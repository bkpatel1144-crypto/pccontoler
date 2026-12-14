using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>Full-size live view of one PC, with optional mouse and keyboard control.</summary>
    sealed class ViewerForm : ThemedForm
    {
        readonly MainForm main;
        readonly PcTile tile;
        readonly RemoteScreen screen;
        readonly GButton controlBtn;
        readonly Segmented quality;
        readonly Label titleLabel, info;
        readonly GlassGroup gControl, gFiles;
        volatile bool closing;
        volatile AgentClient client;
        volatile bool controlOn;
        volatile bool minimized;
        volatile int qualityIndex = 1;
        static readonly int[] Widths = { 1280, 1600, 1920 };
        static readonly int[] Qualities = { 45, 60, 75 };

        public ViewerForm(MainForm main, PcTile tile, bool startWithControl)
        {
            this.main = main;
            this.tile = tile;
            controlOn = startWithControl;
            Size = UiUtil.S(1280, 820);
            MinimumSize = UiUtil.S(760, 480);
            StartPosition = FormStartPosition.CenterScreen;

            titleLabel = new TextLabel(tile.DisplayName, Theme.Title, false);
            info = new TextLabel("Connecting…", Theme.Label, true);
            Controls.Add(titleLabel);
            Controls.Add(info);

            gControl = new GlassGroup();
            controlBtn = gControl.AddButton("Take control", Ico.Control, delegate { SetControl(!controlOn); },
                "Use your mouse and keyboard on this PC. The employee sees a red notice while you do.");
            var keys = GlassMenuRenderer.Menu();
            if (tile.IsAndroidPc)
            {
                // The phone turns these into its own buttons.
                keys.Items.Add("Back", null, delegate { SendCombo(true, 0x1B); });
                keys.Items.Add("Home", null, delegate { SendCombo(true, 0x24); });
                keys.Items.Add("Recent apps", null, delegate { SendCombo(true, 0x5D); });
            }
            else if (tile.IsMacPc)
            {
                // Codes as the Mac receives them: 0x5B is Command, 0x12 is Option.
                keys.Items.Add("Command+Tab (switch app)", null, delegate { SendCombo(true, 0x5B, 0x09); });
                keys.Items.Add("Command+Space (Spotlight search)", null, delegate { SendCombo(true, 0x5B, 0x20); });
                keys.Items.Add("Command+Option+Esc (Force Quit)", null, delegate { SendCombo(true, 0x5B, 0x12, 0x1B); });
                keys.Items.Add("Command+Q (quit app)", null, delegate { SendCombo(true, 0x5B, 0x51); });
                keys.Items.Add("Command+W (close window)", null, delegate { SendCombo(true, 0x5B, 0x57); });
            }
            else
            {
                keys.Items.Add("Windows key", null, delegate { SendCombo(true, 0x5B); });
                keys.Items.Add("Alt+Tab (switch window)", null, delegate { SendCombo(true, 0x12, 0x09); });
                keys.Items.Add("Ctrl+Shift+Esc (Task Manager)", null, delegate { SendCombo(true, 0x11, 0x10, 0x1B); });
                keys.Items.Add("Windows+D (show desktop)", null, delegate { SendCombo(true, 0x5B, 0x44); });
                keys.Items.Add("Alt+F4 (close window)", null, delegate { SendCombo(true, 0x12, 0x73); });
            }
            GButton keysBtn = null;
            keysBtn = gControl.AddIcon(Ico.Keyboard, "Send special keys", delegate { keys.Show(keysBtn, new Point(0, keysBtn.Height + Sp.X4)); });

            gFiles = new GlassGroup();
            gFiles.AddIcon(Ico.Upload, "Send files to this PC", delegate { Transfers.SendFiles(this, tile); });
            gFiles.AddIcon(Ico.Folder, "Browse this PC's files", delegate { new FileBrowserForm(main, tile).Show(); });
            gFiles.AddIcon(Ico.Lock, "Lock screen", delegate { tile.SetLock(true); });
            gFiles.AddIcon(Ico.Unlock, "Unlock screen", delegate { tile.SetLock(false); });

            quality = new Segmented("Fast", "Balanced", "Sharp") { AccessibleName = "Picture quality" };
            quality.SelectedIndex = 1;
            quality.SelectedChanged += delegate { qualityIndex = quality.SelectedIndex; };
            new ToolTip().SetToolTip(quality, "Picture quality: Fast uses the least network and CPU");

            screen = new RemoteScreen { MacTarget = tile.IsMacPc };
            screen.Send = m => { var c = client; if (c != null) c.Post(m); };
            screen.ControlEnabled = startWithControl;

            Controls.Add(screen);
            Controls.Add(gControl);
            Controls.Add(gFiles);
            Controls.Add(quality);
            UpdateTitle();
            LayoutHeader();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            minimized = WindowState == FormWindowState.Minimized;
            LayoutHeader();
        }

        void LayoutHeader()
        {
            if (quality == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, gap = Sp.X12, cw = ClientSize.Width;
            var groups = new Control[] { gControl, gFiles, quality };
            int groupsW = -gap;
            foreach (var g in groups) groupsW += g.Width - 2 * m + gap;
            int glassH = gControl.Height - 2 * m;
            int titleW = Math.Max(titleLabel.Width, info.Width);
            bool oneRow = Sp.X24 + titleW + Sp.X24 + groupsW + edge <= cw;
            titleLabel.Location = new Point(Sp.X24, edge + Math.Max(0, (glassH - titleLabel.Height - info.Height) / 2));
            info.Location = new Point(Sp.X24, titleLabel.Bottom);
            int gx = oneRow ? cw - edge - groupsW : edge;
            int gy = oneRow ? edge : info.Bottom + Sp.X12;
            foreach (var g in groups)
            {
                g.Location = new Point(gx - m, gy - m);
                gx += g.Width - 2 * m + gap;
            }
            int top = Math.Max(gy + glassH, info.Bottom) + Sp.X16;
            screen.Bounds = new Rectangle(edge, top, Math.Max(0, cw - 2 * edge), Math.Max(0, ClientSize.Height - top - edge));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var t = new Thread(Work) { IsBackground = true, Name = "Viewer " + tile.Host };
            t.Start();
            screen.Focus();
        }

        void UpdateTitle()
        {
            Text = tile.DisplayName + (controlOn ? " – controlling" : " – viewing") + " – " + Const.Product;
            titleLabel.Text = tile.DisplayName + (controlOn ? "  ·  You are controlling" : "  ·  Viewing");
            controlBtn.Text = controlOn ? "Stop control" : "Take control";
            // The one tint on this bar is a real status: you are controlling the PC.
            controlBtn.StatusTint = controlOn ? (Status?)Status.Urgent : null;
            LayoutHeader();
        }

        void SetControl(bool on)
        {
            controlOn = on;
            screen.ControlEnabled = on;
            if (!on) screen.ReleaseKeys();
            UpdateTitle();
            var c = client;
            if (c != null)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { c.Request(new Msg("mode").Set("m", on ? "control" : "view")); } catch { }
                });
            }
            main.Settings.Log.Write((on ? "Started controlling " : "Stopped controlling ") + tile.DisplayName);
            screen.Invalidate();
            screen.Focus();
        }

        void SendCombo(bool raw, params int[] vks)
        {
            var c = client;
            if (c == null) return;
            if (!controlOn) SetControl(true);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    c.Request(new Msg("mode").Set("m", "control"));
                    foreach (int vk0 in vks) { int vk = raw ? vk0 : RemoteScreen.MapKey(vk0, tile.IsMacPc); c.Post(new Msg("key").Set("vk", vk).Set("down", true).Set("ext", vk == 0x5B)); }
                    Thread.Sleep(60);
                    for (int i = vks.Length - 1; i >= 0; i--) { int vk = raw ? vks[i] : RemoteScreen.MapKey(vks[i], tile.IsMacPc); c.Post(new Msg("key").Set("vk", vk).Set("down", false).Set("ext", vk == 0x5B)); }
                }
                catch { }
            });
        }

        void SetInfo(string text)
        {
            try { BeginInvoke((Action)(() => { info.Text = text; LayoutHeader(); })); } catch { }
        }

        void Work()
        {
            var sw = Stopwatch.StartNew();
            int frames = 0;
            long bytes = 0;
            while (!closing)
            {
                try
                {
                    if (minimized) { Thread.Sleep(300); continue; } // nothing to show: don't make the PC capture
                    if (client == null || client.IsClosed)
                    {
                        screen.SetOverlay("Connecting to " + tile.DisplayName + "…");
                        client = main.OpenConnection(tile);
                        client.Request(new Msg("mode").Set("m", controlOn ? "control" : "view"));
                        main.Settings.Log.Write("Started viewing " + client.Machine + (controlOn ? " (control)" : ""));
                        screen.SetOverlay(null);
                    }
                    int qi = qualityIndex;
                    Msg f = client.Request(new Msg("frame").Set("w", Widths[qi]).Set("q", Qualities[qi]), 15000);
                    if (f.Body.Length == 0)
                    {
                        // Nobody signed in (a Mac at its login window has no screen to share).
                        string why;
                        if (!f.GetBool("signedIn")) why = (tile.IsMacPc ? "Nobody is signed in on " + tile.DisplayName + " (it is at the login window)." : "Nobody is signed in on " + tile.DisplayName + ".");
                        else if (f.Get("note") == "screen-sharing-off") why = "Screen viewing isn't allowed on " + tile.DisplayName + " yet.\nAndroid asks the employee after every restart: they got a notification on the phone. Ask them to tap it, then Start now.";
                        else if (f.Get("note") == "screen-recording-off") why = tile.DisplayName + " hasn't allowed Screen Recording yet.\nOn that Mac: System Settings › Privacy & Security › Screen Recording › turn on OfficeSight Agent.";
                        else why = "Waiting for the screen…";
                        screen.SetOverlay(why);
                        Thread.Sleep(1500);
                        continue;
                    }
                    screen.SetOverlay(null);
                    Bitmap bmp;
                    using (var ms = new MemoryStream(f.Body))
                    using (var tmp = Image.FromStream(ms))
                        bmp = new Bitmap(tmp);
                    screen.SetFrame(bmp);
                    frames++;
                    bytes += f.Body.Length;
                    if (sw.ElapsedMilliseconds >= 1000)
                    {
                        SetInfo(string.Format("{0:0.0} pictures a second  ·  {1} KB/s", frames * 1000.0 / sw.ElapsedMilliseconds, bytes / 1024 * 1000 / sw.ElapsedMilliseconds));
                        frames = 0; bytes = 0; sw.Restart();
                    }
                }
                catch (AuthException)
                {
                    screen.SetOverlay("This PC uses a different office password");
                    SetInfo("Not connected");
                    Drop();
                    Thread.Sleep(5000);
                }
                catch (Exception)
                {
                    if (closing) break;
                    screen.SetOverlay("Connection lost. Reconnecting…");
                    SetInfo("Reconnecting");
                    Drop();
                    Thread.Sleep(2000);
                }
            }
        }

        void Drop()
        {
            var c = client;
            client = null;
            if (c != null) c.Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            screen.ReleaseKeys();
            var c = client;
            client = null;
            if (c != null)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { c.Request(new Msg("mode").Set("m", "none"), 3000); } catch { }
                    c.Close();
                });
            }
            main.Settings.Log.Write("Stopped viewing " + tile.DisplayName);
            base.OnFormClosing(e);
        }
    }

    /// <summary>
    /// Dark content surface showing the remote screen scaled to fit; when control is on, forwards mouse and keyboard.
    /// A red ring (matching the employee's red notice) shows while you are in control.
    /// </summary>
    sealed class RemoteScreen : Control, IThemed
    {
        Bitmap frame;
        string overlay = "Connecting…";
        readonly object frameLock = new object();
        public Action<Msg> Send;
        public bool ControlEnabled;
        readonly HashSet<int> downKeys = new HashSet<int>();
        long lastMoveTicks;
        static readonly Color ScreenFill = Color.FromArgb(18, 18, 20);

        public RemoteScreen()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Selectable | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "Remote screen";
        }

        public void SetFrame(Bitmap b)
        {
            lock (frameLock)
            {
                var old = frame;
                frame = b;
                if (old != null) old.Dispose();
            }
            try { BeginInvoke((Action)(() => Invalidate(ImageRect()))); } catch { }
        }

        public void SetOverlay(string text)
        {
            if (overlay == text) return;
            overlay = text;
            try { BeginInvoke((Action)(() => Invalidate())); } catch { }
        }

        int Inset { get { return Sp.X8; } }

        Rectangle ImageRect()
        {
            Size fs;
            lock (frameLock)
            {
                if (frame == null) return Rectangle.Empty;
                fs = frame.Size;
            }
            var c = Rectangle.Inflate(ClientRectangle, -Inset, -Inset);
            if (c.Width <= 0 || c.Height <= 0) return Rectangle.Empty;
            double s = Math.Min(c.Width / (double)fs.Width, c.Height / (double)fs.Height);
            int w = (int)(fs.Width * s), h = (int)(fs.Height * s);
            return new Rectangle(c.X + (c.Width - w) / 2, c.Y + (c.Height - h) / 2, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var form = FindForm() as ThemedForm;
            if (form != null) form.PaintWashFor(this, g, e.ClipRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var outer = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            int radius = Shape.Card;
            using (var p = Shape.Round(outer, radius))
            using (var b = new SolidBrush(ScreenFill))
                g.FillPath(b, p);

            var r = ImageRect();
            lock (frameLock)
            {
                if (frame != null && r.IntersectsWith(e.ClipRectangle))
                {
                    var state = g.Save();
                    using (var clip = Shape.Round(r, Shape.Inner(radius, Inset)))
                        g.SetClip(clip, CombineMode.Intersect);
                    g.SmoothingMode = SmoothingMode.None;
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(frame, r);
                    g.Restore(state);
                }
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            string text = overlay;
            if (text != null)
            {
                var size = TextRenderer.MeasureText(text, Theme.Body);
                int m = Glass.ShadowMargin(Glass.Size.Large);
                var pill = new RectangleF((Width - size.Width) / 2f - Sp.X24, (Height - Shape.GroupHeight) / 2f, size.Width + 2 * Sp.X24, Shape.GroupHeight);
                Glass.Paint(g, pill, Shape.Capsule(pill), Glass.Size.Large, false);
                TextRenderer.DrawText(g, text, Theme.Body, Rectangle.Round(pill), Theme.C.OnSurface,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (ControlEnabled)
            {
                var ring = new RectangleF(1.5f, 1.5f, Width - 3, Height - 3);
                using (var p = Shape.Round(ring, radius - 1))
                using (var pen = new Pen(Theme.HighContrast ? Theme.C.Primary : Color.FromArgb(220, 38, 38), UiUtil.S(3)))
                    g.DrawPath(pen, p);
            }
            else if (Focused && ShowFocusCues)
            {
                var ring = new RectangleF(1.5f, 1.5f, Width - 3, Height - 3);
                using (var p = Shape.Round(ring, radius - 1))
                using (var pen = new Pen(Theme.C.Primary, UiUtil.S(2)))
                    g.DrawPath(pen, p);
            }
        }

        bool ToRemote(Point p, out double x, out double y)
        {
            var r = ImageRect();
            x = y = 0;
            if (r.Width <= 0 || r.Height <= 0) return false;
            x = (p.X - r.X) / (double)r.Width;
            y = (p.Y - r.Y) / (double)r.Height;
            return x >= 0 && x <= 1 && y >= 0 && y <= 1;
        }

        void SendMouse(Point p, string action, MouseButtons b)
        {
            double x, y;
            if (!ToRemote(p, out x, out y) && action != "up") return;
            x = Math.Max(0, Math.Min(1, x));
            y = Math.Max(0, Math.Min(1, y));
            string btn = b == MouseButtons.Right ? "right" : b == MouseButtons.Middle ? "middle" : "left";
            var m = new Msg("mouse").Set("x", x.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture))
                .Set("y", y.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)).Set("a", action).Set("b", btn);
            if (Send != null) Send(m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!ControlEnabled) return;
            long now = DateTime.UtcNow.Ticks;
            if (now - lastMoveTicks < TimeSpan.TicksPerMillisecond * 25) return;
            lastMoveTicks = now;
            SendMouse(e.Location, "move", e.Button);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (ControlEnabled) SendMouse(e.Location, "down", e.Button);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (ControlEnabled) SendMouse(e.Location, "up", e.Button);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (ControlEnabled && Send != null) Send(new Msg("wheel").Set("d", e.Delta));
        }

        protected override bool IsInputKey(Keys keyData) { return ControlEnabled || base.IsInputKey(keyData); }

        protected override void WndProc(ref Message m)
        {
            const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_SYSCHAR = 0x106;
            if (ControlEnabled)
            {
                int msg = m.Msg;
                if (msg == WM_KEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYDOWN || msg == WM_SYSKEYUP)
                {
                    int vk = (int)(m.WParam.ToInt64() & 0xFF);
                    bool ext = ((m.LParam.ToInt64() >> 24) & 1) != 0;
                    bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    vk = MapKey(vk, MacTarget);
                    if (down) downKeys.Add(vk); else downKeys.Remove(vk);
                    if (Send != null) Send(new Msg("key").Set("vk", vk).Set("down", down).Set("ext", ext));
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (msg == WM_CHAR || msg == WM_SYSCHAR) return;
            }
            base.WndProc(ref m);
        }

        /// <summary>True when the computer being controlled is a Mac: Ctrl is sent as Command (so Ctrl+C copies there) and the Windows key as Control.</summary>
        public bool MacTarget;

        public static int MapKey(int vk, bool mac)
        {
            if (!mac) return vk;
            if (vk == 0x11 || vk == 0xA2 || vk == 0xA3) return 0x5B;
            if (vk == 0x5B || vk == 0x5C) return 0x11;
            return vk;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            ReleaseKeys();
            Invalidate();
        }

        /// <summary>Lifts any keys still held so nothing stays stuck on the employee PC.</summary>
        public void ReleaseKeys()
        {
            if (Send != null)
                foreach (int vk in downKeys) Send(new Msg("key").Set("vk", vk).Set("down", false).Set("ext", false));
            downKeys.Clear();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) lock (frameLock) { if (frame != null) frame.Dispose(); frame = null; }
            base.Dispose(disposing);
        }
    }
}
