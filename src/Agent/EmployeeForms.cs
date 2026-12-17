using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// What the employee can see about themselves: the notice built from the office's real rules (and whether they
    /// read it), their own day and hours, and what the administrator did on this PC.
    /// </summary>
    sealed class EmployeeView
    {
        readonly ActivityTracker activity;
        readonly Func<Policy> rules;
        readonly string auditPath, ackPath;

        public EmployeeView(ActivityTracker activity, Func<Policy> rules, string auditPath, string dataDir)
        {
            this.activity = activity;
            this.rules = rules;
            this.auditPath = auditPath;
            ackPath = Path.Combine(dataDir, "notice-read.txt");
        }

        public Policy Rules { get { return rules(); } }
        public DayReport Today() { return activity.BuildReport(Workday.DateKey(DateTime.Today)); }
        public List<WorkDay> LastDays(int n) { return activity.BuildDays(Workday.DateKey(DateTime.Today.AddDays(-(n - 1))), Workday.DateKey(DateTime.Today)); }

        /// <summary>Each line: icon glyph and text. Built from the rules in force, so it never promises less than is collected.</summary>
        public List<string[]> NoticeLines()
        {
            var p = rules();
            var l = new List<string[]>
            {
                new[] { Ico.View, "Your administrator always sees a small, low-detail preview of this screen. A black notice shows at the top while they view it full size." },
                new[] { Ico.Control, "They can use the mouse and keyboard to help you, and fix things in the background (close a stuck app, restart a service). A red notice shows while they control the PC, and a message tells you about background fixes." },
                new[] { Ico.Clock, "It records which app or website is in front and whether the PC is in use, to make the work report and the attendance sheet." }
            };
            if (p.ShotMinutes > 0)
                l.Add(new[] { Ico.Picture, "It saves a screenshot every " + p.ShotMinutes + " minutes while the PC is in use. Screenshots are deleted after " + p.KeepDays + " day" + (p.KeepDays == 1 ? "" : "s") + ". Banking and password apps" + (p.PrivateApps.Count > 0 ? ", and " + string.Join(", ", p.PrivateApps.Take(5)) + (p.PrivateApps.Count > 5 ? "…" : "") : "") + ", are blurred." });
            else
                l.Add(new[] { Ico.Picture, "It does not save screenshots." });
            if (p.AskAwayMinutes > 0)
                l.Add(new[] { Ico.Help, "When you come back after " + p.AskAwayMinutes + " minutes away, it asks what you were doing, so meetings and calls count as work." });
            if (p.BlockedApps.Count + p.BlockedSites.Count > 0 || p.BlockUsb)
            {
                var parts = new List<string>();
                if (p.BlockedApps.Count > 0) parts.Add(p.BlockedApps.Count + " app" + (p.BlockedApps.Count == 1 ? "" : "s"));
                if (p.BlockedSites.Count > 0) parts.Add(p.BlockedSites.Count + " website" + (p.BlockedSites.Count == 1 ? "" : "s"));
                if (p.BlockUsb) parts.Add("USB drives");
                l.Add(new[] { Ico.Shield, "Blocked on this PC" + (p.HoursOn ? " in work hours (" + p.HoursText() + ")" : "") + ": " + string.Join(", ", parts) + "." });
            }
            l.Add(new[] { Ico.Lock, "It never records what you type, your passwords, your webcam, your microphone or your chats." });
            l.Add(new[] { Ico.Log, "You can see your own hours (My day) and everything your administrator did on this PC (tray icon menu)." });
            l.Add(new[] { Ico.Send, "To send a file to your administrator, put it in the “" + Const.OutboxFolder + "” folder on your desktop." });
            return l;
        }

        string NoticeHash()
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", NoticeLines().Select(x => x[1]))))).Replace("-", "").Substring(0, 16);
        }

        public bool NoticeRead()
        {
            try { return File.Exists(ackPath) && File.ReadAllText(ackPath).Split('|')[0] == NoticeHash(); }
            catch { return false; }
        }

        /// <summary>When the employee confirmed they read the notice now in force, "" if they haven't.</summary>
        public string NoticeReadAt()
        {
            try
            {
                if (!File.Exists(ackPath)) return "";
                var p = File.ReadAllText(ackPath).Trim().Split('|');
                return p.Length > 1 && p[0] == NoticeHash() ? p[1] : "";
            }
            catch { return ""; }
        }

        public void MarkRead()
        {
            try { File.WriteAllText(ackPath, NoticeHash() + "|" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)); } catch { }
        }

        /// <summary>The administrator's actions on this PC in the last 30 days, newest first.</summary>
        public List<string[]> AdminActions()
        {
            var rows = new List<string[]>();
            string cutoff = DateTime.Now.AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var path in new[] { auditPath + ".old", auditPath })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    string[] lines;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8))
                        lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines)
                    {
                        if (line.Length < 21 || string.CompareOrdinal(line.Substring(0, 10), cutoff) < 0) continue;
                        string text = line.Substring(21);
                        if (text.IndexOf("dmin", StringComparison.Ordinal) < 0 && !text.StartsWith("Rules changed") && !text.StartsWith("Office rules")) continue;
                        // Hide network addresses: they mean nothing to the employee.
                        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*\((\d{1,3}\.){3}\d{1,3}\)$", "");
                        rows.Add(new[] { line.Substring(0, 16), text });
                    }
                }
                catch { }
            }
            rows.Reverse();
            return rows;
        }
    }

    /// <summary>"What can my administrator see?": the notice from the rules in force, with "I have read this" when it is new.</summary>
    sealed class NoticeForm : DialogForm
    {
        public NoticeForm(EmployeeView view, bool askToConfirm) : base(Const.Product, 520)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading(askToConfirm ? "Please read: what your office can see on this PC" : "This PC is managed by your company", Ico.Info, Status.Info);
            var card = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X12), Width = ContentWidth };
            int y = Sp.X12;
            foreach (var l in view.NoticeLines())
            {
                int tw = ContentWidth - Sp.X24 - UiUtil.S(32);
                int th = TextRenderer.MeasureText(l[1], Theme.Body, new Size(tw, 0), TextFormatFlags.WordBreak).Height;
                if (Theme.HasIcons)
                    card.Controls.Add(new Label { Text = l[0], Font = Theme.IconFont(11f), AutoSize = false, Tag = "muted", TextAlign = ContentAlignment.TopCenter, Bounds = new Rectangle(Sp.X12, y + UiUtil.S(2), UiUtil.S(24), UiUtil.S(24)) });
                card.Controls.Add(new Label { Text = l[1], AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(Sp.X12 + UiUtil.S(32), y, tw, th + UiUtil.S(2)) });
                y += th + Sp.X8;
            }
            card.Height = y + Sp.X4;
            AddControl(card, Sp.X12);
            string readAt = view.NoticeReadAt();
            if (!askToConfirm && readAt.Length > 0) AddText("You confirmed you read this on " + readAt + ".", true, Theme.Small);
            if (askToConfirm)
            {
                AddText("Your administrator sees when you confirm. Questions? Use “Message my administrator” in the tray icon menu.", true, Theme.Small);
                AddAction("I have read this", ButtonKind.Tinted, DialogResult.OK, delegate { view.MarkRead(); Close(); });
            }
            else
            {
                var close = AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
                AcceptButton = close;
            }
        }
    }

    /// <summary>Small corner question when the employee comes back: what were you doing? Never steals the keyboard.</summary>
    sealed class AwayPromptForm : DialogForm
    {
        readonly Action<string> answer;
        bool answered;
        readonly Timer expire = new Timer { Interval = 5 * 60 * 1000 };

        public AwayPromptForm(AwayEntry e, Action<string> answer) : base(Const.Product, 500)
        {
            this.answer = answer;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AddHeading("Welcome back. What were you doing?", Ico.Clock, Status.Info);
            AddText("The PC wasn't used from " + e.From + " to " + e.To + " (" + DayReport.FormatMinutes(e.Minutes) +
                    "). Meetings, calls and work away from the PC count as working time.");
            foreach (var r in new[] { AwayReasons.Meeting, AwayReasons.Call, AwayReasons.Work, AwayReasons.Break })
            {
                string reason = r;
                AddAction(r == AwayReasons.Work ? "Other work" : AwayReasons.Label(r), r == AwayReasons.Break ? ButtonKind.Tonal : ButtonKind.Tonal, DialogResult.None, delegate { Answer(reason); });
            }
            expire.Tick += delegate { Close(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        void Answer(string reason)
        {
            if (answered) return;
            answered = true;
            try { answer(reason); } catch { }
            Close();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - Sp.X16, wa.Bottom - Height - Sp.X16);
            expire.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            expire.Dispose();
            base.OnFormClosed(e);
        }
    }

    /// <summary>The employee's own hours: today, the last 7 days, and time away with the reasons they gave.</summary>
    sealed class MyDayForm : DialogForm
    {
        public MyDayForm(EmployeeView view, Action fixTime) : base("My day – " + Const.Product, 600)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading("My day and hours", Ico.Clock, Status.Info);
            var t = view.Today();
            string today = t.First.Length == 0
                ? "No work recorded yet today."
                : "Today you started at " + t.First + " and were last active at " + t.Last + ". Working " + DayReport.FormatMinutes(t.ActiveMinutes + t.OffPcMinutes) +
                  (t.OffPcMinutes > 0 ? " (including " + DayReport.FormatMinutes(t.OffPcMinutes) + " in meetings, calls or other work)" : "") +
                  ", idle " + DayReport.FormatMinutes(Math.Max(0, t.IdleMinutes - t.OffPcMinutes)) + ".";
            AddText(today, false);
            if (t.Apps.Count > 0)
                AddText("Most used today: " + string.Join(", ", t.Apps.Take(3).Select(a => a.Key + " " + DayReport.FormatMinutes(a.Value))) + ".", true, Theme.Small);

            var list = new ThemedList { Height = UiUtil.S(260), AccessibleName = "My last 7 days" };
            foreach (var c in new[] { "Day", "Started", "Finished", "Working", "Meetings, calls" }) list.Columns.Add(c, UiUtil.S(c == "Day" ? 128 : c == "Meetings, calls" ? 110 : 82));
            foreach (var d in view.LastDays(7).AsEnumerable().Reverse())
            {
                DateTime day = DateTime.ParseExact(d.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                var it = new ListViewItem(new[]
                {
                    day == DateTime.Today ? "Today" : day.ToString("ddd d MMM"),
                    d.Used ? d.First : "–", d.Used ? d.Last : "–",
                    d.Used ? DayReport.FormatMinutes(d.Active + d.OffPc) : "–",
                    d.OffPc > 0 ? DayReport.FormatMinutes(d.OffPc) : "–"
                });
                if (!d.Used) ThemedList.MarkMuted(it);
                list.Items.Add(it);
            }
            var card = new Card { Padding = new Padding(Sp.X8), Height = list.Height + 2 * Sp.X8 };
            list.Dock = DockStyle.Fill;
            card.Controls.Add(list);
            AddControl(card, Sp.X12);

            if (t.Away.Count > 0)
                AddText("Away today: " + string.Join("; ", t.Away.Select(a => a.From + "–" + a.To + " " + AwayReasons.Label(a.Reason).ToLowerInvariant())) + ".", true, Theme.Small);
            AddText("Something wrong, like a forgotten start time? Ask your administrator to fix it.", true, Theme.Small);
            AddAction("Ask to fix my time…", ButtonKind.Tinted, DialogResult.None, delegate { fixTime(); });
            AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
        }
    }

    /// <summary>The employee asks the administrator to correct a day (forgot to come to the PC, worked outside, PC broken).</summary>
    sealed class FixTimeForm : DialogForm
    {
        readonly DayPicker day;
        readonly TextField inBox, outBox, why;
        readonly Func<string, bool> send;

        public FixTimeForm(Func<string, bool> send) : base("Fix my time – " + Const.Product, 480)
        {
            this.send = send;
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading("Ask to fix my time", Ico.Edit, Status.Info);
            AddText("Your administrator approves or declines it. Use it when the PC didn't record your day correctly.");
            day = new DayPicker { MaxDaysBack = 31 };
            day.Day = DateTime.Today.AddDays(-1);
            AddField("Day", day);
            inBox = AddField("I started at (for example 09:30)", new TextField(false, false));
            outBox = AddField("I finished at (for example 18:30)", new TextField(false, false));
            why = AddField("Why", new TextField(true, false) { Height = UiUtil.S(72) });
            why.Box.AcceptsReturn = false;
            AddAction("Send", ButtonKind.Tinted, DialogResult.None, delegate { Send(); });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
        }

        void Send()
        {
            int a = Workday.ToMinutes(inBox.Text.Replace('.', ':')), b = Workday.ToMinutes(outBox.Text.Replace('.', ':'));
            if (a < 0) { ShowError("Type the start time like 09:30."); inBox.Box.Focus(); return; }
            if (b < 0) { ShowError("Type the finish time like 18:30."); outBox.Box.Focus(); return; }
            if (b <= a) { ShowError("The finish time must be after the start time."); outBox.Box.Focus(); return; }
            if (why.Text.Trim().Length < 3) { ShowError("Write a short reason."); why.Box.Focus(); return; }
            string reason = why.Text.Trim().Replace('|', '/').Replace('\n', ' ').Replace('\r', ' ');
            if (reason.Length > 300) reason = reason.Substring(0, 300);
            send(FixRequest.Format(Workday.DateKey(day.Day), Workday.FromMinutes(a), Workday.FromMinutes(b), reason));
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Everything the administrator did on this PC in the last 30 days, from this PC's own log.</summary>
    sealed class AdminActionsForm : DialogForm
    {
        public AdminActionsForm(EmployeeView view) : base("What my administrator did – " + Const.Product, 660)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading("What your administrator did on this PC", Ico.Log, Status.Info);
            AddText("The last 30 days: viewing, controlling, files, messages, rules and fixes. This list is kept on this PC.");
            var list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = "Administrator actions" };
            list.Columns.Add("When", UiUtil.S(140));
            list.Columns.Add("What", UiUtil.S(440));
            var rows = view.AdminActions();
            foreach (var r in rows.Take(500)) list.Items.Add(new ListViewItem(r));
            if (rows.Count == 0) { var it = new ListViewItem(new[] { "", "Nothing in the last 30 days." }); ThemedList.MarkMuted(it); list.Items.Add(it); }
            var card = new Card { Padding = new Padding(Sp.X8), Height = UiUtil.S(320) };
            card.Controls.Add(list);
            AddControl(card, Sp.X12);
            var close = AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            AcceptButton = close;
        }
    }
}
