using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OfficeConnect
{
    public static class UiUtil
    {
        static float scale = 0;

        public static float Scale
        {
            get
            {
                if (scale == 0)
                {
                    try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f; }
                    catch { scale = 1; }
                    if (scale < 1) scale = 1;
                }
                return scale;
            }
        }

        public static int S(int px) { return (int)Math.Round(px * Scale); }
        public static Size S(int w, int h) { return new Size(S(w), S(h)); }

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        public static void MakeDpiAware()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        static Icon appIcon;

        /// <summary>The OfficeSight logo (a white lens on a black tile, as on the website), drawn at runtime so no icon files are needed.</summary>
        public static Icon AppIcon
        {
            get
            {
                if (appIcon == null) appIcon = MakeIcon(Color.FromArgb(9, 9, 11));
                return appIcon;
            }
        }

        public static Icon MakeIcon(Color color)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (var path = RoundRect(new RectangleF(0.5f, 0.5f, 31, 31), 7))
                    using (var b = new SolidBrush(color))
                        g.FillPath(b, path);
                    using (var w = new SolidBrush(Color.White))
                    using (var c = new SolidBrush(color))
                    {
                        g.FillEllipse(w, 6.5f, 6.5f, 19, 19);   // lens ring
                        g.FillEllipse(c, 9.5f, 9.5f, 13, 13);
                        g.FillEllipse(w, 13, 13, 6, 6);         // pupil
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.#") + " MB";
            return (bytes / 1024.0 / 1024 / 1024).ToString("0.##") + " GB";
        }
    }

}
