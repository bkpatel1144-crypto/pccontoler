using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OfficeConnect
{
    /// <summary>Segoe Fluent Icons / MDL2 glyphs used across the apps (monochrome, scale with text).</summary>
    public static class Ico
    {
        public const string Add = "", Search = "", Refresh = "", People = "", Chart = "",
            Shield = "", Folder = "", Log = "", Settings = "", View = "", Control = "",
            Message = "", Lock = "", Unlock = "", Power = "", Send = "", Upload = "",
            Download = "", Up = "", Back = "", Forward = "", Calendar = "", Pc = "",
            Help = "", Close = "", Check = "", Warning = "", Info = "", Keyboard = "",
            More = "", Save = "", Export = "", Picture = "", Clock = "", Desktop = "",
            Usb = "", Apps = "", Globe = "", Camera = "", Minus = "", Plus = "",
            Admin = "", Error = "", Inbox = "", Exit = "";
        public const string ChevronDown = "\uE70D", ChevronRight = "\uE76C", Laptop = "\uE7F8", Phone = "\uE8EA", Printer = "\uE749",
            Wifi = "\uE701", Bell = "\uEA8F", Tag = "\uE8EC", Link = "\uE71B", Unknown = "\uE9CE", Copy = "\uE8C8", Edit = "\uE70F";
    }

    public enum ButtonKind { Glass, Tinted, Tonal, Plain, Danger }

    /// <summary>
    /// Capsule button. Glass kind lives inside a GlassGroup; Tinted is the one primary action of a surface;
    /// Tonal and Plain are for content and dialogs. Presses scale on a spring; focus ring for the keyboard.
    /// </summary>
    public class GButton : Control, IThemed, IButtonControl
    {
        public ButtonKind Kind = ButtonKind.Glass;
        string glyph;
        bool toggled;
        Status? statusTint;
        bool hover, down;
        readonly Spring scale = new Spring(1f, 1500, 1f);
        public bool IconOnly;
        public DialogResult DialogResult { get; set; }
        readonly ToolTip tip = new ToolTip();

        public GButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            BackColor = Color.Transparent;
            Height = Shape.ControlHeight;
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
        }

        public GButton(string text, string glyph, ButtonKind kind) : this()
        {
            Text = text;
            this.glyph = glyph;
            Kind = kind;
            AutoWidth();
        }

        public string Glyph { get { return glyph; } set { glyph = value; AutoWidth(); Invalidate(); } }
        /// <summary>Draws a thin border while not toggled, so an "off" chip still reads as a button on any card.</summary>
        public bool Outlined;
        public bool Toggled { get { return toggled; } set { toggled = value; AccessibleDescription = value ? "on" : "off"; Invalidate(); } }
        public Status? StatusTint { get { return statusTint; } set { statusTint = value; Invalidate(); } }

        public string Tooltip
        {
            set { tip.SetToolTip(this, value); if (string.IsNullOrEmpty(AccessibleName)) AccessibleName = value; }
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; AutoWidth(); Invalidate(); }

        public void AutoWidth()
        {
            int w = Sp.X16 * 2;
            bool hasGlyph = !string.IsNullOrEmpty(glyph) && Theme.HasIcons;
            if (hasGlyph) w += UiUtil.S(16);
            if (!IconOnly && !string.IsNullOrEmpty(Text))
            {
                w += TextRenderer.MeasureText(Text, Theme.Body).Width - UiUtil.S(6);
                if (hasGlyph) w += Sp.X8;
            }
            if (IconOnly || string.IsNullOrEmpty(Text)) w = Shape.ControlHeight;
            Width = Math.Max(w, Shape.ControlHeight);
        }

        public void NotifyDefault(bool value) { }
        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; Focus(); Animate(0.96f, true); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (down) { down = false; Animate(1f, false); }
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Animate(0.96f, true);
                Animate(1f, false);
                PerformClick();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (DialogResult != DialogResult.None)
            {
                var f = FindForm();
                if (f != null) f.DialogResult = DialogResult;
            }
        }

        bool animating;

        void Animate(float to, bool press)
        {
            if (Theme.ReduceMotion) { scale.Value = 1f; Invalidate(); return; }
            if (press) Spring.Press(scale); else Spring.Release(scale);
            scale.Target = to;
            if (animating) return;
            animating = true;
            Motion.Run(dt =>
            {
                bool more = scale.Step(dt);
                if (!IsDisposed) Invalidate();
                if (!more) animating = false;
                return more && !IsDisposed;
            });
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            if (scale.Value != 1f)
            {
                float s = scale.Value;
                g.TranslateTransform(Width / 2f, Height / 2f);
                g.ScaleTransform(s, s);
                g.TranslateTransform(-Width / 2f, -Height / 2f);
            }

            Color fill = Color.Empty, text = c.OnSurface, outline = Color.Empty;
            switch (Kind)
            {
                case ButtonKind.Tinted:
                    fill = c.Primary;      // solid black (white in dark mode), like the website's buttons
                    text = c.OnPrimary;
                    break;
                case ButtonKind.Tonal:
                    fill = Card.OnSection(Parent) ? c.SurfaceHigh : c.SurfaceContainer;
                    break;
                case ButtonKind.Danger:
                    fill = c.UrgentWash;
                    text = Palette.Readable(c.Urgent, fill, 4.5);
                    break;
            }
            if (toggled)
            {
                fill = c.Primary;
                text = c.OnPrimary;
            }
            if (statusTint.HasValue)
            {
                fill = c.StatusWash(statusTint.Value);
                text = Palette.Readable(c.StatusColor(statusTint.Value), fill, 4.5);
            }
            if (Outlined && !toggled) outline = c.Outline;
            if (!Enabled && (toggled || Kind == ButtonKind.Tinted)) fill = Palette.Blend(fill, c.Surface, 0.6);
            if (Theme.HighContrast && Kind != ButtonKind.Glass && !toggled) outline = c.OnSurface;

            using (var path = Shape.Round(r, Shape.Capsule(r)))
            {
                if (fill != Color.Empty)
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (Enabled && (hover || down))
                {
                    double o = down ? 0.10 : 0.05;
                    using (var b = new SolidBrush(Palette.Alpha(toggled || (Kind == ButtonKind.Tinted && !statusTint.HasValue) ? c.OnPrimary : c.OnSurface, o * (Kind == ButtonKind.Tinted ? 2 : 1)))) g.FillPath(b, path);
                }
                if (outline != Color.Empty)
                    using (var p = new Pen(outline, 1.5f)) g.DrawPath(p, path);
                if (Focused && ShowFocusCues)
                {
                    var fr = new RectangleF(1.5f, 1.5f, Width - 3, Height - 3);
                    using (var fp = Shape.Round(fr, Shape.Capsule(fr)))
                    using (var p = new Pen(c.Primary, UiUtil.S(2))) g.DrawPath(p, fp);
                }
            }

            if (!Enabled) text = Palette.Alpha(text, 0.45);
            g.ResetTransform();
            bool hasGlyph = !string.IsNullOrEmpty(glyph) && Theme.HasIcons;
            bool showText = !IconOnly && !string.IsNullOrEmpty(Text);
            var tf = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int textW = showText ? TextRenderer.MeasureText(g, Text, Theme.Body, Size, tf).Width : 0;
            int glyphW = hasGlyph ? UiUtil.S(16) : 0;
            int gap = hasGlyph && showText ? Sp.X8 - UiUtil.S(2) : 0;
            int total = glyphW + gap + textW;
            int x = Math.Max(Sp.X8, (Width - total) / 2);
            float sc = scale.Value;
            if (hasGlyph)
            {
                var gr = new Rectangle(x, 0, glyphW, Height);
                if (sc != 1f) gr = Scale(gr, sc);
                TextRenderer.DrawText(g, glyph, Theme.IconFont(10.5f), gr, text, TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if (showText)
            {
                var tr = new Rectangle(x + glyphW + gap, 0, Math.Min(textW, Width - x - glyphW - gap - Sp.X8 + UiUtil.S(4)), Height);
                if (sc != 1f) tr = Scale(tr, sc);
                TextRenderer.DrawText(g, Text, Theme.Body, tr, text, tf);
            }
        }

        Rectangle Scale(Rectangle r, float s)
        {
            float cx = Width / 2f, cy = Height / 2f;
            return Rectangle.Round(new RectangleF(cx + (r.X - cx) * s, cy + (r.Y - cy) * s, r.Width * s, r.Height * s));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Glass capsule that groups neighbouring controls into one shape with one shadow (Apple's container).</summary>
    public class GlassGroup : Control, IThemed
    {
        public Glass.Size GlassSize = Glass.Size.Small;
        public bool Tinted;

        public GlassGroup()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            int m = Glass.ShadowMargin(GlassSize);
            Padding = new Padding(m + Shape.GroupPad, m + Shape.GroupPad, m + Shape.GroupPad, m + Shape.GroupPad);
            Height = Shape.GroupHeight + 2 * m;
            Margin = new Padding(0, 0, Sp.X12 - 2 * m > 0 ? Sp.X12 - 2 * m : 0, 0);
        }

        public T Add<T>(T c) where T : Control
        {
            Controls.Add(c);
            Relayout();
            return c;
        }

        public GButton AddButton(string text, string glyph, EventHandler click, string tooltip = null)
        {
            var b = new GButton(text, glyph, ButtonKind.Glass);
            if (click != null) b.Click += click;
            if (tooltip != null) b.Tooltip = tooltip;
            return Add(b);
        }

        public GButton AddIcon(string glyph, string name, EventHandler click)
        {
            var b = new GButton("", glyph, ButtonKind.Glass) { IconOnly = true, AccessibleName = name };
            b.Tooltip = name;
            b.AutoWidth();
            if (click != null) b.Click += click;
            return Add(b);
        }

        /// <summary>Removes every button (for toolbars that change with a tab).</summary>
        public void Clear()
        {
            var old = Controls.Cast<Control>().ToList();
            Controls.Clear();
            foreach (var c in old) c.Dispose();
            Relayout();
        }

        public void Relayout()
        {
            int x = Padding.Left;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                c.Location = new Point(x, Padding.Top + (Shape.ControlHeight - c.Height) / 2);
                x += c.Width + UiUtil.S(2);
            }
            Width = x - UiUtil.S(2) + Padding.Right;
        }

        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            e.Control.SizeChanged += delegate { Relayout(); };
            e.Control.VisibleChanged += delegate { Relayout(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int m = Glass.ShadowMargin(GlassSize);
            var shape = new RectangleF(m, m, Width - 2 * m, Height - 2 * m);
            if (Parent is Card)
            {
                // No glass in the content layer: on a card the group is a tonal capsule.
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = Shape.Round(shape, Shape.Capsule(shape)))
                {
                    using (var b = new SolidBrush(Card.OnSection(this) ? Theme.C.SurfaceHigh : Theme.C.SurfaceContainer)) g.FillPath(b, p);
                    using (var pen = new Pen(Theme.HighContrast ? Theme.C.OnSurface : Theme.C.OutlineVariant)) g.DrawPath(pen, p);
                }
                return;
            }
            Glass.Paint(e.Graphics, shape, Shape.Capsule(shape), GlassSize, Tinted);
        }
    }

    /// <summary>Single-select control: segments on glass with the sliding selection pill.</summary>
    public class Segmented : Control, IThemed
    {
        readonly List<string> items = new List<string>();
        int selected;
        readonly Spring pillX = new Spring(0, 500, 0.78f);
        readonly Spring pillW = new Spring(0, 500, 0.78f);
        bool animating;
        int hoverIndex = -1;
        public event EventHandler SelectedChanged;

        public Segmented(params string[] segments)
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            items.AddRange(segments);
            int m = Glass.ShadowMargin(Glass.Size.Small);
            Height = Shape.GroupHeight + 2 * m;
            int w = 2 * m + 2 * Shape.GroupPad;
            foreach (var s in items) w += SegWidth(s);
            Width = w;
            TabStop = true;
            AccessibleRole = AccessibleRole.PageTabList;
            Cursor = Cursors.Hand;
            var r = SegRect(0);
            pillX.Value = pillX.Target = r.X;
            pillW.Value = pillW.Target = r.Width;
        }

        int SegWidth(string s) { return TextRenderer.MeasureText(s, Theme.Body).Width + Sp.X24; }

        Rectangle SegRect(int i)
        {
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int x = m + Shape.GroupPad;
            for (int k = 0; k < i; k++) x += SegWidth(items[k]);
            return new Rectangle(x, m + Shape.GroupPad, SegWidth(items[i]), Shape.ControlHeight);
        }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                value = Math.Max(0, Math.Min(items.Count - 1, value));
                if (value == selected) return;
                selected = value;
                var r = SegRect(selected);
                Spring.Select(pillX); Spring.Select(pillW);
                pillX.Target = r.X;
                pillW.Target = r.Width;
                AccessibilityNotifyClients(AccessibleEvents.Selection, selected);
                if (!animating)
                {
                    animating = true;
                    Motion.Run(dt =>
                    {
                        bool a = pillX.Step(dt), b = pillW.Step(dt);
                        if (!IsDisposed) Invalidate();
                        animating = a || b;
                        return animating && !IsDisposed;
                    });
                }
                var h = SelectedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            for (int i = 0; i < items.Count; i++) if (SegRect(i).Contains(e.Location)) { SelectedIndex = i; break; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = -1;
            for (int i = 0; i < items.Count; i++) if (SegRect(i).Contains(e.Location)) h = i;
            if (h != hoverIndex) { hoverIndex = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) SelectedIndex = selected - 1;
            else if (e.KeyCode == Keys.Right) SelectedIndex = selected + 1;
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            var shape = new RectangleF(m, m, Width - 2 * m, Height - 2 * m);
            Glass.Paint(g, shape, Shape.Capsule(shape), Glass.Size.Small, false);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pill = new RectangleF(pillX.Value, m + Shape.GroupPad, pillW.Value, Shape.ControlHeight);
            using (var p = Shape.Round(pill, Shape.Capsule(pill)))
            using (var b = new SolidBrush(c.Primary)) g.FillPath(b, p);
            for (int i = 0; i < items.Count; i++)
            {
                var r = SegRect(i);
                bool sel = i == selected;
                if (!sel && i == hoverIndex)
                    using (var p = Shape.Round(r, Shape.Capsule(r)))
                    using (var b = new SolidBrush(Palette.Alpha(c.OnSurface, 0.05))) g.FillPath(b, p);
                // Label colour follows the pill as it slides.
                bool under = pill.Left < r.Right - r.Width / 2 && pill.Right > r.Left + r.Width / 2;
                TextRenderer.DrawText(g, items[i], Theme.Body, r, under ? c.OnPrimary : c.OnSurface,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            if (Focused && ShowFocusCues)
            {
                var fr = new RectangleF(shape.X + 1, shape.Y + 1, shape.Width - 2, shape.Height - 2);
                using (var p = Shape.Round(fr, Shape.Capsule(fr)))
                using (var pen = new Pen(c.Primary, UiUtil.S(2))) g.DrawPath(pen, p);
            }
        }
    }

    public enum CardTone { Card, Section, Dark }

    /// <summary>Content surface: tonal fill, hairline outline, no elevation.</summary>
    public class Card : Panel, IThemed, IThemedHost
    {
        public CardTone Tone = CardTone.Card;
        public int Radius;
        public bool Hoverable;
        bool hover;

        public Card()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Radius = Shape.Card;
            Padding = new Padding(Sp.X12);
        }

        public Color Fill
        {
            get
            {
                var c = Theme.C;
                switch (Tone)
                {
                    case CardTone.Section: return c.SurfaceContainer;
                    case CardTone.Dark: return Color.FromArgb(18, 18, 20);
                    default: return c.SurfaceHigh;
                }
            }
        }

        public Color ChildBackColor { get { return Fill; } }

        public int InnerRadius { get { return Shape.Inner(Radius, Math.Min(Padding.Left, Padding.Top)); } }

        /// <summary>True when c sits directly on a tonal section, so its own fill must step up a tone.</summary>
        public static bool OnSection(Control c)
        {
            var card = c == null ? null : c.Parent as Card;
            return card != null && card.Tone == CardTone.Section;
        }

        public void SetHover(bool h) { if (Hoverable && h != hover) { hover = h; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (var p = Shape.Round(r, Radius))
            {
                using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
                if (hover)
                    using (var b = new SolidBrush(Palette.Alpha(Theme.C.OnSurface, 0.04))) g.FillPath(b, p);
                if (Tone != CardTone.Dark)
                    using (var pen = new Pen(Theme.HighContrast ? Theme.C.OnSurface : Theme.C.OutlineVariant, Theme.HighContrast ? 1.5f : 1f))
                        g.DrawPath(pen, p);
            }
            base.OnPaint(e);
        }
    }

    /// <summary>Large glass panel for dialogs: the window's functional surface.</summary>
    public class GlassPanel : Panel, IThemed, IThemedHost
    {
        public GlassPanel()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        public Color ChildBackColor { get { return Theme.C.SurfaceHigh; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            int m = Glass.ShadowMargin(Glass.Size.Large);
            var shape = new RectangleF(m, m / 2f, Width - 2 * m, Height - 2 * m);
            Glass.Paint(e.Graphics, shape, Shape.Dialog, Glass.Size.Large, false);
            base.OnPaint(e);
        }
    }

    /// <summary>Status chip: tonal wash + dot + text. Content layer, not pressable.</summary>
    public class StatusChip : Control, IThemed
    {
        Status status = Status.Neutral;
        public bool ShowDot = true;

        public StatusChip()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Transparent;
            Height = UiUtil.S(24);
            AccessibleRole = AccessibleRole.StaticText;
        }

        public Status Status { get { return status; } set { status = value; Invalidate(); } }

        public void Set(Status s, string text)
        {
            if (status == s && Text == text) return;
            status = s;
            Text = text;
            AccessibleName = text;
            Width = TextRenderer.MeasureText(text, Theme.Label).Width + Sp.X12 + (ShowDot ? Sp.X12 : 0);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Color wash = c.StatusWash(status), fg = Palette.Readable(c.StatusColor(status), wash, 4.5);
            using (var p = Shape.Round(r, Shape.Capsule(r)))
            {
                using (var b = new SolidBrush(wash)) g.FillPath(b, p);
                if (Theme.HighContrast) using (var pen = new Pen(c.OnSurface, 1.5f)) g.DrawPath(pen, p);
            }
            int x = Sp.X8;
            if (ShowDot)
            {
                using (var b = new SolidBrush(fg)) g.FillEllipse(b, x, Height / 2f - UiUtil.S(3), UiUtil.S(6), UiUtil.S(6));
                x += Sp.X12 - UiUtil.S(2);
            }
            TextRenderer.DrawText(g, Text, Theme.Label, new Rectangle(x, 0, Width - x - UiUtil.S(4), Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>On/off switch with a label. Thumb moves on the release spring.</summary>
    public class Toggle : Control, IThemed
    {
        bool on;
        readonly Spring thumb = new Spring(0, 400, 0.7f);
        public event EventHandler CheckedChanged;

        public Toggle()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Height = UiUtil.S(32);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.CheckButton;
        }

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                AccessibleDescription = on ? "on" : "off";
                Spring.Release(thumb);
                thumb.Target = on ? 1 : 0;
                Motion.Run(dt => { bool m = thumb.Step(dt); if (!IsDisposed) Invalidate(); return m && !IsDisposed; });
                var h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e) { Focus(); Checked = !Checked; base.OnClick(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int tw = UiUtil.S(40), th = UiUtil.S(22);
            var track = new RectangleF(1, (Height - th) / 2f, tw, th);
            float t = thumb.Value;
            Color trackFill = Palette.Blend(c.SurfaceHighest, c.Primary, t);
            using (var p = Shape.Round(track, th / 2f))
            {
                using (var b = new SolidBrush(trackFill)) g.FillPath(b, p);
                using (var pen = new Pen(on ? c.Primary : c.Outline, 1f)) g.DrawPath(pen, p);
                if (Focused && ShowFocusCues) using (var pen = new Pen(c.Primary, UiUtil.S(2))) g.DrawPath(pen, p);
            }
            float d = th - UiUtil.S(8);
            float x = track.X + UiUtil.S(4) + (tw - UiUtil.S(8) - d) * t;
            using (var b = new SolidBrush(on ? c.OnPrimary : c.Outline)) g.FillEllipse(b, x, track.Y + UiUtil.S(4), d, d);
            TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(tw + Sp.X12, 0, Width - tw - Sp.X12, Height), c.OnSurface,
                TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>− value + number picker.</summary>
    public class Stepper : GlassGroup
    {
        int value, min, max;
        readonly Label label;
        public event EventHandler ValueChanged;

        public Stepper(int min, int max, int value)
        {
            this.min = min;
            this.max = max;
            AddIcon(Ico.Minus, "Less", delegate { Value = this.value - 1; });
            label = new Label
            {
                AutoSize = false, Width = UiUtil.S(44), Height = Shape.ControlHeight, TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent, Font = Theme.BodyStrong
            };
            Add(label);
            AddIcon(Ico.Plus, "More", delegate { Value = this.value + 1; });
            Value = value;
            AccessibleRole = AccessibleRole.SpinButton;
        }

        public int Value
        {
            get { return value; }
            set
            {
                value = Math.Max(min, Math.Min(max, value));
                bool changed = value != this.value;
                this.value = value;
                label.Text = value.ToString();
                label.ForeColor = Theme.C.OnSurface;
                AccessibleName = value.ToString();
                if (changed) { var h = ValueChanged; if (h != null) h(this, EventArgs.Empty); }
            }
        }
    }

    /// <summary>Text input in a rounded tonal container with a focus ring.</summary>
    public class TextField : Panel, IThemed, IThemedHost
    {
        public readonly TextBox Box;
        readonly bool multiline;

        public TextField(bool multiline = false, bool password = false)
        {
            this.multiline = multiline;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Multiline = multiline,
                UseSystemPasswordChar = password,
                Font = Theme.Body,
                BackColor = Theme.C.SurfaceContainer,
                ForeColor = Theme.C.OnSurface
            };
            if (multiline) Box.ScrollBars = ScrollBars.Vertical;
            Controls.Add(Box);
            Height = multiline ? UiUtil.S(96) : UiUtil.S(40);
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Cursor = Cursors.IBeam;
            Click += delegate { Box.Focus(); };
        }

        Color FieldFill { get { return Card.OnSection(this) ? Theme.C.SurfaceHigh : Theme.C.SurfaceContainer; } }
        public Color ChildBackColor { get { return FieldFill; } }
        public override string Text { get { return Box.Text; } set { Box.Text = value; } }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            Box.BackColor = FieldFill;
        }
        public string Hint { set { Box.AccessibleName = value; } }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        string placeholder;
        /// <summary>Grey text shown while the field is empty (single-line fields).</summary>
        public string Placeholder
        {
            get { return placeholder; }
            set
            {
                bool first = placeholder == null;
                placeholder = value;
                if (Box.IsHandleCreated) SendMessage(Box.Handle, 0x1501, (IntPtr)1, placeholder ?? "");
                else if (first) Box.HandleCreated += delegate { SendMessage(Box.Handle, 0x1501, (IntPtr)1, placeholder ?? ""); };
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int px = Sp.X12, py = multiline ? Sp.X8 : (Height - Box.PreferredHeight) / 2;
            Box.Location = new Point(px, py);
            Box.Size = new Size(Width - 2 * px, multiline ? Height - 2 * Sp.X8 : Box.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            float rad = multiline ? Shape.Inner(Shape.Section, Sp.X4) : Shape.Capsule(r);
            using (var p = Shape.Round(r, rad))
            {
                using (var b = new SolidBrush(FieldFill)) g.FillPath(b, p);
                bool focus = Box.Focused;
                using (var pen = new Pen(focus ? c.Primary : (Theme.HighContrast ? c.OnSurface : c.OutlineVariant), focus ? UiUtil.S(2) : 1f))
                    g.DrawPath(pen, p);
            }
        }
    }

    /// <summary>Thin capsule progress bar.</summary>
    public class CapsuleProgress : Control, IThemed
    {
        int value;

        public CapsuleProgress()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Height = UiUtil.S(6);
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        public int Value
        {
            get { return value; }
            set { value = Math.Max(0, Math.Min(100, value)); if (value != this.value) { this.value = value; AccessibleDescription = value + "%"; Invalidate(); } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var p = Shape.Round(r, Shape.Capsule(r)))
            using (var b = new SolidBrush(Theme.C.SurfaceHighest)) g.FillPath(b, p);
            if (value > 0)
            {
                var f = new RectangleF(0, 0, Math.Max(Height, (Width - 1) * value / 100f), Height - 1);
                using (var p = Shape.Round(f, Shape.Capsule(f)))
                using (var b = new SolidBrush(Theme.C.Primary)) g.FillPath(b, p);
            }
        }
    }

    /// <summary>Shimmer placeholder painter for first load.</summary>
    public static class Skeleton
    {
        public static void Paint(Graphics g, Rectangle r, float radius, float phase)
        {
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Shape.Round(r, radius))
            {
                using (var b = new SolidBrush(c.SurfaceContainer)) g.FillPath(b, p);
                if (Theme.ReduceMotion || r.Width < 4) return;
                float band = r.Width * 0.6f;
                float x = r.X - band + (r.Width + band) * phase;
                var br = new RectangleF(x, r.Y, band, r.Height);
                using (var lg = new LinearGradientBrush(new RectangleF(br.X - 1, br.Y, br.Width + 2, br.Height), Color.Transparent, Color.Transparent, 0f))
                {
                    var blend = new ColorBlend(3)
                    {
                        Colors = new[] { Palette.Alpha(c.SurfaceHighest, 0), Palette.Alpha(c.SurfaceHighest, 1), Palette.Alpha(c.SurfaceHighest, 0) },
                        Positions = new[] { 0f, 0.5f, 1f }
                    };
                    lg.InterpolationColors = blend;
                    var clip = g.Clip;
                    g.SetClip(p, CombineMode.Intersect);
                    g.FillRectangle(lg, br);
                    g.Clip = clip;
                }
            }
        }
    }

    /// <summary>Owner-drawn details list in theme colours, roomy rows, Windows dark scroll bars.</summary>
    public class ThemedList : ListView, IThemed
    {
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
        int hotIndex = -1;

        public ThemedList()
        {
            View = View.Details;
            FullRowSelect = true;
            OwnerDraw = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            DoubleBuffered = true;
            Font = Theme.Body;
            SmallImageList = new ImageList { ImageSize = new Size(1, UiUtil.S(32)) };
            BackColor = Theme.C.SurfaceHigh;
            ForeColor = Theme.C.OnSurface;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                bool dark = Theme.Dark && !Theme.HighContrast;
                SetWindowTheme(Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
                IntPtr header = SendMessage(Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero) SetWindowTheme(header, dark ? "DarkMode_ItemsView" : "ItemsView", null);
            }
            catch { }
            FillLastColumn();
        }

        bool filling;

        /// <summary>Stretches the last column to the edge, so the header has no unpainted strip on the right.</summary>
        void FillLastColumn()
        {
            if (filling || !IsHandleCreated || Columns.Count == 0) return;
            filling = true;
            try
            {
                int used = 0;
                for (int i = 0; i < Columns.Count - 1; i++) used += Columns[i].Width;
                var last = Columns[Columns.Count - 1];
                int room = ClientSize.Width - used;
                int min = TextRenderer.MeasureText(last.Text, Theme.Label).Width + Sp.X24;
                if (room >= min && last.Width != room) last.Width = room;
            }
            finally { filling = false; }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); FillLastColumn(); }

        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e)
        {
            base.OnColumnWidthChanged(e);
            if (e.ColumnIndex != Columns.Count - 1) FillLastColumn();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var it = GetItemAt(e.X, e.Y);
            int idx = it == null ? -1 : it.Index;
            if (idx != hotIndex)
            {
                int old = hotIndex;
                hotIndex = idx;
                if (old >= 0 && old < Items.Count) Invalidate(Items[old].Bounds);
                if (idx >= 0) Invalidate(Items[idx].Bounds);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            int old = hotIndex;
            hotIndex = -1;
            if (old >= 0 && old < Items.Count) Invalidate(Items[old].Bounds);
            base.OnMouseLeave(e);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var c = Theme.C;
            using (var b = new SolidBrush(BackColor)) e.Graphics.FillRectangle(b, e.Bounds);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            var r = new Rectangle(e.Bounds.X + Sp.X8, e.Bounds.Y, e.Bounds.Width - Sp.X16, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, Theme.Label, r, c.OnSurfaceVariant, flags);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F /* WM_PAINT */ || !IsHandleCreated) return;
            // The Windows list draws faint column lines in the empty space below the rows; cover them.
            int top = 0;
            if (Items.Count > 0)
            {
                var last = GetItemRect(Items.Count - 1);
                top = last.Bottom;
            }
            else
            {
                IntPtr header = SendMessage(Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
                RECT hr;
                if (header != IntPtr.Zero && GetWindowRect(header, out hr)) top = hr.Bottom - hr.Top;
            }
            if (top >= ClientSize.Height) return;
            using (var g = Graphics.FromHwnd(Handle))
            using (var b = new SolidBrush(BackColor))
                g.FillRectangle(b, 0, top, ClientSize.Width, ClientSize.Height - top);
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            var c = Theme.C;
            var g = e.Graphics;
            bool sel = e.Item.Selected;
            bool hot = e.ItemIndex == hotIndex;
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, e.Bounds);
            if (sel || hot)
            {
                // One selection language: a rounded pill behind the whole row.
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var row = e.Item.Bounds;
                var rr = new RectangleF(row.X + UiUtil.S(4), row.Y + UiUtil.S(2), Math.Max(ClientSize.Width, row.Width) - UiUtil.S(8), row.Height - UiUtil.S(4));
                var clip = g.Clip;
                g.SetClip(e.Bounds);
                using (var p = Shape.Round(rr, UiUtil.S(8)))
                using (var b = new SolidBrush(sel ? (Theme.HighContrast ? c.Primary : c.PrimaryContainer) : Palette.Alpha(c.OnSurface, 0.05)))
                    g.FillPath(b, p);
                g.Clip = clip;
            }
            bool link = e.Item.ForeColor == Color.FromArgb(29, 78, 216);
            Color fg = e.Item.ForeColor == Color.Gray || e.Item.ForeColor == SystemColors.GrayText ? c.OnSurfaceVariant
                     : link ? (e.ColumnIndex == 0 ? c.Primary : c.OnSurfaceVariant) : c.OnSurface;
            if (sel) fg = Theme.HighContrast ? c.OnPrimary : c.OnPrimaryContainer;
            var col = Columns[e.ColumnIndex];
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                        (col.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            var r = new Rectangle(e.Bounds.X + Sp.X8, e.Bounds.Y, e.Bounds.Width - Sp.X16, e.Bounds.Height);
            var font = e.ColumnIndex == 0 && e.Item.Font != null && e.Item.Font.Bold ? Theme.BodyStrong : Theme.Body;
            TextRenderer.DrawText(g, e.SubItem.Text, font, r, fg, flags);
        }

        /// <summary>Marks an item as a folder/drive (drawn in primary) or muted (offline rows).</summary>
        public static void MarkLink(ListViewItem it) { it.ForeColor = Color.FromArgb(29, 78, 216); }
        public static void MarkMuted(ListViewItem it) { it.ForeColor = Color.Gray; }
    }

    /// <summary>List box with the selection pill and roomy rows.</summary>
    public class ThemedListBox : ListBox, IThemed
    {
        public ThemedListBox()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = UiUtil.S(34);
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            Font = Theme.Body;
            BackColor = Theme.C.SurfaceHigh;
            ForeColor = Theme.C.OnSurface;
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.StyleNative(this); }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            var c = Theme.C;
            var g = e.Graphics;
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, e.Bounds);
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            if (sel)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rr = new RectangleF(e.Bounds.X + UiUtil.S(4), e.Bounds.Y + UiUtil.S(2), e.Bounds.Width - UiUtil.S(8), e.Bounds.Height - UiUtil.S(4));
                using (var p = Shape.Round(rr, Shape.Capsule(rr)))
                using (var b = new SolidBrush(c.Primary)) g.FillPath(b, p);
            }
            TextRenderer.DrawText(g, Items[e.Index].ToString(), Font, new Rectangle(e.Bounds.X + Sp.X16, e.Bounds.Y, e.Bounds.Width - Sp.X24, e.Bounds.Height),
                sel ? c.OnPrimary : c.OnSurface, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>◀ day ▶ Today, on one glass capsule.</summary>
    public class DayPicker : GlassGroup
    {
        DateTime day = DateTime.Today;
        readonly GButton label;
        public event EventHandler DayChanged;
        public int MaxDaysBack = 90;

        public DayPicker()
        {
            AddIcon(Ico.Back, "Previous day", delegate { Day = day.AddDays(-1); });
            label = AddButton("", Ico.Calendar, null);
            label.Cursor = Cursors.Default;
            label.TabStop = false;
            AddIcon(Ico.Forward, "Next day", delegate { Day = day.AddDays(1); });
            AddButton("Today", null, delegate { Day = DateTime.Today; });
            Show();
        }

        public DateTime Day
        {
            get { return day; }
            set
            {
                value = value.Date;
                if (value > DateTime.Today) value = DateTime.Today;
                if (value < DateTime.Today.AddDays(-MaxDaysBack)) value = DateTime.Today.AddDays(-MaxDaysBack);
                bool changed = value != day;
                day = value;
                Show();
                if (changed) { var h = DayChanged; if (h != null) h(this, EventArgs.Empty); }
            }
        }

        new void Show()
        {
            label.Text = day == DateTime.Today ? "Today, " + day.ToString("d MMM") : day == DateTime.Today.AddDays(-1) ? "Yesterday, " + day.ToString("d MMM") : day.ToString("ddd d MMM yyyy");
            label.AccessibleName = "Day: " + label.Text;
        }
    }

    /// <summary>Menus and tray menus in theme colours, rounded hover pills, Windows 11 rounded popups.</summary>
    public class GlassMenuRenderer : ToolStripProfessionalRenderer
    {
        public GlassMenuRenderer() : base(new Colors()) { RoundedEdges = true; }

        class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.C.SurfaceHigh; } }
            public override Color ImageMarginGradientBegin { get { return Theme.C.SurfaceHigh; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.C.SurfaceHigh; } }
            public override Color ImageMarginGradientEnd { get { return Theme.C.SurfaceHigh; } }
            public override Color MenuBorder { get { return Theme.HighContrast ? Theme.C.OnSurface : Theme.C.OutlineVariant; } }
            public override Color SeparatorDark { get { return Theme.C.OutlineVariant; } }
            public override Color SeparatorLight { get { return Theme.C.SurfaceHigh; } }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(UiUtil.S(4), 1, e.Item.Width - UiUtil.S(8), e.Item.Height - 2);
            using (var p = Shape.Round(r, UiUtil.S(8)))
            using (var b = new SolidBrush(Theme.HighContrast ? Theme.C.Primary : Palette.Alpha(Theme.C.OnSurface, 0.07))) g.FillPath(b, p);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Palette.Alpha(Theme.C.OnSurface, 0.45)
                        : Theme.HighContrast && e.Item.Selected ? Theme.C.OnPrimary : Theme.C.OnSurface;
            e.TextFont = Theme.Body;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.C.OnSurfaceVariant;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            TextRenderer.DrawText(e.Graphics, Ico.Check, Theme.IconFont(9f), r, Theme.C.Primary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            // Spacing, not a hairline: menus group by space like the rest of the app.
        }

        public static ContextMenuStrip Menu()
        {
            var m = new ContextMenuStrip { Renderer = new GlassMenuRenderer(), Font = Theme.Body, ShowImageMargin = false, Padding = new Padding(0, Sp.X4, 0, Sp.X4) };
            Prepare(m);
            return m;
        }

        public static void Prepare(ToolStripDropDown m)
        {
            m.Renderer = new GlassMenuRenderer();
            m.Font = Theme.Body;
            m.Opening += delegate { Theme.StyleWindow(m.Handle, true); };
            m.ItemAdded += (s, e) =>
            {
                e.Item.Padding = new Padding(Sp.X8, UiUtil.S(5), Sp.X16, UiUtil.S(5));
                var mi = e.Item as ToolStripMenuItem;
                if (mi != null) Prepare(mi.DropDown);
            };
        }
    }

    /// <summary>A plain text label for content and chrome (titles and counts stay off glass).</summary>
    public class TextLabel : Label
    {
        public TextLabel(string text, Font font, bool muted)
        {
            Text = text;
            Font = font;
            AutoSize = true;
            BackColor = Color.Transparent;
            Tag = muted ? "muted" : null;
            ForeColor = muted ? Theme.C.OnSurfaceVariant : Theme.C.OnSurface;
            UseMnemonic = false;
        }
    }
}
