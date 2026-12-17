using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// The one setup window for an employee PC. Windows asks for administrator rights once, before it opens.
    /// Install: password → progress checklist → done. Installed: status, change password, or remove
    /// (both need the current office password).
    /// </summary>
    sealed class SetupForm : DialogForm
    {
        public enum Mode { Auto, Install, Remove }

        int result = 2;
        int wrongTries;

        public static int Run(Mode mode)
        {
            using (var f = new SetupForm(mode))
            {
                Application.Run(f);
                return f.result;
            }
        }

        SetupForm(Mode mode) : base("OfficeSight setup", 480)
        {
            Text = Const.Product + " setup";
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            if (mode == Mode.Remove && Installer.IsInstalled()) BuildRemove();
            else if (Installer.IsInstalled() && mode == Mode.Auto) BuildManage();
            else BuildInstall();
        }

        // ---------- preview (screenshots only; nothing is installed) ----------

        internal static SetupForm ForPreview(Mode m) { return new SetupForm(m); }

        internal void PreviewProgress()
        {
            ResetContent();
            AddHeading("Setting up…", Ico.Pc, Status.Info);
            var steps = AddControl(new StepList("Copying the app", "Saving the office password", "Allowing it through Windows Firewall", "Starting it now and with Windows"), Sp.X16);
            FinishContent();
            steps.SetCurrent(2);
        }

        internal void PreviewDone() { Done(true); }
        internal void PreviewOtherWifi() { installedWith = "preview"; BuildAdminAddress(); }

        // ---------- install ----------

        void BuildInstall()
        {
            bool update = Installer.IsInstalled();
            AddHeading(update ? "Update OfficeSight" : "Set up OfficeSight on this PC", Ico.Pc, Status.Info);
            AddNotice();
            var pw = AddField(update ? "Current office password" : "Office password (the same one as in the admin app)", new TextField(false, true));
            AddAction(update ? "Update" : "Install", ButtonKind.Tinted, DialogResult.None, delegate
            {
                string p = pw.Text;
                if (p.Length < 8) { ShowError("The office password has at least 8 characters."); pw.Box.Focus(); return; }
                if (update && !Installer.PasswordMatches(p, "change")) { WrongPassword(pw); return; }
                RunInstall(p);
            });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            Shown += delegate { pw.Box.Focus(); };
        }

        /// <summary>What the employee will see: said plainly, before anything is installed.</summary>
        void AddNotice()
        {
            var card = new Card { Tone = CardTone.Section, Radius = Shape.Section, Padding = new Padding(Sp.X12), Width = ContentWidth };
            var lines = new[]
            {
                new[] { Ico.View, "Your administrator always sees a small preview of this screen. A black notice shows while they view it full size." },
                new[] { Ico.Control, "They can help with the mouse and keyboard. A red notice shows while they do." },
                new[] { Ico.Send, "They can send and collect files. The icon near the clock lets you message them." }
            };
            int y = Sp.X12;
            foreach (var l in lines)
            {
                var icon = new Label { Text = l[0], Font = Theme.IconFont(11f), AutoSize = false, Bounds = new Rectangle(Sp.X12, y, UiUtil.S(24), UiUtil.S(24)), TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" };
                int tw = ContentWidth - Sp.X12 * 2 - UiUtil.S(32);
                int th = TextRenderer.MeasureText(l[1], Theme.Label, new Size(tw, 0), TextFormatFlags.WordBreak).Height;
                var text = new Label { Text = l[1], Font = Theme.Label, AutoSize = false, Bounds = new Rectangle(Sp.X12 + UiUtil.S(32), y + Math.Max(0, (UiUtil.S(24) - th) / 2), tw, th + UiUtil.S(2)), UseMnemonic = false };
                if (Theme.HasIcons) card.Controls.Add(icon);
                card.Controls.Add(text);
                y += Math.Max(UiUtil.S(24), th) + Sp.X8;
            }
            card.Height = y + Sp.X4;
            AddControl(card, Sp.X16);
        }

        string installedWith;   // the password just used, so "Other Wi-Fi…" right after setup doesn't ask again

        void RunInstall(string password)
        {
            installedWith = password;
            ResetContent();
            AddHeading("Setting up…", Ico.Pc, Status.Info);
            var steps = AddControl(new StepList("Copying the app", "Saving the office password", "Allowing it through Windows Firewall", "Starting it now and with Windows"), Sp.X16);
            FinishContent();
            ControlBox = false;
            Task.Run(() =>
            {
                try
                {
                    bool fw = Installer.InstallCore(password, i => steps.SetCurrent(i));
                    steps.SetCurrent(4);
                    Ui(() => Done(fw));
                }
                catch (Exception ex)
                {
                    steps.Fail();
                    Ui(() => Failed("Setup didn't finish", ex.Message));
                }
            });
        }

        void Done(bool firewallOk)
        {
            result = 0;
            ControlBox = true;
            ResetContent();
            AddHeading("This PC is set up", Ico.Check, Status.Success);
            AddText("It shows up in the admin app within a minute when both PCs use the same Wi-Fi. It starts by itself every time this PC starts.");
            AddText("Is the admin PC on a different Wi-Fi? Choose Other Wi-Fi and type the admin PC's address.", true, Theme.Small);
            if (!firewallOk)
                AddText("Windows Firewall didn't accept the rule. If the admin app can't reach this PC, allow “" + Const.Product + "” in Windows Security › Firewall.", false);
            AddAction("Other Wi-Fi…", ButtonKind.Tonal, DialogResult.None, delegate { BuildAdminAddress(); });
            var close = AddAction("Done", ButtonKind.Tinted, DialogResult.OK, delegate { Close(); });
            AcceptButton = close;
            CancelButton = close;
            FinishContent();
            close.Focus();
        }

        void Failed(string heading, string why)
        {
            result = 4;
            ControlBox = true;
            ResetContent();
            AddHeading(heading, Ico.Error, Status.Urgent);
            AddText(why + "\n\nNothing you did caused this. Restart the PC and run setup again; if it happens again, send this message to whoever looks after your PCs.");
            AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            FinishContent();
        }

        // ---------- already installed ----------

        void BuildManage()
        {
            bool running;
            using (var sc = new ServiceControllerLite(Const.ServiceName)) running = sc.IsRunning;
            AddHeading("OfficeSight is set up on this PC", Ico.Pc, running ? Status.Success : Status.Caution);
            var chip = new StatusChip();
            chip.Set(running ? Status.Success : Status.Caution, running ? "Running" : "Not running. Choose Repair");
            AddControl(chip, Sp.X12);
            chip.Width = TextRenderer.MeasureText(chip.Text, Theme.Label).Width + Sp.X24;
            AddText("Version " + Const.Version + ". The administrator's permission (the office password) is needed to change or remove it.");
            AddAction(running ? "Change password" : "Repair", ButtonKind.Tinted, DialogResult.None, delegate { BuildChangePassword(running); });
            AddAction("Other Wi-Fi…", ButtonKind.Tonal, DialogResult.None, delegate { BuildAdminAddress(); });
            AddAction("Remove…", ButtonKind.Tonal, DialogResult.None, delegate { ResetContent(); BuildRemove(); FinishContent(); });
            AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
        }

        void BuildChangePassword(bool running)
        {
            ResetContent();
            AddHeading(running ? "Change the office password" : "Repair OfficeSight", Ico.Lock, Status.Info);
            AddText(running ? "Use the new password you set in the admin app (Settings › Change office password)."
                            : "Type the office password to reinstall and restart it.");
            var current = AddField("Current office password", new TextField(false, true));
            TextField next = running ? AddField("New office password", new TextField(false, true)) : null;
            AddAction(running ? "Change password" : "Repair", ButtonKind.Tinted, DialogResult.None, delegate
            {
                if (!Installer.PasswordMatches(current.Text, "change")) { WrongPassword(current); return; }
                string p = next != null ? next.Text : current.Text;
                if (p.Length < 8) { ShowError("The new password needs at least 8 characters."); next.Box.Focus(); return; }
                RunInstall(p);
            });
            AddAction("Back", ButtonKind.Tonal, DialogResult.None, delegate { ResetContent(); BuildManage(); FinishContent(); });
            FinishContent();
            current.Box.Focus();
        }

        /// <summary>For a PC on a different Wi-Fi from the admin PC: it connects to the admin PC's address instead.</summary>
        void BuildAdminAddress()
        {
            ResetContent();
            AddHeading("Connect to an admin PC on another Wi-Fi", Ico.Wifi, Status.Info);
            AddText("When this PC and the admin PC use different Wi-Fi networks, this PC connects to the admin PC by its address. " +
                    "The admin app shows the address under Settings › Computers on other Wi-Fi.");
            var known = Installer.AdminAddresses();
            if (known.Count > 0) AddText("Saved now: " + string.Join(", ", known), true, Theme.Small);
            TextField pw = installedWith == null ? AddField("Office password (your administrator's permission)", new TextField(false, true)) : null;
            var admin = AddField("Admin PC's address, like 192.168.29.50", new TextField());
            AddAction("Save", ButtonKind.Tinted, DialogResult.None, delegate
            {
                if (pw != null && !Installer.PasswordMatches(pw.Text, "change")) { WrongPassword(pw); return; }
                string a = admin.Text.Trim();
                if (Callback.CleanHubs(new[] { a }).Count == 0) { ShowError("Type the admin PC's address like 192.168.29.50."); admin.Box.Focus(); return; }
                try { Installer.AddAdminAddress(a); }
                catch (Exception ex) { ShowError("Couldn't save it: " + ex.Message); return; }
                ResetContent();
                AddHeading("Saved", Ico.Check, Status.Success);
                AddText("This PC now connects to " + a + ". It shows up in the admin app within a minute if the admin app is open there.");
                var done = AddAction("Done", ButtonKind.Tinted, DialogResult.OK, delegate { Close(); });
                AcceptButton = done;
                FinishContent();
            });
            if (installedWith == null) AddAction("Back", ButtonKind.Tonal, DialogResult.None, delegate { ResetContent(); BuildManage(); FinishContent(); });
            else AddAction("Skip", ButtonKind.Tonal, DialogResult.OK, delegate { Close(); });
            FinishContent();
            (pw != null ? pw.Box : admin.Box).Focus();
        }

        void BuildRemove()
        {
            AddHeading("Remove OfficeSight from this PC?", Ico.Warning, Status.Caution);
            AddText("The administrator can no longer see or help with this PC, and any blocked apps, websites or USB drives are allowed again.");
            var pw = AddField("Office password (your administrator's permission)", new TextField(false, true));
            AddAction("Remove", ButtonKind.Danger, DialogResult.None, delegate
            {
                if (!Installer.PasswordMatches(pw.Text, "remove")) { WrongPassword(pw); return; }
                RunRemove();
            });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            Shown += delegate { pw.Box.Focus(); };
            if (IsHandleCreated) BeginInvoke((Action)(() => pw.Box.Focus()));
        }

        void RunRemove()
        {
            ResetContent();
            AddHeading("Removing…", Ico.Pc, Status.Info);
            var steps = AddControl(new StepList("Stopping it", "Removing its rules and firewall entry", "Deleting its files"), Sp.X16);
            FinishContent();
            ControlBox = false;
            Task.Run(() =>
            {
                try
                {
                    Installer.UninstallCore(i => steps.SetCurrent(i));
                    steps.SetCurrent(3);
                    Ui(() =>
                    {
                        result = 0;
                        ControlBox = true;
                        ResetContent();
                        AddHeading("Removed from this PC", Ico.Check, Status.Success);
                        AddText("OfficeSight no longer runs here. You can delete the setup file too.");
                        var done = AddAction("Done", ButtonKind.Tinted, DialogResult.OK, delegate { Close(); });
                        AcceptButton = done;
                        CancelButton = done;
                        FinishContent();
                    });
                }
                catch (Exception ex)
                {
                    steps.Fail();
                    Ui(() => Failed("Removing didn't finish", ex.Message));
                }
            });
        }

        void WrongPassword(TextField field)
        {
            wrongTries++;
            if (wrongTries >= 5)
            {
                result = 5;
                Failed("Too many wrong passwords", "Ask your administrator for the office password, then run setup again.");
                return;
            }
            ShowError("That isn't the office password. Ask your administrator for it.");
            field.Box.SelectAll();
            field.Box.Focus();
        }

        void Ui(Action a)
        {
            try { if (!IsDisposed) BeginInvoke(a); } catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!ControlBox) { e.Cancel = true; return; } // never stop half-way through
            base.OnFormClosing(e);
        }
    }

    /// <summary>A checklist of steps: done (check), current (spinning arc), waiting (ring). Thread-safe.</summary>
    sealed class StepList : Card
    {
        readonly string[] steps;
        volatile int current = -1;
        volatile bool failed;
        float angle;
        bool spinning;

        public StepList(params string[] steps)
        {
            this.steps = steps;
            Tone = CardTone.Section;
            Radius = Shape.Section;
            Padding = new Padding(Sp.X16);
            Height = Sp.X16 * 2 + steps.Length * UiUtil.S(32);
            AccessibleRole = AccessibleRole.List;
        }

        public void SetCurrent(int i)
        {
            current = i;
            try { BeginInvoke((Action)(() => { AccessibleDescription = i < steps.Length ? "Now: " + steps[i] : "All done"; Invalidate(); Spin(); })); } catch { }
        }

        public void Fail()
        {
            failed = true;
            try { BeginInvoke((Action)Invalidate); } catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Spin();
        }

        void Spin()
        {
            if (spinning || Theme.ReduceMotion) return;
            spinning = true;
            Motion.Run(dt =>
            {
                angle = (angle + dt * 360f) % 360f;
                bool more = !IsDisposed && !failed && current < steps.Length;
                if (!IsDisposed) Invalidate();
                if (!more) spinning = false;
                return more;
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int row = UiUtil.S(32), d = UiUtil.S(18);
            for (int i = 0; i < steps.Length; i++)
            {
                int y = Sp.X16 + i * row;
                var circle = new RectangleF(Sp.X16, y + (row - d) / 2f, d, d);
                bool done = i < current;
                bool now = i == current && !failed;
                Color text = c.OnSurface;
                if (done)
                {
                    using (var b = new SolidBrush(c.Success)) g.FillEllipse(b, circle);
                    TextRenderer.DrawText(g, Ico.Check, Theme.IconFont(7.5f), Rectangle.Round(circle), c.IsDark ? c.SuccessWash : Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                else if (now)
                {
                    using (var p = new Pen(c.OutlineVariant, UiUtil.S(2))) g.DrawEllipse(p, circle);
                    using (var p = new Pen(c.Primary, UiUtil.S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(p, circle, Theme.ReduceMotion ? -90 : angle, 100);
                }
                else if (i == current && failed)
                {
                    using (var b = new SolidBrush(c.Urgent)) g.FillEllipse(b, circle);
                    TextRenderer.DrawText(g, "!", Theme.BodyStrong, Rectangle.Round(circle), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                else
                {
                    using (var p = new Pen(c.Outline, 1.5f)) g.DrawEllipse(p, circle);
                    text = c.OnSurfaceVariant;
                }
                TextRenderer.DrawText(g, steps[i], now ? Theme.BodyStrong : Theme.Body, new Rectangle(Sp.X16 + d + Sp.X12, y, Width - Sp.X48 - d, row), text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}
