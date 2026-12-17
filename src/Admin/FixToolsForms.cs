using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>Every PC's health and hardware on one page: problems first, then a list you can export (the office's inventory).</summary>
    sealed class HealthForm : ThemedForm
    {
        readonly MainForm main;
        readonly GlassGroup gActions;
        readonly ThemedList list;
        readonly Card listCard;
        readonly Label titleLabel, status;
        readonly KpiCard kOk, kProblems, kOffline, kDisk;
        readonly Dictionary<ListViewItem, PcTile> rowTile = new Dictionary<ListViewItem, PcTile>();
        static HealthForm open;

        public static void Open(MainForm main)
        {
            if (open != null && !open.IsDisposed) { open.Activate(); open.Reload(); return; }
            open = new HealthForm(main);
            open.Show();
        }

        HealthForm(MainForm main)
        {
            this.main = main;
            Text = "PC health – " + Const.Product;
            Size = UiUtil.S(1240, 700);
            MinimumSize = UiUtil.S(820, 480);
            StartPosition = FormStartPosition.CenterScreen;
            titleLabel = new TextLabel("PC health", Theme.Title, false);
            status = new TextLabel("Checking…", Theme.Label, true);
            gActions = new GlassGroup();
            gActions.AddIcon(Ico.Refresh, "Check again", delegate { Reload(); });
            gActions.AddButton("Fix tools", Ico.Settings, delegate { OpenTools(); }, "Running apps, services, installed apps and commands on the selected PC");
            gActions.AddButton("Export for Excel", Ico.Export, delegate { ExportCsv(); }, "Save every PC's hardware and health as a file Excel opens");
            kOk = new KpiCard("PCs with no problems");
            kProblems = new KpiCard("PCs that need attention");
            kOffline = new KpiCard("Offline");
            kDisk = new KpiCard("Least free disk");
            listCard = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, AccessibleName = "Health of each PC" };
            foreach (var c in new[] { "PC", "Employee", "Health", "Problems", "Disk free", "Antivirus", "Memory", "Windows", "Model", "RAM", "Processor", "On for" })
                list.Columns.Add(c, UiUtil.S(c == "Problems" ? 340 : c == "Processor" || c == "Model" || c == "Windows" ? 200 : c == "PC" || c == "Antivirus" ? 150 : c == "Employee" || c == "Disk free" ? 120 : 96));
            gActions.SizeChanged += delegate { DoLayout(); };
            list.DoubleClick += delegate { OpenTools(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenTools(); };
            listCard.Controls.Add(list);
            foreach (Control c in new Control[] { titleLabel, status, gActions, kOk, kProblems, kOffline, kDisk, listCard }) Controls.Add(c);
            DoLayout();
        }

        void OpenTools()
        {
            if (list.SelectedItems.Count == 1 && rowTile.ContainsKey(list.SelectedItems[0])) PcToolsForm.Open(main, rowTile[list.SelectedItems[0]]);
            else Toast.Show(this, "Pick a PC first", Status.Neutral);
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
            gActions.Location = new Point(cw - edge - (gActions.Width - 2 * m) - m, y - m);
            y += gActions.Height - 2 * m + Sp.X16;
            y = Row.Place(new Control[] { kOk, kProblems, kOffline, kDisk }, edge, y, cw - 2 * edge, Sp.X12) + Sp.X12;
            listCard.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Reload(); }

        sealed class Result { public PcTile Tile; public Msg Health, Info; }

        public async void Reload()
        {
            var tiles = main.Tiles.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            status.Text = "Checking " + tiles.Count + " PCs…";
            var results = await Task.WhenAll(tiles.Select(t => Task.Run(() =>
            {
                var r = new Result { Tile = t };
                var c = t.Client;
                if (c == null) return r;
                try { r.Info = c.Request(new Msg("info"), 15000); } catch { }
                if (!t.IsAndroidPc && !t.IsMacPc) try { r.Health = c.Request(new Msg("health"), 30000); } catch { }
                return r;
            })));
            if (IsDisposed) return;
            list.BeginUpdate();
            list.Items.Clear();
            rowTile.Clear();
            int ok = 0, problems = 0, offline = 0;
            long leastFree = long.MaxValue;
            string leastName = "";
            // Problems first, then the rest by name.
            foreach (var r in results.OrderBy(x => x.Info == null ? 2 : x.Health != null && x.Health.GetInt("issues", 0) > 0 ? 0 : 1).ThenBy(x => x.Tile.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                ListViewItem item;
                if (r.Info == null)
                {
                    offline++;
                    item = new ListViewItem(new[] { r.Tile.DisplayName, r.Tile.User ?? "", "Offline", "Right-click the PC on the main page → Why is it offline?", "", "", "", "", "", "", "", "" });
                    ThemedList.MarkMuted(item);
                }
                else
                {
                    var h = r.Health;
                    var issues = h != null ? Tsv.Decode(h.Body).Where(x => x.Length >= 2).ToList() : new List<string[]>();
                    if (issues.Count > 0) problems++; else ok++;
                    long free = h != null ? h.GetLong("diskFreeGB", -1) : r.Info.GetLong("diskFreeGB", -1);
                    long total = h != null ? h.GetLong("diskGB", -1) : r.Info.GetLong("diskGB", -1);
                    if (free >= 0 && free < leastFree) { leastFree = free; leastName = r.Tile.DisplayName; }
                    int ram = r.Info.GetInt("ramMB", 0);
                    long up = r.Info.GetLong("uptimeMin", 0);
                    string av = h == null ? (r.Tile.IsAndroidPc || r.Tile.IsMacPc ? "Not checked on this device" : "Needs OfficeSight 1.4") :
                        h.GetInt("avOn", -1) == 1 ? (h.Get("av") ?? "On") + (h.GetInt("avCurrent", -1) == 0 ? " (out of date)" : "") :
                        h.GetInt("avOn", -1) == 0 ? "Off" : "Unknown";
                    item = new ListViewItem(new[]
                    {
                        r.Tile.DisplayName, r.Tile.User ?? "",
                        h == null ? "–" : issues.Count == 0 ? "OK" : issues.Count + " problem" + (issues.Count == 1 ? "" : "s"),
                        string.Join("; ", issues.Select(i => HealthIssue.Title(i[0]))),
                        free >= 0 && total > 0 ? free + " of " + total + " GB" : "",
                        av,
                        h != null && h.GetInt("ram", -1) >= 0 ? h.GetInt("ram", -1) + "% used" : "",
                        (r.Info.Get("os") ?? "") + (string.IsNullOrEmpty(r.Info.Get("osBuild")) ? "" : " (" + r.Info.Get("osBuild") + ")"),
                        r.Info.Get("model") ?? "",
                        ram > 0 ? (ram >= 1024 ? Math.Round(ram / 1024.0) + " GB" : ram + " MB") : "",
                        r.Info.Get("cpu") ?? "",
                        up >= 1440 ? (up / 1440) + " days" : up >= 60 ? (up / 60) + " h" : up + " min"
                    });
                    if (issues.Count > 0) item.ToolTipText = string.Join("\n", issues.Select(i => i[1]));
                }
                rowTile[item] = r.Tile;
                list.Items.Add(item);
            }
            list.EndUpdate();
            kOk.Set(ok.ToString(CultureInfo.InvariantCulture));
            kProblems.Set(problems.ToString(CultureInfo.InvariantCulture));
            kOffline.Set(offline.ToString(CultureInfo.InvariantCulture));
            kDisk.Set(leastFree == long.MaxValue ? "–" : leastFree + " GB · " + leastName);
            status.Text = tiles.Count == 0 ? "No PCs yet." :
                problems == 0 ? "No problems found. PCs also warn you by themselves (Alerts) when the disk fills up, the antivirus is turned off or a restart is needed."
                : problems + " PC" + (problems == 1 ? " needs" : "s need") + " attention. Double-click one for its problems and fix tools.";
            DoLayout();
        }

        void ExportCsv()
        {
            using (var sfd = new SaveFileDialog { Filter = "CSV for Excel (*.csv)|*.csv", FileName = "PC health " + DateTime.Today.ToString("yyyy-MM-dd") + ".csv" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(",", list.Columns.Cast<ColumnHeader>().Select(c => AttendanceForm.Csv(c.Text))));
                foreach (ListViewItem it in list.Items)
                    sb.AppendLine(string.Join(",", it.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => AttendanceForm.Csv(s.Text))));
                File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
                Toast.Show(this, "Saved " + Path.GetFileName(sfd.FileName), Status.Success);
            }
        }
    }

    /// <summary>
    /// Fix tools for one PC, without taking over the screen: its health, running apps, Windows services, installed
    /// apps and a command line. The employee gets a short notice for every change.
    /// </summary>
    sealed class PcToolsForm : ThemedForm
    {
        readonly MainForm main;
        readonly PcTile tile;
        readonly Label titleLabel, status;
        readonly Segmented tabs;
        readonly GlassGroup gActions;
        readonly TextField search;
        readonly Card card;
        readonly ThemedList list;
        readonly TextField command;
        readonly TextBox output;
        readonly GButton runBtn;
        List<string[]> rows = new List<string[]>();
        int tab;
        static readonly Dictionary<string, PcToolsForm> open = new Dictionary<string, PcToolsForm>();

        public static void Open(MainForm main, PcTile tile, int tab = 0)
        {
            if (tile.IsAndroidPc || tile.IsMacPc)
            {
                Ask.Info(main, "Fix tools are for Windows PCs", "On " + (tile.IsAndroidPc ? "phones" : "Macs") + ", use View screen or Control to help.", Status.Neutral);
                return;
            }
            PcToolsForm f;
            if (open.TryGetValue(tile.Host, out f) && !f.IsDisposed) { f.Activate(); f.tabs.SelectedIndex = tab; return; }
            f = new PcToolsForm(main, tile, tab);
            open[tile.Host] = f;
            f.Show();
        }

        PcToolsForm(MainForm main, PcTile tile, int startTab)
        {
            this.main = main;
            this.tile = tile;
            Text = "Fix tools – " + tile.DisplayName;
            Size = UiUtil.S(1000, 680);
            MinimumSize = UiUtil.S(760, 460);
            StartPosition = FormStartPosition.CenterScreen;
            titleLabel = new TextLabel("Fix tools · " + tile.DisplayName + (string.IsNullOrEmpty(tile.User) ? "" : " · " + tile.User), Theme.Title, false);
            status = new TextLabel("", Theme.Label, true);
            tabs = new Segmented("Health", "Running apps", "Services", "Installed apps", "Command");
            tabs.AccessibleName = "Tool";
            gActions = new GlassGroup();
            search = new TextField(false, false) { AccessibleName = "Search", Placeholder = "Search…" };
            search.Box.AccessibleName = "Search the list";
            search.Box.TextChanged += delegate { FillList(); };
            card = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, MultiSelect = false };
            card.Controls.Add(list);
            command = new TextField(false, false) { AccessibleName = "Command", Placeholder = "Type a command, like ipconfig /all, then press Enter" };
            command.Box.AccessibleName = "Command to run on the PC";
            command.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; RunCommand(); } };
            runBtn = new GButton("Run", Ico.Forward, ButtonKind.Tinted);
            runBtn.Click += delegate { RunCommand(); };
            output = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9.5f), BackColor = Color.FromArgb(24, 24, 27), ForeColor = Color.FromArgb(228, 228, 231),
                AccessibleName = "Command output"
            };
            foreach (Control c in new Control[] { titleLabel, status, tabs, gActions, search, card, command, runBtn, output }) Controls.Add(c);
            tabs.SelectedChanged += delegate { ShowTab(tabs.SelectedIndex); };
            gActions.SizeChanged += delegate { DoLayout(); };
            tabs.SelectedIndex = startTab;
            ShowTab(startTab);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            open.Remove(tile.Host);
            base.OnFormClosed(e);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }

        void DoLayout()
        {
            if (output == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, cw = ClientSize.Width;
            titleLabel.Location = new Point(Sp.X24, edge);
            titleLabel.MaximumSize = new Size(cw - Sp.X48, 0);
            status.Location = new Point(Sp.X24, titleLabel.Bottom);
            status.MaximumSize = new Size(cw - Sp.X48, 0);
            int y = status.Bottom + Sp.X12;
            tabs.Location = new Point(edge - m, y - m);
            gActions.Location = new Point(cw - edge - (gActions.Width - 2 * m) - m, y - m);
            y += tabs.Height - 2 * m + Sp.X12;
            bool isCommand = tab == 4;
            search.Visible = tab >= 1 && tab <= 3;
            card.Visible = !isCommand;
            command.Visible = runBtn.Visible = output.Visible = isCommand;
            if (search.Visible)
            {
                search.Bounds = new Rectangle(edge, y, Math.Min(UiUtil.S(360), cw - 2 * edge), Shape.ControlHeight);
                y += Shape.ControlHeight + Sp.X12;
            }
            if (isCommand)
            {
                runBtn.Location = new Point(cw - edge - runBtn.Width, y);
                command.Bounds = new Rectangle(edge, y, runBtn.Left - Sp.X8 - edge, Shape.ControlHeight);
                y += Shape.ControlHeight + Sp.X12;
                output.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
            }
            else card.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
        }

        void ShowTab(int i)
        {
            tab = i;
            gActions.Clear();
            gActions.AddIcon(Ico.Refresh, "Refresh", delegate { LoadTab(); });
            switch (i)
            {
                case 1:
                    gActions.AddButton("End task", Ico.Close, delegate { EndTask(); }, "Close the selected app (unsaved work in it is lost)");
                    break;
                case 2:
                    gActions.AddButton("Start", null, delegate { Service("start"); });
                    gActions.AddButton("Stop", null, delegate { Service("stop"); });
                    gActions.AddButton("Restart", null, delegate { Service("restart"); }, "Often fixes printing (Print Spooler) or audio problems");
                    break;
                case 3:
                    gActions.AddButton("Export for Excel", Ico.Export, delegate { Export(); });
                    break;
            }
            list.Columns.Clear();
            list.Items.Clear();
            string[] cols;
            switch (i)
            {
                case 0: cols = new[] { "Check", "Result", "What to do" }; break;
                case 1: cols = new[] { "App", "Window", "CPU %", "Memory", "Id" }; break;
                case 2: cols = new[] { "Service", "Status", "Starts", "Name" }; break;
                case 3: cols = new[] { "App", "Version", "Publisher", "Installed", "Size" }; break;
                default: cols = new string[0]; break;
            }
            foreach (var c in cols)
                list.Columns.Add(c, UiUtil.S(c == "What to do" ? 560 : c == "Window" ? 420 : c == "Service" || c == "App" ? 260 : c == "Result" ? 320 : c == "Publisher" || c == "Name" ? 200 : c == "Check" ? 100 : 90),
                    c == "CPU %" || c == "Memory" || c == "Size" || c == "Id" ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            list.AccessibleName = tabs.Text;
            status.Text = new[]
            {
                "What the PC found about itself. It also warns you by itself (Alerts) about a full disk, antivirus off or a needed restart.",
                "Apps running now, busiest first. End a stuck app without disturbing the employee's other work.",
                "Windows services. Restarting “Print Spooler” fixes most stuck printers.",
                "Everything installed on this PC. Export it for your records or licence checks.",
                "Runs one command on the PC as the system, hidden from the employee (they get a short notice). For example: ipconfig /all · sfc /scannow · winget upgrade --all"
            }[i];
            if (search.Visible) search.Text = "";
            DoLayout();
            if (i < 4) LoadTab();
            else command.Box.Focus();
        }

        AgentClient Client()
        {
            var c = tile.Client;
            if (c == null) { status.Text = tile.DisplayName + " is offline. Turn it on, then press Refresh."; }
            return c;
        }

        async void LoadTab()
        {
            var c = Client();
            if (c == null) return;
            int forTab = tab;
            string op = new[] { "health", "procs", "services", "apps" }[forTab];
            list.Items.Clear();
            Skeleton(true);
            try
            {
                var r = await Task.Run(() => c.Request(new Msg(op), 60000));
                if (IsDisposed || tab != forTab) return;
                rows = forTab == 0 ? HealthRows(r) : Tsv.Decode(r.Body);
                if (forTab == 1) rows = rows.OrderByDescending(x => Num(x, 2)).ThenByDescending(x => Num(x, 3)).ToList();
                FillList();
            }
            catch (RemoteException ex)
            {
                if (IsDisposed || tab != forTab) return;
                status.Text = ex.Message.StartsWith("Unknown command") ? tile.DisplayName + " needs OfficeSight 1.4 for fix tools. Run the new setup file on it." : ex.Message;
            }
            catch (Exception ex) { if (!IsDisposed) status.Text = "Couldn't load: " + ex.Message; }
            finally { if (!IsDisposed) Skeleton(false); }
        }

        void Skeleton(bool on) { Cursor = on ? Cursors.AppStarting : Cursors.Default; }

        static double Num(string[] r, int i)
        {
            double v;
            return r.Length > i && double.TryParse(r[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        static List<string[]> HealthRows(Msg h)
        {
            var r = new List<string[]>();
            var issues = Tsv.Decode(h.Body).Where(x => x.Length >= 2).ToDictionary(x => x[0], x => x[1]);
            Func<string, string> fix = k => { string t; return issues.TryGetValue(k, out t) ? t : ""; };
            long free = h.GetLong("diskFreeGB", -1), total = h.GetLong("diskGB", -1);
            r.Add(new[] { "Disk", free >= 0 ? free + " GB free of " + total + " GB" + (issues.ContainsKey(HealthIssue.Disk) ? " – almost full" : " – OK") : "Unknown", fix(HealthIssue.Disk) });
            int avOn = h.GetInt("avOn", -1), avCur = h.GetInt("avCurrent", -1);
            r.Add(new[] { "Antivirus", (h.Get("av") ?? "") + (avOn == 1 ? (avCur == 0 ? " – on, out of date" : " – on") : avOn == 0 ? " – OFF" : "Unknown (Windows Server or no Security Center)"), fix(HealthIssue.Antivirus) });
            int fw = h.GetInt("fw", -1);
            r.Add(new[] { "Firewall", fw == 1 ? "On" : fw == 0 ? "OFF" : "Unknown", fix(HealthIssue.Firewall) });
            long up = h.GetLong("uptimeMin", 0);
            r.Add(new[] { "Restart", (h.GetBool("reboot") ? "Updates waiting for a restart" : "Not needed") + " · on for " + (up >= 1440 ? (up / 1440) + " days" : (up / 60) + " h"), fix(HealthIssue.Restart) });
            int ram = h.GetInt("ram", -1);
            long ramMb = h.GetLong("ramMB", 0);
            r.Add(new[] { "Memory", ram >= 0 ? ram + "% used of " + (ramMb >= 1024 ? Math.Round(ramMb / 1024.0) + " GB" : ramMb + " MB") : "Unknown", fix(HealthIssue.Memory) });
            return r;
        }

        void FillList()
        {
            if (tab >= 4) return;
            string q = search.Visible ? search.Text.Trim().ToLowerInvariant() : "";
            list.BeginUpdate();
            list.Items.Clear();
            int shown = 0;
            foreach (var r in rows)
            {
                if (q.Length > 0 && !r.Any(x => x.ToLowerInvariant().Contains(q))) continue;
                string[] cells;
                switch (tab)
                {
                    case 1: cells = new[] { ActivityName(r, 1), Get(r, 5), Get(r, 2), Get(r, 3) + " MB", Get(r, 0) }; break;
                    case 2: cells = new[] { Get(r, 1), Get(r, 2), Get(r, 3), Get(r, 0) }; break;
                    case 3: cells = new[] { Get(r, 0), Get(r, 1), Get(r, 2), Get(r, 3), Get(r, 4).Length > 0 ? Get(r, 4) + " MB" : "" }; break;
                    default: cells = r; break;
                }
                var it = new ListViewItem(cells) { Tag = r };
                if (tab == 0 && cells.Length > 2 && cells[2].Length == 0) ThemedList.MarkMuted(it);
                list.Items.Add(it);
                shown++;
            }
            list.EndUpdate();
            if (tab == 3) status.Text = rows.Count + " apps installed" + (q.Length > 0 ? ", " + shown + " match" : "") + ".";
        }

        static string Get(string[] r, int i) { return r.Length > i ? r[i] : ""; }
        static string ActivityName(string[] r, int i) { return Get(r, i); }

        string[] Selected()
        {
            return list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as string[] : null;
        }

        async void EndTask()
        {
            var r = Selected();
            var c = Client();
            if (r == null) { Toast.Show(this, "Pick an app first", Status.Neutral); return; }
            if (c == null) return;
            if (!Ask.Confirm(this, "End " + r[1] + "?", "It closes at once on " + tile.DisplayName + ". Anything unsaved in it is lost. The employee gets a short notice.", "End task", true)) return;
            try
            {
                await Task.Run(() => c.Request(new Msg("kill").Set("pid", r[0]), 20000));
                main.Settings.Log.Write("Ended " + r[1] + " on " + tile.DisplayName);
                Toast.Show(this, "Ended " + r[1], Status.Success);
                LoadTab();
            }
            catch (Exception ex) { Ask.Problem(this, "Couldn't end it", ex.Message); }
        }

        async void Service(string action)
        {
            var r = Selected();
            var c = Client();
            if (r == null) { Toast.Show(this, "Pick a service first", Status.Neutral); return; }
            if (c == null) return;
            if (action != "start" && !Ask.Confirm(this, (action == "stop" ? "Stop " : "Restart ") + r[1] + "?", "Stopping the wrong service can stop printing, sound or the network until the PC restarts.", action == "stop" ? "Stop" : "Restart", action == "stop")) return;
            status.Text = (action == "start" ? "Starting " : action == "stop" ? "Stopping " : "Restarting ") + r[1] + "…";
            try
            {
                await Task.Run(() => c.Request(new Msg("svc").Set("name", r[0]).Set("a", action), 70000));
                main.Settings.Log.Write("Service " + action + ": " + r[1] + " on " + tile.DisplayName);
                Toast.Show(this, "Done: " + action + " " + r[1], Status.Success);
                LoadTab();
            }
            catch (Exception ex) { status.Text = ""; Ask.Problem(this, "Couldn't " + action + " " + r[1], ex.Message); }
        }

        void Export()
        {
            using (var sfd = new SaveFileDialog { Filter = "CSV for Excel (*.csv)|*.csv", FileName = "Installed apps " + tile.DisplayName + ".csv" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(",", list.Columns.Cast<ColumnHeader>().Select(c => AttendanceForm.Csv(c.Text))));
                foreach (ListViewItem it in list.Items)
                    sb.AppendLine(string.Join(",", it.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => AttendanceForm.Csv(s.Text))));
                File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
                Toast.Show(this, "Saved " + Path.GetFileName(sfd.FileName), Status.Success);
            }
        }

        bool running;

        async void RunCommand()
        {
            string cmd = command.Text.Trim();
            var c = Client();
            if (cmd.Length == 0) { command.Box.Focus(); return; }
            if (c == null || running) return;
            running = true;
            runBtn.Enabled = false;
            output.AppendText((output.TextLength > 0 ? "\r\n" : "") + "> " + cmd + "\r\n");
            try
            {
                var r = await Task.Run(() => c.Request(new Msg("run").Set("cmd", cmd).Set("t", 60), 90000));
                string text = Encoding.UTF8.GetString(r.Body).Replace("\r\n", "\n").Replace("\n", "\r\n");
                output.AppendText(text + (r.GetBool("timedOut") ? "(stopped after 60 seconds)\r\n" : "(finished, code " + r.GetInt("exit", 0) + ")\r\n"));
                main.Settings.Log.Write("Ran a command on " + tile.DisplayName + ": " + cmd);
            }
            catch (Exception ex)
            {
                output.AppendText((ex.Message.StartsWith("Unknown command") ? "This PC needs OfficeSight 1.4 to run commands." : "Error: " + ex.Message) + "\r\n");
            }
            finally
            {
                running = false;
                if (!IsDisposed) { runBtn.Enabled = true; command.Box.SelectAll(); command.Box.Focus(); }
            }
        }
    }

    /// <summary>Works out in plain words why a PC is offline, from what this PC can see on the network.</summary>
    static class WhyOffline
    {
        [DllImport("iphlpapi.dll")] static extern int SendARP(uint destIp, uint srcIp, byte[] mac, ref uint len);

        public static async void Show(MainForm main, PcTile tile)
        {
            main.SetStatus("Checking why " + tile.DisplayName + " is offline…", Status.Neutral);
            string heading, text;
            Status st;
            bool canWake = tile.Known != null && WakeOnLan.IsValid(tile.Known.Mac);
            var res = await Task.Run(() => Diagnose(main, tile));
            heading = res[0];
            text = res[1];
            st = res[2] == "ok" ? Status.Success : res[2] == "warn" ? Status.Caution : Status.Neutral;
            main.SetStatus("", Status.Neutral);
            using (var d = new DialogForm(Const.Product, 500))
            {
                d.AddHeading(heading, st == Status.Success ? Ico.Check : st == Status.Caution ? Ico.Warning : Ico.Info, st);
                d.AddText(text);
                var k = tile.Known;
                if (k != null && k.LastSeen > DateTime.MinValue) d.AddText("Last seen " + k.LastSeen.ToString("d MMM yyyy, HH:mm") + ".", true, Theme.Small);
                if (canWake && res[3] == "off") d.AddAction("Wake it up", ButtonKind.Tinted, DialogResult.OK, delegate { tile.WakeUp(); });
                d.AddAction("Setup guide", ButtonKind.Tonal, DialogResult.None, delegate { try { System.Diagnostics.Process.Start(Const.Website + "/setup#troubleshooting"); } catch { } });
                d.AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel);
                d.ShowDialog(main);
            }
        }

        /// <summary>[heading, text, tone ok/warn/info, kind off/on/other]</summary>
        static string[] Diagnose(MainForm main, PcTile tile)
        {
            if (tile.IsOnline) return new[] { tile.DisplayName + " is online now", "It connected again. Nothing to do.", "ok", "on" };
            if (tile.StateText == "Wrong password")
                return new[] { "Different office password", tile.DisplayName + " answers, but it uses a different office password. On that PC, run the OfficeSight setup again and type the same password as this app.", "warn", "on" };
            var k = tile.Known;
            if (tile.IsCallback)
                return new[] { tile.DisplayName + " is off or has no network", "This PC is on another Wi-Fi and calls this app by itself. It hasn't called: it is switched off or asleep, its network is down, or this PC's address changed (then open Settings → Computers on other Wi-Fi and set it up again on that PC).", "info", "off" };
            IPAddress ip;
            if (!IPAddress.TryParse(tile.Host, out ip) && !(k != null && IPAddress.TryParse(k.Ip, out ip)))
            {
                try { ip = Dns.GetHostAddresses(tile.Host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork); } catch { ip = null; }
                if (ip == null) return new[] { "Can't find " + tile.DisplayName, "Its name doesn't lead to an address on this network. Check that it is on, then use Add PC with its IP address.", "info", "off" };
            }
            var mine = LocalNet.Subnets();
            uint ipNum = ToUInt(ip);
            bool sameNet = mine.Any(s => (ipNum & ~(s.Size - 1)) == s.Network);
            // 1. Is OfficeSight answering? (refused = PC on, OfficeSight not running)
            string tcp = TryConnect(ip, k != null && k.Port > 0 ? k.Port : Const.TcpPort);
            if (tcp == "open")
                return new[] { "OfficeSight on " + tile.DisplayName + " is answering", "The PC is on and reachable. The connection usually comes back within a few seconds. If it keeps going offline, the Wi-Fi signal there may be weak.", "ok", "on" };
            if (tcp == "refused")
                return new[] { tile.DisplayName + " is on, but OfficeSight isn't running", "Restart the PC. If it stays offline, run the OfficeSight setup file on it again (Repair).", "warn", "on" };
            // 2. Is the PC there at all? ARP answers even when the firewall blocks everything else (same network only).
            bool there = sameNet && Arp(ip);
            if (!there) try { using (var p = new Ping()) there = p.Send(ip, 1500).Status == IPStatus.Success; } catch { }
            if (there)
                return new[] { tile.DisplayName + " is on, but something blocks OfficeSight", "The PC answers on the network, but not OfficeSight. Usually the network is set to Public, or another antivirus or firewall blocks it. On that PC: Settings → Network → set the Wi-Fi to Private, or allow OfficeSight in the antivirus.", "warn", "on" };
            if (!sameNet)
                return new[] { tile.DisplayName + " is on a different network", "Its address (" + ip + ") isn't on any network this PC is connected to" + (mine.Count > 0 ? " (" + string.Join(", ", mine.Select(s => s.Address.ToString())) + ")" : "") + ". Connect this PC to that network too, or set the PC up with Settings → Computers on other Wi-Fi.", "info", "other" };
            return new[] { tile.DisplayName + " is switched off or not on the network", "It doesn't answer at all: it is off, asleep, its Wi-Fi is off or its cable is out. It may also have a new address: press Search on the main page.", "info", "off" };
        }

        static uint ToUInt(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }

        static string TryConnect(IPAddress ip, int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var t = c.ConnectAsync(ip, port);
                    if (!t.Wait(2500)) return "timeout";
                    return c.Connected ? "open" : "timeout";
                }
            }
            catch (AggregateException ex)
            {
                var se = ex.InnerException as SocketException;
                return se != null && se.SocketErrorCode == SocketError.ConnectionRefused ? "refused" : "timeout";
            }
            catch { return "timeout"; }
        }

        static bool Arp(IPAddress ip)
        {
            try
            {
                var mac = new byte[6];
                uint len = 6;
                return SendARP(BitConverter.ToUInt32(ip.GetAddressBytes(), 0), 0, mac, ref len) == 0 && len > 0;
            }
            catch { return false; }
        }
    }
}
