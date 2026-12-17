using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OfficeConnect
{
    /// <summary>Why an employee was away from the PC. Asked when they come back (only if the admin turned it on).</summary>
    public static class AwayReasons
    {
        public const string Meeting = "meeting", Call = "call", Work = "work", Break = "break", None = "none";
        public static readonly string[] All = { Meeting, Call, Work, Break };

        /// <summary>Meetings, phone calls and work away from the PC count as working time.</summary>
        public static bool CountsAsWork(string r) { return r == Meeting || r == Call || r == Work; }

        public static string Label(string r)
        {
            switch (r)
            {
                case Meeting: return "Meeting";
                case Call: return "Phone call";
                case Work: return "Work away from the PC";
                case Break: return "Break";
                default: return "Not answered";
            }
        }
    }

    /// <summary>A stretch of time away from the PC and the reason the employee gave.</summary>
    public sealed class AwayEntry
    {
        public string From = "", To = "", Reason = AwayReasons.None;

        public int Minutes
        {
            get
            {
                int a = Workday.ToMinutes(From), b = Workday.ToMinutes(To);
                return a < 0 || b < 0 ? 0 : Math.Max(0, b - a);
            }
        }

        public string ToLine() { return From + "\t" + To + "\t" + Reason; }

        public static AwayEntry FromLine(string line)
        {
            var p = (line ?? "").Split('\t');
            if (p.Length < 3 || Workday.ToMinutes(p[0]) < 0 || Workday.ToMinutes(p[1]) < 0) return null;
            string r = AwayReasons.All.Contains(p[2]) ? p[2] : AwayReasons.None;
            return new AwayEntry { From = p[0], To = p[1], Reason = r };
        }
    }

    /// <summary>One day of one PC, for the attendance sheet: first and last use, working and idle minutes.</summary>
    public sealed class WorkDay
    {
        public string Date = "";
        public string First = "", Last = "";      // HH:mm, empty when the PC wasn't used
        public int Active, Idle, OffPc;           // minutes; OffPc = meetings, calls and work away from the PC

        public bool Used { get { return First.Length > 0; } }

        /// <summary>Minutes from first to last use: how long the employee was at work.</summary>
        public int Span
        {
            get
            {
                int a = Workday.ToMinutes(First), b = Workday.ToMinutes(Last);
                return a < 0 || b < 0 ? 0 : Math.Max(0, b - a + 1);
            }
        }

        public string ToLine()
        {
            return string.Join("\t", Date, First, Last, Active.ToString(CultureInfo.InvariantCulture),
                Idle.ToString(CultureInfo.InvariantCulture), OffPc.ToString(CultureInfo.InvariantCulture));
        }

        public static WorkDay FromLine(string line)
        {
            var p = (line ?? "").Split('\t');
            if (p.Length < 5 || !Workday.IsDate(p[0])) return null;
            var d = new WorkDay { Date = p[0], First = Workday.ToMinutes(p[1]) >= 0 ? p[1] : "", Last = Workday.ToMinutes(p[2]) >= 0 ? p[2] : "" };
            int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out d.Active);
            int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out d.Idle);
            if (p.Length > 5) int.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out d.OffPc);
            if (d.Last.Length == 0) d.First = "";
            return d;
        }

        public static byte[] Encode(IEnumerable<WorkDay> days)
        {
            return Encoding.UTF8.GetBytes(string.Join("\n", days.Select(d => d.ToLine())));
        }

        public static List<WorkDay> Decode(byte[] body)
        {
            return Encoding.UTF8.GetString(body ?? new byte[0]).Split('\n').Select(FromLine).Where(d => d != null).ToList();
        }

        public static WorkDay FromReport(DayReport r)
        {
            return new WorkDay { Date = r.Date ?? "", First = r.First ?? "", Last = r.Last ?? "", Active = r.ActiveMinutes, Idle = r.IdleMinutes, OffPc = r.OffPcMinutes };
        }
    }

    public static class Workday
    {
        /// <summary>"09:05" → 545; anything else → -1.</summary>
        public static int ToMinutes(string hhmm)
        {
            DateTime t;
            if (!DateTime.TryParseExact((hhmm ?? "").Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return -1;
            return t.Hour * 60 + t.Minute;
        }

        public static string FromMinutes(int m)
        {
            m = Math.Max(0, Math.Min(23 * 60 + 59, m));
            return (m / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (m % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        public static bool IsDate(string s)
        {
            DateTime d;
            return DateTime.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }

        public static string DateKey(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
    }

    /// <summary>Rows of text for lists (running apps, services, installed apps): one row per line, columns split by tabs.</summary>
    public static class Tsv
    {
        public static string Clean(string s)
        {
            return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        public static byte[] Encode(IEnumerable<string[]> rows)
        {
            return Encoding.UTF8.GetBytes(string.Join("\n", rows.Select(r => string.Join("\t", r.Select(Clean)))));
        }

        public static List<string[]> Decode(byte[] body)
        {
            return Encoding.UTF8.GetString(body ?? new byte[0])
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r').Split('\t')).ToList();
        }
    }

    /// <summary>A problem a PC found with itself, in plain words.</summary>
    public sealed class HealthIssue
    {
        public const string Disk = "disk", Antivirus = "antivirus", Restart = "restart", Memory = "memory", Firewall = "firewall";
        public string Kind = "", Text = "";

        public static string Title(string kind)
        {
            switch (kind)
            {
                case Disk: return "Disk almost full";
                case Antivirus: return "Antivirus off";
                case Restart: return "Restart needed";
                case Memory: return "Memory full";
                case Firewall: return "Firewall off";
                default: return "Problem";
            }
        }
    }
}

namespace OfficeConnect
{
    /// <summary>An employee's request to correct a day, sent as a message: "[FIX] yyyy-MM-dd|HH:mm|HH:mm|reason".</summary>
    public static class FixRequest
    {
        public const string Prefix = "[FIX] ";

        public static string Format(string date, string start, string end, string reason)
        {
            string why = System.Text.RegularExpressions.Regex.Replace((reason ?? "").Replace('|', '/'), @"\s+", " ").Trim();
            if (why.Length > 200) why = why.Substring(0, 200);
            return Prefix + date + "|" + start + "|" + end + "|" + why;
        }

        public static bool TryParse(string text, out string date, out string start, out string end, out string reason)
        {
            date = start = end = reason = "";
            if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            var p = text.Substring(Prefix.Length).Split(new[] { '|' }, 4);
            if (p.Length < 4 || !Workday.IsDate(p[0]) || Workday.ToMinutes(p[1]) < 0 || Workday.ToMinutes(p[2]) <= Workday.ToMinutes(p[1])) return false;
            date = p[0]; start = p[1]; end = p[2]; reason = p[3];
            return true;
        }
    }
}
