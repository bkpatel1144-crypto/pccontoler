using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// Runs in the employee's desktop session: answers the admin app (screen, input, files, lock, messages)
    /// and shows the employee-facing notices.
    /// </summary>
    sealed class AgentHelper
    {
        readonly byte[] key;
        readonly int tcpPort;
        readonly int udpPort;
        readonly IPAddress bindAddress;
        readonly AuditLog audit;
        AgentUi ui;

        readonly object userLock = new object();
        UserContext user;

        readonly Dictionary<int, string> modes = new Dictionary<int, string>();
        readonly ConnectionGuard guard = new ConnectionGuard();
        int connCounter;
        int openConnections;
        int adminConnections;

        readonly string dataDir;
        readonly bool machineWide;
        PolicyEnforcer rules;
        ActivityTracker activity;
        ScreenshotHistory shots;
        readonly List<string> inbox = new List<string>();
        readonly List<string> alerts = new List<string>();
        string primaryMac;
        static readonly System.Text.RegularExpressions.Regex DateOk = new System.Text.RegularExpressions.Regex(@"^\d{4}-\d{2}-\d{2}$");

        // Computers on another Wi-Fi network: admin apps this PC connects out to ("hubs", host:port).
        sealed class HubState { public bool Active; public DateTime NextTry; public DateTime ByeUntil; public int Failures; }
        readonly List<string> cmdHubs;
        readonly Dictionary<string, HubState> hubStates = new Dictionary<string, HubState>();
        readonly Dictionary<int, string> connHubs = new Dictionary<int, string>();
        string agentId;

        public AgentHelper(byte[] key, int tcpPort, int udpPort, IPAddress bindAddress, AuditLog audit, string dataDir, bool machineWide, IEnumerable<string> hubs = null)
        {
            this.key = key;
            this.tcpPort = tcpPort;
            this.udpPort = udpPort;
            this.bindAddress = bindAddress;
            this.audit = audit;
            this.dataDir = dataDir;
            this.machineWide = machineWide;
            cmdHubs = Callback.CleanHubs(hubs);
        }

        string AgentId { get { return agentId ?? (agentId = Inventory.MachineId()); } }
        public static string HubsFile(string dir) { return Path.Combine(dir, "hubs.txt"); }

        public void Run()
        {
            ui = new AgentUi();
            ui.OnEmployeeMessage = EnqueueEmployeeMessage;
            var u = User();
            if (u.SignedIn) EnsureFolders(u);
            ui.ShowStartupNotice();
            audit.Write("Agent started for " + u.DisplayName);
            rules = new PolicyEnforcer(dataDir, machineWide, audit, text => ui.Balloon(Const.Product, text));
            rules.OnAlert = Alert;
            rules.Start();
            activity = new ActivityTracker(dataDir, () => User().SignedIn);
            activity.Rules = () => rules.Current;
            activity.AskReason = (entry, answer) => ui.AskAway(entry, answer);
            activity.Start();
            ui.Employee = new EmployeeView(activity, () => rules.Current, audit.FilePath, dataDir);
            if (machineWide) ui.ShowNoticeIfChanged();
            rules.OnChanged = () => { if (machineWide) ui.ShowNoticeIfChanged(); };
            shots = new ScreenshotHistory(dataDir, () => rules.Current, () => User().SignedIn, activity);
            shots.Start();
            StartThread(ListenLoop, "listen");
            StartThread(DiscoveryLoop, "discovery");
            StartThread(CallbackLoop, "callback");
            StartThread(Housekeeping, "housekeeping");
            StartThread(() => PcHealth.Monitor(Alert), "health");
            Application.Run(ui.Context);
        }

        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        /// <summary>
        /// Keeps the agent light: below-normal CPU priority (the employee's apps always come first), and once
        /// nobody has looked at the screen for two minutes the big picture buffers go back to Windows.
        /// </summary>
        void Housekeeping()
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            Thread.Sleep(30000);
            Trim();
            while (true)
            {
                Thread.Sleep(60000);
                bool watched;
                lock (modes) watched = modes.Count > 0;
                if (watched) continue;
                ScreenGrabber.ReleaseIfIdle(TimeSpan.FromMinutes(2));
                Trim();
            }
        }

        static void Trim()
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }

        static void StartThread(ThreadStart fn, string name)
        {
            var t = new Thread(fn);
            t.IsBackground = true;
            t.Name = name;
            t.Start();
        }

        void Alert(string kind, string text)
        {
            lock (alerts)
            {
                alerts.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "\t" + kind + "\t" + text.Replace("\t", " ").Replace("\n", " "));
                if (alerts.Count > 100) alerts.RemoveAt(0);
            }
        }

        bool EnqueueEmployeeMessage(string text)
        {
            lock (inbox)
            {
                inbox.Add(DateTime.Now.ToString("HH:mm") + "\t" + text.Replace("\n", " ").Replace("\r", " "));
                if (inbox.Count > 50) inbox.RemoveAt(0);
            }
            audit.Write("Employee sent a message to the administrator");
            return Thread.VolatileRead(ref adminConnections) > 0;
        }

        UserContext User()
        {
            lock (userLock)
            {
                if (user == null || !user.SignedIn)
                {
                    bool wasSignedIn = user != null && user.SignedIn;
                    user = UserContext.Detect();
                    if (user.SignedIn && !wasSignedIn && ui != null) EnsureFolders(user);
                }
                return user;
            }
        }

        void EnsureFolders(UserContext u)
        {
            if (u.Desktop == null) return;
            try
            {
                u.RunAsUser(delegate
                {
                    Directory.CreateDirectory(Path.Combine(u.Desktop, Const.OutboxFolder));
                });
            }
            catch (Exception ex) { audit.Write("Could not create the outbox folder: " + ex.Message); }
        }

        // ---------------- network ----------------

        void ListenLoop()
        {
            while (true)
            {
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(bindAddress, tcpPort);
                    listener.ExclusiveAddressUse = true;
                    listener.Start();
                    while (true)
                    {
                        TcpClient c = listener.AcceptTcpClient();
                        string from = "?";
                        try { from = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString(); } catch { }
                        if (!guard.TryEnter(from))
                        {
                            c.Close();
                            continue;
                        }
                        if (Interlocked.Increment(ref openConnections) > 40)
                        {
                            Interlocked.Decrement(ref openConnections);
                            guard.Leave(from);
                            c.Close();
                            continue;
                        }
                        var t = new Thread(delegate () { try { HandleClient(c); } finally { guard.Leave(from); } });
                        t.IsBackground = true;
                        t.Start();
                    }
                }
                catch (Exception ex)
                {
                    audit.Write("Network listener problem: " + ex.Message);
                }
                finally
                {
                    if (listener != null) try { listener.Stop(); } catch { }
                }
                Thread.Sleep(3000);
            }
        }

        // ---------- computers on another Wi-Fi: connect out to the admin app ----------

        /// <summary>Keeps one connection open to every admin app this PC knows about (see <see cref="Callback"/>).</summary>
        void CallbackLoop()
        {
            while (true)
            {
                try
                {
                    foreach (var hub in Hubs())
                    {
                        lock (hubStates)
                        {
                            HubState s;
                            if (!hubStates.TryGetValue(hub, out s)) hubStates[hub] = s = new HubState();
                            if (s.Active || DateTime.UtcNow < s.NextTry) continue;
                            s.Active = true;
                        }
                        string h = hub;
                        StartThread(() => CallHub(h, "-"), "callback " + h);
                    }
                }
                catch { }
                Thread.Sleep(2000);
            }
        }

        /// <summary>Admin addresses from setup (hubs.txt), the ones admin apps sent, and --hub for tests.</summary>
        List<string> Hubs()
        {
            var list = new List<string>(cmdHubs);
            try { if (File.Exists(HubsFile(dataDir))) list.AddRange(File.ReadAllLines(HubsFile(dataDir))); } catch { }
            return Callback.CleanHubs(list);
        }

        /// <summary>Opens a connection to an admin app and then serves it exactly like one the admin opened.</summary>
        void CallHub(string hub, string token)
        {
            bool main = token == "-";
            bool served = false;
            try
            {
                string host; int port;
                if (!Callback.ParseHub(hub, out host, out port)) return;
                var c = new TcpClient();
                try
                {
                    var ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(5000)) throw new TimeoutException();
                    c.EndConnect(ar);
                    c.SendTimeout = 10000;
                    byte[] pre = Callback.Preamble(AgentId, token);
                    c.GetStream().Write(pre, 0, pre.Length);
                }
                catch { c.Close(); throw; }
                if (Interlocked.Increment(ref openConnections) > 40)
                {
                    Interlocked.Decrement(ref openConnections);
                    c.Close();
                    return;
                }
                served = HandleClient(c, hub);
            }
            catch { }
            finally
            {
                if (main)
                    lock (hubStates)
                    {
                        HubState s;
                        if (hubStates.TryGetValue(hub, out s))
                        {
                            s.Active = false;
                            if (served) s.Failures = 0; else s.Failures = Math.Min(s.Failures + 1, 6);
                            // Quick retry after a dropped connection; slower and slower while the admin can't be reached.
                            double wait = served ? 3 : Math.Min(60, 5 * Math.Pow(2, s.Failures - 1));
                            s.NextTry = DateTime.UtcNow.AddSeconds(wait);
                            if (s.ByeUntil > s.NextTry) s.NextTry = s.ByeUntil;
                        }
                    }
            }
        }

        bool HandleClient(TcpClient c, string hub = null)
        {
            int connId = Interlocked.Increment(ref connCounter);
            string ip = "?";
            SecureChannel ch = null;
            bool authenticated = false;
            try
            {
                ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                if (hub != null) lock (connHubs) connHubs[connId] = hub;
                try { ch = SecureChannel.Accept(c, key); }
                catch (AuthException)
                {
                    audit.Write((hub != null ? "The admin app at " + hub : "A connection from " + ip) + " uses a different office password");
                    if (hub == null && guard.Failed(ip))
                        audit.Write("Too many wrong passwords from " + ip + ": connections from there are refused for 15 minutes");
                    return false;
                }
                if (hub == null) guard.Succeeded(ip);

                var u = User();
                var vs = SystemInformation.VirtualScreen;
                var net = NetInfo.Current();
                ch.Send(new Msg("hello")
                    .Set("machine", Environment.MachineName)
                    .Set("user", u.DisplayName)
                    .Set("os", Environment.OSVersion.VersionString)
                    .Set("platform", "windows")
                    .Set("mac", primaryMac ?? (primaryMac = Inventory.PrimaryMac()))
                    .Set("v", Const.Version)
                    .Set("sw", vs.Width)
                    .Set("sh", vs.Height)
                    .Set("pv", rules.Current.Version)
                    .Set("aid", AgentId)
                    .Set("ip", net.Ip)
                    .Set("net", net.Net)
                    .Set("wifi", net.Wifi)
                    .Set("via", hub != null ? "callback" : "direct"));
                Interlocked.Increment(ref adminConnections);
                authenticated = true;
                if (hub != null) audit.Write("Connected to the admin app at " + hub);

                while (true)
                {
                    Msg m = ch.Receive();
                    Msg r;
                    try { r = Handle(m, connId, ip); }
                    catch (Exception ex) { r = new Msg(m.Op).Set("err", ex.Message); }
                    string id = m.Get("id");
                    if (r != null && id != null)
                    {
                        r.H["id"] = id;
                        ch.Send(r);
                    }
                }
            }
            catch (IOException) { }                 // the admin closed the connection or the network dropped
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            catch (CryptographicException) { audit.Write("Dropped a connection from " + ip + ": a message failed its integrity check"); }
            catch (Exception ex) { audit.Write("Connection from " + ip + " ended by an unexpected error: " + ex.GetType().Name + ": " + ex.Message); }
            finally
            {
                SetMode(connId, "none", ip);
                if (authenticated) Interlocked.Decrement(ref adminConnections);
                if (ch != null) ch.Dispose(); else try { c.Close(); } catch { }
                Interlocked.Decrement(ref openConnections);
                lock (connHubs) connHubs.Remove(connId);
            }
            return authenticated;
        }

        string HubOf(int connId)
        {
            string hub;
            lock (connHubs) connHubs.TryGetValue(connId, out hub);
            return hub;
        }

        Msg Handle(Msg m, int connId, string ip)
        {
            switch (m.Op)
            {
                case "ping":
                    return new Msg("pong");

                case "frame":
                case "status":
                    {
                        // "status" is the same report without a picture: the admin uses it while its window is
                        // hidden or this PC is scrolled out of view, so nothing is captured or encoded.
                        // A readable picture only while the employee sees the black (viewing) or red (controlling)
                        // notice. Without it, the admin gets the small preview the employee was told about.
                        int w = 0, h = 0;
                        int maxW = ViewingNoticeShown(connId) ? 3840 : Const.PreviewMaxWidth;
                        byte[] jpg = m.Op == "frame"
                            ? ScreenGrabber.Capture(Clamp(m.GetInt("w", 1600), 160, maxW), Clamp(m.GetInt("q", 60), 10, 95), out w, out h)
                            : new byte[0];
                        string title = activity.CurrentTitle ?? "";
                        // A private app (banking, passwords, the admin's list) in front: the small preview is blurred and
                        // its window title hidden. Full view still shows it, with the black notice on the employee's screen.
                        if (rules.Current.IsPrivate(activity.CurrentApp, title) && !ViewingNoticeShown(connId))
                        {
                            if (jpg.Length > 0) { var b = ImageUtil.Blur(jpg); if (b.Length > 0) jpg = b; }
                            title = "Private app";
                        }
                        if (title.Length > 150) title = title.Substring(0, 150);
                        int waiting;
                        lock (inbox) waiting = inbox.Count;
                        int alertCount;
                        lock (alerts) alertCount = alerts.Count;
                        var r = new Msg("frame").Set("w", w).Set("h", h)
                            .Set("idle", activity.CurrentIdle)
                            .Set("app", ActivityTracker.FriendlyApp(activity.CurrentApp))
                            .Set("title", title)
                            .Set("signedIn", User().SignedIn)
                            .Set("user", User().DisplayName)
                            .Set("inbox", waiting)
                            .Set("alerts", alertCount);
                        var net = NetInfo.Current();
                        r.Set("ip", net.Ip).Set("net", net.Net).Set("wifi", net.Wifi);
                        r.Body = jpg;
                        return r;
                    }

                case "inbox":
                    {
                        string all;
                        lock (inbox) { all = string.Join("\n", inbox); inbox.Clear(); }
                        var r = new Msg("inbox");
                        r.Body = Encoding.UTF8.GetBytes(all);
                        return r;
                    }

                case "alerts":
                    {
                        string all;
                        lock (alerts) { all = string.Join("\n", alerts); alerts.Clear(); }
                        var r = new Msg("alerts");
                        r.Body = Encoding.UTF8.GetBytes(all);
                        return r;
                    }

                case "info":
                    return Inventory.Build(User().DisplayName).Set("ack", ui.NoticeAcknowledged());

                case "days":
                    {
                        string from = m.Get("from") ?? "", to = m.Get("to") ?? "";
                        if (!DateOk.IsMatch(from) || !DateOk.IsMatch(to)) throw new ArgumentException("Bad date");
                        return new Msg("days") { Body = WorkDay.Encode(activity.BuildDays(from, to)) };
                    }

                case "health":
                    return PcHealth.Check();

                case "procs":
                    return FixTools.Processes();

                case "kill":
                    {
                        string name = FixTools.Kill(m.GetInt("pid", -1));
                        audit.Write("Admin closed the app " + name + " (" + ip + ")");
                        ui.Balloon(Const.Product, "Your administrator closed " + ActivityTracker.FriendlyApp(name) + " on this PC.");
                        return new Msg("ok").Set("name", name);
                    }

                case "services":
                    return FixTools.Services();

                case "svc":
                    {
                        string a = m.Get("a") ?? "";
                        string name = FixTools.Service(m.Get("name") ?? "", a);
                        audit.Write("Admin did " + a + " on the Windows service " + name + " (" + ip + ")");
                        ui.Balloon(Const.Product, "Your administrator is fixing something in the background (" + a + " " + name + ").");
                        return new Msg("ok").Set("name", name);
                    }

                case "apps":
                    return FixTools.InstalledApps();

                case "run":
                    {
                        string cmd = m.Get("cmd") ?? "";
                        audit.Write("Admin ran a command: " + (cmd.Length > 300 ? cmd.Substring(0, 300) + "…" : cmd) + " (" + ip + ")");
                        ui.Balloon(Const.Product, "Your administrator is fixing something in the background. You can keep working.");
                        return FixTools.Run(cmd, m.GetInt("t", 60));
                    }

                case "open":
                    {
                        string url = m.Get("url") ?? "";
                        Inventory.OpenUrl(url, User());
                        audit.Write("Admin opened a website on this PC: " + url + " (" + ip + ")");
                        return new Msg("ok");
                    }

                case "report":
                    {
                        string date = m.Get("date") ?? "";
                        if (!DateOk.IsMatch(date)) throw new ArgumentException("Bad date");
                        var r = activity.BuildReport(date).ToMsg();
                        r.Set("user", User().DisplayName);
                        return r;
                    }

                case "shots":
                    {
                        var r = new Msg("shots");
                        r.Body = Encoding.UTF8.GetBytes(string.Join("\n", shots.List(m.Get("date"))));
                        return r;
                    }

                case "shot":
                    {
                        var r = new Msg("shot");
                        r.Body = shots.Get(m.Get("date"), m.Get("name"));
                        return r;
                    }

                case "getpolicy":
                    return rules.Current.ToMsg("policy");

                case "setpolicy":
                    rules.Update(Policy.FromMsg(m));
                    audit.Write("Rules changed by admin (" + ip + ")");
                    return new Msg("ok");

                case "power":
                    return Power(m.Get("a") ?? "", ip);

                case "mouse":
                    if (ControlAllowed(connId))
                        InputInjector.Mouse(m.GetDouble("x", 0), m.GetDouble("y", 0), m.Get("a") ?? "move", m.Get("b") ?? "left");
                    return null;

                case "wheel":
                    if (ControlAllowed(connId)) InputInjector.Wheel(m.GetInt("d", 0));
                    return null;

                case "key":
                    if (ControlAllowed(connId)) InputInjector.Key(m.GetInt("vk", 0), m.GetBool("down"), m.GetBool("ext"));
                    return null;

                case "mode":
                    {
                        string mode = m.Get("m");
                        if (mode != "view" && mode != "control") mode = "none";
                        SetMode(connId, mode, ip);
                        return new Msg("ok");
                    }

                case "lock":
                    {
                        bool on = m.GetBool("on");
                        ui.SetLocked(on);
                        audit.Write((on ? "Screen locked" : "Screen unlocked") + " by admin (" + ip + ")");
                        return new Msg("ok");
                    }

                case "msg":
                    {
                        string text = m.Get("text") ?? "";
                        if (text.Length > 2000) text = text.Substring(0, 2000);
                        ui.ShowMessage(text);
                        audit.Write("Admin sent a message (" + ip + ")");
                        return new Msg("ok");
                    }

                case "paths":
                    {
                        var u = User();
                        var r = new Msg("paths").Set("user", u.DisplayName).Set("signedIn", u.SignedIn).Set("sep", "\\");
                        if (u.Desktop != null)
                        {
                            EnsureFolders(u);
                            r.Set("desktop", u.Desktop)
                             .Set("fromAdmin", Path.Combine(u.Desktop, Const.FromAdminFolder))
                             .Set("outbox", Path.Combine(u.Desktop, Const.OutboxFolder));
                        }
                        return r;
                    }

                case "ls":
                    return List(m);

                case "get":
                    return Get(m);

                case "put":
                    return Put(m, ip);

                case "outdone":
                    return OutboxDone(m, ip);

                case "hubs":
                    {
                        // The admin app's own addresses: remembered so this PC can still reach it from another Wi-Fi.
                        var sent = Callback.CleanHubs(new[] { m.Get("list") ?? "" });
                        if (sent.Count > 0)
                        {
                            var old = new List<string>();
                            try { if (File.Exists(HubsFile(dataDir))) old.AddRange(File.ReadAllLines(HubsFile(dataDir))); } catch { }
                            var merged = Callback.CleanHubs(sent.Concat(old));
                            if (!merged.SequenceEqual(Callback.CleanHubs(old)))
                                try { File.WriteAllLines(HubsFile(dataDir), merged.ToArray()); } catch { }
                        }
                        return new Msg("ok").Set("n", sent.Count);
                    }

                case "dial":
                    {
                        // The admin app wants another connection (a viewer or file window) to this PC on another Wi-Fi.
                        string hub = HubOf(connId);
                        if (hub == null) throw new InvalidOperationException("Only computers that connect to the admin app can do this.");
                        string token = m.Get("token");
                        if (!Callback.IsValidId(token) || token == "-") throw new ArgumentException("Bad request");
                        StartThread(() => CallHub(hub, token), "dial");
                        return new Msg("ok");
                    }

                case "bye":
                    {
                        // The admin app already reaches this PC directly; try again later instead of right away.
                        string hub = HubOf(connId);
                        if (hub != null)
                            lock (hubStates)
                            {
                                HubState s;
                                if (hubStates.TryGetValue(hub, out s)) s.ByeUntil = DateTime.UtcNow.AddSeconds(Clamp(m.GetInt("retry", 120), 10, 900));
                            }
                        return null;
                    }

                case "wol":
                    {
                        // Wake another computer on this PC's network (the admin is on a different one).
                        string mac = m.Get("mac") ?? "";
                        if (!WakeOnLan.IsValid(mac)) throw new ArgumentException("That isn't a network (MAC) address.");
                        WakeOnLan.Send(mac, m.Get("ip"));
                        audit.Write("Sent a wake-up to " + mac + " for the admin (" + ip + ")");
                        return new Msg("ok");
                    }

                default:
                    throw new InvalidOperationException("Unknown command: " + m.Op);
            }
        }

        static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }

        Msg Power(string action, string ip)
        {
            if (!machineWide) throw new InvalidOperationException("Restart and shut down are turned off in test mode.");
            string args;
            switch (action)
            {
                case "restart":
                    args = "/r /t 60 /c \"Your administrator is restarting this PC in 1 minute. Please save your work.\"";
                    break;
                case "shutdown":
                    args = "/s /t 60 /c \"Your administrator is shutting down this PC in 1 minute. Please save your work.\"";
                    break;
                case "cancel":
                    args = "/a";
                    break;
                case "logoff":
                    audit.Write("Admin signed out the user (" + ip + ")");
                    if (!Native.WTSLogoffSession(IntPtr.Zero, System.Diagnostics.Process.GetCurrentProcess().SessionId, false))
                        throw new InvalidOperationException("Could not sign out the user.");
                    return new Msg("ok");
                default:
                    throw new ArgumentException("Unknown power action");
            }
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false }))
                p.WaitForExit(10000);
            audit.Write("Admin requested " + action + " (" + ip + ")");
            return new Msg("ok");
        }

        void RunFileOp(bool asUser, Action a)
        {
            if (!asUser) { a(); return; }
            var u = User();
            if (!u.SignedIn) throw new InvalidOperationException("Nobody is signed in on this PC right now.");
            u.RunAsUser(a);
        }

        Msg List(Msg m)
        {
            string path = m.Get("path");
            var list = new List<RemoteEntry>();
            RunFileOp(m.GetBool("user"), delegate
            {
                if (string.IsNullOrEmpty(path))
                {
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (d.DriveType == DriveType.Network || !d.IsReady) continue;
                            list.Add(new RemoteEntry { Name = d.Name, IsDir = true });
                        }
                        catch { }
                    }
                }
                else
                {
                    foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        try
                        {
                            bool isDir = (e.Attributes & FileAttributes.Directory) != 0;
                            list.Add(new RemoteEntry
                            {
                                Name = e.Name,
                                IsDir = isDir,
                                Size = isDir ? 0 : ((FileInfo)e).Length,
                                Modified = e.LastWriteTime
                            });
                        }
                        catch { }
                    }
                }
            });
            var r = new Msg("list");
            r.Body = RemoteEntry.Encode(list);
            return r;
        }

        Msg Get(Msg m)
        {
            string path = m.Get("path");
            long off = Math.Max(0, m.GetLong("off", 0));
            int len = Clamp(m.GetInt("len", Const.ChunkSize), 1, Const.ChunkSize);
            var r = new Msg("data");
            RunFileOp(m.GetBool("user"), delegate
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long size = fs.Length;
                    r.Set("size", size);
                    long start = Math.Min(off, size);
                    fs.Seek(start, SeekOrigin.Begin);
                    int want = (int)Math.Min(len, size - start);
                    byte[] buf = new byte[want];
                    int got = 0;
                    while (got < want)
                    {
                        int n = fs.Read(buf, got, want - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got < want) Array.Resize(ref buf, got);
                    r.Body = buf;
                }
            });
            if (off == 0) audit.Write("Admin copied a file from this PC: " + path);
            return r;
        }

        Msg Put(Msg m, string ip)
        {
            string path = m.Get("path");
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || Path.GetFileName(path).Length == 0)
                throw new ArgumentException("Invalid destination path");
            long off = Math.Max(0, m.GetLong("off", 0));
            bool final = m.GetBool("final");
            bool asUser = m.GetBool("user");
            string partial = path + ".ocpart";
            string saved = null;
            RunFileOp(asUser, delegate
            {
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                using (var fs = new FileStream(partial, off == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    if (fs.Length != off) throw new IOException("Upload interrupted; please send the file again.");
                    fs.Seek(off, SeekOrigin.Begin);
                    fs.Write(m.Body, 0, m.Body.Length);
                }
                if (final)
                {
                    saved = UniquePath(path);
                    File.Move(partial, saved);
                }
            });
            if (final)
            {
                audit.Write("Admin sent a file to this PC: " + saved + " (" + ip + ")");
                if (asUser)
                    ui.Balloon("File from your administrator", Path.GetFileName(saved) + " was saved in the \"" + Const.FromAdminFolder + "\" folder on your Desktop.");
            }
            return new Msg("ok").Set("saved", saved ?? path);
        }

        Msg OutboxDone(Msg m, string ip)
        {
            string name = Path.GetFileName(m.Get("name") ?? "");
            if (name.Length == 0) throw new ArgumentException("Missing file name");
            var u = User();
            if (u.Desktop == null) throw new InvalidOperationException("Nobody is signed in on this PC right now.");
            string outbox = Path.Combine(u.Desktop, Const.OutboxFolder);
            RunFileOp(true, delegate
            {
                string sentDir = Path.Combine(outbox, "Sent");
                Directory.CreateDirectory(sentDir);
                File.Move(Path.Combine(outbox, name), UniquePath(Path.Combine(sentDir, name)));
            });
            audit.Write("Admin collected " + name + " from the " + Const.OutboxFolder + " folder (" + ip + ")");
            ui.Balloon(Const.Product, name + " was delivered to your administrator. It is now in " + Const.OutboxFolder + "\\Sent.");
            return new Msg("ok");
        }

        static string UniquePath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(p) && !Directory.Exists(p)) return p;
            }
        }

        void SetMode(int connId, string mode, string ip)
        {
            string prev;
            string overall;
            lock (modes)
            {
                modes.TryGetValue(connId, out prev);
                if (prev == null) prev = "none";
                if (mode == "none") modes.Remove(connId); else modes[connId] = mode;
                overall = modes.ContainsValue("control") ? "control" : modes.ContainsValue("view") ? "view" : "none";
            }
            if (ui != null) ui.SetBanner(overall);
            if (prev == mode) return;
            if (mode == "control") audit.Write("Admin started controlling this PC (" + ip + ")");
            else if (mode == "view") audit.Write((prev == "control" ? "Admin stopped controlling, still viewing (" : "Admin started viewing this screen (") + ip + ")");
            else audit.Write("Admin stopped " + (prev == "control" ? "controlling this PC" : "viewing this screen") + " (" + ip + ")");
        }

        bool ViewingNoticeShown(int connId)
        {
            lock (modes)
            {
                string v;
                return modes.TryGetValue(connId, out v) && (v == "view" || v == "control");
            }
        }

        bool ControlAllowed(int connId)
        {
            lock (modes)
            {
                string v;
                return modes.TryGetValue(connId, out v) && v == "control";
            }
        }

        void DiscoveryLoop()
        {
            while (true)
            {
                try
                {
                    using (var udp = new UdpClient(new IPEndPoint(bindAddress, udpPort)))
                    {
                        while (true)
                        {
                            var from = new IPEndPoint(IPAddress.Any, 0);
                            byte[] data;
                            try { data = udp.Receive(ref from); }
                            catch (SocketException) { continue; }
                            if (data.Length != DiscoveryProto.Query.Length || Encoding.ASCII.GetString(data) != DiscoveryProto.Query) continue;
                            // No user name: anyone on the network can ask. The admin learns it after proving the password.
                            string reply = DiscoveryProto.ReplyPrefix + Clean(Environment.MachineName) + "||" + tcpPort + "|" + Const.Version + "|windows";
                            byte[] rb = Encoding.UTF8.GetBytes(reply);
                            try { udp.Send(rb, rb.Length, from); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    audit.Write("Discovery problem: " + ex.Message);
                }
                Thread.Sleep(5000);
            }
        }

        static string Clean(string s) { return (s ?? "").Replace("|", "/"); }
    }
}
