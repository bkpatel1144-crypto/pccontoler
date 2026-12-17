using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    sealed class MainForm : ThemedForm
    {
        public readonly AdminSettings Settings;
        public readonly AttendanceBook Attendance;
        readonly WashPanel grid;
        readonly Card emptyState;
        readonly Label titleLabel, countLabel;
        readonly GlassGroup gAdd, gTools, gMore;
        readonly NotifyIcon tray;
        readonly Dictionary<string, PcTile> tiles = new Dictionary<string, PcTile>(StringComparer.OrdinalIgnoreCase);
        readonly DiscoveryClient discovery;
        public readonly int DiscoveryPort;
        readonly HashSet<string> addedTargets = new HashSet<string>();
        readonly CallbackServer callbacks;
        readonly Card sideCard, devicesCard;
        readonly ComputerTree tree;
        readonly GButton scanBtn, alertsBtn;
        readonly Label scanLabel;
        readonly ThemedList devicesList;
        readonly System.Windows.Forms.Timer treeTimer, scanTimer;
        List<NetDevice> devices;
        bool scanning;
        string filter = "all";
        public readonly List<AlertItem> Alerts = new List<AlertItem>();
        public event Action AlertsChanged;
        string lastReceivedFolder;
        bool exiting;
        bool startHidden;
        bool toldAboutTray;
        int headerBottom;
        /// <summary>True while the window is on screen; tiles only pull pictures then.</summary>
        public volatile bool Watching;
        public static readonly string ShowEventName = "Local\\OfficeSightAdminShow";

        public MainForm(AdminSettings settings, int udpPort, IEnumerable<System.Net.IPEndPoint> extraDiscovery, bool startHidden)
        {
            Settings = settings;
            Attendance = new AttendanceBook(settings.Dir);
            AwayAccess.Dir = settings.Dir;
            this.startHidden = startHidden;
            Text = Const.Product;
            Size = UiUtil.S(1180, 800);
            MinimumSize = UiUtil.S(720, 520);
            StartPosition = FormStartPosition.CenterScreen;

            titleLabel = new TextLabel("Office computers", Theme.Display, false);
            countLabel = new TextLabel("Searching the office network…", Theme.Label, true);
            Controls.Add(titleLabel);
            Controls.Add(countLabel);

            gAdd = new GlassGroup();
            gAdd.AddButton("Add PC", Ico.Add, delegate { AddByIp(); }, "Add a PC by its IP address");
            gAdd.AddButton("Search", Ico.Refresh, delegate { SearchNow(); }, "Look for PCs on the office network again");

            gTools = new GlassGroup();
            var allMenu = GlassMenuRenderer.Menu();
            allMenu.Items.Add("Send a message to everyone…", null, delegate { MessageAll(); });
            allMenu.Items.Add("Send files to everyone…", null, delegate { SendFilesAll(); });
            allMenu.Items.Add(new ToolStripSeparator());
            allMenu.Items.Add("Lock all screens…", null, delegate { LockAll(true); });
            allMenu.Items.Add("Unlock all screens", null, delegate { LockAll(false); });
            allMenu.Items.Add(new ToolStripSeparator());
            allMenu.Items.Add("Wake up all computers that are off", null, delegate { WakeAll(); });
            GButton allBtn = null;
            allBtn = gTools.AddButton("Everyone", Ico.People, delegate { allMenu.Show(allBtn, new Point(0, allBtn.Height + Sp.X4)); },
                "Message, send files to, lock or unlock every online PC");
            gTools.AddButton("Reports", Ico.Chart, delegate { new ReportsForm(this).Show(); }, "Who worked when, and on what");
            gTools.AddButton("Attendance", Ico.Calendar, delegate { AttendanceForm.Open(this); }, "Monthly attendance, late marks and salary");
            gTools.AddButton("Health", Ico.Check, delegate { HealthForm.Open(this); }, "Disk, antivirus, updates and hardware of every PC");
            gTools.AddButton("Rules", Ico.Shield, delegate { EditRules(); }, "Block apps, websites and USB drives");

            gMore = new GlassGroup();
            alertsBtn = gMore.AddIcon(Ico.Bell, "Alerts", delegate { ShowAlerts(); });
            gMore.AddIcon(Ico.Download, "Received files", delegate { OpenFolder(AdminSettings.ReceivedDir); });
            gMore.AddIcon(Ico.Log, "Activity log", delegate { OpenFile(Settings.Log.FilePath); });
            var settingsMenu = GlassMenuRenderer.Menu();
            settingsMenu.ShowCheckMargin = true;
            var startItem = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
            try { startItem.Checked = AdminSettings.StartWithWindows; } catch { }
            startItem.CheckedChanged += delegate
            {
                try
                {
                    AdminSettings.StartWithWindows = startItem.Checked;
                    SetStatus(startItem.Checked ? "Starts with Windows" : "No longer starts with Windows");
                }
                catch (Exception ex) { Ask.Problem(this, "Couldn't change this setting", ex.Message); }
            };
            settingsMenu.Items.Add(startItem);
            settingsMenu.Items.Add("Change office password…", null, delegate { ChangePassword(); });
            settingsMenu.Items.Add("Computers on other Wi-Fi…", null, delegate { ShowOtherWifiHelp(); });
            settingsMenu.Items.Add("Use from outside the office…", null, delegate { AwayAccess.Show(this); });
            settingsMenu.Items.Add("Setup guide", null, delegate { OpenGuide(); });
            settingsMenu.Items.Add(new ToolStripSeparator());
            settingsMenu.Items.Add("Exit (stops files and messages arriving)", null, delegate { ExitApp(); });
            GButton setBtn = null;
            setBtn = gMore.AddIcon(Ico.Settings, "Settings", delegate { settingsMenu.Show(setBtn, new Point(setBtn.Width - settingsMenu.Width, setBtn.Height + Sp.X4)); });
            foreach (var g in new[] { gAdd, gTools, gMore }) Controls.Add(g);

            grid = new WashPanel { AutoScroll = true, Padding = new Padding(Sp.X16, 0, Sp.X16, Sp.X16) };
            grid.Scroll += delegate { UpdateOnScreen(); };
            grid.MouseWheel += delegate { UpdateOnScreen(); };
            grid.Layout += delegate { UpdateOnScreen(); };
            Controls.Add(grid);

            emptyState = BuildEmptyState();
            Controls.Add(emptyState);
            emptyState.BringToFront();

            // Computer tree on the left.
            sideCard = new Card { Padding = new Padding(Sp.X8), Radius = Shape.Card };
            tree = new ComputerTree();
            tree.SelectionChanged += r => OnTreeSelect(r, false);
            tree.Activated += r => OnTreeSelect(r, true);
            tree.MenuRequested += (r, p) =>
            {
                var t = r.Tag as PcTile;
                if (t != null) t.ShowMenu(tree, p);
                var d = r.Tag as NetDevice;
                if (d != null) new DeviceForm(this, d).Show(this);
                if (r.Key.StartsWith("net:")) RenameNetwork(r.Key.Substring(4));
            };
            scanBtn = new GButton("Scan network", Ico.Wifi, ButtonKind.Tonal) { Tooltip = "Find every computer and device on this network, with or without OfficeSight" };
            scanBtn.Click += delegate { StartScan(true); };
            scanLabel = new Label { Font = Theme.Label, Tag = "muted", AutoSize = false, UseMnemonic = false, Text = "Not scanned yet", TextAlign = ContentAlignment.MiddleLeft };
            sideCard.Controls.Add(tree);
            sideCard.Controls.Add(scanBtn);
            sideCard.Controls.Add(scanLabel);
            Controls.Add(sideCard);

            // Devices without OfficeSight, shown in place of the cards when that part of the tree is picked.
            devicesCard = new Card { Padding = new Padding(Sp.X8), Visible = false };
            devicesList = new ThemedList();
            foreach (var h in new[] { "Name", "Probably", "IP address", "Network address" }) devicesList.Columns.Add(h);
            devicesList.Columns[0].Width = UiUtil.S(200);
            devicesList.Columns[1].Width = UiUtil.S(250);
            devicesList.Columns[2].Width = UiUtil.S(130);
            devicesList.Columns[3].Width = UiUtil.S(170);
            devicesList.DoubleClick += delegate
            {
                if (devicesList.SelectedItems.Count == 1) new DeviceForm(this, (NetDevice)devicesList.SelectedItems[0].Tag).Show(this);
            };
            devicesList.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && devicesList.SelectedItems.Count == 1) new DeviceForm(this, (NetDevice)devicesList.SelectedItems[0].Tag).Show(this);
            };
            devicesCard.Controls.Add(devicesList);
            Controls.Add(devicesCard);
            treeTimer = new System.Windows.Forms.Timer { Interval = 700 };
            treeTimer.Tick += delegate { treeTimer.Stop(); RebuildTree(); };

            tray = new NotifyIcon { Icon = UiUtil.AppIcon, Text = Const.Product + " (admin)", Visible = true };
            var trayMenu = GlassMenuRenderer.Menu();
            trayMenu.Items.Add("Open " + Const.Product, null, delegate { ShowFromTray(); });
            trayMenu.Items.Add("Exit", null, delegate { ExitApp(); });
            tray.ContextMenuStrip = trayMenu;
            tray.BalloonTipClicked += delegate
            {
                if (lastReceivedFolder != null) OpenFolder(lastReceivedFolder);
                else ShowFromTray();
            };
            tray.DoubleClick += delegate { ShowFromTray(); };

            callbacks = new CallbackServer(this);
            callbacks.Start();
            discovery = new DiscoveryClient(udpPort);
            DiscoveryPort = udpPort;
            if (extraDiscovery != null) foreach (var ep in extraDiscovery) discovery.AddTarget(ep);
            AddDiscoveryTargets(AwayAccess.Targets(udpPort));
            discovery.Found += (ip, machine, user, port) =>
            {
                // Updated agents leave the user name out of discovery replies; keep the one the computer told us.
                try { BeginInvoke((Action)(() => AddOrUpdate(ip, port, machine, string.IsNullOrEmpty(user) ? null : user))); } catch { }
            };
            foreach (var k in settings.Known) AddOrUpdate(k.Host, k.Port, string.IsNullOrEmpty(k.Machine) ? null : k.Machine, null);
            foreach (var h in settings.ManualHosts)
            {
                string host; int port;
                if (ParseHost(h, out host, out port)) AddOrUpdate(host, port, null, null);
            }
            RebuildTree();

            // First network scan shortly after start, then every 15 minutes while the window is open.
            scanTimer = new System.Windows.Forms.Timer { Interval = 8000 };
            scanTimer.Tick += delegate
            {
                scanTimer.Interval = 15 * 60 * 1000;
                if (Watching || devices == null) StartScan(false);
            };
            scanTimer.Start();

            // A second copy of the app asks this one to show itself.
            var showThread = new Thread(() =>
            {
                try
                {
                    using (var ev = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                        while (true)
                        {
                            ev.WaitOne();
                            try { BeginInvoke((Action)ShowFromTray); } catch { }
                        }
                }
                catch { }
            }) { IsBackground = true };
            showThread.Start();
            Settings.Log.Write("Admin app started");
            LayoutHeader();
        }

        Card BuildEmptyState()
        {
            var card = new Card { Size = UiUtil.S(520, 300), Radius = Shape.Dialog, Padding = new Padding(Sp.X24) };
            int x = Sp.X24, w = card.Width - 2 * Sp.X24, y = Sp.X24;
            var badge = new Badge(Ico.Pc, Status.Info) { Location = new Point(x, y), Size = UiUtil.S(48, 48) };
            card.Controls.Add(badge);
            var head = new Label { Text = "Looking for office PCs…", Font = Theme.Title, AutoSize = false, Bounds = new Rectangle(x + UiUtil.S(60), y, w - UiUtil.S(60), UiUtil.S(48)), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            card.Controls.Add(head);
            y += UiUtil.S(48) + Sp.X16;
            string text = "PCs show up here by themselves once OfficeSight is installed on them and they are on this Wi-Fi or network.\n\n" +
                          "Not there after a minute? Add it by its IP address. You find it on that PC in Settings › Network › Properties.";
            int th = TextRenderer.MeasureText(text, Theme.Body, new Size(w, 0), TextFormatFlags.WordBreak).Height;
            card.Controls.Add(new Label { Text = text, AutoSize = false, Bounds = new Rectangle(x, y, w, th + UiUtil.S(4)), Tag = "muted", UseMnemonic = false });
            y += th + Sp.X24;
            var add = new GButton("Add PC by IP", Ico.Add, ButtonKind.Tinted) { Location = new Point(x, y) };
            add.Click += delegate { AddByIp(); };
            var guide = new GButton("Setup guide", Ico.Help, ButtonKind.Tonal) { Location = new Point(add.Right + Sp.X8, y) };
            guide.Click += delegate { OpenGuide(); };
            card.Controls.Add(add);
            card.Controls.Add(guide);
            card.Height = y + Shape.ControlHeight + Sp.X24;
            return card;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutHeader();
            UpdateWatching();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateWatching();
        }

        void UpdateWatching()
        {
            Watching = Visible && WindowState != FormWindowState.Minimized;
            if (Watching) foreach (var t in tiles.Values) t.Wake();
        }

        void UpdateOnScreen()
        {
            if (grid == null) return;
            var view = grid.ClientRectangle;
            foreach (var t in tiles.Values) t.SetOnScreen(t.Visible && view.IntersectsWith(t.Bounds));
        }

        /// <summary>Title block on the left, up to three glass groups on the right; groups wrap below on narrow windows.</summary>
        void LayoutHeader()
        {
            if (gMore == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, gap = Sp.X12;
            int cw = ClientSize.Width;
            int groupsW = gAdd.Width + gTools.Width + gMore.Width - 6 * m + 2 * gap;
            int titleW = Math.Max(titleLabel.Width, countLabel.Width);
            int glassH = gAdd.Height - 2 * m;
            bool oneRow = Sp.X24 + titleW + Sp.X24 + groupsW + edge <= cw;

            int titleTop = edge + (glassH - titleLabel.Height - countLabel.Height) / 2;
            titleLabel.Location = new Point(Sp.X24 - UiUtil.S(2), Math.Max(Sp.X8, titleTop));
            countLabel.Location = new Point(Sp.X24, titleLabel.Bottom);

            int gy, gx;
            if (oneRow) { gy = edge; gx = cw - edge - groupsW; }
            else { gy = countLabel.Bottom + Sp.X12; gx = edge; }
            foreach (var g in new[] { gAdd, gTools, gMore })
            {
                g.Location = new Point(gx - m, gy - m);
                gx += g.Width - 2 * m + gap;
            }
            headerBottom = Math.Max(gy + glassH, countLabel.Bottom) + Sp.X16;

            // The tree needs room: on narrow windows it hides and the cards use the full width.
            bool side = cw >= UiUtil.S(900);
            int left = 0;
            if (sideCard != null)
            {
                sideCard.Visible = side;
                if (side)
                {
                    int sw = UiUtil.S(264), sh = Math.Max(UiUtil.S(200), ClientSize.Height - headerBottom - Sp.X16);
                    sideCard.Bounds = new Rectangle(Sp.X16, headerBottom, sw, sh);
                    int inW = sw - 2 * Sp.X8;
                    scanBtn.Width = inW;
                    scanBtn.Location = new Point(Sp.X8, sh - Sp.X8 - scanBtn.Height);
                    scanLabel.Bounds = new Rectangle(Sp.X12, scanBtn.Top - UiUtil.S(26), inW - Sp.X8, UiUtil.S(22));
                    tree.Bounds = new Rectangle(Sp.X4, Sp.X8, sw - Sp.X8, scanLabel.Top - Sp.X12);
                    left = sideCard.Right;
                }
            }
            grid.Bounds = new Rectangle(left, headerBottom - Sp.X8, cw - left, Math.Max(0, ClientSize.Height - headerBottom + Sp.X8));
            grid.Padding = new Padding(side ? Sp.X8 : Sp.X16, Sp.X8, Sp.X16, Sp.X16);
            if (devicesCard != null)
            {
                devicesCard.Bounds = new Rectangle(left + (side ? Sp.X16 : Sp.X16), headerBottom, cw - left - (side ? Sp.X32 : Sp.X32), Math.Max(UiUtil.S(120), ClientSize.Height - headerBottom - Sp.X16));
                devicesList.Bounds = new Rectangle(Sp.X8, Sp.X8, devicesCard.Width - Sp.X16, devicesCard.Height - Sp.X16);
            }
            emptyState.Location = new Point(left + (cw - left - emptyState.Width) / 2, headerBottom + Math.Max(0, (ClientSize.Height - headerBottom - emptyState.Height) / 3));
        }

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        void ExitApp()
        {
            exiting = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                // Keep running in the tray so files and messages from employees still arrive.
                e.Cancel = true;
                Hide();
                if (!toldAboutTray)
                {
                    toldAboutTray = true;
                    tray.ShowBalloonTip(6000, Const.Product, "Still running here, so employee files and messages keep arriving. Right-click this icon to exit.", ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        public IEnumerable<PcTile> Tiles { get { return tiles.Values; } }

        // ---------- used only by the screenshot self-check (--snapshot) ----------

        internal void PreviewSeed()
        {
            var t = tiles.Values.FirstOrDefault();
            if (t != null) Settings.Remember(t.Host, t.Port, k => k.Group = "Lab");
            Settings.Remember("192.168.1.57", Const.TcpPort, k =>
            {
                k.Machine = "PARTNER-MACBOOK"; k.Platform = "macos"; k.Mac = "a4:83:e7:12:34:56"; k.Group = "Partners"; k.LastSeen = DateTime.Now.AddHours(-3);
            });
            AddOrUpdate("192.168.1.57", Const.TcpPort, "PARTNER-MACBOOK", null);
            GroupsChanged();
        }
        internal bool Scanning { get { return scanning; } }
        internal void PreviewScan() { StartScan(true); }
        internal void PreviewSelect(string key) { RebuildTree(); tree.Select(key); }
        internal List<NetDevice> PreviewDevices { get { return devices == null ? new List<NetDevice>() : OtherDevices(); } }
        public List<PcTile> OnlineTiles { get { return tiles.Values.Where(t => t.IsOnline).ToList(); } }

        /// <summary>Short confirmation as a toast (replaces the old status bar).</summary>
        public void SetStatus(string text) { SetStatus(text, null); }

        public void SetStatus(string text, Status? status)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => SetStatus(text, status))); } catch { } return; }
            Toast.Show(this, text, status);
        }

        void UpdateCount()
        {
            int online = tiles.Values.Count(t => t.IsOnline);
            countLabel.Text = tiles.Count == 0 ? "Searching the office network…"
                : online == tiles.Count ? (online == 1 ? "1 computer, online" : "All " + online + " computers online")
                : online + " of " + tiles.Count + " computers online";
            emptyState.Visible = tiles.Count == 0 && !devicesCard.Visible;
            LayoutHeader();
            treeTimer.Stop();
            treeTimer.Start();
        }

        // ---------- computer tree ----------

        static string Plural(int n, string one) { return n + " " + one + (n == 1 ? "" : "s"); }

        void RebuildTree()
        {
            var rows = new List<TreeRow>();
            var list = tiles.Values.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            Func<PcTile, TreeRow> pcRow = t => new TreeRow
            {
                Key = "pc:" + t.Host, Level = 2, Text = t.DisplayName, Dot = t.TreeStatus, Tag = t
            };
            rows.Add(new TreeRow { Key = "all", Level = 0, Text = "All computers", Count = list.Count(t => t.IsOnline) + "/" + list.Count, Expandable = true });
            foreach (var type in new[] { new[] { "windows", "Windows PCs", Ico.Pc }, new[] { "macos", "Macs", Ico.Laptop }, new[] { "android", "Android phones", Ico.Phone } })
            {
                var of = list.Where(t => t.Platform == type[0]).ToList();
                if (of.Count == 0 && type[0] != "windows" && list.Count > 0) continue;
                rows.Add(new TreeRow { Key = "type:" + type[0], Level = 1, Text = type[1], Glyph = type[2], Count = of.Count(t => t.IsOnline) + "/" + of.Count, Expandable = of.Count > 0 });
                foreach (var t in of) rows.Add(pcRow(t));
            }
            var groups = list.Select(t => t.Group).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g).ToList();
            if (groups.Count > 0)
            {
                rows.Add(new TreeRow { Key = "groups", Level = 0, Text = "Groups", Expandable = true });
                foreach (var g in groups)
                {
                    var of = list.Where(t => string.Equals(t.Group, g, StringComparison.OrdinalIgnoreCase)).ToList();
                    rows.Add(new TreeRow { Key = "group:" + g, Level = 1, Text = g, Glyph = Ico.Tag, Count = of.Count(t => t.IsOnline) + "/" + of.Count, Expandable = true });
                    foreach (var t in of) { var r = pcRow(t); r.Key = "gpc:" + t.Host; rows.Add(r); }
                }
                var none = list.Where(t => t.Group.Length == 0).ToList();
                if (none.Count > 0)
                {
                    rows.Add(new TreeRow { Key = "group:", Level = 1, Text = "Not in a group", Glyph = Ico.Tag, Muted = true, Count = none.Count.ToString(), Expandable = true });
                    foreach (var t in none) { var r = pcRow(t); r.Key = "gpc:" + t.Host; rows.Add(r); }
                }
            }
            // Networks: shown once computers are on more than one Wi-Fi (or one connects from another network).
            var nets = list.Select(t => t.NetKey).Where(n => n.Length > 0).Distinct().OrderBy(n => NetworkName(n), StringComparer.OrdinalIgnoreCase).ToList();
            if (nets.Count > 1 || list.Any(t => t.IsCallback))
            {
                rows.Add(new TreeRow { Key = "networks", Level = 0, Text = "Networks", Expandable = true });
                foreach (var n in nets)
                {
                    var of = list.Where(t => t.NetKey == n).ToList();
                    rows.Add(new TreeRow
                    {
                        Key = "net:" + n, Level = 1, Text = NetworkName(n), Glyph = Ico.Wifi,
                        Count = of.Count(t => t.IsOnline) + "/" + of.Count, Expandable = true
                    });
                    foreach (var t in of) { var r = pcRow(t); r.Key = "npc:" + t.Host; rows.Add(r); }
                }
            }
            var others = OtherDevices();
            rows.Add(new TreeRow
            {
                Key = "other", Level = 0, Text = "Without OfficeSight", Expandable = others.Count > 0,
                Count = devices == null ? (scanning ? "…" : "") : others.Count.ToString()
            });
            foreach (var d in others)
                rows.Add(new TreeRow { Key = "dev:" + d.Ip, Level = 1, Text = d.Name.Length > 0 ? ShortName(d.Name) : d.Ip, Glyph = DeviceGlyph(d), Muted = true, Tag = d, Count = d.Name.Length > 0 ? d.Ip : "" });
            tree.SetRows(rows);
        }

        static string ShortName(string n)
        {
            if (n.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 6);
            return n;
        }

        public static string DeviceGlyph(NetDevice d)
        {
            if (d.Kind.Contains("Mac")) return Ico.Laptop;
            if (d.Kind.Contains("Windows")) return Ico.Pc;
            if (d.Kind.Contains("iPhone") || d.Kind.Contains("phone") || d.Kind.Contains("Phone")) return Ico.Phone;
            if (d.Kind.Contains("Printer")) return Ico.Printer;
            return Ico.Wifi;
        }

        /// <summary>Scanned devices that aren't one of our computers (and aren't this admin PC).</summary>
        List<NetDevice> OtherDevices()
        {
            if (devices == null) return new List<NetDevice>();
            var hosts = new HashSet<string>(tiles.Values.Where(t => t.IsOnline || t.Known != null).Select(t => t.Host), StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(tiles.Values.Select(t => t.DisplayName), StringComparer.OrdinalIgnoreCase);
            return devices.Where(d => !d.Self && !hosts.Contains(d.Ip) && !names.Contains(ShortName(d.Name)) &&
                                      !tiles.Values.Any(t => t.Known != null && t.Known.Mac.Length > 0 && string.Equals(t.Known.Mac, d.Mac, StringComparison.OrdinalIgnoreCase)))
                          .ToList();
        }

        void OnTreeSelect(TreeRow r, bool activate)
        {
            var t = r.Tag as PcTile;
            var d = r.Tag as NetDevice;
            if (t != null)
            {
                if (activate) { t.OpenViewerPublic(); return; }
                if (!t.Visible) SetFilter("all");
                grid.ScrollControlIntoView(t);
                t.Flash();
                return;
            }
            if (d != null)
            {
                SetFilter("other");
                foreach (ListViewItem it in devicesList.Items)
                    if (it.Tag == d) { it.Selected = true; it.Focused = true; it.EnsureVisible(); }
                if (activate) new DeviceForm(this, d).Show(this);
                return;
            }
            if (r.Key == "groups" || r.Key == "networks") return;
            SetFilter(r.Key);
            if (r.Key == "other" && devices == null && !scanning) StartScan(true);
        }

        void SetFilter(string f)
        {
            filter = f;
            bool other = f == "other";
            devicesCard.Visible = other;
            grid.Visible = !other;
            if (other) FillDevices();
            grid.SuspendLayout();
            foreach (var t in tiles.Values)
            {
                bool show = f == "all" ? true
                    : f.StartsWith("type:") ? t.Platform == f.Substring(5)
                    : f.StartsWith("group:") ? string.Equals(t.Group, f.Substring(6), StringComparison.OrdinalIgnoreCase)
                    : f.StartsWith("net:") ? t.NetKey == f.Substring(4)
                    : true;
                t.Visible = show;
            }
            grid.ResumeLayout();
            titleLabel.Text = other ? "Other devices" : f.StartsWith("type:macos") ? "Macs" : f.StartsWith("type:windows") ? "Windows PCs"
                : f.StartsWith("group:") ? (f.Length > 6 ? f.Substring(6) : "Not in a group")
                : f.StartsWith("net:") ? NetworkName(f.Substring(4)) : "Office computers";
            emptyState.Visible = tiles.Count == 0 && !other;
            UpdateOnScreen();
            LayoutHeader();
        }

        void FillDevices()
        {
            var others = OtherDevices();
            devicesList.BeginUpdate();
            devicesList.Items.Clear();
            foreach (var d in others)
            {
                var it = new ListViewItem(d.Name.Length > 0 ? ShortName(d.Name) : "(no name)");
                it.SubItems.Add(d.Kind + (d.HasAgent ? " · OfficeSight, not connected" : ""));
                it.SubItems.Add(d.Ip);
                it.SubItems.Add(d.Mac.ToUpperInvariant());
                it.Tag = d;
                if (d.Name.Length == 0) ThemedList.MarkMuted(it);
                devicesList.Items.Add(it);
            }
            devicesList.EndUpdate();
            countLabel.Text = devices == null ? (scanning ? "Scanning the network…" : "Not scanned yet")
                : others.Count == 0 ? "Every computer on this network has OfficeSight"
                : Plural(others.Count, "device") + " without OfficeSight";
        }

        void StartScan(bool userAsked)
        {
            if (scanning) { if (userAsked) SetStatus("Already scanning…"); return; }
            scanning = true;
            scanBtn.Enabled = false;
            scanLabel.Text = "Scanning the network…";
            RebuildTree();
            var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            Task.Run(() => NetworkScanner.Scan((done, total) =>
            {
                try { BeginInvoke((Action)(() => scanLabel.Text = "Scanning… " + (done * 100 / Math.Max(1, total)) + "%")); } catch { }
            }, cts.Token)).ContinueWith(t =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        scanning = false;
                        scanBtn.Enabled = true;
                        if (t.IsFaulted)
                        {
                            scanLabel.Text = "Scan didn't finish";
                            if (userAsked) SetStatus("The network scan didn't finish: " + t.Exception.GetBaseException().Message, Status.Caution);
                        }
                        else
                        {
                            devices = t.Result;
                            scanLabel.Text = Plural(devices.Count, "device") + " found at " + DateTime.Now.ToString("HH:mm");
                            Settings.Log.Write("Network scan: " + devices.Count + " devices, " + OtherDevices().Count + " without OfficeSight");
                            if (userAsked) SetStatus("Found " + Plural(devices.Count, "device") + " on the network", Status.Success);
                            // An agent we didn't know about: try it (it may just have a different password).
                            foreach (var d in devices.Where(x => x.HasAgent && !x.Self && !tiles.ContainsKey(x.Ip)))
                                if (!tiles.Values.Any(x => x.IsOnline && string.Equals(x.DisplayName, ShortName(d.Name), StringComparison.OrdinalIgnoreCase)))
                                    AddOrUpdate(d.Ip, Const.TcpPort, null, null);
                        }
                        RebuildTree();
                        if (devicesCard.Visible) FillDevices();
                    }));
                }
                catch { }
            });
        }

        public void AddHost(string ip)
        {
            Settings.ManualHosts.Add(ip);
            Settings.SaveHosts();
            AddOrUpdate(ip, Const.TcpPort, null, null);
            SetStatus("Added " + ip + ". Connecting…");
        }

        public void GroupsChanged()
        {
            RebuildTree();
            if (filter.StartsWith("group:")) SetFilter(filter);
        }

        // ---------- computers on other Wi-Fi networks ----------

        /// <summary>A computer on another network connected to this app (called on a background thread).</summary>
        public void OnCallback(AgentClient c)
        {
            try { BeginInvoke((Action)(() => AcceptCallback(c))); } catch { c.Close(); }
        }

        void AcceptCallback(AgentClient c)
        {
            string aid = c.AgentId;
            string plat = KnownPc.NormPlatform(c.Hello.Get("platform"));
            // Already connected the usual way (same Wi-Fi): ask it to check back later instead.
            if (tiles.Values.Any(t => !t.IsCallback && t.IsOnline && t.IsAgent(aid, c.Machine, plat)))
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { c.Post(new Msg("bye").Set("retry", 120)); Thread.Sleep(500); } catch { }
                    c.Close();
                });
                return;
            }
            string host = KnownPc.CallbackPrefix + aid;
            AddOrUpdate(host, Const.TcpPort, c.Machine, c.User);
            PcTile tile;
            if (tiles.TryGetValue(host, out tile)) tile.Offer(c); else c.Close();
            RebuildTreeSoon();
        }

        /// <summary>A second connection to a computer, for a viewer or file window.</summary>
        public AgentClient OpenConnection(PcTile t)
        {
            if (!t.IsCallback) return AgentClient.Connect(t.Host, t.Port, Settings.Key);
            var via = t.Client;
            if (via == null) throw new IOException(t.DisplayName + " is offline.");
            return callbacks.Dial(via, 15000);
        }

        /// <summary>This PC's addresses, sent to every computer so it can still reach this app from another Wi-Fi.</summary>
        public string HubList
        {
            get
            {
                if (!callbacks.Listening) return "";
                if (System.Net.IPAddress.IsLoopback(CallbackServer.BindAddress)) return "127.0.0.1:" + CallbackServer.Port;
                var list = NetInfo.Addresses().Where(a => !a.StartsWith("127.")).Take(4).Select(a => a + ":" + CallbackServer.Port);
                return string.Join(",", list);
            }
        }

        /// <summary>Wake-on-LAN: from this PC, and through a computer that is on on the same network (wake-ups don't cross routers).</summary>
        public int SendWake(PcTile t)
        {
            var k = t.Known;
            if (k == null || !WakeOnLan.IsValid(k.Mac)) throw new ArgumentException("This computer's network address isn't known yet. It is learned the first time the computer is online.");
            try { WakeOnLan.Send(k.Mac, t.IsCallback ? null : t.Host); } catch { }
            var helpers = k.Net.Length == 0 ? new List<PcTile>()
                : tiles.Values.Where(x => x != t && x.IsOnline && x.Known != null && x.Known.Net == k.Net).Take(2).ToList();
            string mac = k.Mac, ip = k.Ip;
            foreach (var h in helpers)
            {
                var c = h.Client;
                if (c == null) continue;
                ThreadPool.QueueUserWorkItem(_ => { try { c.Request(new Msg("wol").Set("mac", mac).Set("ip", ip)); } catch { } });
            }
            return helpers.Count;
        }

        public string NetworkName(string net)
        {
            string name;
            if (Settings.NetworkNames.TryGetValue(net, out name) && name.Length > 0) return name;
            var wifi = tiles.Values.Where(t => t.Known != null && t.Known.Net == net && t.Known.Wifi.Length > 0)
                .GroupBy(t => t.Known.Wifi).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            return wifi != null ? wifi + " Wi-Fi" : "Network " + NetInfo.Range(net);
        }

        void RenameNetwork(string net)
        {
            string current;
            Settings.NetworkNames.TryGetValue(net, out current);
            using (var p = new TextPrompt("Name this network", "For example Reception Wi-Fi or Lab Wi-Fi. Its computers use addresses " + NetInfo.Range(net) + ". Leave empty for the automatic name.",
                current ?? "", false, "Save"))
            {
                if (p.ShowDialog(this) != DialogResult.OK) return;
                Settings.SetNetworkName(net, p.Value.Trim());
                RebuildTree();
                if (filter == "net:" + net) SetFilter(filter);
            }
        }

        public void RebuildTreeSoon() { if (InvokeRequired) { try { BeginInvoke((Action)RebuildTreeSoon); } catch { } return; } treeTimer.Stop(); treeTimer.Start(); }

        void ShowOtherWifiHelp()
        {
            var addrs = NetInfo.Addresses().Where(a => !a.StartsWith("127.")).ToList();
            var me = NetInfo.Current();
            string here = addrs.Count == 0 ? "This PC isn't on a network right now."
                : "This PC's address: " + string.Join("  or  ", addrs) + (me.Wifi.Length > 0 ? "   (Wi-Fi: " + me.Wifi + ")" : "");
            // Computers this app already knows can always call in; new ones only while this window is open.
            callbacks.AcceptNewComputers(TimeSpan.FromMinutes(30));
            string status = callbacks.Listening ? "Ready: new computers on other Wi-Fi can connect to this PC for the next 30 minutes (open this again for more time). Computers already added can always connect."
                : "Not ready: " + (callbacks.Problem ?? "starting…");
            Ask.Info(this, "Computers on other Wi-Fi networks",
                here + "\n" + status + "\n\n" +
                "Computers on the same Wi-Fi as this PC appear by themselves. A computer on a different Wi-Fi (another router) can't be reached from here, so it connects to this PC instead:\n\n" +
                "1. Use this admin app on the main Wi-Fi: the one from the router the internet comes into. Computers on the other routers can reach that one.\n" +
                "2. On each computer on another Wi-Fi, open OfficeSight setup › Other Wi-Fi… (on a Mac: OfficeSight Agent › Other Wi-Fi…) and type this PC's address.\n" +
                "3. If Windows asks whether OfficeSight Admin may use the network, choose Allow.\n\n" +
                "Tip: in your router, reserve this PC's address so it never changes. Easiest of all: set the extra routers to \"Access point\" mode. Then every Wi-Fi is one network and nothing needs typing.",
                Status.Info);
        }

        void WakeAll()
        {
            var off = tiles.Values.Where(t => !t.IsOnline && t.Known != null && WakeOnLan.IsValid(t.Known.Mac)).ToList();
            if (off.Count == 0)
            {
                Ask.Info(this, "Nothing to wake up", "Every computer is on, or the ones that are off haven't been online since this version was installed (their network address is learned then).", Status.Neutral);
                return;
            }
            foreach (var t in off) SendWake(t);
            Settings.Log.Write("Sent wake-up to " + off.Count + " computers");
            SetStatus("Sent a wake-up to " + Plural(off.Count, "computer") + ". They start within a minute if Wake-on-LAN is turned on in them.", Status.Success);
        }

        // ---------- alerts ----------

        public void AddAlerts(PcTile tile, IEnumerable<string> lines)
        {
            if (InvokeRequired) { var copy = lines.ToList(); try { BeginInvoke((Action)(() => AddAlerts(tile, copy))); } catch { } return; }
            var added = new List<AlertItem>();
            foreach (var line in lines)
            {
                var p = line.Split('\t');
                var a = new AlertItem { Tile = tile, Time = p[0], Computer = tile.DisplayName, Kind = p.Length > 1 ? p[1] : "", Text = p.Length > 2 ? p[2] : line };
                Alerts.Add(a);
                added.Add(a);
                Settings.Log.Write("Alert from " + tile.DisplayName + ": " + a.Text);
            }
            if (Alerts.Count > 500) Alerts.RemoveRange(0, Alerts.Count - 500);
            if (added.Count == 0) return;
            alertsBtn.Tooltip = "Alerts (" + Alerts.Count + ")";
            alertsBtn.StatusTint = Status.Caution;
            alertsBtn.Invalidate();
            var last = added[added.Count - 1];
            if (Watching && Form.ActiveForm == this) SetStatus(tile.DisplayName + ": " + last.Text, last.Kind == "tamper" ? Status.Urgent : Status.Caution);
            else tray.ShowBalloonTip(6000, "Alert from " + tile.DisplayName, last.Text, ToolTipIcon.Warning);
            var h = AlertsChanged;
            if (h != null) h();
        }

        AlertsForm alertsForm;

        void ShowAlerts()
        {
            alertsBtn.StatusTint = null;
            alertsBtn.Invalidate();
            if (alertsForm != null && !alertsForm.IsDisposed) { alertsForm.Activate(); return; }
            alertsForm = new AlertsForm(this);
            alertsForm.Show(this);
        }

        public void TileStateChanged()
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)UpdateCount); } catch { }
        }

        public void SearchNowPublic() { SearchNow(); }

        /// <summary>Extra addresses to ask each search (office networks reached over a VPN).</summary>
        public void AddDiscoveryTargets(IEnumerable<System.Net.IPEndPoint> eps)
        {
            foreach (var ep in eps)
                if (addedTargets.Add(ep.ToString())) discovery.AddTarget(ep);
        }

        void SearchNow()
        {
            discovery.ScanNow();
            SetStatus("Searching the office network…");
        }

        void AddOrUpdate(string host, int port, string machine, string user)
        {
            PcTile t;
            if (!tiles.TryGetValue(host, out t))
            {
                // The same computer may already be listed under another address (manual entry vs discovery,
                // or the router gave it a new address). Keep the connected one; move an offline one to the new address.
                if (machine != null)
                {
                    var same = tiles.Values.FirstOrDefault(x => string.Equals(x.Machine, machine, StringComparison.OrdinalIgnoreCase) && x.Port == port);
                    if (same != null)
                    {
                        if (same.IsOnline) return;
                        string group = same.Group;
                        tiles.Remove(same.Host);
                        grid.Controls.Remove(same);
                        same.Stop();
                        same.Dispose();
                        Settings.Forget(same.Host);
                        Settings.Remember(host, port, k => { k.Machine = machine; k.Group = group; });
                    }
                }
                t = new PcTile(this, host, port);
                tiles[host] = t;
                grid.Controls.Add(t);
                SortTiles();
                if (filter != "all") SetFilter(filter);
            }
            t.UpdateInfo(machine, user);
            UpdateCount();
            UpdateOnScreen();
        }

        void SortTiles()
        {
            var ordered = tiles.Values.OrderBy(t => t.Machine ?? t.Host, StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < ordered.Count; i++) grid.Controls.SetChildIndex(ordered[i], i);
        }

        public void RemoveTile(PcTile t)
        {
            if (!Ask.Confirm(this, "Remove " + t.DisplayName + " from the list?",
                "OfficeSight stays installed on that PC. It comes back here when it is found on the network again.", "Remove")) return;
            tiles.Remove(t.Host);
            grid.Controls.Remove(t);
            t.Stop();
            t.Dispose();
            Settings.ManualHosts.RemoveAll(h => h.StartsWith(t.Host, StringComparison.OrdinalIgnoreCase));
            Settings.SaveHosts();
            Settings.Forget(t.Host);
            UpdateCount();
        }

        void AddByIp()
        {
            using (var p = new TextPrompt("Add a PC by IP address", "IP address of the employee PC, for example 192.168.1.25", "", false, "Add PC"))
            {
                if (p.ShowDialog(this) != DialogResult.OK) return;
                string host; int port;
                if (!ParseHost(p.Value.Trim(), out host, out port))
                {
                    Ask.Problem(this, "That isn't an IP address",
                        "It looks like four numbers with dots, for example 192.168.1.25. Find it on the employee PC in Settings › Network › Properties.");
                    return;
                }
                Settings.ManualHosts.Add(port == Const.TcpPort ? host : host + ":" + port);
                Settings.SaveHosts();
                AddOrUpdate(host, port, null, null);
                SetStatus("Added " + host + ". Connecting…");
            }
        }

        public static bool ParseHost(string s, out string host, out int port)
        {
            host = s; port = Const.TcpPort;
            if (string.IsNullOrWhiteSpace(s)) return false;
            int i = s.LastIndexOf(':');
            if (i > 0)
            {
                host = s.Substring(0, i);
                if (!int.TryParse(s.Substring(i + 1), out port) || port <= 0 || port > 65535) return false;
            }
            System.Net.IPAddress ip;
            return System.Net.IPAddress.TryParse(host, out ip) || Uri.CheckHostName(host) == UriHostNameType.Dns;
        }

        void ChangePassword()
        {
            using (var d = new PasswordDialog("Change office password",
                "Then, on each employee PC, open OfficeSight setup again and choose “Change password”. It asks for the old password first.", true))
            {
                d.StartPosition = FormStartPosition.CenterParent;
                d.TopMost = false;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Cursor = Cursors.WaitCursor;
                Settings.SetPassword(d.Password);
                Cursor = Cursors.Default;
                Settings.Log.Write("Office password changed");
                foreach (var t in tiles.Values) t.Reconnect();
                SetStatus("Office password changed", Status.Success);
            }
        }

        void EditRules()
        {
            using (var f = new RulesForm(Settings.Policy))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Settings.SavePolicy(f.Result);
                Settings.Log.Write("Office rules changed: " + f.Result.BlockedApps.Count + " apps, " + f.Result.BlockedSites.Count +
                                   " websites blocked, USB " + (f.Result.BlockUsb ? "blocked" : "allowed"));
                foreach (var t in tiles.Values) t.PushRulesSoon();
                int n = OnlineTiles.Count;
                SetStatus("Rules saved and sent to " + n + " online PC" + (n == 1 ? "" : "s") + ". Offline PCs get them when they come online.", Status.Success);
            }
        }

        void OpenGuide()
        {
            string guide = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HOW TO SET UP.txt");
            if (File.Exists(guide)) { try { Process.Start("notepad.exe", "\"" + guide + "\""); } catch { } }
            else Ask.Info(this, "Setting up employee PCs",
                "1. Copy OfficeSightAgent.exe (Windows) or OfficeSight Agent (Mac) to the employee computer.\n2. Double-click it and choose Install.\n3. Type the same office password you use here.\n\nThe PC shows up here within a minute.");
        }

        // ---------- group actions ----------

        bool AnyOnline(List<PcTile> online)
        {
            if (online.Count > 0) return true;
            Ask.Info(this, "No PCs are online right now", "Try again when the employee PCs are switched on.", Status.Neutral);
            return false;
        }

        void MessageAll()
        {
            var online = OnlineTiles;
            if (!AnyOnline(online)) return;
            using (var p = new TextPrompt("Message to everyone", "Pops up on all " + online.Count + " online PCs", "", true, "Send to " + online.Count + " PCs"))
            {
                if (p.ShowDialog(this) != DialogResult.OK || p.Value.Trim().Length == 0) return;
                string text = p.Value.Trim();
                RunOnAll(online, "Message sent", c => c.Request(new Msg("msg").Set("text", text)));
                Settings.Log.Write("Sent a message to all PCs");
            }
        }

        void LockAll(bool on)
        {
            var online = OnlineTiles;
            if (!AnyOnline(online)) return;
            if (on && !Ask.Confirm(this, "Lock all " + online.Count + " online screens?",
                "Employees see a lock screen until you unlock them here. Their work stays open.", "Lock " + online.Count + " PCs", true)) return;
            RunOnAll(online, on ? "Locked" : "Unlocked", c => c.Request(new Msg("lock").Set("on", on)));
            Settings.Log.Write((on ? "Locked" : "Unlocked") + " all PCs");
        }

        void SendFilesAll()
        {
            var online = OnlineTiles;
            if (!AnyOnline(online)) return;
            using (var ofd = new OpenFileDialog { Multiselect = true, Title = "Choose files to send to all " + online.Count + " online PCs" })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                new SendProgressForm(this, online, ofd.FileNames).Show(this);
            }
        }

        void RunOnAll(List<PcTile> targets, string verb, Action<AgentClient> action)
        {
            Task.Run(() =>
            {
                int ok = 0;
                var failed = new List<string>();
                Parallel.ForEach(targets, t =>
                {
                    try
                    {
                        var c = t.Client;
                        if (c == null) throw new Exception("offline");
                        action(c);
                        Interlocked.Increment(ref ok);
                    }
                    catch { lock (failed) failed.Add(t.DisplayName); }
                });
                if (failed.Count == 0) SetStatus(verb + " on " + ok + " PC" + (ok == 1 ? "" : "s"), Status.Success);
                else SetStatus(verb + " on " + ok + " PC(s). Didn't reach: " + string.Join(", ", failed), Status.Caution);
            });
        }

        // ---------- notifications ----------

        public void NotifyReceived(string machine, string localPath)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => NotifyReceived(machine, localPath))); } catch { } return; }
            lastReceivedFolder = Path.GetDirectoryName(localPath);
            if (Watching && Form.ActiveForm == this) SetStatus("Received " + Path.GetFileName(localPath) + " from " + machine, Status.Success);
            else tray.ShowBalloonTip(8000, "File received from " + machine, Path.GetFileName(localPath) + "\nClick to open the folder.", ToolTipIcon.Info);
        }

        public void ShowEmployeeMessage(PcTile tile, string time, string text)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => ShowEmployeeMessage(tile, time, text))); } catch { } return; }
            Settings.Log.Write("Message from " + tile.DisplayName + " (" + tile.User + "): " + text);
            lastReceivedFolder = null;
            AttendanceBook.Request req;
            if (FixRequests.TryAdd(this, tile, text, out req))
            {
                tray.ShowBalloonTip(8000, "Request to fix time from " + (tile.User ?? tile.DisplayName), req.Date + ": " + req.In + " to " + req.Out, ToolTipIcon.Info);
                new FixRequestPopup(this, tile, req).Show();
                return;
            }
            bool help = text.StartsWith("[HELP]");
            if (!Watching) tray.ShowBalloonTip(8000, (help ? "Help request from " : "Message from ") + tile.DisplayName, text.Replace("[HELP] ", ""), ToolTipIcon.Info);
            new EmployeeMessagePopup(this, tile, time, text).Show();
        }

        public static void OpenFolder(string dir)
        {
            try { Directory.CreateDirectory(dir); Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
        }

        static void OpenFile(string path)
        {
            try
            {
                if (!File.Exists(path)) File.WriteAllText(path, "");
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            discovery.Dispose();
            foreach (var t in tiles.Values) t.Stop();
            tray.Visible = false;
            tray.Dispose();
            Settings.Log.Write("Admin app closed");
            base.OnFormClosed(e);
        }
    }

    /// <summary>
    /// The PC's picture with rounded corners. Frames are pre-scaled and pre-rounded on the tile's worker thread,
    /// so painting is a single unscaled copy. Shows a shimmer until the first state is known.
    /// </summary>
    sealed class Thumb : Control, IThemed
    {
        Bitmap image;
        string glyph, message;
        bool loading = true;
        float phase;
        bool shimmering;
        public int Radius;

        public Thumb()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "Screen picture";
        }

        public Color Corner = Color.White;

        public void SetImage(Bitmap bmp)
        {
            var old = image;
            image = bmp;
            loading = false;
            message = null;
            if (old != null) old.Dispose();
            Invalidate();
        }

        public void SetMessage(string glyph, string text)
        {
            loading = false;
            if (this.glyph == glyph && message == text && image == null) return;
            this.glyph = glyph;
            message = text;
            AccessibleDescription = text;
            if (image != null) { image.Dispose(); image = null; }
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (loading && !shimmering && !Theme.ReduceMotion)
            {
                shimmering = true;
                Motion.Run(dt =>
                {
                    phase = (phase + dt / 1.2f) % 1f;
                    if (IsDisposed || !loading) { shimmering = false; if (!IsDisposed) Invalidate(); return false; }
                    Invalidate();
                    return true;
                });
            }
        }

        /// <summary>Scales the frame to this size and rounds the corners in the card colour (runs off the UI thread).</summary>
        public static Bitmap Prepare(Image src, Size size, int radius, Color corner)
        {
            var bmp = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(18, 18, 20));
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float s = Math.Min(size.Width / (float)src.Width, size.Height / (float)src.Height);
                int w = (int)Math.Round(src.Width * s), h = (int)Math.Round(src.Height * s);
                g.DrawImage(src, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = Shape.Round(new RectangleF(0, 0, size.Width, size.Height), radius))
                using (var outside = new GraphicsPath())
                {
                    outside.AddRectangle(new RectangleF(-1, -1, size.Width + 2, size.Height + 2));
                    outside.AddPath(p, false);
                    outside.FillMode = FillMode.Alternate;
                    using (var b = new SolidBrush(corner)) g.FillPath(b, outside);
                }
            }
            return bmp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            using (var b = new SolidBrush(Corner)) g.FillRectangle(b, ClientRectangle);
            if (image != null) { g.DrawImageUnscaled(image, 0, 0); return; }
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (loading) { Skeleton.Paint(g, r, Radius, phase); return; }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Shape.Round(r, Radius))
            using (var b = new SolidBrush(c.SurfaceContainer)) g.FillPath(b, p);
            int gy = Height / 2 - UiUtil.S(26);
            if (glyph != null && Theme.HasIcons)
                TextRenderer.DrawText(g, glyph, Theme.IconFont(18f), new Rectangle(0, gy, Width, UiUtil.S(32)), c.OnSurfaceVariant,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (message != null)
                TextRenderer.DrawText(g, message, Theme.Label, new Rectangle(Sp.X12, gy + UiUtil.S(36), Width - Sp.X24, UiUtil.S(40)), c.OnSurfaceVariant,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null) { image.Dispose(); image = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>One employee PC: live picture, status, what they're doing, and actions. Polls on its own thread.</summary>
    sealed class PcTile : Card
    {
        readonly MainForm main;
        public readonly string Host;
        public readonly int Port;
        public string Machine;
        public string User;
        readonly Thumb pic;
        readonly Label title;
        readonly Label sub;
        readonly Label doing;
        readonly StatusChip chip;
        readonly ContextMenuStrip menu;
        volatile bool stopped;
        volatile AgentClient client;
        volatile bool reconnect;
        volatile bool pushRules;
        volatile bool onScreen = true;
        volatile bool wake;
        bool agentHasStatus = true;
        readonly Size thumbSize;
        public bool IsOnline { get { var c = client; return c != null && !c.IsClosed; } }

        string outboxPath;
        readonly Dictionary<string, string> outboxSeen = new Dictionary<string, string>();
        readonly object outboxLock = new object();

        public PcTile(MainForm main, string host, int port)
        {
            this.main = main;
            Host = host;
            Port = port;
            int pad = Sp.X12;
            Padding = new Padding(pad);
            Margin = new Padding(Sp.X8);
            int w = UiUtil.S(320);
            int inner = w - 2 * pad;
            thumbSize = new Size(inner, inner * 9 / 16);

            pic = new Thumb { Location = new Point(pad, pad), Size = thumbSize, Radius = InnerRadius, Corner = Fill };
            int y = pic.Bottom + Sp.X12;
            chip = new StatusChip();
            chip.Set(Status.Neutral, "Connecting");
            chip.Location = new Point(w - pad - chip.Width, y);
            title = new Label { Font = Theme.BodyStrong, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Text = host, Bounds = new Rectangle(pad, y, inner - chip.Width - Sp.X8, UiUtil.S(24)), TextAlign = ContentAlignment.MiddleLeft };
            y += UiUtil.S(26);
            sub = new Label { Font = Theme.Label, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Text = host, Bounds = new Rectangle(pad, y, inner, UiUtil.S(20)), Tag = "muted" };
            y += UiUtil.S(20);
            doing = new Label { Font = Theme.Label, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Text = " ", Bounds = new Rectangle(pad, y, inner, UiUtil.S(20)), Tag = "muted" };
            y += UiUtil.S(20) + Sp.X12;

            var more = new GButton("", Ico.More, ButtonKind.Tonal) { IconOnly = true, AccessibleName = "More actions" };
            more.Tooltip = "More actions";
            more.AutoWidth();
            var control = new GButton("", Ico.Control, ButtonKind.Tonal) { IconOnly = true, AccessibleName = "Control mouse and keyboard" };
            control.Tooltip = "Control mouse and keyboard";
            control.AutoWidth();
            var view = new GButton("View screen", Ico.View, ButtonKind.Tonal) { Location = new Point(pad, y) };
            more.Location = new Point(w - pad - more.Width, y);
            control.Location = new Point(more.Left - Sp.X8 - control.Width, y);
            view.Width = control.Left - Sp.X8 - pad;
            Size = new Size(w, y + Shape.ControlHeight + pad);

            menu = GlassMenuRenderer.Menu();
            menu.Items.Add("View screen", null, delegate { OpenViewer(false); });
            menu.Items.Add("Control mouse and keyboard", null, delegate { OpenViewer(true); });
            menu.Items.Add("Details", null, delegate { DetailsForm.Open(main, this); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Today's work report", null, delegate { new ReportDetailForm(main, this, DateTime.Today).Show(); });
            menu.Items.Add("Screenshot history", null, delegate { new HistoryForm(main, this).Show(); });
            var attItem = new ToolStripMenuItem("Attendance this month", null, delegate { new EmployeeMonthForm(main, this, new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Show(main); });
            menu.Items.Add(attItem);
            menu.Items.Add(new ToolStripSeparator());
            var fixItem = new ToolStripMenuItem("Fix in the background…", null, delegate { PcToolsForm.Open(main, this); });
            var healthItem = new ToolStripMenuItem("Health check", null, delegate { PcToolsForm.Open(main, this, 0); });
            var whyItem = new ToolStripMenuItem("Why is it offline?", null, delegate { WhyOffline.Show(main, this); });
            menu.Items.Add(whyItem);
            menu.Items.Add(healthItem);
            menu.Items.Add(fixItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Send files…", null, delegate { Transfers.SendFiles(main, this); });
            menu.Items.Add("Browse files", null, delegate { new FileBrowserForm(main, this).Show(); });
            menu.Items.Add("Collect “Send to Admin” files now", null, delegate { ThreadPool.QueueUserWorkItem(_ => CollectOutboxSafe(true)); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Send message…", null, delegate { SendMessage(); });
            menu.Items.Add("Open a website…", null, delegate { OpenWebsite(); });
            menu.Items.Add("Lock screen", null, delegate { SetLock(true); });
            menu.Items.Add("Unlock screen", null, delegate { SetLock(false); });
            menu.Items.Add(new ToolStripSeparator());
            var power = new ToolStripMenuItem("Power");
            power.DropDownItems.Add("Restart (1-minute warning)…", null, delegate { PowerAction("restart", "Restart"); });
            power.DropDownItems.Add("Shut down (1-minute warning)…", null, delegate { PowerAction("shutdown", "Shut down"); });
            power.DropDownItems.Add("Sign out the employee…", null, delegate { PowerAction("logoff", "Sign out the employee on"); });
            power.DropDownItems.Add("Cancel restart or shut down", null, delegate { PowerAction("cancel", null); });
            menu.Items.Add(power);
            wakeItem = new ToolStripMenuItem("Wake up (Wake-on-LAN)", null, delegate { WakeUp(); });
            menu.Items.Add(wakeItem);
            menu.Items.Add("Put in a group…", null, delegate { ChooseGroup(); });
            // Phones can't be restarted, shut down or woken from here (Android doesn't allow it without a factory-reset setup).
            menu.Opening += delegate
            {
                wakeItem.Enabled = !IsOnline; wakeItem.Visible = !IsAndroidPc; power.Visible = !IsAndroidPc;
                bool win = !IsAndroidPc && !IsMacPc;
                whyItem.Visible = !IsOnline;
                fixItem.Visible = healthItem.Visible = win && IsOnline;
            };
            menu.Items.Add("Remove from list…", null, delegate { main.RemoveTile(this); });

            view.Click += delegate { OpenViewer(false); };
            control.Click += delegate { OpenViewer(true); };
            more.Click += delegate { menu.Show(more, new Point(more.Width - menu.Width, more.Height + Sp.X4)); };
            foreach (Control c in new Control[] { this, pic, title, sub, doing, chip })
            {
                c.ContextMenuStrip = menu;
                c.DoubleClick += delegate { OpenViewer(false); };
            }
            AccessibleRole = AccessibleRole.Grouping;

            Controls.Add(pic);
            Controls.Add(chip);
            Controls.Add(title);
            Controls.Add(sub);
            Controls.Add(doing);
            Controls.Add(view);
            Controls.Add(control);
            Controls.Add(more);
            Theme.Apply(this);

            // Polls even while the window is hidden in the tray, so messages and files keep arriving.
            var t = new Thread(Work) { IsBackground = true, Name = "Tile " + Host, Priority = ThreadPriority.BelowNormal };
            t.Start();
        }

        public AgentClient Client { get { var c = client; return c != null && !c.IsClosed ? c : null; } }
        public bool IsCallback { get { return Host.StartsWith(KnownPc.CallbackPrefix, StringComparison.Ordinal); } }
        /// <summary>The network it is on, like 192.168.0.x (empty until it has connected once).</summary>
        public string NetKey { get { var k = Known; return k != null ? k.Net ?? "" : ""; } }
        /// <summary>Address to show: its own address on its network for a computer on another Wi-Fi.</summary>
        public string Address { get { var k = Known; return IsCallback ? (k != null && k.Ip.Length > 0 ? k.Ip : "another network") : Host; } }

        public bool IsAgent(string aid, string machine, string platform)
        {
            var k = Known;
            if (k != null && k.Aid.Length > 0) return k.Aid == aid;
            return string.Equals(Machine, machine, StringComparison.OrdinalIgnoreCase) && Platform == platform;
        }

        // A computer on another Wi-Fi hands its connection over here (see CallbackServer).
        AgentClient offered;
        readonly AutoResetEvent offeredEvent = new AutoResetEvent(false);

        public void Offer(AgentClient c)
        {
            AgentClient old;
            lock (offeredEvent) { old = offered; offered = c; }
            if (old != null) old.Close();
            if (client != null) reconnect = true;   // it reconnected: the old connection is dead
            offeredEvent.Set();
        }

        AgentClient TakeOffered(int waitMs)
        {
            offeredEvent.WaitOne(waitMs);
            lock (offeredEvent)
            {
                var c = offered;
                offered = null;
                return c != null && !c.IsClosed ? c : null;
            }
        }
        public string DisplayName { get { return Machine ?? Host; } }

        // ---------- remembered details: platform, group, network address for Wake-on-LAN ----------

        KnownPc known;
        ToolStripMenuItem wakeItem;
        public KnownPc Known
        {
            get
            {
                if (known == null) known = main.Settings.Known.FirstOrDefault(k => string.Equals(k.Host, Host, StringComparison.OrdinalIgnoreCase));
                return known;
            }
        }
        public string Platform { get { var k = Known; return k != null ? k.Platform : "windows"; } }
        public bool IsMacPc { get { return Platform == "macos"; } }
        public bool IsAndroidPc { get { return Platform == "android"; } }
        public string Group { get { var k = Known; return k != null ? k.Group ?? "" : ""; } }
        Status treeStatus = Status.Neutral;
        public Status TreeStatus { get { return treeStatus; } }

        public void ShowMenu(Control at, Point p) { menu.Show(at, p); }
        public void OpenViewerPublic() { OpenViewer(false); }

        public void WakeUp()
        {
            var k = Known;
            if (IsOnline) { main.SetStatus(DisplayName + " is already on", Status.Neutral); return; }
            if (k == null || !WakeOnLan.IsValid(k.Mac))
            {
                Ask.Info(main, "Can't wake " + DisplayName + " yet", "Its network address is learned the first time it connects to this app. Switch it on by hand once; after that you can wake it from here.", Status.Neutral);
                return;
            }
            try
            {
                int relayed = main.SendWake(this);
                main.Settings.Log.Write("Sent wake-up to " + DisplayName + (relayed > 0 ? " (also through a computer on its network)" : ""));
                main.SetStatus("Wake-up sent to " + DisplayName + ". It starts within a minute if Wake-on-LAN is turned on in it." +
                    (IsCallback && relayed == 0 ? " It is on another Wi-Fi: this works best while another computer on that Wi-Fi is on." : ""), Status.Success);
                Wake();
            }
            catch (Exception ex) { Ask.Problem(main, "Couldn't send the wake-up", ex.Message); }
        }

        void ChooseGroup()
        {
            var existing = main.Settings.Groups.ToList();
            using (var p = new TextPrompt("Group for " + DisplayName,
                "Group name, like Reception or Lab" + (existing.Count > 0 ? ". Existing: " + string.Join(", ", existing) : "") + ". Leave empty for no group.",
                Group, false, "Save"))
            {
                if (p.ShowDialog(main) != DialogResult.OK) return;
                string g = p.Value.Trim().Replace('\t', ' ');
                var match = existing.FirstOrDefault(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase));
                if (match != null) g = match;
                string name = Machine;
                known = main.Settings.Remember(Host, Port, k => { k.Group = g; if (!string.IsNullOrEmpty(name)) k.Machine = name; });
                main.GroupsChanged();
                main.SetStatus(g.Length == 0 ? DisplayName + " is no longer in a group" : DisplayName + " is now in " + g, Status.Success);
            }
        }

        void OpenWebsite()
        {
            var c = RequireOnline();
            if (c == null) return;
            using (var p = new TextPrompt("Open a website on " + DisplayName, "Web address, for example https://example.com. It opens in their browser.", "https://", false, "Open website"))
            {
                if (p.ShowDialog(main) != DialogResult.OK) return;
                string url = p.Value.Trim();
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Host.Length == 0 || u.Host.IndexOf('.') < 0)
                {
                    Ask.Problem(main, "That isn't a web address", "Type it like example.com or https://example.com/page.");
                    return;
                }
                try
                {
                    c.Request(new Msg("open").Set("url", u.AbsoluteUri));
                    main.Settings.Log.Write("Opened " + u.AbsoluteUri + " on " + DisplayName);
                    main.SetStatus("Opened " + u.Host + " on " + DisplayName, Status.Success);
                }
                catch (RemoteException ex)
                {
                    Ask.Problem(main, "Couldn't open it", ex.Message.StartsWith("Unknown command") ? "That computer needs OfficeSight 1.3 or newer. Run the new setup file on it." : ex.Message);
                }
                catch (Exception ex) { Ask.Problem(main, "Couldn't open it", ex.Message); }
            }
        }

        void FetchAlerts()
        {
            var c = client;
            if (c == null) return;
            var r = c.Request(new Msg("alerts"));
            var lines = Encoding.UTF8.GetString(r.Body).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length > 0) main.AddAlerts(this, lines);
        }

        // ---------- highlight when picked in the tree ----------

        float flash;

        public void Flash()
        {
            if (Theme.ReduceMotion)
            {
                flash = 1;
                Invalidate();
                var t = new System.Windows.Forms.Timer { Interval = 900 };
                t.Tick += delegate { t.Dispose(); flash = 0; Invalidate(); };
                t.Start();
                return;
            }
            float elapsed = 0;
            Motion.Run(dt =>
            {
                elapsed += dt;
                flash = elapsed < 0.15f ? elapsed / 0.15f : Math.Max(0, 1 - (elapsed - 0.9f) / 0.4f);
                if (IsDisposed) return false;
                Invalidate();
                return elapsed < 1.3f;
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (flash <= 0.01f) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float w = UiUtil.S(2) * 1.25f;
            var r = new RectangleF(w / 2, w / 2, Width - w - 1, Height - w - 1);
            using (var p = Shape.Round(r, Radius - w / 2))
            using (var pen = new Pen(Palette.Alpha(Theme.C.Primary, flash), w)) e.Graphics.DrawPath(pen, p);
        }
        public void SetOnScreen(bool v) { if (v && !onScreen) wake = true; onScreen = v; }
        public void Wake() { wake = true; }

        public void UpdateInfo(string machine, string user)
        {
            if (machine != null) Machine = machine;
            if (user != null) User = user;
            title.Text = Machine ?? Host;
            AccessibleName = DisplayName;
        }

        void Ui(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch { }
        }

        string lastState;
        /// <summary>What the status chip says, like Online or Wrong password.</summary>
        public string StateText = "";

        void SetState(Status status, string chipText, string subText, string doingText, string thumbGlyph = null, string thumbText = null)
        {
            string key = status + "|" + chipText + "|" + subText + "|" + doingText + "|" + thumbText;
            if (key == lastState) return;
            lastState = key;
            StateText = chipText;
            treeStatus = status;
            Ui(() =>
            {
                chip.Set(status, chipText);
                chip.Left = Width - Padding.Right - chip.Width;
                title.Width = chip.Left - Sp.X8 - title.Left;
                sub.Text = subText;
                if (doingText != null) doing.Text = doingText.Length == 0 ? " " : doingText;
                if (thumbText != null) pic.SetMessage(thumbGlyph, thumbText);
                UpdateInfo(null, null);
                AccessibleDescription = chipText + ". " + subText + ". " + doingText;
            });
            main.TileStateChanged();
        }

        string Who { get { return (string.IsNullOrEmpty(User) ? "" : User + "  ·  ") + Address + (IsMacPc ? "  ·  Mac" : IsAndroidPc ? "  ·  Android phone" : ""); } }

        /// <summary>Keeps its network up to date (laptops move between Wi-Fi networks).</summary>
        void NoteNetwork(Msg f)
        {
            string net = f.Get("net");
            if (net == null) return;
            var k = Known;
            string wifi = f.Get("wifi") ?? "", ip = f.Get("ip") ?? "";
            if (k != null && k.Net == net && k.Wifi == wifi && k.Ip == ip) return;
            known = main.Settings.Remember(Host, Port, x => { x.Net = net; x.Wifi = wifi; x.Ip = ip; });
            main.RebuildTreeSoon();
        }

        public void Reconnect() { reconnect = true; }
        public void PushRulesSoon() { pushRules = true; }
        public void Stop() { stopped = true; var c = client; if (c != null) c.Close(); }

        void Work()
        {
            DateTime nextOutbox = DateTime.MinValue;
            while (!stopped)
            {
                try
                {
                    if (reconnect) { reconnect = false; Drop(); }
                    if (client == null || client.IsClosed)
                    {
                        if (main.Settings.Key == null) { Thread.Sleep(1000); continue; }
                        if (IsCallback)
                        {
                            client = TakeOffered(5000);
                            if (client == null) throw new TimeoutException("Waiting for it to connect");
                        }
                        else client = AgentClient.Connect(Host, Port, main.Settings.Key);
                        Machine = client.Machine;
                        User = client.User;
                        string plat = KnownPc.NormPlatform(client.Hello.Get("platform"));
                        string mac = client.Hello.Get("mac") ?? "";
                        string machineName = Machine;
                        var hello = client.Hello;
                        known = main.Settings.Remember(Host, Port, k =>
                        {
                            k.Machine = machineName;
                            k.Platform = plat;
                            if (WakeOnLan.IsValid(mac)) k.Mac = mac;
                            k.LastSeen = DateTime.Now;
                            if (Callback.IsValidId(hello.Get("aid"))) k.Aid = hello.Get("aid");
                            if (hello.Get("net") != null) { k.Net = hello.Get("net"); k.Wifi = hello.Get("wifi") ?? ""; k.Ip = hello.Get("ip") ?? ""; }
                        });
                        main.RebuildTreeSoon();
                        // So it can still reach this app if it moves to another Wi-Fi (older versions don't know this request).
                        string hubs = main.HubList;
                        if (hubs.Length > 0) try { client.Request(new Msg("hubs").Set("list", hubs)); } catch (RemoteException) { }
                        outboxPath = null;
                        var pol = main.Settings.Policy;
                        if (pol.Version > 0 && client.Hello.GetLong("pv", 0) != pol.Version) pushRules = true;
                        SetState(Status.Success, "Online", Who, "");
                    }
                    if (pushRules)
                    {
                        pushRules = false;
                        var pol = main.Settings.Policy;
                        if (pol.Version > 0) client.Request(pol.ToMsg("setpolicy"));
                    }

                    // Pictures only while someone can see this card; otherwise a picture-free status check.
                    bool showing = main.Watching && onScreen;
                    Msg f;
                    if (showing || !agentHasStatus)
                    {
                        f = client.Request(new Msg("frame").Set("w", thumbSize.Width).Set("q", 60), 15000);
                        if (showing && f.Body.Length > 0)
                        {
                            Bitmap bmp;
                            using (var ms = new MemoryStream(f.Body))
                            using (var tmp = Image.FromStream(ms))
                                bmp = Thumb.Prepare(tmp, thumbSize, pic.Radius, pic.Corner);
                            Ui(() => pic.SetImage(bmp));
                        }
                    }
                    else
                    {
                        try { f = client.Request(new Msg("status"), 15000); }
                        catch (RemoteException) { agentHasStatus = false; continue; }
                    }
                    ShowActivity(f);
                    NoteNetwork(f);

                    if (f.GetInt("inbox", 0) > 0) FetchMessages();
                    if (f.GetInt("alerts", 0) > 0) FetchAlerts();

                    if (DateTime.Now >= nextOutbox)
                    {
                        nextOutbox = DateTime.Now.AddSeconds(15);
                        CollectOutboxSafe(false);
                    }
                    Sleep(showing ? 2000 : 5000);
                }
                catch (AuthException)
                {
                    Drop();
                    SetState(Status.Urgent, "Wrong password", Host, "This PC uses a different office password", Ico.Lock,
                        "Set the same office password on this PC");
                    Sleep(15000);
                }
                catch (Exception)
                {
                    if (stopped) break;
                    Drop();
                    var seen = Known != null ? Known.LastSeen : DateTime.MinValue;
                    SetState(Status.Neutral, "Offline", Who, seen > DateTime.MinValue ? "Last seen " + (seen.Date == DateTime.Today ? seen.ToString("HH:mm") : seen.ToString("d MMM, HH:mm")) : "Not seen yet", Ico.Pc,
                        IsCallback ? "Off, or it can't reach this PC from its Wi-Fi" : "Switched off or not on the network");
                    Sleep(5000);
                }
            }
        }

        void ShowActivity(Msg f)
        {
            string user = f.Get("user");
            if (user != null) User = user;
            if (!f.GetBool("signedIn"))
            {
                SetState(Status.Neutral, "Signed out", Who, IsMacPc ? "At the Mac login window" : "At the Windows sign-in screen");
                return;
            }
            int idle = f.GetInt("idle", 0);
            string app = f.Get("app") ?? "";
            string what = app.Length == 0 ? "Desktop" : app;
            string t = f.Get("title") ?? "";
            if (t.Length > 0 && !string.Equals(t, app, StringComparison.OrdinalIgnoreCase)) what += " – " + t;
            if (idle >= 300)
                SetState(Status.Caution, "Away " + DayReport.FormatMinutes(idle / 60), Who, "Last used " + what);
            else
                SetState(Status.Success, "Working", Who, what);
        }

        void FetchMessages()
        {
            var c = client;
            if (c == null) return;
            var r = c.Request(new Msg("inbox"));
            foreach (var line in Encoding.UTF8.GetString(r.Body).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int i = line.IndexOf('\t');
                main.ShowEmployeeMessage(this, i > 0 ? line.Substring(0, i) : "", i > 0 ? line.Substring(i + 1) : line);
            }
        }

        void Sleep(int ms)
        {
            wake = false;
            for (int i = 0; i < ms / 100 && !stopped && !reconnect && !pushRules && !wake; i++) Thread.Sleep(100);
        }

        void Drop()
        {
            var c = client;
            client = null;
            if (c != null) c.Close();
        }

        /// <summary>
        /// Pulls files the employee put in Desktop\Send to Admin. A file is only taken once its size and
        /// time are unchanged between two checks, so files still being copied in are left alone.
        /// </summary>
        void CollectOutboxSafe(bool now)
        {
            if (!Monitor.TryEnter(outboxLock)) return;
            try
            {
                var c = client;
                if (c == null || c.IsClosed) { if (now) main.SetStatus(DisplayName + " is offline right now", Status.Neutral); return; }
                if (outboxPath == null)
                {
                    var p = c.Request(new Msg("paths"));
                    outboxPath = p.Get("outbox");
                    if (string.IsNullOrEmpty(outboxPath)) { outboxPath = null; return; }
                }
                var entries = c.List(outboxPath, true);
                var current = new Dictionary<string, string>();
                int got = 0;
                foreach (var e in entries)
                {
                    if (e.IsDir || e.Name.EndsWith(".ocpart", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("~$") ||
                        e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string sig = e.Size + "|" + e.Modified.Ticks;
                    current[e.Name] = sig;
                    string prev;
                    bool stable = outboxSeen.TryGetValue(e.Name, out prev) && prev == sig;
                    if (!stable && !now) continue;

                    string dir = Path.Combine(AdminSettings.ReceivedDir, Transfers.SafeName(DisplayName));
                    Directory.CreateDirectory(dir);
                    string local = Transfers.UniqueLocalPath(LocalFiles.SafeChildPath(dir, e.Name));   // never trust the name as a path
                    c.Download(RemotePath.Join(outboxPath, e.Name), local, true, null);
                    c.Request(new Msg("outdone").Set("name", e.Name));
                    current.Remove(e.Name);
                    got++;
                    main.Settings.Log.Write("Received " + e.Name + " from " + DisplayName + " → " + local);
                    main.NotifyReceived(DisplayName, local);
                }
                outboxSeen.Clear();
                foreach (var kv in current) outboxSeen[kv.Key] = kv.Value;
                if (now && got == 0) main.SetStatus("Nothing waiting in “Send to Admin” on " + DisplayName, Status.Neutral);
            }
            catch (Exception ex)
            {
                if (now) main.SetStatus("Couldn't collect files from " + DisplayName + ": " + ex.Message, Status.Urgent);
            }
            finally { Monitor.Exit(outboxLock); }
        }

        void OpenViewer(bool control)
        {
            new ViewerForm(main, this, control).Show();
        }

        AgentClient RequireOnline()
        {
            var c = Client;
            if (c == null) Ask.Info(main, DisplayName + " is offline right now", "Try again when the PC is switched on and connected.", Status.Neutral);
            return c;
        }

        public void SendMessage(string initial = "")
        {
            var c = RequireOnline();
            if (c == null) return;
            using (var p = new TextPrompt("Message to " + DisplayName, "Pops up on " + (User ?? "the employee") + "'s screen", initial, true, "Send message"))
            {
                if (p.ShowDialog(main) != DialogResult.OK || p.Value.Trim().Length == 0) return;
                try
                {
                    c.Request(new Msg("msg").Set("text", p.Value.Trim()));
                    main.Settings.Log.Write("Sent a message to " + DisplayName);
                    main.SetStatus("Message sent to " + DisplayName, Status.Success);
                }
                catch (Exception ex) { Ask.Problem(main, "The message didn't go through", ex.Message + "\n\nCheck that the PC is still online and try again."); }
            }
        }

        public void SetLock(bool on)
        {
            var c = RequireOnline();
            if (c == null) return;
            try
            {
                c.Request(new Msg("lock").Set("on", on));
                main.Settings.Log.Write((on ? "Locked " : "Unlocked ") + DisplayName);
                main.SetStatus((on ? "Locked " : "Unlocked ") + DisplayName, Status.Success);
            }
            catch (Exception ex) { Ask.Problem(main, "Couldn't " + (on ? "lock" : "unlock") + " the screen", ex.Message); }
        }

        void PowerAction(string action, string verb)
        {
            var c = RequireOnline();
            if (c == null) return;
            if (verb != null && !Ask.Confirm(main, verb + " " + DisplayName + "?",
                    action == "logoff" ? "Anything unsaved on that PC will be lost." : "The employee gets a 1-minute warning to save their work. You can cancel it from Power › Cancel.",
                    verb.Split(' ')[0] == "Sign" ? "Sign out" : verb, true)) return;
            try
            {
                c.Request(new Msg("power").Set("a", action));
                main.Settings.Log.Write("Power: " + action + " " + DisplayName);
                main.SetStatus(action == "cancel" ? "Cancelled on " + DisplayName : verb + " sent to " + DisplayName, Status.Success);
            }
            catch (Exception ex) { Ask.Problem(main, "That didn't work", ex.Message); }
        }
    }

    /// <summary>A message or help request from an employee: who, when, what, and the next steps.</summary>
    sealed class EmployeeMessagePopup : DialogForm
    {
        public EmployeeMessagePopup(MainForm main, PcTile tile, string time, string text) : base("Message", 460)
        {
            bool help = text.StartsWith("[HELP]");
            if (help) text = text.Substring(6).Trim();
            Text = (help ? "Help request" : "Message") + " from " + tile.DisplayName;
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading((help ? "Help request from " : "Message from ") + (tile.User ?? tile.DisplayName), help ? Ico.Help : Ico.Message, help ? Status.Caution : Status.Info);
            AddText(tile.DisplayName + (time.Length > 0 ? "  ·  " + time : ""), true, Theme.Label);
            var body = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X12) };
            int th = TextRenderer.MeasureText(text, Theme.Body, new Size(ContentWidth - Sp.X24, 0), TextFormatFlags.WordBreak).Height;
            body.Size = new Size(ContentWidth, Math.Min(UiUtil.S(220), th + Sp.X24));
            var lbl = new Label { Text = text, AutoSize = false, Bounds = new Rectangle(Sp.X12, Sp.X12, ContentWidth - Sp.X24, body.Height - Sp.X24), UseMnemonic = false };
            body.Controls.Add(lbl);
            AddControl(body, Sp.X16);
            AddAction("Reply", ButtonKind.Tinted, DialogResult.None, delegate { Close(); tile.SendMessage(); });
            AddAction("View screen", ButtonKind.Tonal, DialogResult.None, delegate { new ViewerForm(main, tile, false).Show(); Close(); });
            AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
        }
    }
}
