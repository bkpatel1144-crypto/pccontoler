using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OfficeConnect
{
    public enum Status { Success, Caution, Urgent, Info, Neutral }

    /// <summary>Semantic colour roles (Material 3 vocabulary), in black, white and greys; only status colours (working, away, problems) have hue. Components read roles, never raw colours.</summary>
    public sealed class Palette
    {
        public bool IsDark, IsContrast;
        public Color Wash1, Wash2, WashTint;
        public Color Surface, SurfaceLow, SurfaceContainer, SurfaceHigh, SurfaceHighest;
        public Color OnSurface, OnSurfaceVariant;
        public Color Primary, OnPrimary, PrimaryContainer, OnPrimaryContainer;
        public Color Outline, OutlineVariant;
        public Color Error, OnError, Shadow;
        public Color Success, SuccessWash, Caution, CautionWash, Urgent, UrgentWash, Info, InfoWash, Neutral, NeutralWash;

        static Color H(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        public static Palette Light()
        {
            return new Palette
            {
                Wash1 = H(0xECECEE), Wash2 = H(0xF4F4F5), WashTint = H(0xE4E4E7),
                Surface = H(0xF4F4F5), SurfaceLow = H(0xEFEFF1), SurfaceContainer = H(0xE9E9EC),
                SurfaceHigh = H(0xFFFFFF), SurfaceHighest = H(0xE4E4E7),
                OnSurface = H(0x18181B), OnSurfaceVariant = H(0x52525B),
                Primary = H(0x18181B), OnPrimary = H(0xFFFFFF), PrimaryContainer = H(0xE4E4E7), OnPrimaryContainer = H(0x18181B),
                Outline = H(0x71717A), OutlineVariant = H(0xD4D4D8),
                Error = H(0xB3261E), OnError = H(0xFFFFFF), Shadow = H(0x000000),
                Success = H(0x1B7432), SuccessWash = H(0xDDF2E3),
                Caution = H(0x8A5200), CautionWash = H(0xFCEBCF),
                Urgent = H(0xB3261E), UrgentWash = H(0xFBE1DE),
                Info = H(0x18181B), InfoWash = H(0xECECEE),
                Neutral = H(0x52525B), NeutralWash = H(0xE9E9EC)
            };
        }

        public static Palette Dark()
        {
            return new Palette
            {
                IsDark = true,
                Wash1 = H(0x09090B), Wash2 = H(0x0F0F11), WashTint = H(0x18181B),
                Surface = H(0x0C0C0E), SurfaceLow = H(0x111113), SurfaceContainer = H(0x18181B),
                SurfaceHigh = H(0x1F1F23), SurfaceHighest = H(0x27272A),
                OnSurface = H(0xFAFAFA), OnSurfaceVariant = H(0xA1A1AA),
                Primary = H(0xFAFAFA), OnPrimary = H(0x09090B), PrimaryContainer = H(0x3F3F46), OnPrimaryContainer = H(0xFAFAFA),
                Outline = H(0x71717A), OutlineVariant = H(0x3F3F46),
                Error = H(0xFFB4AB), OnError = H(0x690005), Shadow = H(0x000000),
                Success = H(0x7DD993), SuccessWash = H(0x183A24),
                Caution = H(0xF4BC63), CautionWash = H(0x3D2C10),
                Urgent = H(0xFFB4AB), UrgentWash = H(0x4B1D1A),
                Info = H(0xE4E4E7), InfoWash = H(0x27272A),
                Neutral = H(0xA1A1AA), NeutralWash = H(0x27272A)
            };
        }

        /// <summary>Windows high-contrast theme: everything comes from the user's system colours.</summary>
        public static Palette Contrast()
        {
            Color bg = SystemColors.Window, fg = SystemColors.WindowText, hi = SystemColors.Highlight, hiText = SystemColors.HighlightText;
            Color gray = SystemColors.GrayText;
            return new Palette
            {
                IsContrast = true,
                IsDark = Luminance(bg) < 0.5,
                Wash1 = bg, Wash2 = bg, WashTint = bg,
                Surface = bg, SurfaceLow = bg, SurfaceContainer = bg, SurfaceHigh = bg, SurfaceHighest = bg,
                OnSurface = fg, OnSurfaceVariant = fg,
                Primary = hi, OnPrimary = hiText, PrimaryContainer = hi, OnPrimaryContainer = hiText,
                Outline = fg, OutlineVariant = gray,
                Error = fg, OnError = bg, Shadow = bg,
                Success = fg, SuccessWash = bg, Caution = fg, CautionWash = bg,
                Urgent = fg, UrgentWash = bg, Info = fg, InfoWash = bg, Neutral = fg, NeutralWash = bg
            };
        }

        public static double Luminance(Color c)
        {
            Func<double, double> ch = v => { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
        }

        public static double ContrastRatio(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>Moves fg toward black or white until it reaches the contrast ratio on bg.</summary>
        public static Color Readable(Color fg, Color bg, double min)
        {
            if (ContrastRatio(fg, bg) >= min) return fg;
            Color target = Luminance(bg) > 0.4 ? Color.Black : Color.White;
            for (double t = 0.1; t <= 1.0; t += 0.1)
            {
                var c = Blend(fg, target, t);
                if (ContrastRatio(c, bg) >= min) return c;
            }
            return target;
        }

        public static Color Blend(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t), (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static Color Alpha(Color c, double opacity)
        {
            return Color.FromArgb((int)Math.Round(255 * Math.Max(0, Math.Min(1, opacity))), c.R, c.G, c.B);
        }

        public Color StatusColor(Status s)
        {
            switch (s)
            {
                case Status.Success: return Success;
                case Status.Caution: return Caution;
                case Status.Urgent: return Urgent;
                case Status.Info: return Info;
                default: return Neutral;
            }
        }

        public Color StatusWash(Status s)
        {
            switch (s)
            {
                case Status.Success: return SuccessWash;
                case Status.Caution: return CautionWash;
                case Status.Urgent: return UrgentWash;
                case Status.Info: return InfoWash;
                default: return NeutralWash;
            }
        }
    }

    /// <summary>Spacing scale: 4, 8, 12, 16, 20, 24, 32, 48 (scaled for the screen's DPI).</summary>
    public static class Sp
    {
        public static int X4 { get { return UiUtil.S(4); } }
        public static int X8 { get { return UiUtil.S(8); } }
        public static int X12 { get { return UiUtil.S(12); } }
        public static int X16 { get { return UiUtil.S(16); } }
        public static int X20 { get { return UiUtil.S(20); } }
        public static int X24 { get { return UiUtil.S(24); } }
        public static int X32 { get { return UiUtil.S(32); } }
        public static int X48 { get { return UiUtil.S(48); } }
    }

    /// <summary>Corner radii. Nested radii always go through Inner (Apple: inner = outer − padding, min 8).</summary>
    public static class Shape
    {
        public static int Dialog { get { return UiUtil.S(28); } }
        public static int Card { get { return UiUtil.S(20); } }
        public static int Section { get { return UiUtil.S(16); } }
        public static int ControlHeight { get { return UiUtil.S(36); } }
        public static int GroupPad { get { return UiUtil.S(4); } }
        public static int GroupHeight { get { return ControlHeight + 2 * GroupPad; } }

        public static int Inner(int outer, int padding)
        {
            return Math.Max(UiUtil.S(8), outer - padding);
        }

        /// <summary>Rounded rectangle; a radius of half the height or more gives a capsule.</summary>
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float rad = Math.Min(radius, Math.Min(r.Width, r.Height) / 2f);
            if (rad <= 0.5f) { p.AddRectangle(r); return p; }
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static float Capsule(RectangleF r) { return r.Height / 2f; }
    }

    /// <summary>Theme state: palette, fonts and the Windows accessibility settings we honour.</summary>
    public static class Theme
    {
        public static Palette C { get; private set; }
        public static bool Dark { get; private set; }
        public static bool HighContrast { get; private set; }
        public static bool ReduceTransparency { get; private set; }
        public static bool ReduceMotion { get; private set; }
        public static float TextScale { get; private set; }
        public static event EventHandler Changed;

        public static Font Display, Title, Body, BodyStrong, Label, Small;
        static string family;
        static string iconFamily;
        static readonly Dictionary<float, Font> iconFonts = new Dictionary<float, Font>();

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int param, ref bool value, int ini);

        static Theme()
        {
            Load();
            try
            {
                SystemEvents.UserPreferenceChanged += (s, e) =>
                {
                    if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color ||
                        e.Category == UserPreferenceCategory.Accessibility || e.Category == UserPreferenceCategory.VisualStyle)
                    {
                        Load();
                        var h = Changed;
                        if (h != null) h(null, EventArgs.Empty);
                    }
                };
            }
            catch { }
        }

        static int RegInt(string path, string name, int def)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(path))
                {
                    if (k == null) return def;
                    object v = k.GetValue(name);
                    return v is int ? (int)v : def;
                }
            }
            catch { return def; }
        }

        public static void Load()
        {
            const string personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            string force = (Environment.GetEnvironmentVariable("OC_THEME") ?? "").ToLowerInvariant();

            HighContrast = force == "contrast" || (force == "" && SystemInformation.HighContrast);
            Dark = force == "dark" || (force == "" && RegInt(personalize, "AppsUseLightTheme", 1) == 0);
            ReduceTransparency = force == "opaque" || RegInt(personalize, "EnableTransparency", 1) == 0;
            bool anim = true;
            try { SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, ref anim, 0); } catch { }
            ReduceMotion = !anim || Environment.GetEnvironmentVariable("OC_REDUCE_MOTION") == "1";
            TextScale = Math.Max(1f, Math.Min(2.25f, RegInt(@"Software\Microsoft\Accessibility", "TextScaleFactor", 100) / 100f));

            C = HighContrast ? Palette.Contrast() : Dark ? Palette.Dark() : Palette.Light();
            if (HighContrast) Dark = C.IsDark;

            family = HasFont("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
            string strong = HasFont("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold";
            string display = HasFont("Segoe UI Variable Display Semib") ? "Segoe UI Variable Display Semib" : strong;
            Display = new Font(display, 15f * TextScale);
            Title = new Font(strong, 11.5f * TextScale);
            Body = new Font(family, 10f * TextScale);
            BodyStrong = new Font(strong, 10f * TextScale);
            Label = new Font(family, 9f * TextScale);
            Small = new Font(family, 8.25f * TextScale);
            iconFamily = HasFont("Segoe Fluent Icons") ? "Segoe Fluent Icons" : HasFont("Segoe MDL2 Assets") ? "Segoe MDL2 Assets" : null;
            iconFonts.Clear();
        }

        static bool HasFont(string name)
        {
            try
            {
                foreach (var f in FontFamily.Families) if (f.Name == name) return true;
            }
            catch { }
            return false;
        }

        public static bool HasIcons { get { return iconFamily != null; } }

        public static Font IconFont(float points)
        {
            Font f;
            if (!iconFonts.TryGetValue(points, out f))
            {
                f = new Font(iconFamily ?? "Segoe UI Symbol", points * TextScale);
                iconFonts[points] = f;
            }
            return f;
        }

        /// <summary>The ambient background wash, painted in window coordinates so neighbouring controls line up.</summary>
        public static void PaintWash(Graphics g, Rectangle formClient, Rectangle area)
        {
            if (C.IsContrast || formClient.Width <= 0 || formClient.Height <= 0)
            {
                using (var b = new SolidBrush(C.Surface)) g.FillRectangle(b, area);
                return;
            }
            using (var b = new LinearGradientBrush(new Rectangle(formClient.X, formClient.Y, formClient.Width, Math.Max(1, formClient.Height)),
                C.Wash1, C.Wash2, LinearGradientMode.ForwardDiagonal))
                g.FillRectangle(b, area);
            // A faint primary tint in the top-leading corner gives the glass something to show through.
            var tint = new Rectangle(formClient.X - formClient.Width / 4, formClient.Y - formClient.Height / 2, formClient.Width, formClient.Height);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(tint);
                using (var pb = new PathGradientBrush(path))
                {
                    pb.CenterColor = Palette.Alpha(C.WashTint, C.IsDark ? 0.55 : 0.7);
                    pb.SurroundColors = new[] { Palette.Alpha(C.WashTint, 0) };
                    var clip = g.Clip;
                    g.SetClip(area, CombineMode.Intersect);
                    g.FillPath(pb, path);
                    g.Clip = clip;
                }
            }
        }

        // ---------- windows ----------

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        /// <summary>Dark or light title bar and Windows 11 rounded corners, matching the theme.</summary>
        public static void StyleWindow(IntPtr hwnd, bool smallCorners)
        {
            try
            {
                int dark = Dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, 20, ref dark, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref dark, 4);
                int corner = smallCorners ? 3 : 2; // DWMWCP_ROUNDSMALL : DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref corner, 4);
            }
            catch { }
        }

        /// <summary>Gives standard controls (lists, text boxes, scroll bars) Windows' own dark look in dark mode.</summary>
        public static void StyleNative(Control c)
        {
            try { SetWindowTheme(c.Handle, Dark && !HighContrast ? "DarkMode_Explorer" : "Explorer", null); } catch { }
        }

        /// <summary>Applies colours to standard controls under root. Custom controls read the theme when they paint.</summary>
        public static void Apply(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is TextBoxBase || c is ListBox || c is ListView || c is ComboBox || c is NumericUpDown)
                {
                    c.ForeColor = C.OnSurface;
                    if (c.Parent is IThemedHost) c.BackColor = ((IThemedHost)c.Parent).ChildBackColor;
                    else c.BackColor = C.SurfaceHigh;
                    if (c.IsHandleCreated) StyleNative(c);
                    else c.HandleCreated += (s, e) => StyleNative((Control)s);
                }
                else if (c is Label && !(c is IThemed))
                {
                    // Opaque on tonal hosts (cheaper, no flicker); transparent over the wash.
                    c.BackColor = c.Parent is IThemedHost ? ((IThemedHost)c.Parent).ChildBackColor : Color.Transparent;
                    if (!"muted".Equals(c.Tag)) c.ForeColor = C.OnSurface;
                    else c.ForeColor = C.OnSurfaceVariant;
                }
                else if (c is ScrollableControl && !(c is IThemed) && c.Controls.Count > 0 && c is Panel)
                {
                    if (c.IsHandleCreated) StyleNative(c); else c.HandleCreated += (s, e) => StyleNative((Control)s);
                }
                Apply(c);
            }
        }
    }

    /// <summary>Marks a control that paints itself from the theme.</summary>
    public interface IThemed { }

    /// <summary>A container whose standard child controls should take its fill colour.</summary>
    public interface IThemedHost { Color ChildBackColor { get; } }

    /// <summary>The Tier B glass recipe: soft shadow, translucent fill over the wash, rim highlight.</summary>
    public static class Glass
    {
        public enum Size { Small, Large }

        public static int ShadowMargin(Size s) { return UiUtil.S(s == Size.Small ? 6 : 12); }

        public static void Paint(Graphics g, RectangleF shape, float radius, Size size, bool tinted)
        {
            var c = Theme.C;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool identity = Theme.ReduceTransparency || Theme.HighContrast;

            if (!identity)
            {
                // Shadow: a few widening rounded rectangles, offset down; cheap and good enough at these sizes.
                int elev = ShadowMargin(size);
                double strength = c.IsDark ? 0.40 : 0.18;
                int layers = 4;
                for (int i = layers; i >= 1; i--)
                {
                    float grow = elev * i / (float)layers;
                    var r = new RectangleF(shape.X - grow / 2, shape.Y - grow / 2 + elev / 3f, shape.Width + grow, shape.Height + grow);
                    using (var p = Shape.Round(r, radius + grow / 2))
                    using (var b = new SolidBrush(Palette.Alpha(c.Shadow, strength / layers * 0.9)))
                        g.FillPath(b, p);
                }
            }

            using (var path = Shape.Round(shape, radius))
            {
                Color fill;
                if (identity) fill = c.SurfaceHigh;
                else
                {
                    fill = Palette.Alpha(c.SurfaceHigh, size == Size.Small ? 0.88 : 0.97);
                    if (tinted) fill = Palette.Alpha(Palette.Blend(c.SurfaceHigh, c.Primary, 0.35), size == Size.Small ? 0.92 : 0.98);
                }
                if (tinted && identity && !Theme.HighContrast) fill = Palette.Blend(c.SurfaceHigh, c.Primary, 0.35);
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);

                if (Theme.HighContrast)
                {
                    using (var pen = new Pen(c.OnSurface, UiUtil.S(2) * 0.75f)) g.DrawPath(pen, path);
                }
                else if (identity)
                {
                    using (var pen = new Pen(c.OutlineVariant, 1f)) g.DrawPath(pen, path);
                }
                else
                {
                    // Rim: white at the top-leading edge fading out toward the bottom-trailing edge.
                    var rimRect = new RectangleF(shape.X, shape.Y, Math.Max(1, shape.Width), Math.Max(1, shape.Height));
                    using (var rb = new LinearGradientBrush(rimRect, Palette.Alpha(Color.White, c.IsDark ? 0.14 : 0.35),
                        Palette.Alpha(Color.White, 0), LinearGradientMode.ForwardDiagonal))
                    using (var pen = new Pen(rb, 1f))
                        g.DrawPath(pen, path);
                    using (var pen = new Pen(Palette.Alpha(c.Outline, c.IsDark ? 0.25 : 0.18), 1f))
                    using (var inset = Shape.Round(new RectangleF(shape.X + 0.5f, shape.Y + 0.5f, shape.Width - 1, shape.Height - 1), radius))
                        g.DrawPath(pen, inset);
                }
            }
        }
    }

    /// <summary>Damped spring (mass 1). Retargets mid-flight; reports when it has settled.</summary>
    public sealed class Spring
    {
        public float Value, Velocity, Target;
        float stiffness, damping;

        public Spring(float value, float stiffness, float dampingRatio)
        {
            Value = Target = value;
            Use(stiffness, dampingRatio);
        }

        public void Use(float k, float ratio)
        {
            if (Theme.ReduceMotion) { k = 800; ratio = 1f; }
            stiffness = k;
            damping = 2f * ratio * (float)Math.Sqrt(k);
        }

        /// <summary>Advances by dt seconds. Returns false once at rest.</summary>
        public bool Step(float dt)
        {
            int n = Math.Max(1, (int)Math.Ceiling(dt / 0.004f));
            float h = dt / n;
            for (int i = 0; i < n; i++)
            {
                float a = -stiffness * (Value - Target) - damping * Velocity;
                Velocity += a * h;
                Value += Velocity * h;
            }
            if (Math.Abs(Value - Target) < 0.0015f && Math.Abs(Velocity) < 0.01f)
            {
                Value = Target;
                Velocity = 0;
                return false;
            }
            return true;
        }

        // Tokens (stiffness, damping ratio). Release uses the profile's 0.7.
        public static void Press(Spring s) { s.Use(1500, 1.0f); }
        public static void Release(Spring s) { s.Use(400, 0.7f); }
        public static void Select(Spring s) { s.Use(500, 0.78f); }
        public static void Morph(Spring s) { s.Use(380, 0.82f); }
    }

    /// <summary>One shared frame timer that only runs while something is animating, so idle apps use no CPU.</summary>
    public static class Motion
    {
        // Durations in ms, productivity profile (template × 0.8).
        public const int Micro = 96, Short = 160, Medium = 240, Long = 300;

        static readonly List<Func<float, bool>> active = new List<Func<float, bool>>();
        static Timer timer;
        static DateTime last;

        /// <summary>tick(dtSeconds) is called each frame on the UI thread until it returns false.</summary>
        public static void Run(Func<float, bool> tick)
        {
            if (timer == null)
            {
                timer = new Timer { Interval = 15 };
                timer.Tick += delegate { Frame(); };
            }
            active.Add(tick);
            if (!timer.Enabled) { last = DateTime.UtcNow; timer.Start(); }
        }

        static void Frame()
        {
            var now = DateTime.UtcNow;
            float dt = (float)Math.Min(0.05, (now - last).TotalSeconds);
            last = now;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                bool keep;
                try { keep = active[i](dt); } catch { keep = false; }
                if (!keep) active.RemoveAt(i);
            }
            if (active.Count == 0) timer.Stop();
        }

        /// <summary>Emphasized easing, cubic-bezier(0.2, 0, 0, 1).</summary>
        public static float Emphasized(float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            // Solve the bezier x(u) = t by bisection, return y(u).
            float lo = 0, hi = 1, u = t;
            for (int i = 0; i < 14; i++)
            {
                u = (lo + hi) / 2;
                float x = 3 * (1 - u) * (1 - u) * u * 0.2f + 3 * (1 - u) * u * u * 0f + u * u * u;
                if (x < t) lo = u; else hi = u;
            }
            return 3 * (1 - u) * u * u * 1f + u * u * u;
        }

        /// <summary>Runs a 0→1 tween over ms milliseconds (instant under reduced motion).</summary>
        public static void Tween(int ms, Action<float> apply, Action done = null)
        {
            if (Theme.ReduceMotion || ms <= 0) { apply(1f); if (done != null) done(); return; }
            float elapsed = 0;
            Run(dt =>
            {
                elapsed += dt * 1000f;
                float t = Math.Min(1f, elapsed / ms);
                apply(Emphasized(t));
                if (t >= 1f) { if (done != null) done(); return false; }
                return true;
            });
        }
    }

    /// <summary>A borderless per-pixel-alpha window (toasts, the employee banner). Painted once per change, no timers when idle.</summary>
    public class LayeredPopup : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PT { public int x, y; public PT(int x, int y) { this.x = x; this.y = y; } }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int cx, cy; public SZ(int w, int h) { cx = w; cy = h; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte op, flags, alpha, format; }
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        Bitmap frame;
        public bool ClickThrough;

        public LayeredPopup()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 /*LAYERED*/ | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/ | 0x8 /*TOPMOST*/;
                if (ClickThrough) cp.ExStyle |= 0x20 /*TRANSPARENT*/;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        /// <summary>Sets the picture (premultiplied ARGB is handled here) and pushes it to the screen.</summary>
        public void SetFrame(Bitmap bmp)
        {
            if (frame != null && frame != bmp) frame.Dispose();
            frame = bmp;
            Size = bmp.Size;
            Push(255, Location);
        }

        public void Push(int alpha, Point location)
        {
            if (frame == null || !IsHandleCreated) return;
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hbmp = frame.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(mem, hbmp);
                var size = new SZ(frame.Width, frame.Height);
                var src = new PT(0, 0);
                var dst = new PT(location.X, location.Y);
                var blend = new BLEND { op = 0, flags = 0, alpha = (byte)Math.Max(0, Math.Min(255, alpha)), format = 1 };
                UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && frame != null) { frame.Dispose(); frame = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Small glass notice near the bottom of a window. Rises 12 and fades in; a new one replaces the old one.
    /// </summary>
    public static class Toast
    {
        static LayeredPopup current;
        static Timer hideTimer;

        public static void Show(Form owner, string text, Status? status = null)
        {
            if (owner == null || owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized) return;
            Hide(true);
            var bmp = Render(text, status);
            var popup = new LayeredPopup { ClickThrough = true };
            var ob = owner.RectangleToScreen(owner.ClientRectangle);
            var final = new Point(ob.Left + (ob.Width - bmp.Width) / 2, ob.Bottom - bmp.Height - Sp.X24);
            popup.Location = final;
            popup.Show(owner);
            popup.SetFrame(bmp);
            current = popup;
            int rise = UiUtil.S(12);
            Motion.Tween(Motion.Short, t =>
            {
                if (popup.IsDisposed) return;
                popup.Push((int)(255 * t), new Point(final.X, final.Y + (int)(rise * (1 - t))));
            });
            if (hideTimer == null)
            {
                hideTimer = new Timer();
                hideTimer.Tick += delegate { hideTimer.Stop(); Hide(false); };
            }
            hideTimer.Stop();
            hideTimer.Interval = Math.Max(3500, Math.Min(8000, 2500 + text.Length * 40));
            hideTimer.Start();
        }

        static void Hide(bool instant)
        {
            var p = current;
            current = null;
            if (p == null || p.IsDisposed) return;
            if (instant) { p.Close(); p.Dispose(); return; }
            var start = p.Location;
            Motion.Tween(Motion.Short, t =>
            {
                if (!p.IsDisposed) p.Push((int)(255 * (1 - t)), start);
            }, () => { if (!p.IsDisposed) { p.Close(); p.Dispose(); } });
        }

        static Bitmap Render(string text, Status? status)
        {
            var font = Theme.Body;
            Size textSize = TextRenderer.MeasureText(text, font, new Size(UiUtil.S(520), 0), TextFormatFlags.WordBreak);
            int pad = Sp.X16, dot = status.HasValue ? Sp.X8 + Sp.X8 : 0;
            int margin = Glass.ShadowMargin(Glass.Size.Small);
            int w = textSize.Width + pad * 2 + dot + margin * 2, h = Math.Max(Shape.ControlHeight + Sp.X8, textSize.Height + Sp.X12 * 2) + margin * 2;
            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var shape = new RectangleF(margin, margin, w - margin * 2, h - margin * 2);
                // Toasts float over arbitrary content, so they use the opaque large fill.
                bool reduce = Theme.ReduceTransparency;
                Glass.Paint(g, shape, Shape.Capsule(shape), Glass.Size.Large, false);
                float x = shape.X + pad;
                if (status.HasValue)
                {
                    using (var b = new SolidBrush(Theme.C.StatusColor(status.Value)))
                        g.FillEllipse(b, x, shape.Y + shape.Height / 2 - Sp.X4, Sp.X8, Sp.X8);
                    x += dot;
                }
                using (var b = new SolidBrush(Theme.C.OnSurface))
                using (var sf = new StringFormat { LineAlignment = StringAlignment.Center })
                    g.DrawString(text, font, b, new RectangleF(x, shape.Y, shape.Right - x - pad + Sp.X4, shape.Height), sf);
            }
            return bmp;
        }
    }
}
