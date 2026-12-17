using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace OfficeConnect.Admin
{
    /// <summary>
    /// Computers on another Wi-Fi network (behind a second router) can't be reached from here, but they can reach this PC.
    /// They connect to the callback port and this app runs the admin side of the normal handshake on that connection.
    /// A computer's main connection goes to its card; extra ones (viewer, files) are asked for with "dial".
    /// </summary>
    sealed class CallbackServer
    {
        sealed class PendingDial
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public AgentClient Client;
            public bool Abandoned;
        }

        public static IPAddress BindAddress = IPAddress.Any;
        public static int Port = Const.CallbackPort;

        readonly MainForm main;
        readonly Dictionary<string, PendingDial> dials = new Dictionary<string, PendingDial>();
        readonly HashSet<string> wrongPasswordSeen = new HashSet<string>();
        readonly HashSet<string> unknownSeen = new HashSet<string>();
        readonly ConnectionGuard guard = new ConnectionGuard();
        int active;
        const int MaxActive = 64;
        long acceptNewUntilTicks;
        volatile bool listening;
        volatile string problem;

        public CallbackServer(MainForm main) { this.main = main; }

        public bool Listening { get { return listening; } }
        public string Problem { get { return problem; } }

        /// <summary>
        /// Lets computers this app hasn't seen before connect for a while. Outside that window only known computers
        /// (and connections this app asked for) get a handshake, so a stranger can't collect password-checkable replies.
        /// </summary>
        public void AcceptNewComputers(TimeSpan forHowLong)
        {
            Interlocked.Exchange(ref acceptNewUntilTicks, DateTime.UtcNow.Add(forHowLong).Ticks);
            main.Settings.Log.Write("New computers on other networks may connect until " + DateTime.Now.Add(forHowLong).ToString("HH:mm"));
        }

        public bool AcceptingNew { get { return DateTime.UtcNow.Ticks < Interlocked.Read(ref acceptNewUntilTicks); } }

        bool IsKnown(string aid)
        {
            foreach (var k in main.Settings.Known)
                if (k.Aid.Length > 0 && string.Equals(k.Aid, aid, StringComparison.Ordinal)) return true;
            return false;
        }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "callback listener" };
            t.Start();
        }

        void Loop()
        {
            while (true)
            {
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(BindAddress, Port);
                    listener.ExclusiveAddressUse = true;
                    listener.Start();
                    listening = true;
                    problem = null;
                    while (true)
                    {
                        TcpClient c = listener.AcceptTcpClient();
                        string from = "?";
                        try { from = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString(); } catch { }
                        if (!guard.TryEnter(from)) { try { c.Close(); } catch { } continue; }
                        if (Interlocked.Increment(ref active) > MaxActive)
                        {
                            Interlocked.Decrement(ref active);
                            guard.Leave(from);
                            try { c.Close(); } catch { }
                            continue;
                        }
                        var t = new Thread(() =>
                        {
                            try { Serve(c); }
                            finally { Interlocked.Decrement(ref active); guard.Leave(from); }
                        }) { IsBackground = true, Name = "callback" };
                        t.Start();
                    }
                }
                catch (Exception ex)
                {
                    listening = false;
                    problem = ex is SocketException && ((SocketException)ex).SocketErrorCode == SocketError.AddressAlreadyInUse
                        ? "Port " + Port + " is used by another program on this PC."
                        : ex.Message;
                }
                finally
                {
                    if (listener != null) try { listener.Stop(); } catch { }
                }
                Thread.Sleep(10000);
            }
        }

        void Serve(TcpClient c)
        {
            string ip = "?";
            try
            {
                ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                c.ReceiveTimeout = 10000;
                string aid, token;
                if (!Callback.ReadPreamble(c.GetStream(), out aid, out token)) { c.Close(); return; }
                byte[] key = main.Settings.Key;
                if (key == null) { c.Close(); return; }
                // Only answer a computer we know, a connection we asked for, or anyone while "accept new" is open.
                bool expected;
                if (token == "-") expected = IsKnown(aid) || AcceptingNew;
                else lock (dials) expected = dials.ContainsKey(token);
                if (!expected)
                {
                    lock (unknownSeen)
                        if (unknownSeen.Count < 1000 && unknownSeen.Add(aid))
                            main.Settings.Log.Write("Ignored a computer on another network (" + ip + ") that this app doesn't know yet. To add it, open Settings › Computers on other Wi-Fi… first.");
                    c.Close();
                    return;
                }
                AgentClient client;
                try { client = AgentClient.FromCallback(c, key); }
                catch (AuthException)
                {
                    if (guard.Failed(ip)) main.Settings.Log.Write("Too many failed connections from " + ip + ": ignoring it for 15 minutes");
                    lock (wrongPasswordSeen)
                        if (wrongPasswordSeen.Add(aid))
                            main.Settings.Log.Write("A computer on another network (" + ip + ") uses a different office password");
                    return;
                }
                // It must be the computer it said it was in the first line.
                if (client.AgentId != aid) { client.Close(); return; }
                if (token == "-") { main.OnCallback(client); return; }
                PendingDial p;
                lock (dials)
                {
                    dials.TryGetValue(token, out p);
                    if (p != null && !p.Abandoned) { p.Client = client; p.Done.Set(); return; }
                }
                client.Close();
            }
            catch
            {
                try { c.Close(); } catch { }
            }
        }

        /// <summary>Asks a computer on another network for one more connection (for a viewer or file window).</summary>
        public AgentClient Dial(AgentClient via, int timeoutMs)
        {
            string token = Guid.NewGuid().ToString("N");
            var p = new PendingDial();
            lock (dials) dials[token] = p;
            bool handedOver = false;
            try
            {
                via.Request(new Msg("dial").Set("token", token));
                if (!p.Done.WaitOne(timeoutMs))
                    throw new IOException("The computer didn't open another connection in time. Try again.");
                handedOver = true;
                return p.Client;
            }
            finally
            {
                lock (dials)
                {
                    dials.Remove(token);
                    p.Abandoned = true;
                    // Arrived just after we gave up: nobody will use it.
                    if (!handedOver && p.Client != null) p.Client.Close();
                }
            }
        }
    }
}
