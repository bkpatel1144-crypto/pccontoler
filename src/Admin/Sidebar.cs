using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>One line of the computer tree.</summary>
    sealed class TreeRow
    {
        public string Key;            // "all", "type:windows", "type:macos", "groups", "group:Name", "other", "pc:host", "dev:ip"
        public int Level;
        public string Text, Count, Glyph;
        public Status? Dot;
        public bool Expandable, Expanded = true;
        public object Tag;            // PcTile or NetDevice
        public bool Muted;
    }

    /// <summary>
    /// The computer tree on the left: every Windows PC and Mac with OfficeSight, the admin's own groups,
    /// and other devices on the network that don't have it. Selecting a heading filters the cards.
    /// Fully keyboard driven (arrows, Home/End, Enter, Space, menu key).
    /// </summary>
    sealed class ComputerTree : Control, IThemed
    {
        readonly List<TreeRow> all = new List<TreeRow>();
        readonly List<TreeRow> visible = new List<TreeRow>();
        readonly HashSet<string> collapsed = new HashSet<string>();
        int selected = -1, hot = -1, scroll;
        readonly VScrollBar bar = new VScrollBar();
        public event Action<TreeRow> SelectionChanged;
        public event Action<TreeRow> Activated;
        public event Action<TreeRow, Point> MenuRequested;

        int RowH { get { return UiUtil.S(34); } }

        public ComputerTree()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Outline;
            AccessibleName = "Computers";
            bar.Dock = DockStyle.Right;
            bar.Visible = false;
            bar.Scroll += delegate { scroll = bar.Value; Invalidate(); };
            Controls.Add(bar);
            collapsed.Add("other");
        }

        public void ApplyTheme() { Invalidate(); }

        public TreeRow Selected { get { return selected >= 0 && selected < visible.Count ? visible[selected] : null; } }

        /// <summary>Replaces the rows, keeping the selection and what is folded.</summary>
        public void SetRows(IEnumerable<TreeRow> rows)
        {
            string key = Selected != null ? Selected.Key : "all";
            all.Clear();
            all.AddRange(rows);
            Rebuild();
            int i = visible.FindIndex(r => r.Key == key);
            selected = i >= 0 ? i : 0;
            Invalidate();
        }

        void Rebuild()
        {
            visible.Clear();
            int hideBelow = int.MaxValue;
            foreach (var r in all)
            {
                if (r.Level > hideBelow) continue;
                hideBelow = int.MaxValue;
                r.Expanded = !collapsed.Contains(r.Key);
                visible.Add(r);
                if (r.Expandable && !r.Expanded) hideBelow = r.Level;
            }
            UpdateBar();
        }

        void UpdateBar()
        {
            int content = visible.Count * RowH + Sp.X8;
            bar.Visible = content > Height;
            if (bar.Visible)
            {
                bar.Maximum = content;
                bar.LargeChange = Math.Max(1, Height);
                bar.SmallChange = RowH;
                scroll = Math.Min(scroll, Math.Max(0, content - Height));
                bar.Value = Math.Max(0, Math.Min(scroll, bar.Maximum));
            }
            else scroll = 0;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateBar(); }

        public void Select(string key)
        {
            int i = visible.FindIndex(r => r.Key == key);
            if (i >= 0) SetSelected(i, true);
        }

        void SetSelected(int i, bool notify)
        {
            if (visible.Count == 0) return;
            i = Math.Max(0, Math.Min(visible.Count - 1, i));
            bool changed = i != selected;
            selected = i;
            EnsureVisible(i);
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.Focus, i);
            if (changed && notify && SelectionChanged != null) SelectionChanged(visible[i]);
        }

        void EnsureVisible(int i)
        {
            int top = i * RowH + Sp.X4, bottom = top + RowH;
            if (top < scroll) scroll = top;
            else if (bottom > scroll + Height) scroll = bottom - Height;
            UpdateBar();
        }

        void Toggle(TreeRow r)
        {
            if (!r.Expandable) return;
            if (collapsed.Contains(r.Key)) collapsed.Remove(r.Key); else collapsed.Add(r.Key);
            string key = Selected != null ? Selected.Key : r.Key;
            Rebuild();
            int i = visible.FindIndex(x => x.Key == key);
            selected = i >= 0 ? i : visible.IndexOf(r);
            Invalidate();
        }

        int RowAt(Point p)
        {
            int i = (p.Y + scroll - Sp.X4) / RowH;
            return i >= 0 && i < visible.Count ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = RowAt(e.Location);
            if (h != hot) { hot = h; Invalidate(); }
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int i = RowAt(e.Location);
            if (i < 0) return;
            var r = visible[i];
            int chevronRight = Sp.X8 + r.Level * UiUtil.S(16) + UiUtil.S(20);
            if (r.Expandable && e.X < chevronRight && e.Button == MouseButtons.Left) { Toggle(r); return; }
            SetSelected(i, true);
            if (e.Button == MouseButtons.Right && MenuRequested != null) MenuRequested(r, e.Location);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int i = RowAt(e.Location);
            if (i < 0) return;
            var r = visible[i];
            if (r.Expandable && r.Tag == null) Toggle(r);
            else if (Activated != null) Activated(r);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!bar.Visible) return;
            scroll = Math.Max(0, Math.Min(bar.Maximum - bar.LargeChange + 1, scroll - e.Delta / 120 * RowH * 2));
            bar.Value = Math.Max(0, Math.Min(scroll, bar.Maximum));
            Invalidate();
        }

        protected override bool IsInputKey(Keys k)
        {
            switch (k & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right: case Keys.Home: case Keys.End: case Keys.Enter: return true;
            }
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var r = Selected;
            switch (e.KeyCode)
            {
                case Keys.Up: SetSelected(selected - 1, true); break;
                case Keys.Down: SetSelected(selected + 1, true); break;
                case Keys.Home: SetSelected(0, true); break;
                case Keys.End: SetSelected(visible.Count - 1, true); break;
                case Keys.Left:
                    if (r == null) break;
                    if (r.Expandable && r.Expanded) Toggle(r);
                    else
                    {
                        for (int i = selected - 1; i >= 0; i--)
                            if (visible[i].Level < r.Level) { SetSelected(i, true); break; }
                    }
                    break;
                case Keys.Right:
                    if (r != null && r.Expandable && !r.Expanded) Toggle(r);
                    else if (r != null && r.Expandable) SetSelected(selected + 1, true);
                    break;
                case Keys.Enter:
                case Keys.Space:
                    if (r != null && Activated != null) Activated(r);
                    break;
                case Keys.Apps:
                    if (r != null && MenuRequested != null) MenuRequested(r, new Point(Sp.X24, (selected + 1) * RowH - scroll));
                    break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var c = Theme.C;
            var host = Parent as Card;
            using (var b = new SolidBrush(host != null ? host.Fill : c.SurfaceLow)) g.FillRectangle(b, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width - (bar.Visible ? bar.Width : 0);
            for (int i = 0; i < visible.Count; i++)
            {
                int y = Sp.X4 + i * RowH - scroll;
                if (y + RowH < 0 || y > Height) continue;
                var r = visible[i];
                var rowRect = new Rectangle(Sp.X4, y + UiUtil.S(1), w - Sp.X8, RowH - UiUtil.S(2));
                if (i == selected || i == hot)
                {
                    Color fill = i == selected ? Palette.Alpha(c.Primary, Theme.Dark ? 0.24 : 0.14) : Palette.Alpha(c.OnSurface, 0.055);
                    using (var p = Shape.Round(rowRect, Shape.Capsule(rowRect)))
                    using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                    if (i == selected && Focused)
                        using (var p = Shape.Round(rowRect, Shape.Capsule(rowRect)))
                        using (var pen = new Pen(c.Primary, UiUtil.S(2) * 0.75f)) g.DrawPath(pen, p);
                }
                int x = Sp.X8 + r.Level * UiUtil.S(16);
                if (r.Expandable && Theme.HasIcons)
                    TextRenderer.DrawText(g, r.Expanded ? Ico.ChevronDown : Ico.ChevronRight, Theme.IconFont(7f),
                        new Rectangle(x, y, UiUtil.S(20), RowH), c.OnSurfaceVariant, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                x += UiUtil.S(20);
                if (r.Dot.HasValue)
                {
                    int d = UiUtil.S(8);
                    var dot = new Rectangle(x + UiUtil.S(4), y + (RowH - d) / 2, d, d);
                    using (var b = new SolidBrush(c.StatusColor(r.Dot.Value))) g.FillEllipse(b, dot);
                    if (r.Dot.Value == Status.Neutral)
                        using (var pen = new Pen(c.Outline)) g.DrawEllipse(pen, dot);
                    x += UiUtil.S(18);
                }
                else if (r.Glyph != null && Theme.HasIcons)
                {
                    TextRenderer.DrawText(g, r.Glyph, Theme.IconFont(9.5f), new Rectangle(x, y, UiUtil.S(22), RowH),
                        r.Muted ? c.OnSurfaceVariant : c.OnSurface, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                    x += UiUtil.S(28);
                }
                int countW = 0;
                if (!string.IsNullOrEmpty(r.Count))
                {
                    countW = TextRenderer.MeasureText(r.Count, Theme.Label).Width;
                    TextRenderer.DrawText(g, r.Count, Theme.Label, new Rectangle(w - Sp.X12 - countW, y, countW, RowH), c.OnSurfaceVariant,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                var font = r.Level == 0 ? Theme.BodyStrong : Theme.Body;
                TextRenderer.DrawText(g, r.Text, font, new Rectangle(x, y, w - x - Sp.X16 - countW, RowH), r.Muted ? c.OnSurfaceVariant : c.OnSurface,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new TreeAccessible(this); }

        sealed class TreeAccessible : ControlAccessibleObject
        {
            readonly ComputerTree tree;
            public TreeAccessible(ComputerTree t) : base(t) { tree = t; }
            public override int GetChildCount() { return tree.visible.Count; }
            public override AccessibleObject GetChild(int index) { return new RowAccessible(tree, index); }
            public override AccessibleObject GetFocused() { return tree.selected >= 0 ? GetChild(tree.selected) : this; }
        }

        sealed class RowAccessible : AccessibleObject
        {
            readonly ComputerTree tree;
            readonly int i;
            public RowAccessible(ComputerTree t, int i) { tree = t; this.i = i; }
            TreeRow R { get { return i < tree.visible.Count ? tree.visible[i] : null; } }
            public override string Name { get { return R == null ? "" : R.Text + (string.IsNullOrEmpty(R.Count) ? "" : ", " + R.Count); } }
            public override AccessibleRole Role { get { return AccessibleRole.OutlineItem; } }
            public override AccessibleObject Parent { get { return tree.AccessibilityObject; } }
            public override string Value { get { return R == null ? "" : "level " + (R.Level + 1); } }
            public override AccessibleStates State
            {
                get
                {
                    var s = AccessibleStates.Selectable | AccessibleStates.Focusable;
                    if (i == tree.selected) s |= AccessibleStates.Selected | AccessibleStates.Focused;
                    if (R != null && R.Expandable) s |= R.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed;
                    return s;
                }
            }
            public override Rectangle Bounds
            {
                get { return tree.RectangleToScreen(new Rectangle(0, Sp.X4 + i * tree.RowH - tree.scroll, tree.Width, tree.RowH)); }
            }
        }
    }
}
