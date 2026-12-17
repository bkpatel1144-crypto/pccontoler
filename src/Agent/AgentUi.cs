using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// What the employee sees: a tray icon (always), a notice while the admin watches or controls,
    /// the lock screen, and messages. Every method is safe to call from any thread.
    /// This process may run as SYSTEM, so it never shows file dialogs or anything that could browse the disk.
    /// </summary>
    sealed class AgentUi
    {
        public readonly ApplicationContext Context = new ApplicationContext();
        readonly Control invoker;
        readonly NotifyIcon tray;
        readonly BannerForm banner;
        readonly List<LockForm> locks = new List<LockForm>();

        public AgentUi()
        {
            invoker = new Control();
            invoker.CreateControl();
            IntPtr force = invoker.Handle;

            tray = new NotifyIcon();
            tray.Icon = UiUtil.AppIcon;
            tray.Text = Const.Product + ": this PC is managed by your company";
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowAbout(); };
            var menu = GlassMenuRenderer.Menu();
            menu.Items.Add("Message my administrator…", null, delegate { AskForMessage(false); });
            menu.Items.Add("I need help…", null, delegate { AskForMessage(true); });
            menu.Items.Add(new ToolStripSeparator());
            var myDay = menu.Items.Add("My day and hours…", null, delegate { ShowMyDay(); });
            var fix = menu.Items.Add("Ask to fix my time…", null, delegate { ShowFixTime(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("What can my administrator see?", null, delegate { ShowAbout(); });
            var did = menu.Items.Add("What my administrator did…", null, delegate { ShowAdminActions(); });
            menu.Opening += delegate { myDay.Visible = fix.Visible = did.Visible = Employee != null; };
            tray.ContextMenuStrip = menu;
            banner = new BannerForm();
        }

        public void ShowStartupNotice()
        {
            Ui(delegate
            {
                tray.ShowBalloonTip(10000, Const.Product,
                    "This PC is managed by your company. Your administrator can view this screen, help remotely and exchange files with you.",
                    ToolTipIcon.Info);
            });
        }

        Form about;

        /// <summary>Set once the agent has started: the employee's own view of their data.</summary>
        public EmployeeView Employee;

        void ShowAbout()
        {
            if (about != null && !about.IsDisposed) { about.Activate(); return; }
            var e = Employee;
            about = e != null ? (Form)new NoticeForm(e, !e.NoticeRead()) : new AboutForm();
            about.Show();
            about.Activate();
        }

        /// <summary>Shows the notice when the employee hasn't confirmed the version now in force (first start, or rules collect more).</summary>
        public void ShowNoticeIfChanged()
        {
            Ui(delegate
            {
                var e = Employee;
                if (e == null || e.NoticeRead()) return;
                if (about != null && !about.IsDisposed) about.Close();
                about = new NoticeForm(e, true);
                about.Show();
            });
        }

        public string NoticeAcknowledged()
        {
            var e = Employee;
            return e != null ? e.NoticeReadAt() : "";
        }

        Form myDayForm, fixForm, actionsForm;

        void ShowMyDay()
        {
            if (Employee == null) return;
            if (myDayForm != null && !myDayForm.IsDisposed) { myDayForm.Activate(); return; }
            myDayForm = new MyDayForm(Employee, ShowFixTime);
            myDayForm.Show();
            myDayForm.Activate();
        }

        void ShowFixTime()
        {
            if (fixForm != null && !fixForm.IsDisposed) { fixForm.Activate(); return; }
            fixForm = new FixTimeForm(text =>
            {
                var h = OnEmployeeMessage;
                bool online = h != null && h(text);
                tray.ShowBalloonTip(5000, Const.Product, online ? "Sent to your administrator for approval."
                    : "Saved. It reaches your administrator as soon as their app is open.", ToolTipIcon.Info);
                return online;
            });
            fixForm.FormClosed += delegate { fixForm = null; };
            fixForm.Show();
            fixForm.Activate();
        }

        void ShowAdminActions()
        {
            if (Employee == null) return;
            if (actionsForm != null && !actionsForm.IsDisposed) { actionsForm.Activate(); return; }
            actionsForm = new AdminActionsForm(Employee);
            actionsForm.Show();
            actionsForm.Activate();
        }

        AwayPromptForm awayForm;

        /// <summary>Asks what the employee was doing while away; one question at a time (a newer one replaces it).</summary>
        public void AskAway(AwayEntry entry, Action<string> answer)
        {
            Ui(delegate
            {
                if (awayForm != null && !awayForm.IsDisposed) awayForm.Close();
                awayForm = new AwayPromptForm(entry, answer);
                awayForm.Show();
            });
        }

        /// <summary>Called with the employee's text when they message the admin.</summary>
        public Func<string, bool> OnEmployeeMessage;
        EmployeeMessageForm openMessageForm;

        void AskForMessage(bool help)
        {
            if (openMessageForm != null && !openMessageForm.IsDisposed) { openMessageForm.Activate(); return; }
            openMessageForm = new EmployeeMessageForm(help, text =>
            {
                var h = OnEmployeeMessage;
                bool online = h != null && h(text);
                tray.ShowBalloonTip(5000, Const.Product, online ? "Sent to your administrator."
                    : "Saved. It reaches your administrator as soon as their app is open.", ToolTipIcon.Info);
            });
            openMessageForm.Show();
            openMessageForm.Activate();
        }

        void Ui(Action a)
        {
            try { invoker.BeginInvoke(a); } catch { }
        }

        public void SetBanner(string mode) { Ui(delegate { banner.SetMode(mode); }); }

        public void SetLocked(bool on)
        {
            Ui(delegate
            {
                if (on)
                {
                    if (locks.Count > 0) return;
                    foreach (var s in Screen.AllScreens)
                    {
                        var f = new LockForm(s, s.Primary);
                        locks.Add(f);
                        f.Show();
                    }
                }
                else
                {
                    foreach (var f in locks) { f.AllowClose = true; f.Close(); }
                    locks.Clear();
                }
            });
        }

        public void ShowMessage(string text)
        {
            Ui(delegate
            {
                var f = new AdminMessageForm(text);
                f.Show();
                f.Activate();
            });
        }

        public void Balloon(string title, string text)
        {
            Ui(delegate { tray.ShowBalloonTip(8000, title, text, ToolTipIcon.Info); });
        }

        public void Shutdown()
        {
            Ui(delegate { tray.Visible = false; tray.Dispose(); Context.ExitThread(); });
        }
    }

    /// <summary>
    /// Click-through notice at the top of the screen while the admin is watching (black) or controlling (red).
    /// A status-tinted glass pill with an icon and words, so it never relies on colour alone.
    /// Painted once per change; no timers.
    /// </summary>
    sealed class BannerForm : LayeredPopup
    {
        string mode = "none";

        public BannerForm() { ClickThrough = true; }

        public void SetMode(string newMode)
        {
            if (newMode == "none")
            {
                mode = newMode;
                if (Visible) Hide();
                return;
            }
            bool control = newMode == "control";
            var bmp = Render(control);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - bmp.Width) / 2, wa.Top + Sp.X4);
            if (!Visible) { Show(); }
            SetFrame(bmp);
            if (mode == "none" && !Theme.ReduceMotion)
            {
                var final = Location;
                Motion.Tween(Motion.Short, t => { if (!IsDisposed) Push((int)(255 * t), new Point(final.X, final.Y - (int)(UiUtil.S(12) * (1 - t)))); });
            }
            mode = newMode;
        }

        static Bitmap Render(bool control)
        {
            string text = control ? "Your administrator is controlling this PC" : "Your administrator is viewing this screen";
            string glyph = control ? Ico.Control : Ico.View;
            // Viewing is black, like the rest of OfficeSight. Control stays red: someone else is using this mouse and keyboard.
            Color status = control ? Color.FromArgb(196, 43, 28) : Color.FromArgb(24, 24, 27);
            var font = Theme.BodyStrong;
            var ts = TextRenderer.MeasureText(text, font);
            int margin = Glass.ShadowMargin(Glass.Size.Small);
            int iconW = Theme.HasIcons ? UiUtil.S(20) + Sp.X8 : 0;
            int w = ts.Width + iconW + Sp.X24 * 2 + margin * 2, h = Shape.ControlHeight + Sp.X4 + margin * 2;
            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var shape = new RectangleF(margin, margin, w - 2 * margin, h - 2 * margin);
                // Shadow from the glass recipe, then a strong status tint: this notice must be seen.
                for (int i = 4; i >= 1; i--)
                {
                    float grow = margin * i / 4f;
                    var r = new RectangleF(shape.X - grow / 2, shape.Y - grow / 2 + margin / 3f, shape.Width + grow, shape.Height + grow);
                    using (var p = Shape.Round(r, r.Height / 2))
                    using (var b = new SolidBrush(Color.FromArgb(14, 0, 0, 0))) g.FillPath(b, p);
                }
                using (var p = Shape.Round(shape, shape.Height / 2))
                {
                    using (var b = new SolidBrush(Color.FromArgb(Theme.ReduceTransparency ? 255 : 240, status))) g.FillPath(b, p);
                    using (var rim = new LinearGradientBrush(shape, Color.FromArgb(90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.ForwardDiagonal))
                    using (var pen = new Pen(rim, 1f)) g.DrawPath(pen, p);
                }
                float x = shape.X + Sp.X24;
                using (var white = new SolidBrush(Color.White))
                using (var sf = new StringFormat { LineAlignment = StringAlignment.Center })
                {
                    if (Theme.HasIcons)
                    {
                        g.DrawString(glyph, Theme.IconFont(11f), white, new RectangleF(x, shape.Y, UiUtil.S(22), shape.Height), sf);
                        x += iconW;
                    }
                    g.DrawString(text, font, white, new RectangleF(x, shape.Y, shape.Right - x, shape.Height), sf);
                }
            }
            return bmp;
        }
    }

    /// <summary>Full-screen lock. One per monitor; the main one explains what is happening.</summary>
    sealed class LockForm : Form
    {
        public bool AllowClose;
        readonly bool primary;
        readonly Timer keepOnTop;

        public LockForm(Screen screen, bool primary)
        {
            this.primary = primary;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen.Bounds;
            TopMost = true;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleName = "This PC is locked by your administrator";
            keepOnTop = new Timer { Interval = 700 };
            keepOnTop.Tick += delegate
            {
                if (AllowClose) return;
                TopMost = true;
                BringToFront();
                if (this.primary && !ContainsFocus) Activate();
            };
            keepOnTop.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            using (var b = new LinearGradientBrush(r, Color.FromArgb(9, 9, 11), Color.FromArgb(24, 24, 27), LinearGradientMode.ForwardDiagonal))
                g.FillRectangle(b, r);
            if (!primary) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = UiUtil.S(560), h = UiUtil.S(244);
            var panel = new RectangleF((Width - w) / 2f, (Height - h) / 2f, w, h);
            using (var p = Shape.Round(panel, Shape.Dialog))
            {
                using (var b = new SolidBrush(Color.FromArgb(31, 31, 35))) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(60, 255, 255, 255))) g.DrawPath(pen, p);
            }
            int badge = UiUtil.S(64);
            var circle = new RectangleF(panel.X + (w - badge) / 2f, panel.Y + Sp.X32, badge, badge);
            using (var b = new SolidBrush(Color.FromArgb(250, 250, 250))) g.FillEllipse(b, circle);
            if (Theme.HasIcons)
                TextRenderer.DrawText(g, Ico.Lock, Theme.IconFont(20f), Rectangle.Round(circle), Color.FromArgb(9, 9, 11),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int y = (int)circle.Bottom + Sp.X24;
            TextRenderer.DrawText(g, "This PC is locked by your administrator", Theme.Display,
                new Rectangle((int)panel.X + Sp.X24, y, w - Sp.X48, UiUtil.S(36)), Color.FromArgb(244, 244, 245),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
            y += UiUtil.S(44);
            TextRenderer.DrawText(g, "Your work is still open. Please wait, or speak to your administrator.", Theme.Body,
                new Rectangle((int)panel.X + Sp.X32, y, w - Sp.X32 * 2, UiUtil.S(60)), Color.FromArgb(161, 161, 170),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            keepOnTop.Stop();
            base.OnFormClosing(e);
        }
    }

    /// <summary>Employee writes a short note or help request to the admin. Text only: nothing here can open files.</summary>
    sealed class EmployeeMessageForm : DialogForm
    {
        public EmployeeMessageForm(bool help, Action<string> send)
            : base(help ? "Ask your administrator for help" : "Message your administrator", 460)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading(help ? "Ask for help" : "Message your administrator", help ? Ico.Help : Ico.Message, Status.Info);
            var box = AddField(help ? "What do you need help with? (you can leave this empty)" : "Your message", new TextField(true));
            box.Box.MaxLength = 1000;
            box.Box.AcceptsReturn = true;
            AddAction(help ? "Ask for help" : "Send message", ButtonKind.Tinted, DialogResult.None, delegate
            {
                string t = box.Text.Trim();
                if (t.Length == 0 && !help) { ShowError("Type your message first."); box.Box.Focus(); return; }
                send((help ? "[HELP] " : "") + (t.Length == 0 ? "I need help." : t));
                Close();
            });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            AcceptButton = null;
            Shown += delegate { box.Box.Focus(); };
        }
    }

    /// <summary>A message the administrator sent to this PC.</summary>
    sealed class AdminMessageForm : DialogForm
    {
        public AdminMessageForm(string text) : base("Message from your administrator", 460)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading("Message from your administrator", Ico.Message, Status.Info);
            AddText("Received at " + DateTime.Now.ToString("HH:mm"), true, Theme.Label);
            var body = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X12) };
            int th = TextRenderer.MeasureText(text, Theme.Body, new Size(ContentWidth - Sp.X24, 0), TextFormatFlags.WordBreak).Height;
            body.Size = new Size(ContentWidth, Math.Min(UiUtil.S(260), th + Sp.X24));
            body.Controls.Add(new Label { Text = text, AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(Sp.X12, Sp.X12, ContentWidth - Sp.X24, body.Height - Sp.X24) });
            AddControl(body, Sp.X16);
            var ok = AddAction("Got it", ButtonKind.Tinted, DialogResult.OK, delegate { Close(); });
            CancelButton = ok;
        }
    }

    /// <summary>Plain answer to "what can my administrator see?", from the tray icon.</summary>
    sealed class AboutForm : DialogForm
    {
        public AboutForm() : base(Const.Product, 480)
        {
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AddHeading("This PC is managed by your company", Ico.Info, Status.Info);
            var card = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X12), Width = ContentWidth };
            var lines = new[]
            {
                new[] { Ico.View, "Your administrator always sees a small, low-detail preview of this screen. A black notice shows at the top while they view it full size." },
                new[] { Ico.Control, "They can use the mouse and keyboard to help you. A red notice shows while they do." },
                new[] { Ico.Clock, "It records which app or website is in front and whether the PC is in use, and can save a screenshot every few minutes." },
                new[] { Ico.Shield, "It never records what you type or your passwords." },
                new[] { Ico.Send, "To send a file to your administrator, put it in the “" + Const.OutboxFolder + "” folder on your desktop." }
            };
            int y = Sp.X12;
            foreach (var l in lines)
            {
                int tw = ContentWidth - Sp.X24 - UiUtil.S(32);
                int th = TextRenderer.MeasureText(l[1], Theme.Body, new Size(tw, 0), TextFormatFlags.WordBreak).Height;
                if (Theme.HasIcons)
                    card.Controls.Add(new Label { Text = l[0], Font = Theme.IconFont(11f), AutoSize = false, Tag = "muted", TextAlign = ContentAlignment.TopCenter, Bounds = new Rectangle(Sp.X12, y + UiUtil.S(2), UiUtil.S(24), UiUtil.S(24)) });
                card.Controls.Add(new Label { Text = l[1], AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(Sp.X12 + UiUtil.S(32), y, tw, th + UiUtil.S(2)) });
                y += th + Sp.X8;
            }
            card.Height = y + Sp.X4;
            AddControl(card, Sp.X16);
            var close = AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            AcceptButton = close;
        }
    }
}
