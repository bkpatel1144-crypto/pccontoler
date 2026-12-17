using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>
    /// The office's attendance book, kept on the admin PC: rules (start time, half day, weekly off, late marks,
    /// holidays), each employee's monthly salary, day corrections and the employees' fix requests.
    /// Each employee PC keeps its own record of the days; this only adds what the admin decided.
    /// </summary>
    sealed class AttendanceBook
    {
        public sealed class Fix { public string In = "", Out = "", Status = "", Note = ""; }
        public sealed class Request { public string Key = "", Pc = "", Employee = "", Date = "", In = "", Out = "", Reason = "", Sent = ""; }

        public string Start = "10:00";
        public int GraceMinutes = 15;
        public int HalfBelowHours = 5;       // at work less than this: half day
        public int AbsentBelowHours = 2;     // less than this: absent
        public List<int> OffDays = new List<int> { 7 };   // 1 = Monday ... 7 = Sunday
        public int LatesPerHalfDay = 3;      // every N late marks cut half a day's pay (0 = never)
        public HashSet<string> Holidays = new HashSet<string>();
        public readonly Dictionary<string, decimal> Salary = new Dictionary<string, decimal>();
        public readonly Dictionary<string, Fix> Fixes = new Dictionary<string, Fix>();     // key|date
        public readonly List<Request> Requests = new List<Request>();

        readonly string path, cacheDir;
        public readonly object Gate = new object();
        public event Action Changed;

        public AttendanceBook(string dir)
        {
            path = Path.Combine(dir, "attendance.txt");
            cacheDir = Path.Combine(dir, "attendance");
            Load();
        }

        public static string KeyOf(PcTile t)
        {
            var k = t.Known;
            return k != null && !string.IsNullOrEmpty(k.Aid) ? "aid:" + k.Aid : "host:" + t.Host.ToLowerInvariant();
        }

        void Load()
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    var p = k.Split('|');
                    switch (p[0])
                    {
                        case "start": if (Workday.ToMinutes(v) >= 0) Start = v; break;
                        case "grace": GraceMinutes = Clamp(v, 0, 240, 15); break;
                        case "half": HalfBelowHours = Clamp(v, 1, 16, 5); break;
                        case "absent": AbsentBelowHours = Clamp(v, 0, 16, 2); break;
                        case "lates": LatesPerHalfDay = Clamp(v, 0, 31, 3); break;
                        case "off": OffDays = v.Split(',').Select(s => Clamp(s, 0, 7, 0)).Where(d => d >= 1).Distinct().ToList(); break;
                        case "hol": Holidays = new HashSet<string>(v.Split(',').Where(Workday.IsDate)); break;
                        case "salary":
                            decimal sal;
                            if (p.Length == 2 && decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out sal)) Salary[p[1]] = sal;
                            break;
                        case "fix":
                            if (p.Length == 3)
                            {
                                var f = v.Split('|');
                                Fixes[p[1] + "|" + p[2]] = new Fix { In = f[0], Out = f.Length > 1 ? f[1] : "", Status = f.Length > 2 ? f[2] : "", Note = f.Length > 3 ? f[3] : "" };
                            }
                            break;
                        case "req":
                            {
                                var f = v.Split('|');
                                if (f.Length >= 7) Requests.Add(new Request { Key = f[0], Pc = f[1], Employee = f[2], Date = f[3], In = f[4], Out = f[5], Reason = f[6], Sent = f.Length > 7 ? f[7] : "" });
                            }
                            break;
                    }
                }
            }
            catch { }
        }

        static int Clamp(string s, int lo, int hi, int def)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? Math.Max(lo, Math.Min(hi, v)) : def;
        }

        static string Clean(string s) { return (s ?? "").Replace('|', '/').Replace('\n', ' ').Replace('\r', ' ').Replace('=', '-'); }

        public void Save()
        {
            var sb = new StringBuilder();
            lock (Gate)
            {
                sb.Append("start=").Append(Start).Append("\r\n");
                sb.Append("grace=").Append(GraceMinutes).Append("\r\n");
                sb.Append("half=").Append(HalfBelowHours).Append("\r\n");
                sb.Append("absent=").Append(AbsentBelowHours).Append("\r\n");
                sb.Append("lates=").Append(LatesPerHalfDay).Append("\r\n");
                sb.Append("off=").Append(string.Join(",", OffDays)).Append("\r\n");
                sb.Append("hol=").Append(string.Join(",", Holidays.OrderBy(h => h))).Append("\r\n");
                foreach (var kv in Salary) sb.Append("salary|").Append(kv.Key).Append('=').Append(kv.Value.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                foreach (var kv in Fixes)
                    sb.Append("fix|").Append(kv.Key).Append('=').Append(string.Join("|", Clean(kv.Value.In), Clean(kv.Value.Out), Clean(kv.Value.Status), Clean(kv.Value.Note))).Append("\r\n");
                foreach (var r in Requests)
                    sb.Append("req=").Append(string.Join("|", new[] { r.Key, r.Pc, r.Employee, r.Date, r.In, r.Out, r.Reason, r.Sent }.Select(Clean))).Append("\r\n");
            }
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
            var handler = Changed;
            if (handler != null) handler();
        }

        public Fix FixFor(string key, string date)
        {
            lock (Gate) { Fix f; return Fixes.TryGetValue(key + "|" + date, out f) ? f : null; }
        }

        public void SetFix(string key, string date, Fix f)
        {
            lock (Gate)
            {
                if (f == null || (f.In == "" && f.Out == "" && f.Status == "" && f.Note == "")) Fixes.Remove(key + "|" + date);
                else Fixes[key + "|" + date] = f;
            }
            Save();
        }

        public int PendingCount { get { lock (Gate) return Requests.Count; } }

        public void AddRequest(Request r)
        {
            lock (Gate)
            {
                Requests.RemoveAll(x => x.Key == r.Key && x.Date == r.Date);
                Requests.Add(r);
            }
            Save();
        }

        // ---------- days copied from the PCs, so offline PCs still show ----------

        public void Remember(string key, IEnumerable<WorkDay> days)
        {
            try
            {
                Directory.CreateDirectory(cacheDir);
                string file = Path.Combine(cacheDir, SafeName(key) + ".tsv");
                var all = Cached(key);
                foreach (var d in days) all[d.Date] = d;
                // Keep 400 days.
                string cutoff = Workday.DateKey(DateTime.Today.AddDays(-400));
                File.WriteAllLines(file, all.Values.Where(d => string.CompareOrdinal(d.Date, cutoff) >= 0).OrderBy(d => d.Date).Select(d => d.ToLine()).ToArray(), Encoding.UTF8);
            }
            catch { }
        }

        public Dictionary<string, WorkDay> Cached(string key)
        {
            var r = new Dictionary<string, WorkDay>();
            try
            {
                string file = Path.Combine(cacheDir, SafeName(key) + ".tsv");
                if (File.Exists(file))
                    foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
                    {
                        var d = WorkDay.FromLine(line);
                        if (d != null) r[d.Date] = d;
                    }
            }
            catch { }
            return r;
        }

        /// <summary>The first day this PC recorded being used (null when never).</summary>
        public string Since(string key)
        {
            var used = Cached(key).Values.Where(d => d.Used).Select(d => d.Date).OrderBy(d => d, StringComparer.Ordinal).FirstOrDefault();
            return used;
        }

        static string SafeName(string key)
        {
            var sb = new StringBuilder();
            foreach (char c in key) sb.Append(char.IsLetterOrDigit(c) || c == '-' ? c : '_');
            return sb.ToString();
        }

        // ---------- the rules ----------

        public const string Present = "P", Late = "L", Half = "H", Absent = "A", Off = "W", Holiday = "HO", Leave = "PL";

        public static string StatusName(string s)
        {
            switch (s)
            {
                case Present: return "Present";
                case Late: return "Late";
                case Half: return "Half day";
                case Absent: return "Absent";
                case Off: return "Weekly off";
                case Holiday: return "Holiday";
                case Leave: return "Paid leave";
                default: return "";
            }
        }

        /// <summary>In and out time for a day, after any correction.</summary>
        public void Times(WorkDay d, Fix f, out string inT, out string outT)
        {
            inT = f != null && f.In.Length > 0 ? f.In : d != null ? d.First : "";
            outT = f != null && f.Out.Length > 0 ? f.Out : d != null ? d.Last : "";
        }

        /// <summary>The day's mark, or "" for a day still to come (today shows only once the employee started).</summary>
        public string Evaluate(DateTime date, WorkDay d, Fix f, string since = null)
        {
            if (f != null && f.Status.Length > 0) return f.Status;
            if (date > DateTime.Today) return "";
            // Before OfficeSight was on this PC there is nothing to go by: leave the day blank, not absent.
            if (f == null && (since == null || string.CompareOrdinal(Workday.DateKey(date), since) < 0)) return "";
            string inT, outT;
            Times(d, f, out inT, out outT);
            int a = Workday.ToMinutes(inT), b = Workday.ToMinutes(outT);
            bool used = a >= 0 && b >= 0;
            int dow = date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek;
            string key = Workday.DateKey(date);
            if (!used)
            {
                if (Holidays.Contains(key)) return Holiday;
                if (OffDays.Contains(dow)) return Off;
                return date == DateTime.Today ? "" : Absent;
            }
            bool late = a > Workday.ToMinutes(Start) + GraceMinutes;
            if (date == DateTime.Today) return late ? Late : Present;   // the day isn't over yet
            int span = Math.Max(0, b - a);
            if (span < AbsentBelowHours * 60) return Absent;
            if (span < HalfBelowHours * 60) return Half;
            return late ? Late : Present;
        }

        public sealed class Month
        {
            public int Present, Late, Half, Absent, Off, Leave, WorkMinutes, Days;
            public double PaidDays;
            public decimal? Salary, Payable;
        }

        public Month Summarise(string key, DateTime first, IList<string> marks, IList<WorkDay> days)
        {
            var m = new Month { Days = DateTime.DaysInMonth(first.Year, first.Month) };
            foreach (var s in marks)
            {
                switch (s)
                {
                    case Present: m.Present++; break;
                    case Late: m.Present++; m.Late++; break;
                    case Half: m.Half++; break;
                    case Absent: m.Absent++; break;
                    case Off: case Holiday: m.Off++; break;
                    case Leave: m.Leave++; break;
                }
            }
            m.WorkMinutes = days.Where(d => d != null).Sum(d => d.Active + d.OffPc);
            int cuts = LatesPerHalfDay > 0 ? m.Late / LatesPerHalfDay : 0;
            m.PaidDays = Math.Max(0, m.Present + m.Half * 0.5 + m.Off + m.Leave - cuts * 0.5);
            decimal sal;
            lock (Gate) if (Salary.TryGetValue(key, out sal) && sal > 0)
            {
                m.Salary = sal;
                m.Payable = Math.Round(sal * (decimal)m.PaidDays / m.Days, 0);
            }
            return m;
        }

        public static string Money(decimal v) { return "₹" + v.ToString("N0", CultureInfo.GetCultureInfo("en-IN")); }
    }

    /// <summary>‹ December 2026 › with the same look as the day picker.</summary>
    sealed class MonthPicker : GlassGroup
    {
        DateTime month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        readonly GButton label;
        public event EventHandler MonthChanged;

        public MonthPicker()
        {
            AddIcon(Ico.Back, "Previous month", delegate { Month = month.AddMonths(-1); });
            label = AddButton("", Ico.Calendar, null);
            label.Cursor = Cursors.Default;
            label.TabStop = false;
            AddIcon(Ico.Forward, "Next month", delegate { Month = month.AddMonths(1); });
            AddButton("This month", null, delegate { Month = DateTime.Today; });
            Show();
        }

        public DateTime Month
        {
            get { return month; }
            set
            {
                var v = new DateTime(value.Year, value.Month, 1);
                var max = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                if (v > max) v = max;
                if (v < max.AddMonths(-12)) v = max.AddMonths(-12);
                bool changed = v != month;
                month = v;
                Show();
                if (changed) { var h = MonthChanged; if (h != null) h(this, EventArgs.Empty); }
            }
        }

        new void Show()
        {
            label.Text = month.ToString("MMMM yyyy");
            label.AutoWidth();
            label.AccessibleName = "Month: " + label.Text;
        }
    }

    /// <summary>
    /// Attendance: one row per employee PC, one column per day (P, L, H, A, W), totals, paid days and salary.
    /// Built from each PC's own record of when it was used, plus the admin's corrections.
    /// </summary>
    sealed class AttendanceForm : ThemedForm
    {
        readonly MainForm main;
        readonly MonthPicker month;
        readonly GlassGroup gActions;
        readonly GButton requestsBtn;
        readonly ThemedList list;
        readonly Card listCard;
        readonly Label titleLabel, status, legend;
        readonly KpiCard kPresent, kLate, kAbsent, kRequests;
        readonly Dictionary<ListViewItem, PcTile> rowTile = new Dictionary<ListViewItem, PcTile>();
        static AttendanceForm open;

        public static void Open(MainForm main)
        {
            if (open != null && !open.IsDisposed) { open.Activate(); open.Reload(); return; }
            open = new AttendanceForm(main);
            open.Show();
        }

        AttendanceBook Book { get { return main.Attendance; } }

        AttendanceForm(MainForm main)
        {
            this.main = main;
            Text = "Attendance – " + Const.Product;
            Size = UiUtil.S(1240, 720);
            MinimumSize = UiUtil.S(860, 500);
            StartPosition = FormStartPosition.CenterScreen;

            titleLabel = new TextLabel("Attendance", Theme.Title, false);
            status = new TextLabel("Loading…", Theme.Label, true);
            legend = new TextLabel("P present · L late · H half day · A absent · W weekly off · HO holiday · PL paid leave. Double-click an employee to see or fix their days.", Theme.Label, true);
            month = new MonthPicker();
            month.MonthChanged += delegate { Reload(); };
            gActions = new GlassGroup();
            gActions.AddIcon(Ico.Refresh, "Refresh", delegate { Reload(); });
            requestsBtn = gActions.AddButton("Requests", Ico.Inbox, delegate { new FixRequestsForm(main).ShowDialog(this); }, "Employees' requests to fix their time");
            gActions.AddButton("Rules", Ico.Settings, delegate { if (new AttendanceRulesForm(Book).ShowDialog(this) == DialogResult.OK) Reload(); }, "Start time, half day, weekly off, late marks and holidays");
            gActions.AddButton("Export for Excel", Ico.Export, delegate { ExportCsv(); }, "Save this month as a file Excel opens");

            kPresent = new KpiCard("Present today");
            kLate = new KpiCard("Late today");
            kAbsent = new KpiCard("Not in yet today");
            kRequests = new KpiCard("Requests to fix time");

            listCard = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = "Attendance for each employee" };
            list.DoubleClick += delegate { OpenDetail(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenDetail(); };
            listCard.Controls.Add(list);
            foreach (Control c in new Control[] { titleLabel, status, month, gActions, kPresent, kLate, kAbsent, kRequests, legend, listCard }) Controls.Add(c);
            Book.Changed += OnBookChanged;
            gActions.SizeChanged += delegate { DoLayout(); };
            month.SizeChanged += delegate { DoLayout(); };
            DoLayout();
        }

        void OnBookChanged()
        {
            if (IsDisposed) return;
            try { BeginInvoke((Action)UpdateRequests); } catch { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Book.Changed -= OnBookChanged;
            base.OnFormClosed(e);
        }

        void UpdateRequests()
        {
            int n = Book.PendingCount;
            requestsBtn.Text = n > 0 ? "Requests (" + n + ")" : "Requests";
            requestsBtn.AutoWidth();
            gActions.PerformLayout();
            kRequests.Set(n.ToString(CultureInfo.InvariantCulture));
            DoLayout();
        }

        void OpenDetail()
        {
            if (list.SelectedItems.Count == 1 && rowTile.ContainsKey(list.SelectedItems[0]))
            {
                var f = new EmployeeMonthForm(main, rowTile[list.SelectedItems[0]], month.Month);
                f.FormClosed += delegate { if (!IsDisposed) Reload(); };
                f.Show(this);
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }

        void DoLayout()
        {
            if (listCard == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, cw = ClientSize.Width;
            titleLabel.Location = new Point(Sp.X24, edge);
            status.Location = new Point(Sp.X24, titleLabel.Bottom);
            status.MaximumSize = new Size(cw - Sp.X48, 0);
            int y = status.Bottom + Sp.X12;
            month.Location = new Point(edge - m, y - m);
            gActions.Location = new Point(cw - edge - (gActions.Width - 2 * m) - m, y - m);
            y += month.Height - 2 * m + Sp.X16;
            y = Row.Place(new Control[] { kPresent, kLate, kAbsent, kRequests }, edge, y, cw - 2 * edge, Sp.X12) + Sp.X8;
            legend.Location = new Point(Sp.X24, y);
            legend.MaximumSize = new Size(cw - Sp.X48, 0);
            y = legend.Bottom + Sp.X8;
            listCard.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Reload(); }

        /// <summary>Gets the month from each PC (or what it sent last time, when it is offline).</summary>
        public static List<WorkDay> FetchMonth(AttendanceBook book, PcTile t, DateTime first, out bool live)
        {
            live = false;
            DateTime last = first.AddMonths(1).AddDays(-1);
            if (last > DateTime.Today) last = DateTime.Today;
            string key = AttendanceBook.KeyOf(t);
            var c = t.Client;
            if (c != null && last >= first)
            {
                try
                {
                    var r = c.Request(new Msg("days").Set("from", Workday.DateKey(first)).Set("to", Workday.DateKey(last)), 30000);
                    var days = WorkDay.Decode(r.Body);
                    book.Remember(key, days);
                    live = true;
                }
                catch (RemoteException)
                {
                    // Phones and Macs answer day by day (their apps don't have the month request yet).
                    try
                    {
                        var days = new List<WorkDay>();
                        for (var d = first; d <= last; d = d.AddDays(1))
                            days.Add(WorkDay.FromReport(DayReport.FromMsg(c.Request(new Msg("report").Set("date", Workday.DateKey(d)), 20000))));
                        book.Remember(key, days);
                        live = true;
                    }
                    catch { }
                }
                catch { }
            }
            var cached = book.Cached(key);
            var result = new List<WorkDay>();
            for (var d = first; d < first.AddMonths(1); d = d.AddDays(1))
            {
                WorkDay w;
                result.Add(cached.TryGetValue(Workday.DateKey(d), out w) ? w : null);
            }
            return result;
        }

        sealed class RowData { public PcTile Tile; public List<WorkDay> Days; public bool Live; }

        public async void Reload()
        {
            DateTime first = month.Month;
            int n = DateTime.DaysInMonth(first.Year, first.Month);
            var tiles = main.Tiles.OrderBy(t => t.User ?? t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            status.Text = "Loading attendance from " + tiles.Count + " PCs…";
            UpdateRequests();
            var rows = await Task.WhenAll(tiles.Select(t => Task.Run(() =>
            {
                bool live;
                var days = FetchMonth(Book, t, first, out live);
                return new RowData { Tile = t, Days = days, Live = live };
            })));
            if (IsDisposed || month.Month != first) return;

            list.BeginUpdate();
            list.Items.Clear();
            list.Columns.Clear();
            rowTile.Clear();
            list.Columns.Add("Employee", UiUtil.S(140));
            list.Columns.Add("PC", UiUtil.S(120));
            foreach (var c in new[] { "Present", "Late", "Half", "Absent", "Hours", "Paid days", "Salary" })
                list.Columns.Add(c, UiUtil.S(c == "Salary" ? 92 : c == "Hours" || c == "Paid days" ? 76 : 62), HorizontalAlignment.Right);
            for (int d = 1; d <= n; d++)
                list.Columns.Add(d.ToString(CultureInfo.InvariantCulture), UiUtil.S(40), HorizontalAlignment.Center);

            int presentToday = 0, lateToday = 0, notInToday = 0, offline = 0;
            bool thisMonth = first.Year == DateTime.Today.Year && first.Month == DateTime.Today.Month;
            foreach (var r in rows)
            {
                string key = AttendanceBook.KeyOf(r.Tile);
                string since = Book.Since(key);
                var marks = new List<string>();
                for (int d = 0; d < n; d++)
                {
                    var date = first.AddDays(d);
                    marks.Add(Book.Evaluate(date, r.Days[d], Book.FixFor(key, Workday.DateKey(date)), since));
                }
                var sum = Book.Summarise(key, first, marks, r.Days);
                var cells = new List<string> { r.Tile.User ?? "", r.Tile.DisplayName };
                cells.Add(sum.Present.ToString(CultureInfo.InvariantCulture));
                cells.Add(sum.Late.ToString(CultureInfo.InvariantCulture));
                cells.Add(sum.Half.ToString(CultureInfo.InvariantCulture));
                cells.Add(sum.Absent.ToString(CultureInfo.InvariantCulture));
                cells.Add(DayReport.FormatMinutes(sum.WorkMinutes));
                cells.Add(sum.PaidDays.ToString("0.#", CultureInfo.InvariantCulture));
                cells.Add(sum.Payable.HasValue ? AttendanceBook.Money(sum.Payable.Value) : "–");
                cells.AddRange(marks.Select(s => s.Length > 0 ? s : "·"));
                var item = new ListViewItem(cells.ToArray());
                item.ToolTipText = r.Live ? "" : "Offline: showing what this PC sent last time.";
                if (!r.Live) { offline++; if (r.Days.All(x => x == null)) ThemedList.MarkMuted(item); }
                rowTile[item] = r.Tile;
                list.Items.Add(item);
                if (thisMonth)
                {
                    string today = marks[DateTime.Today.Day - 1];
                    if (today == AttendanceBook.Present) presentToday++;
                    else if (today == AttendanceBook.Late) { presentToday++; lateToday++; }
                    else if (today == "") notInToday++;
                }
            }
            list.EndUpdate();
            kPresent.Set(thisMonth ? presentToday + " of " + rows.Length : "–");
            kLate.Set(thisMonth ? lateToday.ToString(CultureInfo.InvariantCulture) : "–");
            kAbsent.Set(thisMonth ? notInToday.ToString(CultureInfo.InvariantCulture) : "–");
            status.Text = rows.Length == 0 ? "No PCs yet. Install OfficeSight on the employee PCs first."
                : "Office starts at " + Book.Start + " (late after " + Book.GraceMinutes + " min). " +
                  (offline > 0 ? offline + " PC" + (offline == 1 ? " is" : "s are") + " offline: showing what they sent last time. " : "") +
                  "Each PC keeps its own record, so nothing is lost while this app is closed.";
            UpdateRequests();
            DoLayout();
        }

        void ExportCsv()
        {
            using (var sfd = new SaveFileDialog { Filter = "CSV for Excel (*.csv)|*.csv", FileName = "Attendance " + month.Month.ToString("yyyy-MM") + ".csv" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(",", list.Columns.Cast<ColumnHeader>().Select(c => Csv(c.Text))));
                foreach (ListViewItem it in list.Items)
                    sb.AppendLine(string.Join(",", it.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => Csv(s.Text == "·" ? "" : s.Text))));
                File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
                Toast.Show(this, "Saved " + Path.GetFileName(sfd.FileName), Status.Success);
            }
        }

        public static string Csv(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }
    }

    /// <summary>One employee's month, day by day, with corrections and their monthly salary.</summary>
    sealed class EmployeeMonthForm : ThemedForm
    {
        readonly MainForm main;
        readonly PcTile tile;
        readonly DateTime first;
        readonly string key;
        readonly ThemedList list;
        readonly Card listCard;
        readonly Label titleLabel, status;
        readonly GlassGroup gActions;
        List<WorkDay> days = new List<WorkDay>();

        public EmployeeMonthForm(MainForm main, PcTile tile, DateTime first)
        {
            this.main = main;
            this.tile = tile;
            this.first = first;
            key = AttendanceBook.KeyOf(tile);
            Text = (tile.User ?? tile.DisplayName) + " – attendance " + first.ToString("MMMM yyyy");
            Size = UiUtil.S(1000, 700);
            MinimumSize = UiUtil.S(720, 460);
            StartPosition = FormStartPosition.CenterParent;
            titleLabel = new TextLabel((tile.User ?? "") + (string.IsNullOrEmpty(tile.User) ? "" : " · ") + tile.DisplayName + " · " + first.ToString("MMMM yyyy"), Theme.Title, false);
            status = new TextLabel("Loading…", Theme.Label, true);
            gActions = new GlassGroup();
            gActions.AddButton("Fix this day", Ico.Edit, delegate { FixSelected(); }, "Change the times or mark leave, a holiday or absent");
            gActions.AddButton("Monthly salary", Ico.Tag, delegate { SetSalary(); }, "Used to work out the pay for the month");
            listCard = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = "Days of the month" };
            foreach (var c in new[] { "Day", "In", "Out", "At work", "Working", "Meetings/calls", "Mark", "Note" })
                list.Columns.Add(c, UiUtil.S(c == "Day" ? 120 : c == "Note" ? 220 : c == "Mark" ? 96 : c == "Meetings/calls" ? 120 : c == "In" || c == "Out" ? 64 : 80));
            list.DoubleClick += delegate { FixSelected(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) FixSelected(); };
            listCard.Controls.Add(list);
            foreach (Control c in new Control[] { titleLabel, status, gActions, listCard }) Controls.Add(c);
            DoLayout();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }

        void DoLayout()
        {
            if (listCard == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, cw = ClientSize.Width;
            titleLabel.Location = new Point(Sp.X24, edge);
            titleLabel.MaximumSize = new Size(cw - Sp.X48, 0);
            status.Location = new Point(Sp.X24, titleLabel.Bottom);
            status.MaximumSize = new Size(cw - Sp.X48, 0);
            int y = status.Bottom + Sp.X12;
            gActions.Location = new Point(edge - m, y - m);
            y += gActions.Height - 2 * m + Sp.X12;
            listCard.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            bool live = false;
            days = await Task.Run(() => AttendanceForm.FetchMonth(main.Attendance, tile, first, out live));
            if (IsDisposed) return;
            Fill(live);
        }

        void Fill(bool? live = null)
        {
            var book = main.Attendance;
            int sel = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1;
            list.BeginUpdate();
            list.Items.Clear();
            var marks = new List<string>();
            string since = book.Since(key);
            for (int i = 0; i < days.Count; i++)
            {
                var date = first.AddDays(i);
                var d = days[i];
                var f = book.FixFor(key, Workday.DateKey(date));
                string inT, outT;
                book.Times(d, f, out inT, out outT);
                string mark = book.Evaluate(date, d, f, since);
                marks.Add(mark);
                int span = Workday.ToMinutes(inT) >= 0 && Workday.ToMinutes(outT) >= 0 ? Math.Max(0, Workday.ToMinutes(outT) - Workday.ToMinutes(inT)) : 0;
                var it = new ListViewItem(new[]
                {
                    date.ToString("ddd d MMM"),
                    inT.Length > 0 ? inT : "–", outT.Length > 0 ? outT : "–",
                    span > 0 ? DayReport.FormatMinutes(span) : "–",
                    d != null && d.Used ? DayReport.FormatMinutes(d.Active + d.OffPc) : "–",
                    d != null && d.OffPc > 0 ? DayReport.FormatMinutes(d.OffPc) : "–",
                    AttendanceBook.StatusName(mark),
                    f != null ? (f.Note.Length > 0 ? f.Note : "Changed by you") : ""
                });
                if (mark == "" || mark == AttendanceBook.Off || mark == AttendanceBook.Holiday) ThemedList.MarkMuted(it);
                it.Tag = i;
                list.Items.Add(it);
            }
            list.EndUpdate();
            if (sel >= 0 && sel < list.Items.Count) { list.Items[sel].Selected = true; list.Items[sel].Focused = true; }
            var sum = book.Summarise(key, first, marks, days);
            status.Text = sum.Present + " present (" + sum.Late + " late), " + sum.Half + " half days, " + sum.Absent + " absent, " + sum.Leave + " paid leave. Paid days " +
                          sum.PaidDays.ToString("0.#", CultureInfo.InvariantCulture) + " of " + sum.Days +
                          (sum.Payable.HasValue ? ". Salary " + AttendanceBook.Money(sum.Salary.Value) + " → pay " + AttendanceBook.Money(sum.Payable.Value) : ". Set the monthly salary to see the pay") +
                          (book.LatesPerHalfDay > 0 && sum.Late >= book.LatesPerHalfDay ? " (" + (sum.Late / book.LatesPerHalfDay) + " half day cut for late marks)" : "") + "." +
                          (live == false ? " PC offline: showing what it sent last time." : "");
            DoLayout();
        }

        void FixSelected()
        {
            if (list.SelectedItems.Count != 1) { Toast.Show(this, "Pick a day first", Status.Neutral); return; }
            int i = (int)list.SelectedItems[0].Tag;
            var date = first.AddDays(i);
            if (date > DateTime.Today) { Toast.Show(this, "That day hasn't come yet", Status.Neutral); return; }
            using (var dlg = new FixDayForm(main.Attendance, key, date, days[i]))
                if (dlg.ShowDialog(this) == DialogResult.OK) Fill();
        }

        void SetSalary()
        {
            decimal cur;
            lock (main.Attendance.Gate) main.Attendance.Salary.TryGetValue(key, out cur);
            using (var p = new TextPrompt("Monthly salary", "Monthly salary of " + (tile.User ?? tile.DisplayName) + " in rupees (0 to remove)", cur > 0 ? cur.ToString("0", CultureInfo.InvariantCulture) : "", false, "Save"))
            {
                if (p.ShowDialog(this) != DialogResult.OK) return;
                decimal v;
                string text = p.Value.Replace(",", "").Replace("₹", "").Trim();
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out v) || v < 0 || v > 100000000)
                {
                    Ask.Info(this, "That isn't an amount", "Type the salary as a number, like 18000.", Status.Caution);
                    return;
                }
                lock (main.Attendance.Gate) { if (v == 0) main.Attendance.Salary.Remove(key); else main.Attendance.Salary[key] = v; }
                main.Attendance.Save();
                Fill();
            }
        }
    }

    /// <summary>Correct one day: times, or a mark (paid leave, holiday, absent...).</summary>
    sealed class FixDayForm : DialogForm
    {
        readonly TextField inBox, outBox, note;
        readonly Segmented mark;
        static readonly string[] Marks = { "", AttendanceBook.Present, AttendanceBook.Half, AttendanceBook.Absent, AttendanceBook.Leave, AttendanceBook.Holiday };

        public FixDayForm(AttendanceBook book, string key, DateTime date, WorkDay d) : base("Fix " + date.ToString("d MMM"), 560)
        {
            AddHeading("Fix " + date.ToString("dddd d MMMM"), Ico.Edit, Status.Info);
            var f = book.FixFor(key, Workday.DateKey(date)) ?? new AttendanceBook.Fix();
            AddText(d != null && d.Used ? "The PC recorded " + d.First + " to " + d.Last + ". Leave a time empty to use the PC's time." : "The PC recorded nothing this day.");
            inBox = AddField("In time (like 09:30)", new TextField(false, false));
            outBox = AddField("Out time (like 18:30)", new TextField(false, false));
            inBox.Text = f.In;
            outBox.Text = f.Out;
            mark = AddField("Mark", new Segmented("Automatic", "Present", "Half day", "Absent", "Paid leave", "Holiday"));
            mark.SelectedIndex = Math.Max(0, Array.IndexOf(Marks, f.Status));
            note = AddField("Note (optional)", new TextField(false, false));
            note.Text = f.Note;
            AddAction("Save", ButtonKind.Tinted, DialogResult.None, delegate
            {
                string a = inBox.Text.Trim().Replace('.', ':'), b = outBox.Text.Trim().Replace('.', ':');
                if (a.Length > 0 && Workday.ToMinutes(a) < 0) { ShowError("Type the in time like 09:30."); inBox.Box.Focus(); return; }
                if (b.Length > 0 && Workday.ToMinutes(b) < 0) { ShowError("Type the out time like 18:30."); outBox.Box.Focus(); return; }
                if (a.Length > 0 && b.Length > 0 && Workday.ToMinutes(b) <= Workday.ToMinutes(a)) { ShowError("The out time must be after the in time."); outBox.Box.Focus(); return; }
                book.SetFix(key, Workday.DateKey(date), new AttendanceBook.Fix
                {
                    In = a.Length > 0 ? Workday.FromMinutes(Workday.ToMinutes(a)) : "",
                    Out = b.Length > 0 ? Workday.FromMinutes(Workday.ToMinutes(b)) : "",
                    Status = Marks[Math.Max(0, mark.SelectedIndex)],
                    Note = note.Text.Trim()
                });
                DialogResult = DialogResult.OK;
            });
            AddAction("Undo my changes", ButtonKind.Tonal, DialogResult.None, delegate { book.SetFix(key, Workday.DateKey(date), null); DialogResult = DialogResult.OK; });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
        }
    }

    /// <summary>Start time, half day, weekly off, late marks and holidays.</summary>
    sealed class AttendanceRulesForm : DialogForm
    {
        public AttendanceRulesForm(AttendanceBook book) : base("Attendance rules", 560)
        {
            AddHeading("Attendance rules", Ico.Settings, Status.Info);
            AddText("Used for the marks and pay in Attendance. They stay on this PC; employee PCs only record when they were used.");
            var start = AddField("Office starts at (like 10:00)", new TextField(false, false));
            start.Text = book.Start;
            var grace = AddField("Late after how many minutes", new Stepper(0, 120, book.GraceMinutes));
            var half = AddField("Half day if at work less than (hours)", new Stepper(1, 12, book.HalfBelowHours));
            var absent = AddField("Absent if at work less than (hours)", new Stepper(0, 8, book.AbsentBelowHours));
            var lates = AddField("Late marks that cut half a day's pay (0 = never)", new Stepper(0, 10, book.LatesPerHalfDay));
            string[] names = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
            var offRow = new FlowLayoutPanel { Height = Shape.ControlHeight + Sp.X4, BackColor = Color.Transparent, WrapContents = false };
            var offButtons = new GButton[7];
            for (int i = 0; i < 7; i++)
            {
                var b = new GButton(names[i], null, ButtonKind.Tonal) { Toggled = book.OffDays.Contains(i + 1), Outlined = true, AccessibleName = names[i] };
                b.AutoWidth();
                b.Margin = new Padding(0, 0, Sp.X4, 0);
                var me = b;
                b.Click += delegate { me.Toggled = !me.Toggled; me.AccessibleDescription = me.Toggled ? "Off day" : "Work day"; me.Invalidate(); };
                offButtons[i] = b;
                offRow.Controls.Add(b);
            }
            AddField("Weekly off days", offRow);
            var hol = AddField("Holidays (dates like 26-01-2027, separated by commas)", new TextField(true, false) { Height = UiUtil.S(64) });
            hol.Text = string.Join(", ", book.Holidays.OrderBy(h => h).Select(h => DateTime.ParseExact(h, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("dd-MM-yyyy")));
            AddAction("Save rules", ButtonKind.Tinted, DialogResult.None, delegate
            {
                string s = start.Text.Trim().Replace('.', ':');
                if (Workday.ToMinutes(s) < 0) { ShowError("Type the start time like 10:00."); start.Box.Focus(); return; }
                var days = new HashSet<string>();
                foreach (var part in hol.Text.Split(new[] { ',', '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    DateTime d;
                    if (!DateTime.TryParseExact(part.Trim(), new[] { "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd.MM.yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                    { ShowError("“" + part.Trim() + "” isn't a date. Write it like 26-01-2027."); hol.Box.Focus(); return; }
                    days.Add(Workday.DateKey(d));
                }
                if (absent.Value >= half.Value) { ShowError("“Absent” must be fewer hours than “half day”."); return; }
                lock (book.Gate)
                {
                    book.Start = Workday.FromMinutes(Workday.ToMinutes(s));
                    book.GraceMinutes = grace.Value;
                    book.HalfBelowHours = half.Value;
                    book.AbsentBelowHours = absent.Value;
                    book.LatesPerHalfDay = lates.Value;
                    book.OffDays = Enumerable.Range(1, 7).Where(i => offButtons[i - 1].Toggled).ToList();
                    book.Holidays = days;
                }
                book.Save();
                DialogResult = DialogResult.OK;
            });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
            AcceptButton = null;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var wa = Screen.FromControl(this).WorkingArea;
            if (Height > wa.Height)
            {
                int chrome = Height - ClientSize.Height;
                AutoScroll = true;
                AutoScrollMinSize = new Size(0, ClientSize.Height);
                ClientSize = new Size(ClientSize.Width + SystemInformation.VerticalScrollBarWidth, wa.Height - chrome);
                Top = wa.Top;
            }
        }
    }

    /// <summary>Employees' requests to fix their time: approve (the times are used) or decline. They get a message either way.</summary>
    sealed class FixRequestsForm : DialogForm
    {
        readonly MainForm main;
        readonly ThemedList list;

        public FixRequestsForm(MainForm main) : base("Requests to fix time", 760)
        {
            this.main = main;
            AddHeading("Requests to fix time", Ico.Inbox, Status.Info);
            AddText("Employees send these from the OfficeSight icon on their PC (“Ask to fix my time”). Approving uses their times for that day.");
            list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = "Requests", MultiSelect = false };
            foreach (var c in new[] { "Employee", "PC", "Day", "In", "Out", "Why" }) list.Columns.Add(c, UiUtil.S(c == "Why" ? 230 : c == "Day" ? 110 : c == "In" || c == "Out" ? 60 : 110));
            var card = new Card { Padding = new Padding(Sp.X8), Height = UiUtil.S(280) };
            card.Controls.Add(list);
            AddControl(card, Sp.X12);
            AddAction("Approve", ButtonKind.Tinted, DialogResult.None, delegate { Decide(true); });
            AddAction("Decline", ButtonKind.Tonal, DialogResult.None, delegate { Decide(false); });
            AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel);
            AcceptButton = null;
            Fill();
        }

        void Fill()
        {
            list.Items.Clear();
            List<AttendanceBook.Request> reqs;
            lock (main.Attendance.Gate) reqs = main.Attendance.Requests.ToList();
            foreach (var r in reqs.OrderBy(x => x.Date))
            {
                DateTime d;
                string day = DateTime.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.ToString("ddd d MMM") : r.Date;
                list.Items.Add(new ListViewItem(new[] { r.Employee, r.Pc, day, r.In, r.Out, r.Reason }) { Tag = r });
            }
            if (reqs.Count == 0) { var it = new ListViewItem(new[] { "No requests waiting.", "", "", "", "", "" }); ThemedList.MarkMuted(it); list.Items.Add(it); }
            else { list.Items[0].Selected = true; list.Items[0].Focused = true; }
        }

        void Decide(bool approve)
        {
            if (list.SelectedItems.Count != 1 || !(list.SelectedItems[0].Tag is AttendanceBook.Request)) { Toast.Show(this, "Pick a request first", Status.Neutral); return; }
            var r = (AttendanceBook.Request)list.SelectedItems[0].Tag;
            FixRequests.Decide(main, r, approve);
            Fill();
            Toast.Show(this, approve ? "Approved. " + r.Employee + " gets a message." : "Declined. " + r.Employee + " gets a message.", approve ? Status.Success : Status.Neutral);
        }
    }

    static class FixRequests
    {
        /// <summary>A "[FIX]" message from an employee: keep it in the book until the admin decides.</summary>
        public static bool TryAdd(MainForm main, PcTile tile, string text, out AttendanceBook.Request req)
        {
            req = null;
            string date, a, b, reason;
            if (!FixRequest.TryParse(text, out date, out a, out b, out reason)) return false;
            req = new AttendanceBook.Request
            {
                Key = AttendanceBook.KeyOf(tile), Pc = tile.DisplayName, Employee = tile.User ?? tile.DisplayName,
                Date = date, In = a, Out = b, Reason = reason, Sent = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            };
            main.Attendance.AddRequest(req);
            return true;
        }

        public static void Decide(MainForm main, AttendanceBook.Request r, bool approve)
        {
            var book = main.Attendance;
            lock (book.Gate) book.Requests.Remove(r);
            if (approve)
            {
                var f = book.FixFor(r.Key, r.Date) ?? new AttendanceBook.Fix();
                book.SetFix(r.Key, r.Date, new AttendanceBook.Fix { In = r.In, Out = r.Out, Status = f.Status, Note = "Approved request: " + r.Reason });
            }
            else book.Save();
            main.Settings.Log.Write((approve ? "Approved" : "Declined") + " time fix for " + r.Employee + " on " + r.Date + " (" + r.In + "–" + r.Out + ")");
            DateTime d;
            string day = DateTime.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.ToString("d MMMM") : r.Date;
            string text = approve ? "Your time for " + day + " (" + r.In + " to " + r.Out + ") was approved." : "Your request to fix your time for " + day + " was declined. Please talk to your administrator.";
            var tile = main.Tiles.FirstOrDefault(t => AttendanceBook.KeyOf(t) == r.Key);
            var c = tile != null ? tile.Client : null;
            if (c != null) Task.Run(() => { try { c.Request(new Msg("msg").Set("text", text)); } catch { } });
        }
    }

    /// <summary>Shown when a request arrives: approve right here, or look at the month first.</summary>
    sealed class FixRequestPopup : DialogForm
    {
        public FixRequestPopup(MainForm main, PcTile tile, AttendanceBook.Request r) : base("Request to fix time", 480)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            DateTime d;
            string day = DateTime.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.ToString("dddd d MMMM") : r.Date;
            AddHeading(r.Employee + " asks to fix their time", Ico.Clock, Status.Info);
            AddText(day + ": in " + r.In + ", out " + r.Out + ".", false);
            AddText("Why: " + r.Reason);
            AddAction("Approve", ButtonKind.Tinted, DialogResult.None, delegate { FixRequests.Decide(main, r, true); Close(); });
            AddAction("Decline", ButtonKind.Tonal, DialogResult.None, delegate { FixRequests.Decide(main, r, false); Close(); });
            AddAction("Decide later", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
        }
    }
}
