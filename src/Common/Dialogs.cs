using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OfficeConnect
{
    /// <summary>
    /// Base for every window: theme fonts and colours, dark/light title bar, live theme changes, and the
    /// ambient wash (cached as one bitmap, so transparent children cost a copy rather than a gradient).
    /// </summary>
    public class ThemedForm : Form
    {
        protected bool UseWash = true;
        Bitmap washCache;

        public ThemedForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            Icon = UiUtil.AppIcon;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.C.Surface;
            ForeColor = Theme.C.OnSurface;
            Theme.Changed += ThemeChanged;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.StyleWindow(Handle, false);
        }

        protected override void OnLoad(EventArgs e)
        {
            Theme.Apply(this);
            base.OnLoad(e);
        }

        void ThemeChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { try { BeginInvoke((Action)(() => ThemeChanged(sender, e))); } catch { } return; }
            DropCache();
            BackColor = UseWash ? Theme.C.Surface : Theme.C.SurfaceHigh;
            ForeColor = Theme.C.OnSurface;
            Theme.Apply(this);
            Theme.StyleWindow(Handle, false);
            OnThemeChanged();
            Invalidate(true);
        }

        /// <summary>Screens that cache colours or bitmaps refresh them here.</summary>
        protected virtual void OnThemeChanged() { }

        void DropCache()
        {
            if (washCache != null) { washCache.Dispose(); washCache = null; }
        }

        protected override void OnResize(EventArgs e)
        {
            if (washCache != null && washCache.Size != ClientSize) DropCache();
            base.OnResize(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!UseWash)
            {
                using (var b = new SolidBrush(Theme.C.SurfaceHigh)) e.Graphics.FillRectangle(b, e.ClipRectangle);
                return;
            }
            var size = ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            if (washCache == null)
            {
                washCache = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(washCache)) Theme.PaintWash(g, new Rectangle(Point.Empty, size), new Rectangle(Point.Empty, size));
            }
            e.Graphics.DrawImage(washCache, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
        }

        /// <summary>Paints the window's wash into a child's background, for scrolling panels that can't be transparent.</summary>
        public void PaintWashFor(Control child, Graphics g, Rectangle clip)
        {
            var origin = PointToClient(child.PointToScreen(Point.Empty));
            var state = g.Save();
            g.TranslateTransform(-origin.X, -origin.Y);
            var area = new Rectangle(clip.X + origin.X, clip.Y + origin.Y, clip.Width, clip.Height);
            var pe = new PaintEventArgs(g, area);
            OnPaintBackground(pe);
            g.Restore(state);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.Changed -= ThemeChanged;
                DropCache();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>A scrolling area that shows the window's wash behind its children and repaints cleanly while scrolling.</summary>
    public class WashPanel : FlowLayoutPanel, IThemed
    {
        public WashPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            BackColor = Theme.C.Surface;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var f = FindForm() as ThemedForm;
            if (f != null) f.PaintWashFor(this, e.Graphics, e.ClipRectangle);
            else base.OnPaintBackground(e);
        }

        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }
    }

    /// <summary>
    /// The dialog layout every window of this kind shares: 24 padding, heading, text, labelled fields,
    /// an error line that shakes, and a trailing action row with one tinted action.
    /// Dialogs are large glass: an opaque surface; inner sections are tonal.
    /// </summary>
    public class DialogForm : ThemedForm
    {
        protected int Y;
        protected readonly int Pad;
        protected readonly int ContentWidth;
        readonly List<GButton> actions = new List<GButton>();
        Label errorLabel;
        bool laidOut;
        protected bool hasInput;

        public DialogForm(string title, int width)
        {
            UseWash = false;
            BackColor = Theme.C.SurfaceHigh;
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Pad = Sp.X24;
            ClientSize = new Size(UiUtil.S(width), UiUtil.S(200));
            ContentWidth = ClientSize.Width - 2 * Pad;
            Y = Pad;
        }

        /// <summary>Heading with an optional status badge (glyph in a tonal circle).</summary>
        public void AddHeading(string text, string glyph = null, Status status = Status.Info)
        {
            int x = Pad;
            int badge = UiUtil.S(40);
            if (glyph != null && Theme.HasIcons)
            {
                var b = new Badge(glyph, status) { Location = new Point(Pad, Y), Size = new Size(badge, badge) };
                Controls.Add(b);
                x += badge + Sp.X12;
            }
            int w = ClientSize.Width - Pad - x;
            int h = TextRenderer.MeasureText(text, Theme.Title, new Size(w, 0), TextFormatFlags.WordBreak).Height;
            var l = new Label { Text = text, Font = Theme.Title, AutoSize = false, UseMnemonic = false, BackColor = Color.Transparent };
            int rowH = glyph != null && Theme.HasIcons ? Math.Max(badge, h) : h;
            l.Bounds = new Rectangle(x, Y + (rowH - h) / 2, w, h);
            Controls.Add(l);
            Y += rowH + Sp.X12;
        }

        public Label AddText(string text, bool muted = true, Font font = null)
        {
            font = font ?? Theme.Body;
            int h = TextRenderer.MeasureText(text, font, new Size(ContentWidth, 0), TextFormatFlags.WordBreak).Height;
            var l = new Label
            {
                Text = text, Font = font, AutoSize = false, UseMnemonic = false, BackColor = Color.Transparent,
                Bounds = new Rectangle(Pad, Y, ContentWidth, h + UiUtil.S(2)), Tag = muted ? "muted" : null
            };
            Controls.Add(l);
            Y += l.Height + Sp.X16;
            return l;
        }

        /// <summary>Visible label above a field (never a placeholder in its place).</summary>
        public T AddField<T>(string label, T field) where T : Control
        {
            var l = new Label
            {
                Text = label, Font = Theme.Label, AutoSize = false, UseMnemonic = false, BackColor = Color.Transparent,
                Bounds = new Rectangle(Pad, Y, ContentWidth, TextRenderer.MeasureText(label, Theme.Label).Height), Tag = "muted"
            };
            Controls.Add(l);
            Y += l.Height + Sp.X4;
            hasInput = true;
            field.AccessibleName = label;
            var tf = field as TextField;
            if (tf != null) tf.Box.AccessibleName = label;
            return AddControl(field, Sp.X16);
        }

        public T AddControl<T>(T c, int gapAfter) where T : Control
        {
            c.Location = new Point(Pad, Y);
            if (c.Width <= 0 || c.Width > ContentWidth || c is TextField || c is Card || c is CapsuleProgress) c.Width = ContentWidth;
            Controls.Add(c);
            Y += c.Height + gapAfter;
            return c;
        }

        public void AddGap(int px) { Y += px; }

        /// <summary>Adds an action button. Add the primary (tinted) one first; actions line up trailing, in order.</summary>
        public GButton AddAction(string text, ButtonKind kind, DialogResult result, EventHandler click = null)
        {
            var b = new GButton(text, null, kind) { DialogResult = result };
            b.Width = Math.Max(b.Width, UiUtil.S(96));
            if (click != null) b.Click += click;
            actions.Add(b);
            Controls.Add(b);
            if (kind == ButtonKind.Tinted || kind == ButtonKind.Danger) { if (AcceptButton == null) AcceptButton = b; }
            if (result == DialogResult.Cancel) CancelButton = b;
            return b;
        }

        /// <summary>Error text with an icon; a short decaying shake unless motion is reduced.</summary>
        public void ShowError(string text)
        {
            if (errorLabel == null) return;
            errorLabel.Text = (Theme.HasIcons ? "" : "! ") + text;
            errorLabel.Visible = true;
            errorLabel.Invalidate();
            if (Theme.ReduceMotion) return;
            int home = Pad;
            float t = 0;
            Motion.Run(dt =>
            {
                t += dt;
                if (errorLabel.IsDisposed) return false;
                if (t >= 0.36f) { errorLabel.Left = home; return false; }
                float amp = UiUtil.S(8) * (1 - t / 0.36f);
                errorLabel.Left = home + (int)(Math.Sin(t * Math.PI * 2 * 7) * amp);
                return true;
            });
        }

        public void ClearError() { if (errorLabel != null) errorLabel.Text = ""; }

        /// <summary>Clears the dialog so a multi-step window can build its next step in place.</summary>
        protected void ResetContent()
        {
            SuspendLayout();
            var old = new List<Control>();
            foreach (Control c in Controls) old.Add(c);
            Controls.Clear();
            foreach (var c in old) c.Dispose();
            actions.Clear();
            errorLabel = null;
            hasInput = false;
            laidOut = false;
            AcceptButton = null;
            CancelButton = null;
            Y = Pad;
        }

        /// <summary>Finishes a step built after ResetContent: lays out actions, sizes the window, keeps it centred.</summary>
        protected void FinishContent()
        {
            var centre = new Point(Left + Width / 2, Top + Height / 2);
            LayoutContent();
            Theme.Apply(this);
            ResumeLayout();
            var wa = Screen.FromPoint(centre).WorkingArea;
            Location = new Point(Math.Max(wa.Left, centre.X - Width / 2), Math.Max(wa.Top, Math.Min(centre.Y - Height / 2, wa.Bottom - Height)));
            foreach (Control c in Controls) c.Invalidate();
        }

        protected override void OnLoad(EventArgs e)
        {
            LayoutContent();
            base.OnLoad(e);
        }

        void LayoutContent()
        {
            if (!laidOut)
            {
                laidOut = true;
                // Only dialogs that take input keep a line free for errors, so nothing jumps when one appears.
                if (hasInput)
                {
                    errorLabel = new ErrorLine { Bounds = new Rectangle(Pad, Y - Sp.X8, ContentWidth, UiUtil.S(24)) };
                    Controls.Add(errorLabel);
                    Y += UiUtil.S(24);
                }
                else Y += Sp.X8;
                int bh = Shape.ControlHeight;
                int x = ClientSize.Width - Pad;
                for (int i = actions.Count - 1; i >= 0; i--)
                {
                    var b = actions[i];
                    x -= b.Width;
                    b.Location = new Point(x, Y);
                    x -= Sp.X8;
                }
                ClientSize = new Size(ClientSize.Width, Y + (actions.Count > 0 ? bh + Pad : 0));
                if (Owner == null && StartPosition == FormStartPosition.CenterParent) StartPosition = FormStartPosition.CenterScreen;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Materialize: a quick opacity ramp (instant when motion is reduced).
            if (!Theme.ReduceMotion)
            {
                Opacity = 0.01;
                Motion.Tween(Motion.Short, t => { if (!IsDisposed) Opacity = 0.01 + 0.99 * t; });
            }
        }

        sealed class ErrorLine : Label, IThemed
        {
            public ErrorLine()
            {
                SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
                BackColor = Color.Transparent;
                AutoSize = false;
                UseMnemonic = false;
                AccessibleRole = AccessibleRole.Alert;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (string.IsNullOrEmpty(Text)) return;
                var col = Palette.Readable(Theme.C.Error, Theme.C.SurfaceHigh, 4.5);
                int x = 0;
                if (Theme.HasIcons)
                {
                    TextRenderer.DrawText(e.Graphics, Ico.Error, Theme.IconFont(10f), new Rectangle(0, 0, UiUtil.S(20), Height), col,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                    x = UiUtil.S(24);
                }
                TextRenderer.DrawText(e.Graphics, Text, Theme.Body, new Rectangle(x, 0, Width - x, Height), col,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }

    /// <summary>Glyph in a tonal circle; status colour paired with the glyph (never colour alone).</summary>
    public sealed class Badge : Control, IThemed
    {
        readonly string glyph;
        public Status Status;

        public Badge(string glyph, Status status)
        {
            this.glyph = glyph;
            Status = status;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color wash = c.StatusWash(Status), fg = Palette.Readable(c.StatusColor(Status), wash, 3);
            using (var b = new SolidBrush(wash)) g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
            if (Theme.HighContrast) using (var p = new Pen(c.OnSurface, 1.5f)) g.DrawEllipse(p, 0.75f, 0.75f, Width - 2.5f, Height - 2.5f);
            TextRenderer.DrawText(g, glyph, Theme.IconFont(Height > UiUtil.S(48) ? 20f : 12f), ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Confirm and info dialogs that replace the plain Windows message box.</summary>
    public static class Ask
    {
        /// <summary>Returns true when the person chose the action. The action names the verb ("Lock 5 PCs").</summary>
        public static bool Confirm(IWin32Window owner, string heading, string text, string action, bool danger = false)
        {
            using (var d = new DialogForm(Const.Product, 440))
            {
                d.AddHeading(heading, danger ? Ico.Warning : Ico.Help, danger ? Status.Caution : Status.Info);
                if (!string.IsNullOrEmpty(text)) d.AddText(text);
                d.AddAction(action, danger ? ButtonKind.Danger : ButtonKind.Tinted, DialogResult.OK);
                d.AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
                if (owner == null) d.TopMost = true;
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        public static void Info(IWin32Window owner, string heading, string text, Status status = Status.Info)
        {
            using (var d = new DialogForm(Const.Product, 440))
            {
                string glyph = status == Status.Success ? Ico.Check : status == Status.Urgent ? Ico.Error : status == Status.Caution ? Ico.Warning : Ico.Info;
                d.AddHeading(heading, glyph, status);
                if (!string.IsNullOrEmpty(text)) d.AddText(text);
                var ok = d.AddAction("Close", ButtonKind.Tonal, DialogResult.OK);
                d.CancelButton = ok;
                d.AcceptButton = ok;
                if (owner == null) d.TopMost = true;
                d.ShowDialog(owner);
            }
        }

        public static void Problem(IWin32Window owner, string heading, string text)
        {
            Info(owner, heading, text, Status.Urgent);
        }
    }

    /// <summary>Asks for the office password (once, or twice to confirm a new one).</summary>
    public sealed class PasswordDialog : DialogForm
    {
        readonly TextField first;
        readonly TextField second;
        public string Password { get; private set; }
        readonly bool confirming, mayBeExisting;

        /// <param name="mayBeExisting">The office may already use a password from an older version (8 to 11 characters): allow it after a warning.</param>
        public PasswordDialog(string title, string explanation, bool confirm, bool mayBeExisting = false) : base(title, 440)
        {
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            AddHeading(title, Ico.Lock, Status.Info);
            AddText(explanation);
            first = AddField(confirm ? "New office password" : "Office password", new TextField(false, true));
            if (confirm) second = AddField("Type it again", new TextField(false, true));
            confirming = confirm;
            this.mayBeExisting = mayBeExisting;
            AddText(confirm ? "At least " + Const.MinNewPasswordLength + " characters; a short sentence is easy to remember. Every PC in the office uses the same password."
                            : "Every PC in the office uses the same password.", true, Theme.Small);
            AddAction(confirm ? "Save password" : "Continue", ButtonKind.Tinted, DialogResult.None, delegate { Accept(); });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
            first.Box.TextChanged += delegate { ClearError(); };
            if (second != null) second.Box.TextChanged += delegate { ClearError(); };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            first.Box.Focus();
        }

        void Accept()
        {
            string p = first.Text;
            if (p.Length < 8) { ShowError("Use at least " + (confirming ? Const.MinNewPasswordLength : 8) + " characters."); first.Box.Focus(); return; }
            if (second != null && second.Text != p) { ShowError("The two passwords are different. Type them again."); second.Box.Focus(); return; }
            if (confirming && p.Length < Const.MinNewPasswordLength)
            {
                // Anyone who can reach a computer can try guesses offline, so a new password must be long.
                if (!mayBeExisting) { ShowError("Use at least " + Const.MinNewPasswordLength + " characters."); first.Box.Focus(); return; }
                if (!Ask.Confirm(this, "Short password", "Passwords under " + Const.MinNewPasswordLength + " characters can be guessed. Use this one only if your office computers already use it; otherwise choose a longer one and set it on every computer.", "Use it anyway", true))
                { first.Box.Focus(); return; }
            }
            Password = p;
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Single-field text prompt.</summary>
    public sealed class TextPrompt : DialogForm
    {
        readonly TextField box;
        public string Value { get { return box.Text; } }
        public bool Required = true;

        public TextPrompt(string title, string label, string initial, bool multiline, string okText) : base(title, 460)
        {
            AddHeading(title, multiline ? Ico.Message : Ico.Pc, Status.Info);
            box = AddField(label, new TextField(multiline, false));
            box.Text = initial ?? "";
            if (multiline) box.Box.AcceptsReturn = true;
            AddAction(okText, ButtonKind.Tinted, DialogResult.None, delegate
            {
                if (Required && box.Text.Trim().Length == 0) { ShowError("Type something first."); box.Box.Focus(); return; }
                DialogResult = DialogResult.OK;
            });
            AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
            if (multiline) AcceptButton = null;
            box.Box.TextChanged += delegate { ClearError(); };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            box.Box.Focus();
            box.Box.SelectionStart = box.Box.TextLength;
        }
    }
}
