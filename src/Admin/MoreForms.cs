using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>Label/value rows in a section card (used by PC details and device details).</summary>
    static class Facts
    {
        public static Card Build(int width, IList<KeyValuePair<string, string>> rows)
        {
            var card = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X16), Width = width };
            int labelW = UiUtil.S(140), x = Sp.X16, y = Sp.X12, valueW = width - 2 * Sp.X16 - labelW - Sp.X12;
            foreach (var kv in rows)
            {
                string v = string.IsNullOrEmpty(kv.Value) ? "Not known" : kv.Value;
                int h = Math.Max(UiUtil.S(22), TextRenderer.MeasureText(v, Theme.Body, new Size(valueW, 0), TextFormatFlags.WordBreak).Height);
                card.Controls.Add(new Label { Text = kv.Key, Font = Theme.Label, Tag = "muted", AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(x, y + UiUtil.S(2), labelW, UiUtil.S(20)) });
                card.Controls.Add(new Label { Text = v, AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(x + labelW + Sp.X12, y, valueW, h + UiUtil.S(2)), Tag = string.IsNullOrEmpty(kv.Value) ? "muted" : null });
                y += h + Sp.X8;
            }
            card.Height = y + Sp.X4;
            return card;
        }

        public static string Text(IList<KeyValuePair<string, string>> rows)
        {
            return string.Join(Environment.NewLine, rows.Select(kv => kv.Key + ": " + kv.Value));
        }
    }

    /// <summary>System, hardware and network details of one computer, asked for when the window opens.</summary>
    sealed class DetailsForm : DialogForm
    {
        public static async void Open(MainForm main, PcTile tile)
        {
            var c = tile.Client;
            if (c == null)
            {
                var k = tile.Known;
                var rows = new List<KeyValuePair<string, string>>
                {
                    Row("Computer", tile.DisplayName),
                    Row("System", k != null && k.IsMac ? "macOS" : k != null && k.IsAndroid ? "Android" : "Windows"),
                    Row("Last address", tile.Address),
                    Row("Network", k != null && k.Net.Length > 0 ? main.NetworkName(k.Net) + "  ·  " + NetInfo.Range(k.Net) : ""),
                    Row("Network address", k != null ? k.Mac.ToUpperInvariant() : ""),
                    Row("Last seen", k != null && k.LastSeen > DateTime.MinValue ? k.LastSeen.ToString("d MMM yyyy, HH:mm") : "")
                };
                new DetailsForm(main, tile, rows, true).Show(main);
                return;
            }
            Msg info;
            try { info = await Task.Run(() => c.Request(new Msg("info"), 15000)); }
            catch (RemoteException)
            {
                Ask.Info(main, tile.DisplayName + " needs an update", "PC details need OfficeSight 1.3 or newer on that computer. Run the new setup file on it.", Status.Caution);
                return;
            }
            catch (Exception ex) { Ask.Problem(main, "Couldn't get the details", ex.Message); return; }

            int ram = info.GetInt("ramMB", 0);
            long up = info.GetLong("uptimeMin", 0);
            int bat = info.GetInt("battery", -1);
            var list = new List<KeyValuePair<string, string>>
            {
                Row("Computer", info.Get("machine")),
                Row("Signed in", info.Get("user")),
                Row("System", (info.Get("os") ?? "") + (string.IsNullOrEmpty(info.Get("osBuild")) ? "" : " (build " + info.Get("osBuild") + ")")),
                Row("Model", info.Get("model")),
                Row("Processor", (info.Get("cpu") ?? "") + (info.GetInt("cores", 0) > 0 ? ", " + info.GetInt("cores", 0) + " cores" : "")),
                Row("Memory", ram > 0 ? (ram >= 1024 ? Math.Round(ram / 1024.0) + " GB" : ram + " MB") : ""),
                Row("Disk", info.GetLong("diskGB", 0) > 0 ? info.GetLong("diskFreeGB", 0) + " GB free of " + info.GetLong("diskGB", 0) + " GB" : ""),
                Row("IP address", (info.Get("ips") ?? "").Replace(",", ", ")),
                Row("Network", tile.NetKey.Length > 0 ? main.NetworkName(tile.NetKey) + "  ·  " + NetInfo.Range(tile.NetKey) + (tile.IsCallback ? "  (connects to this PC)" : "") : ""),
                Row("Network address", (info.Get("macs") ?? "").Replace(",", ", ").ToUpperInvariant()),
                Row("On for", up >= 1440 ? (up / 1440) + " days " + (up % 1440 / 60) + " h" : up >= 60 ? (up / 60) + " h " + (up % 60) + " min" : up + " min"),
                Row("Battery", bat >= 0 ? bat + "%" : "No battery"),
                Row("OfficeSight", info.Get("v")),
                Row("Monitoring notice", string.IsNullOrEmpty(info.Get("ack")) ? (info.Get("v") ?? "").CompareTo("1.4") >= 0 ? "Not read yet" : "" : "Read by the employee on " + info.Get("ack"))
            };
            new DetailsForm(main, tile, list, false).Show(main);
        }

        static KeyValuePair<string, string> Row(string k, string v) { return new KeyValuePair<string, string>(k, v ?? ""); }

        DetailsForm(MainForm main, PcTile tile, List<KeyValuePair<string, string>> rows, bool offline) : base("Details – " + tile.DisplayName, 520)
        {
            AddHeading(tile.DisplayName, tile.Known != null && tile.Known.IsMac ? Ico.Laptop : tile.Known != null && tile.Known.IsAndroid ? Ico.Phone : Ico.Pc, offline ? Status.Neutral : Status.Info);
            if (offline) AddText("Offline right now. These are the details from the last time it was connected.", true, Theme.Label);
            AddControl(Facts.Build(ContentWidth, rows), Sp.X16);
            AddAction("Copy", ButtonKind.Tonal, DialogResult.None, delegate
            {
                try { Clipboard.SetText(Facts.Text(rows)); Toast.Show(this, "Copied", Status.Success); } catch { }
            });
            if (offline && tile.Known != null && WakeOnLan.IsValid(tile.Known.Mac))
                AddAction("Wake up", ButtonKind.Tinted, DialogResult.None, delegate { tile.WakeUp(); Close(); });
            var close = AddAction("Close", offline ? ButtonKind.Tonal : ButtonKind.Tinted, DialogResult.Cancel, delegate { Close(); });
            if (!offline) AcceptButton = close;
        }
    }

    /// <summary>A device on the network without OfficeSight: what it probably is, and what you can do.</summary>
    sealed class DeviceForm : DialogForm
    {
        public DeviceForm(MainForm main, NetDevice d) : base("Device on the network", 500)
        {
            string glyph = d.Kind.Contains("Mac") ? Ico.Laptop : d.Kind.Contains("Windows") ? Ico.Pc : d.Kind.Contains("phone") || d.Kind.Contains("iPhone") || d.Kind.Contains("Phone") ? Ico.Phone : d.Kind.Contains("Printer") ? Ico.Printer : Ico.Wifi;
            AddHeading(d.Name.Length > 0 ? d.Name : d.Ip, glyph, d.HasAgent ? Status.Caution : Status.Neutral);
            var rows = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Probably", d.Kind),
                new KeyValuePair<string, string>("IP address", d.Ip),
                new KeyValuePair<string, string>("Network address", d.Mac.ToUpperInvariant() + (d.PrivateMac ? " (private address, usually a phone)" : "")),
                new KeyValuePair<string, string>("Name", d.Name),
                new KeyValuePair<string, string>("Answers on", d.Ports.Count == 0 ? "Nothing checked" : string.Join(", ", d.Ports.Select(PortName)))
            };
            AddControl(Facts.Build(ContentWidth, rows), Sp.X16);
            bool computer = d.Kind.Contains("Windows") || d.Kind.Contains("Mac");
            if (d.HasAgent)
            {
                AddText("OfficeSight is running on it, but it isn't in your list. It probably uses a different office password, or the network blocks the search. Add it by its address to see which.");
                AddAction("Add to my list", ButtonKind.Tinted, DialogResult.OK, delegate { main.AddHost(d.Ip); Close(); });
            }
            else if (computer)
            {
                AddText("OfficeSight isn't on this computer. Download the employee app from " + Const.Website + " on it, run it and type your office password.");
                AddAction("Copy download link", ButtonKind.Tinted, DialogResult.None, delegate
                {
                    try { Clipboard.SetText(Const.Website + "/download"); Toast.Show(this, "Link copied", Status.Success); } catch { }
                });
            }
            else AddText("This isn't a computer OfficeSight can run on. It's listed so you know everything that is connected to your network.", true, Theme.Label);
            AddAction("Copy address", ButtonKind.Tonal, DialogResult.None, delegate
            {
                try { Clipboard.SetText(d.Ip); Toast.Show(this, "Copied " + d.Ip, Status.Success); } catch { }
            });
            AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
        }

        static string PortName(int p)
        {
            switch (p)
            {
                case 445: return "Windows file sharing";
                case 3389: return "Remote Desktop";
                case 548: return "Mac file sharing";
                case 22: return "Remote login (SSH)";
                case 62078: return "Apple device sync";
                case 80: return "Web page";
                case 443: return "Secure web page";
                default: return p == Const.TcpPort ? "OfficeSight" : p.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>Alerts from the employee computers since the app started: blocked apps, and Macs where OfficeSight was stopped.</summary>
    sealed class AlertsForm : ThemedForm
    {
        readonly ThemedList list = new ThemedList();
        readonly Card card = new Card { Padding = new Padding(Sp.X8) };
        readonly Label title = new TextLabel("Alerts", Theme.Display, false);
        readonly Label status = new TextLabel("", Theme.Label, true);
        readonly MainForm main;

        public AlertsForm(MainForm main)
        {
            this.main = main;
            Text = "Alerts – " + Const.Product;
            Size = UiUtil.S(820, 560);
            MinimumSize = UiUtil.S(560, 380);
            StartPosition = FormStartPosition.CenterParent;
            foreach (var h in new[] { "Time", "Computer", "What happened" }) list.Columns.Add(h);
            list.Columns[0].Width = UiUtil.S(140);
            list.Columns[1].Width = UiUtil.S(200);
            list.Columns[2].Width = UiUtil.S(400);
            list.ShowItemToolTips = true;
            list.DoubleClick += delegate
            {
                var a = list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as AlertItem : null;
                if (a != null && a.Tile != null && a.Kind == "health") PcToolsForm.Open(main, a.Tile, 0);
            };
            card.Controls.Add(list);
            Controls.Add(title);
            Controls.Add(status);
            Controls.Add(card);
            Fill();
            main.AlertsChanged += OnAlerts;
        }

        void OnAlerts() { try { BeginInvoke((Action)Fill); } catch { } }

        void Fill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var a in main.Alerts.AsEnumerable().Reverse())
            {
                DateTime when;
                var it = new ListViewItem(DateTime.TryParseExact(a.Time, "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out when)
                    ? (when.Date == DateTime.Today ? "Today, " : when.ToString("d MMM, ")) + when.ToString("HH:mm") : a.Time);
                it.SubItems.Add(a.Computer);
                it.SubItems.Add(a.Text);
                it.Tag = a;
                if (a.Kind == "health") it.ToolTipText = "Double-click to open the PC's health check";
                list.Items.Add(it);
            }
            list.EndUpdate();
            status.Text = main.Alerts.Count == 0 ? "Nothing yet. Blocked apps that employees try to open, and PC problems like a full disk or antivirus turned off, show up here." :
                main.Alerts.Count + " alert" + (main.Alerts.Count == 1 ? "" : "s") + " since this app started. They're also in the activity log.";
            OnResize(EventArgs.Empty);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (card == null) return;
            int edge = Sp.X24;
            title.Location = new Point(edge - UiUtil.S(2), Sp.X16);
            status.Location = new Point(edge, title.Bottom);
            card.Bounds = new Rectangle(Sp.X16, status.Bottom + Sp.X16, ClientSize.Width - 2 * Sp.X16, ClientSize.Height - status.Bottom - Sp.X32);
            list.Bounds = new Rectangle(Sp.X8, Sp.X8, card.Width - Sp.X16, card.Height - Sp.X16);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            main.AlertsChanged -= OnAlerts;
            base.OnFormClosed(e);
        }
    }

    sealed class AlertItem
    {
        public string Time, Computer, Kind, Text;
        public PcTile Tile;
    }
}
