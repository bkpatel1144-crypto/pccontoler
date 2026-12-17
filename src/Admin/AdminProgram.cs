using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    static class AdminProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            UiUtil.MakeDpiAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Test options: --data DIR (settings folder), --password X (not saved), --add host:port, --udp N, --snapshot DIR,
            //               --callback-port N, --callback-bind IP
            string data = Arg(args, "--data");
            string password = Arg(args, "--password");
            string add = Arg(args, "--add");
            string snapshot = Arg(args, "--snapshot");
            int udp;
            if (!int.TryParse(Arg(args, "--udp"), out udp)) udp = Const.UdpPort;
            // Computers on other Wi-Fi connect here. Tests use their own port on this PC only (no firewall question).
            int cbPort;
            if (int.TryParse(Arg(args, "--callback-port"), out cbPort) && cbPort > 0 && cbPort < 65536) CallbackServer.Port = cbPort;
            System.Net.IPAddress cbBind;
            if (System.Net.IPAddress.TryParse(Arg(args, "--callback-bind") ?? "", out cbBind)) CallbackServer.BindAddress = cbBind;
            else if (snapshot != null) CallbackServer.BindAddress = System.Net.IPAddress.Loopback;

            bool created;
            using (var single = new Mutex(true, "Local\\OfficeSightAdmin" + (snapshot != null ? "Test" : ""), out created))
            {
                if (!created)
                {
                    // Already running (maybe hidden in the tray): ask it to show its window.
                    try { using (var ev = EventWaitHandle.OpenExisting(MainForm.ShowEventName)) ev.Set(); } catch { }
                    return 0;
                }

                var settings = AdminSettings.Load(data);
                if (password != null)
                {
                    settings.Ephemeral = true;
                    settings.SetPassword(password);
                }
                if (settings.Key == null)
                {
                    using (var d = new PasswordDialog("Welcome to " + Const.Product,
                        "Create the office password. You'll type the same password when installing the agent on each employee PC. Keep it secret; anyone with it can view the PCs.",
                        true, true))
                    {
                        if (d.ShowDialog() != DialogResult.OK) return 1;
                        settings.SetPassword(d.Password);
                    }
                }

                var extra = new List<IPEndPoint>();
                if (add != null)
                {
                    string host; int port;
                    if (MainForm.ParseHost(add, out host, out port) && !settings.ManualHosts.Contains(add))
                    {
                        settings.ManualHosts.Add(add);
                        IPAddress ip;
                        if (IPAddress.TryParse(host, out ip)) extra.Add(new IPEndPoint(ip, udp));
                    }
                }

                settings.FirstRunDefaults();
                bool tray = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
                var form = new MainForm(settings, udp, extra, tray);
                if (snapshot != null) form.Shown += async delegate { await Snapshots(form, snapshot); };
                Application.Run(form);
            }
            return 0;
        }

        /// <summary>Self-test: shows each window and saves what is on screen as PNG files, then exits.</summary>
        static async Task Snapshots(MainForm form, string dir)
        {
            Directory.CreateDirectory(dir);
            await Task.Delay(7000);
            form.PreviewSeed();
            await Task.Delay(1500);
            await Save(form, Path.Combine(dir, "01-main.png"));
            form.SetStatus("Rules saved and sent to 1 online PC", Status.Success);
            await Task.Delay(600);
            await Save(form, Path.Combine(dir, "02-main-toast.png"));
            var tile = form.Tiles.FirstOrDefault();
            if (tile != null)
            {
                var viewer = new ViewerForm(form, tile, true);
                viewer.Show();
                await Task.Delay(6000);
                await Save(viewer, Path.Combine(dir, "03-viewer.png"));
                viewer.Close();

                var files = new FileBrowserForm(form, tile);
                files.Show();
                await Task.Delay(5000);
                await Save(files, Path.Combine(dir, "04-files.png"));
                files.Close();

                var reports = new ReportsForm(form);
                reports.Show();
                await Task.Delay(5000);
                await Save(reports, Path.Combine(dir, "05-reports.png"));
                reports.Close();

                var detail = new ReportDetailForm(form, tile, DateTime.Today);
                detail.Show();
                await Task.Delay(4000);
                await Save(detail, Path.Combine(dir, "06-report-detail.png"));
                detail.Close();

                var history = new HistoryForm(form, tile);
                history.Show();
                await Task.Delay(6000);
                await Save(history, Path.Combine(dir, "07-history.png"));
                history.Close();

                var rules = new RulesForm(form.Settings.Policy);
                rules.Show(form);
                await Task.Delay(1000);
                await Save(rules, Path.Combine(dir, "08-rules.png"));
                rules.Close();

                var msg = new EmployeeMessagePopup(form, tile, "10:42", "[HELP] The printer on the first floor says paper jam and I can't print the lab reports.");
                msg.Show();
                await Task.Delay(800);
                await Save(msg, Path.Combine(dir, "09-help-request.png"));
                msg.Close();
            }
            var pw = new PasswordDialog("Change office password", "Then, on each employee PC, open OfficeSight setup again and choose “Change password”.", true);
            pw.Show();
            await Task.Delay(500);
            pw.Controls.OfType<GButton>().First().PerformClick();
            await Task.Delay(700);
            await Save(pw, Path.Combine(dir, "10-password-error.png"));
            pw.Close();

            var confirm = new DialogForm(Const.Product, 440);
            confirm.AddHeading("Lock all 4 online screens?", Ico.Warning, Status.Caution);
            confirm.AddText("Employees see a lock screen until you unlock them here. Their work stays open.");
            confirm.AddAction("Lock 4 PCs", ButtonKind.Danger, DialogResult.OK);
            confirm.AddAction("Cancel", ButtonKind.Tonal, DialogResult.Cancel);
            confirm.Show(form);
            await Task.Delay(600);
            await Save(confirm, Path.Combine(dir, "11-confirm.png"));
            confirm.Close();

            // 1.3: tree filters, network scan, details, devices, alerts.
            form.PreviewSelect("type:macos");
            await Task.Delay(800);
            await Save(form, Path.Combine(dir, "12-macs.png"));
            form.PreviewSelect("group:Lab");
            await Task.Delay(800);
            await Save(form, Path.Combine(dir, "13-group.png"));

            form.PreviewScan();
            for (int i = 0; i < 240 && form.Scanning; i++) await Task.Delay(500);
            form.PreviewSelect("other");
            await Task.Delay(1000);
            await Save(form, Path.Combine(dir, "14-other-devices.png"));
            var dev = form.PreviewDevices.FirstOrDefault();
            if (dev != null)
            {
                var df = new DeviceForm(form, dev);
                df.Show(form);
                await Task.Delay(600);
                await Save(df, Path.Combine(dir, "15-device.png"));
                df.Close();
            }
            form.PreviewSelect("all");
            await Task.Delay(500);

            var live = form.Tiles.FirstOrDefault(t => t.IsOnline);
            if (live != null)
            {
                DetailsForm.Open(form, live);
                await Task.Delay(3000);
                var d = Application.OpenForms.OfType<DetailsForm>().FirstOrDefault();
                if (d != null) { await Save(d, Path.Combine(dir, "16-details.png")); d.Close(); }
                form.AddAlerts(live, new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\tapp\tClosed YouTube Music (blocked app)" });
            }
            var mac = form.Tiles.FirstOrDefault(t => t.IsMacPc);
            if (mac != null)
            {
                form.AddAlerts(mac, new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\ttamper\tOfficeSight was stopped on this Mac and has been started again" });
                DetailsForm.Open(form, mac);
                await Task.Delay(800);
                var d = Application.OpenForms.OfType<DetailsForm>().FirstOrDefault();
                if (d != null) { await Save(d, Path.Combine(dir, "17-details-offline-mac.png")); d.Close(); }
            }
            // 1.4: attendance, health, fix tools.
            AttendanceForm.Open(form);
            await Task.Delay(9000);
            var att = Application.OpenForms.OfType<AttendanceForm>().FirstOrDefault();
            if (att != null) { await Save(att, Path.Combine(dir, "20-attendance.png")); att.Close(); }
            if (live != null)
            {
                var em = new EmployeeMonthForm(form, live, new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1));
                em.Show(form);
                await Task.Delay(4000);
                await Save(em, Path.Combine(dir, "21-employee-month.png"));
                var fd = new FixDayForm(form.Attendance, AttendanceBook.KeyOf(live), DateTime.Today.AddDays(-1), null);
                fd.Show(em);
                await Task.Delay(600);
                await Save(fd, Path.Combine(dir, "22-fix-day.png"));
                fd.Close();
                em.Close();
                var pop = new FixRequestPopup(form, live, new AttendanceBook.Request { Employee = "Priya", Date = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"), In = "09:40", Out = "18:30", Reason = "PC was off in the morning; I was at the reception desk" });
                pop.Show();
                await Task.Delay(600);
                await Save(pop, Path.Combine(dir, "23-fix-request.png"));
                pop.Close();
            }
            var ar = new AttendanceRulesForm(form.Attendance);
            ar.Show(form);
            await Task.Delay(600);
            await Save(ar, Path.Combine(dir, "24-attendance-rules.png"));
            ar.Close();
            HealthForm.Open(form);
            await Task.Delay(9000);
            var hf = Application.OpenForms.OfType<HealthForm>().FirstOrDefault();
            if (hf != null) { await Save(hf, Path.Combine(dir, "25-health.png")); hf.Close(); }
            if (live != null)
            {
                PcToolsForm.Open(form, live, 0);
                await Task.Delay(5000);
                var tf = Application.OpenForms.OfType<PcToolsForm>().FirstOrDefault();
                if (tf != null)
                {
                    await Save(tf, Path.Combine(dir, "26-tools-health.png"));
                    PcToolsForm.Open(form, live, 1);
                    await Task.Delay(5000);
                    await Save(tf, Path.Combine(dir, "27-tools-apps.png"));
                    PcToolsForm.Open(form, live, 2);
                    await Task.Delay(5000);
                    await Save(tf, Path.Combine(dir, "28-tools-services.png"));
                    PcToolsForm.Open(form, live, 4);
                    await Task.Delay(800);
                    await Save(tf, Path.Combine(dir, "29-tools-command.png"));
                    tf.Close();
                }
                form.AddAlerts(live, new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\thealth\tDisk almost full: 4 GB free of 237 GB" });
            }
            var rules2 = new RulesForm(new Policy { AskAwayMinutes = 15, PrivateApps = { "whatsapp", "gmail" } });
            rules2.Show(form);
            await Task.Delay(1000);
            await Save(rules2, Path.Combine(dir, "30-rules-trust.png"));
            rules2.Close();

            var alerts = new AlertsForm(form);
            alerts.Show(form);
            await Task.Delay(800);
            await Save(alerts, Path.Combine(dir, "18-alerts.png"));
            alerts.Close();
            form.Size = new Size(UiUtil.S(860), form.Height);
            await Task.Delay(800);
            await Save(form, Path.Combine(dir, "19-narrow.png"));
            await Task.Delay(800);
            form.Tag = "exit";
            Application.Exit();
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);
        struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>Copies the window from the screen, so it is exactly what a person sees.</summary>
        static async Task Save(Form f, string path)
        {
            f.Activate();
            f.BringToFront();
            await Task.Delay(400);
            Rectangle r = f.Bounds;
            RECT rc;
            if (DwmGetWindowAttribute(f.Handle, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out rc, 16) == 0)
                r = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            using (var bmp = new Bitmap(r.Width, r.Height))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                bmp.Save(path, ImageFormat.Png);
            }
        }

        static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }
}
