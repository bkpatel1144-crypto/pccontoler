using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OfficeConnect
{
    /// <summary>Office rules the admin sets once; every employee PC keeps a copy and enforces it even when the admin app is closed.</summary>
    public sealed class Policy
    {
        public List<string> BlockedApps = new List<string>();
        public List<string> BlockedSites = new List<string>();
        public bool BlockUsb;
        public int ShotMinutes = 5;   // 0 = no screenshot history
        public int KeepDays = 7;
        public long Version;          // UTC ticks when the admin saved it
        public bool HoursOn;          // app and website blocks apply only in work hours
        public string From = "09:00", To = "18:00";
        public List<int> Days = new List<int> { 1, 2, 3, 4, 5, 6 };   // 1 = Monday ... 7 = Sunday
        // 1.4: ask the employee why the PC was idle after this many minutes (0 = don't ask)
        public int AskAwayMinutes;
        // 1.4: apps or words in the window title whose screen is blurred in screenshots and the small preview
        public List<string> PrivateApps = new List<string>();

        /// <summary>Always blurred, on top of the admin's list: banking and password apps.</summary>
        public static readonly string[] DefaultPrivate = { "bank", "keepass", "1password", "bitwarden", "lastpass" };

        public Msg ToMsg(string op)
        {
            var m = BaseMsg(op);
            // Only sent when set, so older apps and the shared test bytes see exactly the 1.3 rules.
            if (AskAwayMinutes > 0) m.Set("askAway", AskAwayMinutes);
            if (PrivateApps.Count > 0) m.Set("private", string.Join("\n", PrivateApps));
            return m;
        }

        Msg BaseMsg(string op)
        {
            return new Msg(op)
                .Set("apps", string.Join("\n", BlockedApps))
                .Set("sites", string.Join("\n", BlockedSites))
                .Set("usb", BlockUsb)
                .Set("shotMin", ShotMinutes)
                .Set("keepDays", KeepDays)
                .Set("pv", Version)
                .Set("hoursOn", HoursOn)
                .Set("from", From)
                .Set("to", To)
                .Set("days", string.Join(",", Days.Select(d => d.ToString(CultureInfo.InvariantCulture))));
        }

        public static Policy FromMsg(Msg m)
        {
            var p = new Policy();
            p.BlockedApps = SplitApps(m.Get("apps"));
            p.BlockedSites = SplitSites(m.Get("sites"));
            p.BlockUsb = m.GetBool("usb");
            p.ShotMinutes = Math.Max(0, Math.Min(120, m.GetInt("shotMin", 5)));
            p.KeepDays = Math.Max(1, Math.Min(90, m.GetInt("keepDays", 7)));
            p.Version = m.GetLong("pv", 0);
            p.HoursOn = m.GetBool("hoursOn");
            p.From = CleanTime(m.Get("from"), "09:00");
            p.To = CleanTime(m.Get("to"), "18:00");
            if (m.Get("days") != null)
                p.Days = m.Get("days").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => { int d; return int.TryParse(s.Trim(), out d) ? d : 0; })
                    .Where(d => d >= 1 && d <= 7).Distinct().OrderBy(d => d).ToList();
            p.AskAwayMinutes = Math.Max(0, Math.Min(120, m.GetInt("askAway", 0)));
            if (p.AskAwayMinutes > 0 && p.AskAwayMinutes < 5) p.AskAwayMinutes = 5;
            p.PrivateApps = SplitWords(m.Get("private"));
            return p;
        }

        /// <summary>Lines of app names or title words, lowercase, at most 50.</summary>
        public static List<string> SplitWords(string text)
        {
            return (text ?? "").Split(new[] { '\n', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim().ToLowerInvariant()).Select(a => a.EndsWith(".exe") ? a.Substring(0, a.Length - 4) : a)
                .Where(a => a.Length >= 3 && a.Length <= 60).Distinct().Take(50).ToList();
        }

        /// <summary>True when the app or window title in front is on the private list.</summary>
        public bool IsPrivate(string app, string title)
        {
            string a = (app ?? "").ToLowerInvariant(), t = (title ?? "").ToLowerInvariant();
            foreach (var w in PrivateApps.Concat(DefaultPrivate))
                if (a == w || t.Contains(w)) return true;
            return false;
        }

        static string CleanTime(string s, string def)
        {
            DateTime t;
            return DateTime.TryParseExact((s ?? "").Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)
                ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : def;
        }

        /// <summary>True when app and website blocks should be on right now (always, unless limited to work hours).</summary>
        public bool BlocksActive(DateTime now)
        {
            if (!HoursOn) return true;
            int day = now.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)now.DayOfWeek;
            int from = Minutes(From), to = Minutes(To), cur = now.Hour * 60 + now.Minute;
            if (from == to) return Days.Contains(day);
            if (from < to) return Days.Contains(day) && cur >= from && cur < to;
            // Overnight shift, e.g. 22:00-06:00: the part after midnight belongs to the previous day.
            if (cur >= from) return Days.Contains(day);
            int prev = day == 1 ? 7 : day - 1;
            return cur < to && Days.Contains(prev);
        }

        static int Minutes(string hhmm)
        {
            var p = hhmm.Split(':');
            return int.Parse(p[0], CultureInfo.InvariantCulture) * 60 + int.Parse(p[1], CultureInfo.InvariantCulture);
        }

        /// <summary>"Mon–Sat, 09:00–18:00" for the admin.</summary>
        public string HoursText()
        {
            if (!HoursOn) return "All the time";
            string[] names = { "", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
            string days = Days.Count == 7 ? "Every day" : string.Join(", ", Days.Select(d => names[d]));
            return days + ", " + From + "–" + To;
        }

        public void Save(string path)
        {
            var m = ToMsg("policy");
            var sb = new StringBuilder();
            foreach (var kv in m.H)
                sb.Append(kv.Key).Append('=').Append((kv.Value ?? "").Replace("\\", "\\\\").Replace("\n", "\\n")).Append("\r\n");
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static Policy Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new Policy();
                var m = new Msg();
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    m.H[line.Substring(0, i)] = Unescape(line.Substring(i + 1));
                }
                return FromMsg(m);
            }
            catch { return new Policy(); }
        }

        static string Unescape(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    sb.Append(n == 'n' ? '\n' : n);
                }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        /// <summary>"WhatsApp.exe", " steam " -> "whatsapp", "steam"</summary>
        public static List<string> SplitApps(string text)
        {
            return (text ?? "").Split(new[] { '\n', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim().ToLowerInvariant())
                .Select(a => a.EndsWith(".exe") ? a.Substring(0, a.Length - 4) : a)
                .Where(a => a.Length > 0 && a.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                .Distinct().ToList();
        }

        static readonly Regex DomainOk = new Regex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$");

        /// <summary>"https://www.YouTube.com/watch" -> "youtube.com"</summary>
        public static List<string> SplitSites(string text)
        {
            var r = new List<string>();
            foreach (var raw in (text ?? "").Split(new[] { '\n', '\r', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string s = raw.Trim().ToLowerInvariant();
                int i = s.IndexOf("://", StringComparison.Ordinal);
                if (i >= 0) s = s.Substring(i + 3);
                i = s.IndexOfAny(new[] { '/', '?', '#', ':' });
                if (i >= 0) s = s.Substring(0, i);
                if (s.StartsWith("www.")) s = s.Substring(4);
                if (DomainOk.IsMatch(s) && !r.Contains(s)) r.Add(s);
            }
            return r;
        }
    }

    /// <summary>One day's work summary for one PC, built on the employee PC from its activity log.</summary>
    public sealed class DayReport
    {
        public string Date;
        public string First = "", Last = "";   // "HH:mm" of first and last activity
        public int ActiveMinutes, IdleMinutes;
        public int[] Hours = new int[24];      // active minutes per hour
        public List<KeyValuePair<string, int>> Apps = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> Sites = new List<KeyValuePair<string, int>>();
        // 1.4: time away from the PC and why (only when the employee was asked)
        public int OffPcMinutes;
        public List<AwayEntry> Away = new List<AwayEntry>();

        public Msg ToMsg()
        {
            var m = new Msg("report").Set("date", Date).Set("first", First).Set("last", Last)
                .Set("active", ActiveMinutes).Set("idle", IdleMinutes)
                .Set("hours", string.Join(",", Hours.Select(h => h.ToString(CultureInfo.InvariantCulture))));
            if (OffPcMinutes > 0) m.Set("offpc", OffPcMinutes);
            if (Away.Count > 0) m.Set("away", string.Join("\n", Away.Select(a => a.ToLine())));
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                foreach (var list in new[] { Apps, Sites })
                {
                    w.Write(list.Count);
                    foreach (var kv in list) { w.Write(kv.Key); w.Write(kv.Value); }
                }
                w.Flush();
                m.Body = ms.ToArray();
            }
            return m;
        }

        public static DayReport FromMsg(Msg m)
        {
            var r = new DayReport
            {
                Date = m.Get("date"),
                First = m.Get("first") ?? "",
                Last = m.Get("last") ?? "",
                ActiveMinutes = m.GetInt("active", 0),
                IdleMinutes = m.GetInt("idle", 0),
                OffPcMinutes = m.GetInt("offpc", 0)
            };
            foreach (var line in (m.Get("away") ?? "").Split('\n'))
            {
                var a = AwayEntry.FromLine(line);
                if (a != null) r.Away.Add(a);
            }
            var hours = (m.Get("hours") ?? "").Split(',');
            for (int i = 0; i < 24 && i < hours.Length; i++) int.TryParse(hours[i], out r.Hours[i]);
            if (m.Body.Length > 0)
            {
                using (var rd = new BinaryReader(new MemoryStream(m.Body), Encoding.UTF8))
                {
                    foreach (var list in new[] { r.Apps, r.Sites })
                    {
                        int n = rd.ReadInt32();
                        for (int i = 0; i < n; i++) list.Add(new KeyValuePair<string, int>(rd.ReadString(), rd.ReadInt32()));
                    }
                }
            }
            return r;
        }

        public static string FormatMinutes(int min)
        {
            if (min <= 0) return "0m";
            return min >= 60 ? (min / 60) + "h " + (min % 60).ToString("00") + "m" : min + "m";
        }
    }
}
