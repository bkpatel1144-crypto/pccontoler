using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    static class Program
    {
        public static string ExePath { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        [STAThread]
        static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            // --password-file keeps the password out of the process list and shell history (--password still works).
            string password = ArgOrFile(args, "--password");
            bool quiet = Has(args, "--quiet");

            if (mode == "--service")
            {
                ServiceBase.Run(new AgentService(new AuditLog(Path.Combine(Installer.DataDir, "audit.log"))));
                return 0;
            }

            UiUtil.MakeDpiAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                switch (mode)
                {
                    case "--helper":
                        return RunHelper(args, password);
                    case "--install":
                        if (!Installer.IsAdmin()) return Elevate(string.Join(" ", Quote(args)), quiet);
                        return Installer.Install(password, ArgOrFile(args, "--current-password"), quiet, Arg(args, "--admin"));
                    case "--uninstall":
                        if (!Installer.IsAdmin()) return Elevate(string.Join(" ", Quote(args)), quiet);
                        return Installer.Uninstall(password, quiet);
                    case "--ui-preview":
                        return Preview.Run(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "oc-preview"));
                    case "--setup":
                    case "":
                        // Double-click: Windows asks for administrator rights once, then the setup window opens.
                        if (!Installer.IsAdmin()) return Elevate("--setup", false);
                        return SetupForm.Run(SetupForm.Mode.Auto);
                    default:
                        Ask.Info(null, "OfficeSight agent",
                            "Double-click to set up, change the password or remove.\n\nFor scripts:\n  --install --password NEW [--current-password OLD] [--admin ADDRESS] --quiet\n  (--admin: the admin PC's address, only when this PC is on another Wi-Fi)\n  --uninstall --password X --quiet");
                        return 1;
                }
            }
            catch (Exception ex)
            {
                if (!quiet) Ask.Problem(null, "Something went wrong", ex.Message);
                return 10;
            }
        }

        static int Elevate(string args, bool quiet)
        {
            int rc = Installer.RunElevated(args);
            if (rc == -1 && !quiet)
                Ask.Info(null, "Setup needs administrator rights",
                    "Windows asks for permission because OfficeSight runs for every user of this PC. Run setup again and choose Yes, " +
                    "or ask whoever has the administrator password for this PC.", Status.Caution);
            return rc;
        }

        static int RunHelper(string[] args, string password)
        {
            bool test = Has(args, "--test");
            byte[] key;
            string dataDir;
            if (test)
            {
                if (password == null) throw new ArgumentException("--test needs --password");
                key = CryptoUtil.DeriveKey(password);
                dataDir = Arg(args, "--data") ?? Path.Combine(Path.GetTempPath(), "OfficeSight Test");
            }
            else
            {
                key = Convert.FromBase64String(File.ReadAllText(Installer.KeyFile).Trim());
                dataDir = Installer.DataDir;
            }
            Directory.CreateDirectory(dataDir);
            var audit = new AuditLog(Path.Combine(dataDir, "audit.log"));

            int tcp = ParseInt(Arg(args, "--port"), Const.TcpPort);
            int udp = ParseInt(Arg(args, "--udp"), Const.UdpPort);
            string bind = Arg(args, "--bind");
            IPAddress addr = bind != null ? IPAddress.Parse(bind) : IPAddress.Any;

            bool created;
            using (var m = new Mutex(true, "Local\\OfficeSightHelper" + (test ? "Test" : ""), out created))
            {
                if (!created) return 0;
                string hub = Arg(args, "--hub");
                new AgentHelper(key, tcp, udp, addr, audit, dataDir, !test, hub == null ? null : new[] { hub }).Run();
            }
            return 0;
        }

        static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        /// <summary>The value of NAME, or the first line of the file named by NAME-file (for example --password-file C:\deploy\pw.txt).</summary>
        static string ArgOrFile(string[] args, string name)
        {
            string file = Arg(args, name + "-file");
            if (file == null) return Arg(args, name);
            try
            {
                using (var r = new StreamReader(file, true)) return (r.ReadLine() ?? "").TrimEnd('\r', '\n');
            }
            catch (Exception ex)
            {
                Console.WriteLine("Can't read " + name + "-file: " + ex.Message);
                return null;
            }
        }

        static bool Has(string[] args, string name)
        {
            foreach (var a in args) if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static int ParseInt(string s, int def) { int v; return int.TryParse(s, out v) ? v : def; }

        static string[] Quote(string[] args)
        {
            var r = new string[args.Length];
            for (int i = 0; i < args.Length; i++) r[i] = "\"" + args[i].Replace("\"", "\\\"") + "\"";
            return r;
        }
    }

}
