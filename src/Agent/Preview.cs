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

            // 1.4: the employee's own windows (sample data in a temporary folder).
            string tmp = Path.Combine(Path.GetTempPath(), "officesight-preview-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var act = new Directory_(tmp);
            var view = new EmployeeView(act.Tracker, () => new Policy { ShotMinutes = 10, KeepDays = 14, AskAwayMinutes = 15, BlockedApps = { "steam" }, PrivateApps = { "whatsapp" } }, Path.Combine(tmp, "audit.log"), tmp);
            var notice = new NoticeForm(view, true);
            notice.Show();
            Snap(notice, Path.Combine(dir, "c1-notice.png"));
            notice.Dispose();
            var away = new AwayPromptForm(new AwayEntry { From = "11:05", To = "11:48" }, r => { });
            away.Show();
            Snap(away, Path.Combine(dir, "c2-away-question.png"));
            away.Dispose();
            var myDay = new MyDayForm(view, () => { });
            myDay.Show();
            Snap(myDay, Path.Combine(dir, "c3-my-day.png"));
            myDay.Dispose();
            var fix = new FixTimeForm(t => true);
            fix.Show();
            Snap(fix, Path.Combine(dir, "c4-fix-time.png"));
            fix.Dispose();
            var actions = new AdminActionsForm(view);
            actions.Show();
            Snap(actions, Path.Combine(dir, "c5-admin-actions.png"));
            actions.Dispose();
            try { Directory.Delete(tmp, true); } catch { }

            var screen = Screen.PrimaryScreen;
            var lockForm = new LockForm(screen, true);
            lockForm.Show();
            Wait(700);
            SnapRect(screen.Bounds, Path.Combine(dir, "b1-lock.png"));
            lockForm.AllowClose = true;
            lockForm.Close();
            return 0;
        }

        /// <summary>A few days of made-up activity so the windows show real numbers.</summary>
        sealed class Directory_
        {
            public readonly ActivityTracker Tracker;
            public Directory_(string tmp)
            {
                Directory.CreateDirectory(Path.Combine(tmp, "activity"));
                Directory.CreateDirectory(Path.Combine(tmp, "away"));
                var rnd = new Random(7);
                for (int d = 0; d < 7; d++)
                {
                    var day = DateTime.Today.AddDays(-d);
                    if (day.DayOfWeek == DayOfWeek.Sunday) continue;
                    var sb = new System.Text.StringBuilder();
                    int start = 9 * 60 + 50 + rnd.Next(-15, 35), end = d == 0 ? Math.Min(start + 300, DateTime.Now.Hour * 60 + DateTime.Now.Minute) : 18 * 60 + rnd.Next(0, 50);
                    for (int m = start; m < end; m++)
                    {
                        bool idle = rnd.Next(10) == 0 || (m >= 13 * 60 + 30 && m < 14 * 60);
                        string app = m % 7 == 0 ? "chrome\tGmail" : m % 3 == 0 ? "excel\tPatients.xlsx" : "tally\tTally Prime";
                        sb.Append((m / 60).ToString("00") + ":" + (m % 60).ToString("00") + "\t" + (idle ? "i" : "a") + "\t" + app + "\n");
                    }
                    File.WriteAllText(Path.Combine(tmp, "activity", day.ToString("yyyy-MM-dd") + ".tsv"), sb.ToString());
                    if (d == 0 || d == 2)
                        File.WriteAllText(Path.Combine(tmp, "away", day.ToString("yyyy-MM-dd") + ".tsv"), "11:05\t11:48\tmeeting\n15:10\t15:30\tcall\n");
                }
                File.WriteAllText(Path.Combine(tmp, "audit.log"), DateTime.Now.AddHours(-2).ToString("yyyy-MM-dd HH:mm:ss") + "  Admin viewed the screen (192.168.1.10)\n" +
                    DateTime.Now.AddHours(-1).ToString("yyyy-MM-dd HH:mm:ss") + "  Admin ran a command: ipconfig /all\n" + DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd HH:mm:ss") + "  Rules changed by admin\n");
                Tracker = new ActivityTracker(tmp, () => true);
            }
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
