using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// --ui-preview DIR: opens every employee-side window for a moment and saves what is on screen.
    /// Nothing is installed or changed; used to check the design in each theme.
    /// </summary>
    static class Preview
    {
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);
        struct RECT { public int Left, Top, Right, Bottom; }

        public static int Run(string dir)
        {
            Directory.CreateDirectory(dir);

            var setup = SetupForm.ForPreview(Installer.IsInstalled() ? SetupForm.Mode.Auto : SetupForm.Mode.Install);
            setup.Show();
            Snap(setup, Path.Combine(dir, "a1-setup.png"));
            setup.PreviewProgress();
            Wait(900);
            Snap(setup, Path.Combine(dir, "a2-setup-progress.png"));
            setup.PreviewDone();
            Snap(setup, Path.Combine(dir, "a3-setup-done.png"));
            setup.PreviewOtherWifi();
            Snap(setup, Path.Combine(dir, "a3b-other-wifi.png"));
            setup.Hide();
            setup.Dispose();

            var remove = SetupForm.ForPreview(SetupForm.Mode.Remove);
            remove.Show();
            Snap(remove, Path.Combine(dir, "a4-setup-remove.png"));
            remove.Dispose();

            var about = new AboutForm();
            about.Show();
            Snap(about, Path.Combine(dir, "a5-about.png"));
            about.Dispose();

            var ask = new EmployeeMessageForm(true, t => { });
            ask.Show();
            Snap(ask, Path.Combine(dir, "a6-ask-help.png"));
            ask.Dispose();

            var msg = new AdminMessageForm("Please save your work. The PCs restart at 6 pm today for updates.");
            msg.Show();
            Snap(msg, Path.Combine(dir, "a7-admin-message.png"));
            msg.Dispose();

            var banner = new BannerForm();
            banner.SetMode("view");
            Wait(600);
            SnapRect(banner.Bounds, Path.Combine(dir, "a8-banner-view.png"));
            banner.SetMode("control");
            Wait(300);
            SnapRect(banner.Bounds, Path.Combine(dir, "a9-banner-control.png"));
            banner.SetMode("none");
            banner.Dispose();

            var screen = Screen.PrimaryScreen;
            var lockForm = new LockForm(screen, true);
            lockForm.Show();
            Wait(700);
            SnapRect(screen.Bounds, Path.Combine(dir, "b1-lock.png"));
            lockForm.AllowClose = true;
            lockForm.Close();
            return 0;
        }

        static void Wait(int ms)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
        }

        static void Snap(Form f, string path)
        {
            f.Activate();
            Wait(700);
            Rectangle r = f.Bounds;
            RECT rc;
            if (DwmGetWindowAttribute(f.Handle, 9, out rc, 16) == 0) r = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            SnapRect(r, path);
        }

        static void SnapRect(Rectangle r, string path)
        {
            using (var bmp = new Bitmap(r.Width, r.Height))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
