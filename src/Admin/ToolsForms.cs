using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>Office rules: blocked apps and websites, USB drives, screenshot history.</summary>
    sealed class RulesForm : DialogForm
    {
        readonly TextField apps, sites;
        readonly Toggle usb;
        readonly Stepper shotMin, keepDays;
        readonly Toggle hoursOn;
        readonly TextField fromBox, toBox;
        readonly GButton[] dayButtons;
        readonly Toggle askAway;
        readonly Stepper awayMin;
        readonly TextField privateApps;
        public Policy Result { get; private set; }

        public RulesForm(Policy current) : base("Office rules", 860)
        {
            AddHeading("Office rules", Ico.Shield, Status.Info);
            AddText("Applies to every employee PC, even while this app is closed. PCs that are off get the rules when they come online.");

            int colW = (ContentWidth - Sp.X12) / 2;
            int top = Y;
            apps = new TextField(true) { Text = string.Join("\r\n", current.BlockedApps) };
            var appsCard = Section("Block apps", "One per line, like whatsapp. They close as soon as they open.", apps,
                new[] { "Games", "Chat" },
                new[]
                {
                    new[] { "steam", "epicgameslauncher", "minecraft", "robloxplayerbeta", "solitaire" },
                    new[] { "whatsapp", "whatsapp.root", "telegram", "discord" }
                }, colW);
            appsCard.Location = new Point(Pad, top);
            sites = new TextField(true) { Text = string.Join("\r\n", current.BlockedSites) };
            var sitesCard = Section("Block websites", "One per line, like youtube.com. Works in every browser.", sites,
                new[] { "Social", "Video", "Shopping" },
                new[]
                {
                    new[] { "facebook.com", "instagram.com", "x.com", "twitter.com", "snapchat.com", "reddit.com", "sharechat.com" },
                    new[] { "youtube.com", "netflix.com", "primevideo.com", "hotstar.com", "jiocinema.com", "mxplayer.in" },
                    new[] { "amazon.in", "flipkart.com", "myntra.com", "meesho.com", "ajio.com" }
                }, colW);
            sitesCard.Location = new Point(Pad + colW + Sp.X12, top);
            int h = Math.Max(appsCard.Height, sitesCard.Height);
            appsCard.Height = sitesCard.Height = h;
            Controls.Add(appsCard);
            Controls.Add(sitesCard);
            Y = top + h + Sp.X12;

            var more = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X16), Width = ContentWidth };
            int x = Sp.X16, y = Sp.X16, w = ContentWidth - 2 * Sp.X16;
            usb = new Toggle { Text = "Block USB pen drives and external hard disks", Checked = current.BlockUsb, Bounds = new Rectangle(x, y, w, UiUtil.S(32)) };
            more.Controls.Add(usb);
            y += UiUtil.S(32);
            more.Controls.Add(new Label { Text = "Keeps patient data from being copied out. Phones still charge.", Font = Theme.Label, Tag = "muted", AutoSize = false, Bounds = new Rectangle(x + UiUtil.S(52), y, w - UiUtil.S(52), UiUtil.S(20)) });
            y += UiUtil.S(20) + Sp.X16;

            shotMin = new Stepper(0, 120, current.ShotMinutes) { AccessibleName = "Minutes between screenshots" };
            keepDays = new Stepper(1, 90, current.KeepDays) { AccessibleName = "Days to keep screenshots" };
            int m = Glass.ShadowMargin(Glass.Size.Small);
            Func<string, bool, Label> lab = (t, muted) =>
            {
                var sz = TextRenderer.MeasureText(t, Theme.Body);
                return new Label { Text = t, AutoSize = false, Size = new Size(sz.Width + UiUtil.S(2), sz.Height), Tag = muted ? "muted" : null, UseMnemonic = false };
            };
            var l1 = lab("Screenshot every", false);
            var l2 = lab("min (0 = off)", true);
            var l3 = lab("Keep for", false);
            var l4 = lab("days", true);
            foreach (var c in new Control[] { l1, l2, l3, l4, shotMin, keepDays }) more.Controls.Add(c);
            int rowH = Shape.GroupHeight;
            int cx = x;
            Action<Control> place = c =>
            {
                bool isStep = c is Stepper;
                c.Location = new Point(isStep ? cx - m : cx, y + (isStep ? -m : (rowH - c.Height) / 2));
                cx += (isStep ? c.Width - 2 * m : c.Width) + Sp.X8;
            };
            more.PerformLayout();
            Func<Control[], int> span = cs => cs.Sum(c => (c is Stepper ? c.Width - 2 * m : c.Width) + Sp.X8);
            place(l1); place(shotMin); place(l2);
            // Large text or a narrow window: the second setting goes on its own line instead of running off the edge.
            if (cx + Sp.X24 + span(new Control[] { l3, keepDays, l4 }) > x + w) { cx = x; y += rowH + Sp.X8; }
            else cx += Sp.X24;
            place(l3); place(keepDays); place(l4);

            // Work hours: app and website blocks only apply in these hours (lunch breaks and evenings stay free).
            y += rowH + Sp.X12;
            hoursOn = new Toggle { Text = "Block apps and websites only in work hours", Checked = current.HoursOn };
            hoursOn.Bounds = new Rectangle(x, y, TextRenderer.MeasureText(hoursOn.Text, Theme.Body).Width + UiUtil.S(64), UiUtil.S(32));
            more.Controls.Add(hoursOn);
            y += UiUtil.S(36);
            fromBox = new TextField(false) { Text = current.From, AccessibleName = "Work starts at" };
            toBox = new TextField(false) { Text = current.To, AccessibleName = "Work ends at" };
            fromBox.Box.MaxLength = toBox.Box.MaxLength = 5;
            int tw = UiUtil.S(76), th = Shape.ControlHeight;
            var fromLab = lab("From", true);
            var toLab = lab("to", true);
            cx = x + UiUtil.S(52);
            foreach (var c in new Control[] { fromLab, fromBox, toLab, toBox })
            {
                bool field = c is TextField;
                c.Location = new Point(cx, y + (field ? 0 : (th - c.Height) / 2));
                if (field) c.Size = new Size(tw, th);
                more.Controls.Add(c);
                cx += c.Width + Sp.X8;
            }
            cx = x + UiUtil.S(52);
            y += th + Sp.X8;
            string[] dayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
            dayButtons = new GButton[7];
            for (int i = 0; i < 7; i++)
            {
                var b = new GButton(dayNames[i], null, ButtonKind.Tonal) { Toggled = current.Days.Contains(i + 1), AccessibleName = dayNames[i], Outlined = true };
                b.AutoWidth();
                if (cx + b.Width > x + w) { cx = x + UiUtil.S(52); y += th + Sp.X8; }
                b.Location = new Point(cx, y);
                var me = b;
                b.Click += delegate { me.Toggled = !me.Toggled; me.AccessibleDescription = me.Toggled ? "On" : "Off"; me.Invalidate(); };
                b.AccessibleDescription = b.Toggled ? "On" : "Off";
                more.Controls.Add(b);
                dayButtons[i] = b;
                cx += b.Width + Sp.X4;
            }
            Action sync = () =>
            {
                fromBox.Enabled = toBox.Enabled = hoursOn.Checked;
                foreach (var b in dayButtons) b.Enabled = hoursOn.Checked;
            };
            hoursOn.CheckedChanged += delegate { sync(); };
            sync();
            more.Height = y + th + Sp.X16;
            AddControl(more, Sp.X12);

            // Fair attendance and privacy (1.4)
            var fair = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X16), Width = ContentWidth };
            y = Sp.X16;
            askAway = new Toggle { Text = "Ask employees what they were doing after", Checked = current.AskAwayMinutes > 0 };
            askAway.Bounds = new Rectangle(x, y + (rowH - UiUtil.S(32)) / 2, TextRenderer.MeasureText(askAway.Text, Theme.Body).Width + UiUtil.S(64), UiUtil.S(32));
            awayMin = new Stepper(5, 120, current.AskAwayMinutes > 0 ? current.AskAwayMinutes : 15) { AccessibleName = "Minutes away before asking" };
            awayMin.Location = new Point(askAway.Right + Sp.X8 - m, y - m);
            var awayLab = lab("min away", true);
            fair.Controls.Add(askAway);
            fair.Controls.Add(awayMin);
            fair.Controls.Add(awayLab);
            fair.PerformLayout();
            awayLab.Location = new Point(awayMin.Right - m + Sp.X8, y + (rowH - awayLab.Height) / 2);
            y += rowH + Sp.X4;
            string awayHint = "Meetings, phone calls and work away from the PC then count as working time in Attendance, instead of idle.";
            int ah = TextRenderer.MeasureText(awayHint, Theme.Label, new Size(w - UiUtil.S(52), 0), TextFormatFlags.WordBreak).Height;
            fair.Controls.Add(new Label { Text = awayHint, Font = Theme.Label, Tag = "muted", AutoSize = false, Bounds = new Rectangle(x + UiUtil.S(52), y, w - UiUtil.S(52), ah + UiUtil.S(2)) });
            y += ah + Sp.X16;
            askAway.CheckedChanged += delegate { awayMin.Enabled = askAway.Checked; };
            awayMin.Enabled = askAway.Checked;
            fair.Controls.Add(new Label { Text = "Private apps, blurred in screenshots and the small preview", Font = Theme.BodyStrong, AutoSize = false, Bounds = new Rectangle(x, y, w, UiUtil.S(22)) });
            y += UiUtil.S(24);
            privateApps = new TextField(false) { Text = string.Join(", ", current.PrivateApps), Bounds = new Rectangle(x, y, w, Shape.ControlHeight) };
            privateApps.AccessibleName = "Private apps";
            privateApps.Box.AccessibleName = "Private apps or words in the window title, separated by commas";
            fair.Controls.Add(privateApps);
            y += Shape.ControlHeight + Sp.X4;
            fair.Controls.Add(new Label { Text = "App names or words in the window title, separated by commas (like whatsapp, gmail). Banking and password apps are always blurred.", Font = Theme.Label, Tag = "muted", AutoSize = false, Bounds = new Rectangle(x, y, w, UiUtil.S(36)) });
            y += UiUtil.S(36) + Sp.X8;
            fair.Height = y;
            AddControl(fair, Sp.X16);

            AddAction("Save rules", ButtonKind.Tinted, DialogResult.None, delegate
            {
                DateTime t1, t2;
                if (hoursOn.Checked && (!DateTime.TryParseExact(fromBox.Text.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t1) ||
                                        !DateTime.TryParseExact(toBox.Text.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t2)))
                {
                    ShowError("Type work hours like 09:00 and 18:00 (24-hour clock).");
                    fromBox.Box.Focus();
                    return;
                }
                var days = Enumerable.Range(1, 7).Where(d => dayButtons[d - 1].Toggled).ToList();
                if (hoursOn.Checked && days.Count == 0) { ShowError("Pick at least one work day."); return; }
                var p = new Msg()
                    .Set("hoursOn", hoursOn.Checked).Set("from", fromBox.Text.Trim()).Set("to", toBox.Text.Trim())
                    .Set("days", string.Join(",", days));
                var parsed = Policy.FromMsg(p);
                Result = new Policy
                {
                    BlockedApps = Policy.SplitApps(apps.Text),
                    BlockedSites = Policy.SplitSites(sites.Text),
                    BlockUsb = usb.Checked,
                    ShotMinutes = shotMin.Value,
                    KeepDays = keepDays.Value,
                    HoursOn = parsed.HoursOn,
                    From = parsed.From,
                    To = parsed.To,
                    Days = days.Count > 0 ? days : current.Days,
                    AskAwayMinutes = askAway.Checked ? awayMin.Value : 0,
                    PrivateApps = Policy.SplitWords(privateApps.Text)
                };
                DialogResult = DialogResult.OK;
            });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
            AcceptButton = null; // Enter adds a new line in the lists
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Small laptop screens (768 px high): scroll instead of running off the bottom.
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

        Card Section(string title, string hint, TextField field, string[] quickNames, string[][] quickItems, int width)
        {
            var card = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X16), Width = width };
            int x = Sp.X16, w = width - 2 * Sp.X16, y = Sp.X16;
            card.Controls.Add(new Label { Text = title, Font = Theme.BodyStrong, AutoSize = false, Bounds = new Rectangle(x, y, w, UiUtil.S(22)) });
            y += UiUtil.S(24);
            int hh = TextRenderer.MeasureText(hint, Theme.Label, new Size(w, 0), TextFormatFlags.WordBreak).Height;
            card.Controls.Add(new Label { Text = hint, Font = Theme.Label, Tag = "muted", AutoSize = false, Bounds = new Rectangle(x, y, w, hh + UiUtil.S(2)) });
            y += hh + Sp.X8;
            field.Bounds = new Rectangle(x, y, w, UiUtil.S(80));
            field.AccessibleName = title;
            field.Box.AccessibleName = title + ". " + hint;
            card.Controls.Add(field);
            y += field.Height + Sp.X12;
            int bx = x;
            for (int i = 0; i < quickNames.Length; i++)
            {
                var items = quickItems[i];
                var b = new GButton(quickNames[i], Ico.Add, ButtonKind.Tonal) { Location = new Point(bx, y) };
                b.Tooltip = "Add " + quickNames[i].ToLowerInvariant() + ": " + string.Join(", ", items);
                b.AccessibleName = "Add " + quickNames[i].ToLowerInvariant();
                b.Click += delegate
                {
                    var existing = field.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
                    int before = existing.Count;
                    foreach (var it in items) if (!existing.Contains(it, StringComparer.OrdinalIgnoreCase)) existing.Add(it);
                    field.Text = string.Join("\r\n", existing);
                    Toast.Show(this, existing.Count == before ? "Already on the list" : "Added " + (existing.Count - before) + " to the list. Save to apply.", Status.Success);
                };
                card.Controls.Add(b);
                bx = b.Right + Sp.X8;
            }
            card.Height = y + Shape.ControlHeight + Sp.X16;
            return card;
        }
    }

    /// <summary>A number with its label on a tonal card (content layer, not pressable).</summary>
    sealed class KpiCard : Card
    {
        readonly Label value, caption;

        public KpiCard(string label)
        {
            Radius = Shape.Section;
            Padding = new Padding(Sp.X16);
            Height = UiUtil.S(84);
            caption = new Label { Text = label, Font = Theme.Label, Tag = "muted", AutoSize = false, AutoEllipsis = true, Location = new Point(Sp.X16, Sp.X12), Height = UiUtil.S(20) };
            value = new Label { Text = "–", Font = Theme.Display, AutoSize = false, AutoEllipsis = true, Location = new Point(Sp.X16, Sp.X12 + UiUtil.S(22)), Height = UiUtil.S(36), UseMnemonic = false };
            Controls.Add(caption);
            Controls.Add(value);
            AccessibleRole = AccessibleRole.StaticText;
        }

        public void Set(string text)
        {
            value.Text = text;
            AccessibleName = caption.Text + ": " + text;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (value != null) { value.Width = caption.Width = Width - 2 * Sp.X16; }
        }
    }

    /// <summary>Lays out a row of equal cards across a width.</summary>
    static class Row
    {
        public static int Place(IList<Control> items, int x, int y, int width, int gap)
        {
            int w = (width - gap * (items.Count - 1)) / items.Count;
            int h = 0;
            for (int i = 0; i < items.Count; i++)
            {
                items[i].Bounds = new Rectangle(x + i * (w + gap), y, w, items[i].Height);
                h = Math.Max(h, items[i].Height);
            }
            return y + h;
        }
    }

    /// <summary>Everyone's work day at a glance: arrival, working and idle time, top app and website.</summary>
    sealed class ReportsForm : ThemedForm
    {
        readonly MainForm main;
        readonly DayPicker day;
        readonly GlassGroup gActions;
        readonly ThemedList list;
        readonly Card listCard;
        readonly Label titleLabel, status;
        readonly KpiCard kWorking, kAverage, kEarliest, kTopApp;
        readonly Dictionary<ListViewItem, PcTile> rowTile = new Dictionary<ListViewItem, PcTile>();

        public ReportsForm(MainForm main)
        {
            this.main = main;
            Text = "Work reports – " + Const.Product;
            Size = UiUtil.S(1160, 680);
            MinimumSize = UiUtil.S(820, 480);
            StartPosition = FormStartPosition.CenterScreen;

            titleLabel = new TextLabel("Work reports", Theme.Title, false);
            status = new TextLabel("Double-click a row for the hour-by-hour detail. “Working” means the keyboard or mouse was used in the last 2 minutes.", Theme.Label, true);
            day = new DayPicker();
            day.DayChanged += delegate { Load(); };
            gActions = new GlassGroup();
            gActions.AddIcon(Ico.Refresh, "Refresh", delegate { Load(); });
            gActions.AddButton("Export for Excel", Ico.Export, delegate { ExportCsv(); }, "Save this table as a file Excel opens");

            kWorking = new KpiCard("PCs used this day");
            kAverage = new KpiCard("Average working time");
            kEarliest = new KpiCard("Earliest start");
            kTopApp = new KpiCard("Most used app");

            listCard = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = "Work report for each PC" };
            foreach (var c in new[] { "PC", "Employee", "Started", "Last seen", "Working", "Idle", "Most used app", "Most visited website" })
                list.Columns.Add(c, UiUtil.S(c.StartsWith("Most") ? 200 : c == "PC" || c == "Employee" ? 130 : 96));
            list.DoubleClick += delegate { OpenDetail(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenDetail(); };
            listCard.Controls.Add(list);

            foreach (Control c in new Control[] { titleLabel, status, day, gActions, kWorking, kAverage, kEarliest, kTopApp, listCard }) Controls.Add(c);
            DoLayout();
        }

        void OpenDetail()
        {
            if (list.SelectedItems.Count == 1 && rowTile.ContainsKey(list.SelectedItems[0]))
                new ReportDetailForm(main, rowTile[list.SelectedItems[0]], day.Day).Show();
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
            day.Location = new Point(edge - m, y - m);
            gActions.Location = new Point(cw - edge - (gActions.Width - 2 * m) - m, y - m);
            y += day.Height - 2 * m + Sp.X16;
            y = Row.Place(new Control[] { kWorking, kAverage, kEarliest, kTopApp }, edge, y, cw - 2 * edge, Sp.X12) + Sp.X12;
            listCard.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Load(); }

        new async void Load()
        {
            string d = day.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var tiles = main.Tiles.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            status.Text = "Loading reports from " + tiles.Count + " PCs…";
            var tasks = tiles.Select(t => Task.Run(() =>
            {
                var c = t.Client;
                if (c == null) return null;
                try { return DayReport.FromMsg(c.Request(new Msg("report").Set("date", d), 30000)); }
                catch { return null; }
            })).ToList();
            var results = await Task.WhenAll(tasks);
            if (IsDisposed || day.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != d) return;
            list.BeginUpdate();
            list.Items.Clear();
            rowTile.Clear();
            int offline = 0, used = 0, totalWork = 0;
            string earliest = null;
            var appTotals = new Dictionary<string, int>();
            for (int i = 0; i < tiles.Count; i++)
            {
                var t = tiles[i];
                var r = results[i];
                ListViewItem item;
                if (r == null)
                {
                    offline++;
                    item = new ListViewItem(new[] { t.DisplayName, t.User ?? "", "PC offline", "", "", "", "", "" });
                    ThemedList.MarkMuted(item);
                }
                else
                {
                    if (r.ActiveMinutes > 0) { used++; totalWork += r.ActiveMinutes; }
                    if (r.First != "" && (earliest == null || string.CompareOrdinal(r.First, earliest) < 0)) earliest = r.First;
                    foreach (var kv in r.Apps) { int v; appTotals.TryGetValue(kv.Key, out v); appTotals[kv.Key] = v + kv.Value; }
                    item = new ListViewItem(new[]
                    {
                        t.DisplayName, t.User ?? "",
                        r.First == "" ? "–" : r.First, r.Last == "" ? "–" : r.Last,
                        DayReport.FormatMinutes(r.ActiveMinutes), DayReport.FormatMinutes(r.IdleMinutes),
                        r.Apps.Count > 0 ? r.Apps[0].Key + " (" + DayReport.FormatMinutes(r.Apps[0].Value) + ")" : "",
                        r.Sites.Count > 0 ? r.Sites[0].Key + " (" + DayReport.FormatMinutes(r.Sites[0].Value) + ")" : ""
                    });
                }
                rowTile[item] = t;
                list.Items.Add(item);
            }
            list.EndUpdate();
            kWorking.Set(used + " of " + tiles.Count);
            kAverage.Set(used == 0 ? "–" : DayReport.FormatMinutes(totalWork / used));
            kEarliest.Set(earliest ?? "–");
            kTopApp.Set(appTotals.Count == 0 ? "–" : appTotals.OrderByDescending(kv => kv.Value).First().Key);
            status.Text = tiles.Count == 0 ? "No PCs yet. Install OfficeSight on the employee PCs first."
                : (tiles.Count - offline) + " report" + (tiles.Count - offline == 1 ? "" : "s") + " loaded" +
                  (offline > 0 ? ". " + offline + " PC" + (offline == 1 ? " is" : "s are") + " offline; each PC keeps its own record and shows it when it is back." : ". Double-click a row for the hour-by-hour detail.");
            DoLayout();
        }

        void ExportCsv()
        {
            using (var sfd = new SaveFileDialog { Filter = "CSV for Excel (*.csv)|*.csv", FileName = "Work report " + day.Day.ToString("yyyy-MM-dd") + ".csv" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(",", list.Columns.Cast<ColumnHeader>().Select(c => Csv(c.Text))));
                foreach (ListViewItem it in list.Items)
                    sb.AppendLine(string.Join(",", it.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => Csv(s.Text))));
                File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
                Toast.Show(this, "Saved " + Path.GetFileName(sfd.FileName), Status.Success);
            }
        }

        static string Csv(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }
    }

    /// <summary>One PC's day: hour-by-hour working time, apps and websites.</summary>
    sealed class ReportDetailForm : ThemedForm
    {
        readonly MainForm main;
        readonly PcTile tile;
        readonly DayPicker day;
        readonly Label titleLabel, status;
        readonly KpiCard kFirst, kLast, kWork, kIdle;
        readonly Card chartCard, appsCard, sitesCard;
        readonly HoursChart chart;
        readonly ThemedList apps, sites;

        public ReportDetailForm(MainForm main, PcTile tile, DateTime d)
        {
            this.main = main;
            this.tile = tile;
            Text = "Work report – " + tile.DisplayName;
            Size = UiUtil.S(980, 760);
            MinimumSize = UiUtil.S(720, 560);
            StartPosition = FormStartPosition.CenterScreen;

            titleLabel = new TextLabel(tile.DisplayName + (string.IsNullOrEmpty(tile.User) ? "" : "  ·  " + tile.User), Theme.Title, false);
            status = new TextLabel("Loading…", Theme.Label, true);
            day = new DayPicker();
            day.Day = d;
            day.DayChanged += delegate { Load(); };
            kFirst = new KpiCard("First active");
            kLast = new KpiCard("Last active");
            kWork = new KpiCard("Working");
            kIdle = new KpiCard("Idle");

            chartCard = new Card { Padding = new Padding(Sp.X16), Height = UiUtil.S(220) };
            chart = new HoursChart { Dock = DockStyle.Fill, AccessibleName = "Minutes working in each hour" };
            chartCard.Controls.Add(chart);
            appsCard = ListCard("Apps", out apps);
            sitesCard = ListCard("Websites (page title)", out sites);

            foreach (Control c in new Control[] { titleLabel, status, day, kFirst, kLast, kWork, kIdle, chartCard, appsCard, sitesCard }) Controls.Add(c);
            DoLayout();
        }

        static Card ListCard(string first, out ThemedList list)
        {
            var card = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = first };
            list.Columns.Add(first, UiUtil.S(280));
            list.Columns.Add("Time", UiUtil.S(80), HorizontalAlignment.Right);
            card.Controls.Add(list);
            return card;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }

        void DoLayout()
        {
            if (sitesCard == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, cw = ClientSize.Width, gap = Sp.X12;
            titleLabel.Location = new Point(Sp.X24, edge);
            status.Location = new Point(Sp.X24, titleLabel.Bottom);
            int y = status.Bottom + Sp.X12;
            day.Location = new Point(edge - m, y - m);
            y += day.Height - 2 * m + Sp.X16;
            y = Row.Place(new Control[] { kFirst, kLast, kWork, kIdle }, edge, y, cw - 2 * edge, gap) + gap;
            chartCard.Bounds = new Rectangle(edge, y, cw - 2 * edge, chartCard.Height);
            y = chartCard.Bottom + gap;
            int h = Math.Max(UiUtil.S(80), ClientSize.Height - y - edge);
            int w = (cw - 2 * edge - gap) / 2;
            appsCard.Bounds = new Rectangle(edge, y, w, h);
            sitesCard.Bounds = new Rectangle(edge + w + gap, y, cw - 2 * edge - w - gap, h);
            foreach (var l in new[] { apps, sites })
                if (l.Columns.Count == 2) l.Columns[0].Width = Math.Max(UiUtil.S(120), w - 2 * Sp.X8 - UiUtil.S(80) - SystemInformation.VerticalScrollBarWidth - UiUtil.S(4));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Load();
        }

        new async void Load()
        {
            string d = day.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            status.Text = "Loading…";
            DayReport r = null;
            string error = null;
            try
            {
                var c = tile.Client;
                if (c == null) throw new Exception(tile.DisplayName + " is offline. Its record shows when it is back online.");
                r = await Task.Run(() => DayReport.FromMsg(c.Request(new Msg("report").Set("date", d), 30000)));
            }
            catch (Exception ex) { error = ex.Message; }
            if (IsDisposed) return;
            apps.Items.Clear();
            sites.Items.Clear();
            if (r == null)
            {
                status.Text = error;
                chart.SetHours(null);
                foreach (var k in new[] { kFirst, kLast, kWork, kIdle }) k.Set("–");
                return;
            }
            status.Text = day.Day == DateTime.Today ? "Today so far" : "The whole day, as recorded on the PC";
            kFirst.Set(r.First == "" ? "–" : r.First);
            kLast.Set(r.Last == "" ? "–" : r.Last);
            kWork.Set(DayReport.FormatMinutes(r.ActiveMinutes));
            kIdle.Set(DayReport.FormatMinutes(r.IdleMinutes));
            chart.SetHours(r.Hours);
            foreach (var kv in r.Apps) apps.Items.Add(new ListViewItem(new[] { kv.Key, DayReport.FormatMinutes(kv.Value) }));
            foreach (var kv in r.Sites) sites.Items.Add(new ListViewItem(new[] { kv.Key, DayReport.FormatMinutes(kv.Value) }));
            if (r.Apps.Count == 0) { var it = new ListViewItem(new[] { "Nothing recorded for this day", "" }); ThemedList.MarkMuted(it); apps.Items.Add(it); }
            if (r.Sites.Count == 0) { var it = new ListViewItem(new[] { "No websites visited", "" }); ThemedList.MarkMuted(it); sites.Items.Add(it); }
        }
    }

    /// <summary>Minutes worked in each hour, as rounded bars on a tonal card.</summary>
    sealed class HoursChart : Control, IThemed
    {
        int[] hours;

        public HoursChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetHours(int[] h)
        {
            hours = h;
            if (h != null)
            {
                var parts = new List<string>();
                for (int i = 0; i < 24; i++) if (h[i] > 0) parts.Add(i.ToString("00") + ":00 " + h[i] + " min");
                AccessibleDescription = parts.Count == 0 ? "No working time" : string.Join(", ", parts);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            var host = Parent as Card;
            using (var bg = new SolidBrush(host != null ? host.Fill : c.SurfaceHigh)) g.FillRectangle(bg, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            TextRenderer.DrawText(g, "Minutes working in each hour", Theme.BodyStrong, new Point(0, 0), c.OnSurface);
            if (hours == null) return;
            int first = 8, last = 19;
            for (int i = 0; i < 24; i++) if (hours[i] > 0) { first = Math.Min(first, i); last = Math.Max(last, i); }
            int n = last - first + 1;
            int padL = UiUtil.S(28), padT = UiUtil.S(32), padB = UiUtil.S(22);
            float plotW = Width - padL, plotH = Height - padT - padB;
            float slot = plotW / n;
            using (var grid = new Pen(c.OutlineVariant))
            {
                grid.DashStyle = DashStyle.Dot;
                foreach (int m in new[] { 0, 30, 60 })
                {
                    float y = padT + plotH - plotH * m / 60f;
                    g.DrawLine(grid, padL, y, Width, y);
                    TextRenderer.DrawText(g, m.ToString(), Theme.Small, new Rectangle(0, (int)y - UiUtil.S(8), padL - UiUtil.S(4), UiUtil.S(16)), c.OnSurfaceVariant,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }
            using (var bar = new SolidBrush(c.Primary))
            {
                for (int i = 0; i < n; i++)
                {
                    int hr = first + i;
                    int v = Math.Min(60, hours[hr]);
                    float h = plotH * v / 60f;
                    float bw = Math.Min(slot * 0.62f, UiUtil.S(28));
                    float x = padL + i * slot + (slot - bw) / 2;
                    if (v > 0)
                    {
                        var r = new RectangleF(x, padT + plotH - h, bw, h);
                        using (var p = Shape.Round(r, Math.Min(UiUtil.S(6), Math.Min(bw / 2, h / 2)))) g.FillPath(bar, p);
                    }
                    TextRenderer.DrawText(g, hr.ToString("00"), Theme.Small, new Rectangle((int)(padL + i * slot), (int)(padT + plotH + UiUtil.S(4)), (int)slot, UiUtil.S(16)),
                        c.OnSurfaceVariant, TextFormatFlags.HorizontalCenter);
                }
            }
        }
    }

    /// <summary>Dark rounded surface that shows one picture letterboxed (screenshots).</summary>
    sealed class PictureView : Control, IThemed
    {
        Image image;
        string message;

        public PictureView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            AccessibleRole = AccessibleRole.Graphic;
        }

        public Image Image
        {
            get { return image; }
            set { var old = image; image = value; if (old != null && old != value) old.Dispose(); Invalidate(); }
        }

        public string Message { set { message = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var f = FindForm() as ThemedForm;
            if (f != null) f.PaintWashFor(this, g, e.ClipRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int radius = Shape.Card, inset = Sp.X8;
            using (var p = Shape.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), radius))
            using (var b = new SolidBrush(Color.FromArgb(18, 18, 20))) g.FillPath(b, p);
            if (image != null)
            {
                var area = Rectangle.Inflate(ClientRectangle, -inset, -inset);
                float s = Math.Min(area.Width / (float)image.Width, area.Height / (float)image.Height);
                int w = (int)(image.Width * s), h = (int)(image.Height * s);
                var r = new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
                var state = g.Save();
                using (var clip = Shape.Round(r, Shape.Inner(radius, inset))) g.SetClip(clip, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(image, r);
                g.Restore(state);
            }
            else if (message != null)
                TextRenderer.DrawText(g, message, Theme.Body, ClientRectangle, Color.FromArgb(212, 212, 216),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null) { image.Dispose(); image = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>Screenshots the employee PC saved every few minutes.</summary>
    sealed class HistoryForm : ThemedForm
    {
        readonly MainForm main;
        readonly PcTile tile;
        readonly DayPicker day;
        readonly GlassGroup gStep;
        readonly ThemedListBox times;
        readonly Card timesCard;
        readonly PictureView pic;
        readonly Label titleLabel, status;
        AgentClient client;
        string loadedDay;

        public HistoryForm(MainForm main, PcTile tile)
        {
            this.main = main;
            this.tile = tile;
            Text = "Screenshot history – " + tile.DisplayName;
            Size = UiUtil.S(1200, 780);
            MinimumSize = UiUtil.S(760, 480);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            titleLabel = new TextLabel("Screenshot history  ·  " + tile.DisplayName, Theme.Title, false);
            status = new TextLabel("Connecting…", Theme.Label, true);
            day = new DayPicker();
            day.DayChanged += delegate { LoadDay(); };
            gStep = new GlassGroup();
            gStep.AddButton("Earlier", Ico.Back, delegate { Step(-1); }, "Earlier picture (Left arrow)");
            gStep.AddButton("Later", Ico.Forward, delegate { Step(1); }, "Later picture (Right arrow)");
            gStep.AddIcon(Ico.Save, "Save this picture", delegate { SavePicture(); });

            timesCard = new Card { Padding = new Padding(Sp.X8) };
            times = new ThemedListBox { Dock = DockStyle.Fill, AccessibleName = "Times" };
            times.SelectedIndexChanged += delegate { ShowSelected(); };
            timesCard.Controls.Add(times);
            pic = new PictureView { AccessibleName = "Screenshot", Message = "Loading…" };

            foreach (Control c in new Control[] { titleLabel, status, day, gStep, timesCard, pic }) Controls.Add(c);
            DoLayout();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }

        void DoLayout()
        {
            if (pic == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, cw = ClientSize.Width;
            titleLabel.Location = new Point(Sp.X24, edge);
            status.Location = new Point(Sp.X24, titleLabel.Bottom);
            int y = status.Bottom + Sp.X12;
            day.Location = new Point(edge - m, y - m);
            gStep.Location = new Point(cw - edge - (gStep.Width - 2 * m) - m, y - m);
            y += day.Height - 2 * m + Sp.X16;
            int h = Math.Max(UiUtil.S(80), ClientSize.Height - y - edge);
            timesCard.Bounds = new Rectangle(edge, y, UiUtil.S(150), h);
            pic.Bounds = new Rectangle(timesCard.Right + Sp.X12, y, cw - timesCard.Right - Sp.X12 - edge, h);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) { Step(-1); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Step(1); e.Handled = true; }
            base.OnKeyDown(e);
        }

        void Step(int d)
        {
            if (times.Items.Count == 0) return;
            times.SelectedIndex = Math.Max(0, Math.Min(times.Items.Count - 1, times.SelectedIndex + d));
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                client = await Task.Run(() => main.OpenConnection(tile));
                LoadDay();
            }
            catch (Exception ex)
            {
                status.Text = "Couldn't connect. " + ex.Message;
                pic.Message = tile.DisplayName + " is offline. Its screenshots show when it is back online.";
            }
        }

        async void LoadDay()
        {
            if (client == null) return;
            string d = day.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            status.Text = "Loading…";
            try
            {
                var r = await Task.Run(() => client.Request(new Msg("shots").Set("date", d)));
                loadedDay = d;
                times.Items.Clear();
                foreach (var n in Encoding.UTF8.GetString(r.Body).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    times.Items.Add(n.Substring(0, 2) + ":" + n.Substring(2, 2) + ":" + n.Substring(4, 2));
                pic.Image = null;
                if (times.Items.Count == 0)
                {
                    status.Text = "No screenshots for this day";
                    pic.Message = "No screenshots were saved on this day.\nThe PC may have been off, or screenshots are turned off in Rules.";
                }
                else
                {
                    status.Text = times.Items.Count + " screenshots. Use Earlier and Later, or the arrow keys.";
                    times.SelectedIndex = times.Items.Count - 1;
                }
            }
            catch (Exception ex) { status.Text = "Couldn't load this day. " + ex.Message; }
        }

        async void ShowSelected()
        {
            if (client == null || times.SelectedItem == null) return;
            string name = ((string)times.SelectedItem).Replace(":", "");
            string d = loadedDay;
            try
            {
                var r = await Task.Run(() => client.Request(new Msg("shot").Set("date", d).Set("name", name)));
                Bitmap bmp;
                using (var ms = new MemoryStream(r.Body))
                using (var tmp = Image.FromStream(ms))
                    bmp = new Bitmap(tmp);
                pic.Image = bmp;
                pic.AccessibleDescription = "Screenshot at " + times.SelectedItem;
                status.Text = day.Day.ToString("d MMM") + " at " + times.SelectedItem + "  ·  " + (times.SelectedIndex + 1) + " of " + times.Items.Count;
            }
            catch (Exception ex) { status.Text = "Couldn't load the picture. " + ex.Message; }
        }

        void SavePicture()
        {
            if (pic.Image == null) return;
            using (var sfd = new SaveFileDialog { Filter = "JPEG picture (*.jpg)|*.jpg", FileName = Transfers.SafeName(tile.DisplayName + " " + loadedDay + " " + times.SelectedItem) + ".jpg" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                pic.Image.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Jpeg);
                main.Settings.Log.Write("Saved screenshot of " + tile.DisplayName + " from " + loadedDay + " " + times.SelectedItem);
                Toast.Show(this, "Saved " + Path.GetFileName(sfd.FileName), Status.Success);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (client != null) client.Close();
            base.OnFormClosed(e);
        }
    }
}
