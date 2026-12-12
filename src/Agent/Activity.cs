using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// Samples the foreground app and keyboard/mouse idle time every 5 seconds and writes one line per minute
    /// to activity\yyyy-MM-dd.tsv: "HH:mm  a|i  app  window title".
    /// </summary>
    sealed class ActivityTracker
    {
        public const int IdleAfterSeconds = 120;
        readonly string dir;
        readonly Func<bool> signedIn;

        // live status, read by the admin's tile poll
        public volatile string CurrentApp = "";
        public volatile string CurrentTitle = "";
        public volatile int CurrentIdle;

        public ActivityTracker(string dataDir, Func<bool> signedIn)
        {
            dir = Path.Combine(dataDir, "activity");
            this.signedIn = signedIn;
            Directory.CreateDirectory(dir);
        }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "activity" };
            t.Start();
        }

        void Loop()
        {
            DateTime minute = Trunc(DateTime.Now);
            int samples = 0, activeSamples = 0;
            var apps = new Dictionary<string, int>();
            var titles = new Dictionary<string, int>();
            while (true)
            {
                try
                {
                    Sample();
                    bool active = signedIn() && CurrentIdle < IdleAfterSeconds && CurrentApp.Length > 0;
                    samples++;
                    if (active)
                    {
                        activeSamples++;
                        Bump(apps, CurrentApp);
                        Bump(titles, CurrentApp + "\t" + CurrentTitle);
                    }
                    DateTime now = Trunc(DateTime.Now);
                    if (now != minute)
                    {
                        if (signedIn() && samples > 0)
                        {
                            bool wasActive = activeSamples * 2 >= samples && activeSamples > 0;
                            string app = "", title = "";
                            if (wasActive)
                            {
                                var top = titles.OrderByDescending(kv => kv.Value).First().Key.Split('\t');
                                app = top[0];
                                title = top.Length > 1 ? top[1] : "";
                            }
                            Append(minute, wasActive, app, title);
                        }
                        minute = now;
                        samples = activeSamples = 0;
                        apps.Clear();
                        titles.Clear();
                    }
                }
                catch { }
                Thread.Sleep(5000);
            }
        }

        static void Bump(Dictionary<string, int> d, string k) { int v; d.TryGetValue(k, out v); d[k] = v + 1; }
        static DateTime Trunc(DateTime t) { return new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0); }

        void Sample()
        {
            CurrentIdle = Native.IdleSeconds();
            IntPtr h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) { CurrentApp = ""; CurrentTitle = ""; return; }
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            string app = "";
            try { using (var p = Process.GetProcessById(pid)) app = p.ProcessName; } catch { }
            var sb = new StringBuilder(512);
            Native.GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString().Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            if (title.Length > 200) title = title.Substring(0, 200);
            CurrentApp = app;
            CurrentTitle = title;
        }

        void Append(DateTime minute, bool active, string app, string title)
        {
            string file = Path.Combine(dir, minute.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".tsv");
            File.AppendAllText(file, minute.ToString("HH:mm", CultureInfo.InvariantCulture) + "\t" + (active ? "a" : "i") + "\t" + app + "\t" + title + "\r\n", Encoding.UTF8);
        }

        static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "iexplore", "vivaldi" };

        static readonly Regex MorePages = new Regex(@"\s+and \d+ more pages?$", RegexOptions.IgnoreCase);
        static readonly Regex BrowserSuffix = new Regex(@"\s+[-—–]\s+(Google Chrome|Microsoft\u200b? ?Edge|Mozilla Firefox|Brave|Opera|Vivaldi|Personal|Work|Profile \d+|[^-—–]*profile[^-—–]*)$", RegexOptions.IgnoreCase);

        /// <summary>"YouTube - Personal - Microsoft Edge" -> "YouTube"</summary>
        public static string PageName(string title)
        {
            string t = title ?? "";
            for (int i = 0; i < 4; i++)
            {
                string n = BrowserSuffix.Replace(t, "");
                if (n == t) break;
                t = n;
            }
            t = MorePages.Replace(t, "").Trim();
            return t.Length == 0 ? "(new tab)" : t;
        }

        static readonly Dictionary<string, string> FriendlyApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "chrome", "Google Chrome" }, { "msedge", "Microsoft Edge" }, { "firefox", "Firefox" }, { "explorer", "File Explorer" },
            { "winword", "Word" }, { "excel", "Excel" }, { "powerpnt", "PowerPoint" }, { "outlook", "Outlook" },
            { "whatsapp", "WhatsApp" }, { "whatsapp.root", "WhatsApp" }, { "notepad", "Notepad" }, { "acrord32", "Adobe Reader" },
            { "acrobat", "Adobe Acrobat" }, { "applicationframehost", "Windows app" }, { "lockapp", "Lock screen" }
        };

        public static string FriendlyApp(string app)
        {
            string f;
            if (FriendlyApps.TryGetValue(app ?? "", out f)) return f;
            if (string.IsNullOrEmpty(app)) return "";
            return char.ToUpperInvariant(app[0]) + app.Substring(1);
        }

        public DayReport BuildReport(string date)
        {
            var r = new DayReport { Date = date };
            string file = Path.Combine(dir, date + ".tsv");
            if (!File.Exists(file)) return r;
            var apps = new Dictionary<string, int>();
            var sites = new Dictionary<string, int>();
            var seen = new HashSet<string>();
            string[] lines;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
                lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var p = line.Split('\t');
                if (p.Length < 2 || p[0].Length != 5 || !seen.Add(p[0])) continue;
                int hour;
                if (!int.TryParse(p[0].Substring(0, 2), out hour) || hour < 0 || hour > 23) continue;
                if (p[1] == "a")
                {
                    r.ActiveMinutes++;
                    r.Hours[hour]++;
                    if (r.First == "") r.First = p[0];
                    r.Last = p[0];
                    string app = p.Length > 2 ? p[2] : "";
                    Bump(apps, FriendlyApp(app));
                    if (Browsers.Contains(app) && p.Length > 3) Bump(sites, PageName(p[3]));
                }
                else r.IdleMinutes++;
            }
            r.Apps = apps.OrderByDescending(kv => kv.Value).Take(20).ToList();
            r.Sites = sites.OrderByDescending(kv => kv.Value).Take(20).ToList();
            return r;
        }
    }

    /// <summary>Saves a small screenshot every few minutes to shots\yyyy-MM-dd\HHmmss.jpg and deletes old days.</summary>
    sealed class ScreenshotHistory
    {
        readonly string dir;
        readonly Func<Policy> policy;
        readonly Func<bool> signedIn;
        readonly ActivityTracker activity;
        static readonly Regex DateOk = new Regex(@"^\d{4}-\d{2}-\d{2}$");
        static readonly Regex NameOk = new Regex(@"^\d{6}$");

        public ScreenshotHistory(string dataDir, Func<Policy> policy, Func<bool> signedIn, ActivityTracker activity)
        {
            dir = Path.Combine(dataDir, "shots");
            this.policy = policy;
            this.signedIn = signedIn;
            this.activity = activity;
            Directory.CreateDirectory(dir);
        }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "shots" };
            t.Start();
        }

        void Loop()
        {
            DateTime lastShot = DateTime.MinValue, lastCleanup = DateTime.MinValue;
            Thread.Sleep(20000);
            while (true)
            {
                try
                {
                    var p = policy();
                    if (p.ShotMinutes > 0 && signedIn() && (DateTime.Now - lastShot).TotalMinutes >= p.ShotMinutes)
                    {
                        // Skip while nobody is using the PC: the picture would not change.
                        if (activity.CurrentIdle < p.ShotMinutes * 60 + 60 || lastShot == DateTime.MinValue)
                        {
                            int w, h;
                            byte[] jpg = ScreenGrabber.Capture(1280, 50, out w, out h);
                            string day = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                            Directory.CreateDirectory(day);
                            File.WriteAllBytes(Path.Combine(day, DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture) + ".jpg"), jpg);
                        }
                        lastShot = DateTime.Now;
                    }
                    if ((DateTime.Now - lastCleanup).TotalHours >= 1)
                    {
                        lastCleanup = DateTime.Now;
                        Cleanup(p.KeepDays, "shots");
                        Cleanup(Math.Max(p.KeepDays, 60), "activity");
                    }
                }
                catch { }
                Thread.Sleep(15000);
            }
        }

        void Cleanup(int keepDays, string which)
        {
            string root = which == "shots" ? dir : Path.Combine(Path.GetDirectoryName(dir), "activity");
            string cutoff = DateTime.Now.AddDays(-keepDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!Directory.Exists(root)) return;
            foreach (var e in Directory.EnumerateFileSystemEntries(root))
            {
                string name = Path.GetFileNameWithoutExtension(e);
                if (!DateOk.IsMatch(name) || string.CompareOrdinal(name, cutoff) >= 0) continue;
                try
                {
                    if (Directory.Exists(e)) Directory.Delete(e, true); else File.Delete(e);
                }
                catch { }
            }
        }

        public List<string> List(string date)
        {
            if (!DateOk.IsMatch(date ?? "")) throw new ArgumentException("Bad date");
            string day = Path.Combine(dir, date);
            if (!Directory.Exists(day)) return new List<string>();
            return Directory.GetFiles(day, "*.jpg").Select(Path.GetFileNameWithoutExtension).Where(n => NameOk.IsMatch(n)).OrderBy(n => n).ToList();
        }

        public byte[] Get(string date, string name)
        {
            if (!DateOk.IsMatch(date ?? "") || !NameOk.IsMatch(name ?? "")) throw new ArgumentException("Bad screenshot name");
            return File.ReadAllBytes(Path.Combine(dir, date, name + ".jpg"));
        }
    }
}
