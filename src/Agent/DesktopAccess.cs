using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    static class ScreenGrabber
    {
        static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        static readonly object Gate = new object();

        // Reused between captures so a live view doesn't allocate a new full-screen bitmap for every picture.
        static Bitmap full, scaledBmp;
        static byte[] scratch;
        // If the screen hasn't changed, the last picture is sent again instead of being scaled and encoded again.
        static ulong lastHash;
        static int lastW, lastQ, lastOutW, lastOutH;
        static byte[] lastJpeg;
        static DateTime lastUse = DateTime.UtcNow;

        /// <summary>Captures all monitors, draws the mouse pointer, scales to maxWidth and returns JPEG bytes.</summary>
        public static byte[] Capture(int maxWidth, int quality, out int outW, out int outH)
        {
            lock (Gate)
            {
                lastUse = DateTime.UtcNow;
                Rectangle vs = SystemInformation.VirtualScreen;
                if (full == null || full.Width != vs.Width || full.Height != vs.Height)
                {
                    if (full != null) full.Dispose();
                    full = new Bitmap(vs.Width, vs.Height, PixelFormat.Format24bppRgb);
                    lastJpeg = null;
                }
                using (var g = Graphics.FromImage(full))
                {
                    try
                    {
                        g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size, CopyPixelOperation.SourceCopy);
                        DrawCursor(g, vs);
                    }
                    catch (Exception)
                    {
                        // Happens while Windows shows the sign-in screen or a UAC prompt (secure desktop).
                        g.Clear(Color.FromArgb(20, 20, 22));
                        using (var f = new Font("Segoe UI", Math.Max(12, vs.Height / 40f)))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString("Screen not available right now\n(Windows sign-in or security prompt is showing)", f, Brushes.White, new RectangleF(0, 0, vs.Width, vs.Height), sf);
                    }
                }

                ulong hash = Hash(full);
                if (lastJpeg != null && hash == lastHash && maxWidth == lastW && quality == lastQ)
                {
                    outW = lastOutW;
                    outH = lastOutH;
                    return lastJpeg;
                }

                Bitmap outBmp = full;
                if (maxWidth > 0 && vs.Width > maxWidth)
                {
                    int h = Math.Max(1, (int)Math.Round(vs.Height * (double)maxWidth / vs.Width));
                    if (scaledBmp == null || scaledBmp.Width != maxWidth || scaledBmp.Height != h)
                    {
                        if (scaledBmp != null) scaledBmp.Dispose();
                        scaledBmp = new Bitmap(maxWidth, h, PixelFormat.Format24bppRgb);
                    }
                    outBmp = scaledBmp;
                    using (var g2 = Graphics.FromImage(outBmp))
                    {
                        // Small pictures need the better filter to stay readable; near-full size, plain bilinear is enough and cheaper.
                        g2.InterpolationMode = maxWidth * 2 < vs.Width ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
                        g2.PixelOffsetMode = PixelOffsetMode.Half;
                        g2.CompositingMode = CompositingMode.SourceCopy;
                        g2.DrawImage(full, 0, 0, outBmp.Width, outBmp.Height);
                    }
                }
                outW = outBmp.Width;
                outH = outBmp.Height;
                using (var ms = new MemoryStream())
                using (var ep = new EncoderParameters(1))
                {
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(10, Math.Min(95, quality)));
                    outBmp.Save(ms, Jpeg, ep);
                    lastJpeg = ms.ToArray();
                }
                lastHash = hash;
                lastW = maxWidth;
                lastQ = quality;
                lastOutW = outW;
                lastOutH = outH;
                return lastJpeg;
            }
        }

        /// <summary>Fast fingerprint of the picture (every 4th pixel of every 2nd row).</summary>
        static ulong Hash(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                if (scratch == null || scratch.Length < stride) scratch = new byte[stride];
                ulong h = 14695981039346656037UL;
                for (int y = 0; y < bmp.Height; y += 2)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), scratch, 0, stride);
                    for (int x = 0; x < stride - 2; x += 12)
                    {
                        h ^= (ulong)(scratch[x] | scratch[x + 1] << 8 | scratch[x + 2] << 16);
                        h *= 1099511628211UL;
                    }
                }
                return h;
            }
            finally { bmp.UnlockBits(data); }
        }

        /// <summary>Gives the big buffers back once nobody has looked at the screen for a while.</summary>
        public static void ReleaseIfIdle(TimeSpan idle)
        {
            lock (Gate)
            {
                if (DateTime.UtcNow - lastUse < idle) return;
                if (full != null) { full.Dispose(); full = null; }
                if (scaledBmp != null) { scaledBmp.Dispose(); scaledBmp = null; }
                scratch = null;
                lastJpeg = null;
            }
        }

        static void DrawCursor(Graphics g, Rectangle vs)
        {
            var ci = new Native.CURSORINFO();
            ci.cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO));
            if (!Native.GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
            Native.ICONINFO ii;
            if (!Native.GetIconInfo(ci.hCursor, out ii)) return;
            try
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    Native.DrawIconEx(hdc, ci.ptScreenPos.x - vs.Left - ii.xHotspot, ci.ptScreenPos.y - vs.Top - ii.yHotspot,
                        ci.hCursor, 0, 0, 0, IntPtr.Zero, 3 /* DI_NORMAL */);
                }
                finally { g.ReleaseHdc(hdc); }
            }
            finally
            {
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
            }
        }
    }

    static class InputInjector
    {
        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }

        /// <summary>x and y are 0..1 across the whole virtual desktop (all monitors).</summary>
        public static void Mouse(double x, double y, string action, string button)
        {
            int ax = (int)Math.Round(Clamp01(x) * 65535);
            int ay = (int)Math.Round(Clamp01(y) * 65535);
            uint flags = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
            if (action == "down")
                flags |= button == "right" ? Native.MOUSEEVENTF_RIGHTDOWN : button == "middle" ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_LEFTDOWN;
            else if (action == "up")
                flags |= button == "right" ? Native.MOUSEEVENTF_RIGHTUP : button == "middle" ? Native.MOUSEEVENTF_MIDDLEUP : Native.MOUSEEVENTF_LEFTUP;
            var inp = new Native.INPUT { type = Native.INPUT_MOUSE };
            inp.u.mi = new Native.MOUSEINPUT { dx = ax, dy = ay, dwFlags = flags };
            Send(inp);
        }

        public static void Wheel(int delta)
        {
            delta = Math.Max(-1200, Math.Min(1200, delta));
            var inp = new Native.INPUT { type = Native.INPUT_MOUSE };
            inp.u.mi = new Native.MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = Native.MOUSEEVENTF_WHEEL };
            Send(inp);
        }

        public static void Key(int vk, bool down, bool extended)
        {
            if (vk <= 0 || vk > 254) return;
            uint flags = down ? 0 : Native.KEYEVENTF_KEYUP;
            if (extended) flags |= Native.KEYEVENTF_EXTENDEDKEY;
            var inp = new Native.INPUT { type = Native.INPUT_KEYBOARD };
            inp.u.ki = new Native.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)Native.MapVirtualKey((uint)vk, 0),
                dwFlags = flags
            };
            Send(inp);
        }

        static void Send(Native.INPUT inp)
        {
            Native.SendInput(1, new[] { inp }, Marshal.SizeOf(typeof(Native.INPUT)));
        }
    }

    /// <summary>The person signed in to this PC's screen: name, Desktop folder, and a token to act as them for file work.</summary>
    sealed class UserContext
    {
        public IntPtr Token = IntPtr.Zero;
        public string UserName;
        public string Desktop;
        public bool SignedIn;

        public string DisplayName
        {
            get
            {
                if (!SignedIn) return "(nobody signed in)";
                string n = UserName ?? "";
                int i = n.IndexOf('\\');
                return i >= 0 ? n.Substring(i + 1) : n;
            }
        }

        public static UserContext Detect()
        {
            var uc = new UserContext();
            bool isSystem;
            using (var me = WindowsIdentity.GetCurrent()) isSystem = me.IsSystem;

            if (isSystem)
            {
                IntPtr tok;
                uint sid = (uint)Process.GetCurrentProcess().SessionId;
                if (!Native.WTSQueryUserToken(sid, out tok)) return uc; // at the Windows sign-in screen
                uc.Token = tok;
                using (var wi = new WindowsIdentity(tok)) uc.UserName = wi.Name;
            }
            else
            {
                using (var me = WindowsIdentity.GetCurrent()) uc.UserName = me.Name;
            }
            uc.SignedIn = true;

            IntPtr p;
            if (Native.SHGetKnownFolderPath(Native.FOLDERID_Desktop, 0, uc.Token, out p) == 0)
            {
                uc.Desktop = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
            }
            else if (!isSystem)
            {
                uc.Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }
            return uc;
        }

        /// <summary>Runs file work with the employee's own permissions, so their folders can't be used to reach system files.</summary>
        public void RunAsUser(Action a)
        {
            if (Token == IntPtr.Zero) { a(); return; }
            using (var wi = new WindowsIdentity(Token))
            using (wi.Impersonate())
                a();
        }
    }
}
