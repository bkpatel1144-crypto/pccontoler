using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace OfficeConnect.Agent
{
    static class Installer
    {
        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Const.Product); }
        }

        public static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Const.Product); }
        }

        public static string KeyFile { get { return Path.Combine(DataDir, "agent.key"); } }
        public static string InstalledExe { get { return Path.Combine(InstallDir, "OfficeSightAgent.exe"); } }
        const string FirewallRule = "OfficeSight Agent";
        const string LegacyFirewallRule = "HCL Office Connect Agent";

        static string LegacyInstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Const.LegacyProduct); }
        }

        static string LegacyDataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Const.LegacyProduct); }
        }

        /// <summary>The key of this version, or of an older "HCL Office Connect" install that hasn't been updated yet.</summary>
        static string ExistingKeyFile
        {
            get
            {
                if (File.Exists(KeyFile)) return KeyFile;
                string legacy = Path.Combine(LegacyDataDir, "agent.key");
                return File.Exists(legacy) ? legacy : KeyFile;
            }
        }

        static bool LegacyInstalled
        {
            get
            {
                try { using (var sc = new ServiceControllerLite(Const.LegacyServiceName)) return sc.Exists; }
                catch { return false; }
            }
        }

        /// <summary>
        /// Updating from version 1.2 or older (named "HCL Office Connect"): removes the old service, firewall rule and
        /// program folder, and moves its activity history, screenshots and audit log to the new folder.
        /// </summary>
        static void RetireLegacyInstall()
        {
            if (LegacyInstalled)
            {
                Run("sc.exe", "stop " + Const.LegacyServiceName);
                for (int i = 0; i < 30; i++)
                {
                    using (var sc = new ServiceControllerLite(Const.LegacyServiceName))
                        if (!sc.Exists || sc.IsStopped) break;
                    Thread.Sleep(500);
                }
                Run("sc.exe", "delete " + Const.LegacyServiceName);
                foreach (var p in Process.GetProcessesByName("OfficeConnectAgent"))
                {
                    try { if (p.Id != Process.GetCurrentProcess().Id) { p.Kill(); p.WaitForExit(3000); } } catch { }
                    finally { p.Dispose(); }
                }
            }
            Run("netsh", "advfirewall firewall delete rule name=\"" + LegacyFirewallRule + "\"");
            try
            {
                if (Directory.Exists(LegacyDataDir) && !Directory.Exists(DataDir)) Directory.Move(LegacyDataDir, DataDir);
            }
            catch { }
            try { if (Directory.Exists(LegacyInstallDir)) Directory.Delete(LegacyInstallDir, true); } catch { }
        }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool IsInstalled()
        {
            try
            {
                using (var sc = new ServiceControllerLite(Const.ServiceName)) return sc.Exists || LegacyInstalled;
            }
            catch { return false; }
        }

        /// <summary>Relaunches this exe with "Run as administrator". Returns the child's exit code, or -1 if refused.</summary>
        public static int RunElevated(string args)
        {
            try
            {
                var psi = new ProcessStartInfo(Program.ExePath, args) { Verb = "runas", UseShellExecute = true };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return -1;
            }
        }

        /// <summary>True when this PC already has an office password set.</summary>
        /// <summary>The admin PC's address for a PC on another Wi-Fi (kept first; the admin app adds its own addresses later).</summary>
        public static void AddAdminAddress(string address)
        {
            Directory.CreateDirectory(DataDir);
            string file = AgentHelper.HubsFile(DataDir);
            var old = File.Exists(file) ? File.ReadAllLines(file) : new string[0];
            var list = Callback.CleanHubs(new[] { address }.Concat(old));
            File.WriteAllLines(file, list.ToArray());
        }

        public static List<string> AdminAddresses()
        {
            try { string file = AgentHelper.HubsFile(DataDir); return File.Exists(file) ? Callback.CleanHubs(File.ReadAllLines(file)) : new List<string>(); }
            catch { return new List<string>(); }
        }

        public static bool HasKey { get { return File.Exists(ExistingKeyFile); } }

        /// <summary>
        /// True if there is no key yet, or the password matches the installed office password (false if the key can't be read).
        /// This stops anyone without the office password from re-keying or removing the agent.
        /// </summary>
        public static bool PasswordMatches(string pw, string action)
        {
            if (!HasKey) return true;
            byte[] stored;
            try { stored = Convert.FromBase64String(File.ReadAllText(ExistingKeyFile).Trim()); }
            catch (Exception ex)
            {
                // A key that exists but can't be read must not let anyone through. (An administrator of this PC can
                // still delete the key file by hand and set the agent up again.)
                try { new AuditLog(Path.Combine(DataDir, "audit.log")).Write("The stored office key couldn't be read (" + ex.Message + "); refused to " + action + " the agent"); } catch { }
                return false;
            }
            if (pw != null && CryptoUtil.FixedTimeEquals(CryptoUtil.DeriveKey(pw), stored)) return true;
            try { new AuditLog(Path.Combine(DataDir, "audit.log")).Write("Wrong office password typed while trying to " + action + " the agent"); } catch { }
            return false;
        }

        /// <summary>Command-line install (scripts and remote deployment). Without --quiet it opens the setup window.</summary>
        public static int Install(string password, string currentPassword, bool quiet, string adminAddress = null)
        {
            if (!quiet) return SetupForm.Run(SetupForm.Mode.Install);
            if (!PasswordMatches(currentPassword, "change")) { Console.WriteLine("Not changed: the current office password is needed (--current-password)."); return 5; }
            if (password == null || password.Length < 8) { Console.WriteLine("Give the office password with --password-file <file> or --password (at least 8 characters)."); return 3; }
            if (!string.IsNullOrEmpty(adminAddress) && Callback.CleanHubs(new[] { adminAddress }).Count == 0) { Console.WriteLine("--admin needs an address like 192.168.29.50."); return 3; }
            try
            {
                bool fw = InstallCore(password, null);
                if (!string.IsNullOrEmpty(adminAddress)) AddAdminAddress(adminAddress);
                Console.WriteLine("Installed." + (fw ? "" : " The firewall rule could not be added."));
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("Install failed: " + ex.Message); return 4; }
        }

        public static int Uninstall(string password, bool quiet)
        {
            if (!quiet) return SetupForm.Run(SetupForm.Mode.Remove);
            if (!PasswordMatches(password, "remove")) { Console.WriteLine("Not removed: the office password is needed (--password)."); return 5; }
            UninstallCore(null);
            Console.WriteLine("Removed from this PC.");
            return 0;
        }

        /// <summary>
        /// Installs or updates the agent. step(i) is called as each of the 4 steps starts
        /// (copy, password, firewall, service). Returns false if the firewall rule could not be added.
        /// </summary>
        public static bool InstallCore(string password, Action<int> step)
        {
            if (password == null || password.Length < 8) throw new ArgumentException("The office password must have at least 8 characters.");
            byte[] key = CryptoUtil.DeriveKey(password);
            if (step != null) step(0);

            RetireLegacyInstall();
            // Stop an older copy so its files can be replaced.
            Run("sc.exe", "stop " + Const.ServiceName);
            WaitForServiceStopped();
            AgentService.KillStrayHelpers();

            Directory.CreateDirectory(InstallDir);
            string target = InstalledExe;
            if (!string.Equals(Path.GetFullPath(Program.ExePath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; ; i++)
                {
                    try { File.Copy(Program.ExePath, target, true); break; }
                    catch (IOException) { if (i > 10) throw; Thread.Sleep(500); }
                }
            }

            // Key file: only SYSTEM and Administrators may read it.
            if (step != null) step(1);
            Directory.CreateDirectory(DataDir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(DataDir, sec);
            File.WriteAllText(KeyFile, Convert.ToBase64String(key));

            // Firewall: allow the admin app on the local network only.
            if (step != null) step(2);
            Run("netsh", "advfirewall firewall delete rule name=\"" + FirewallRule + "\"");
            int fw = Run("netsh", "advfirewall firewall add rule name=\"" + FirewallRule + "\" dir=in action=allow program=\"" + target +
                "\" enable=yes profile=any remoteip=localsubnet");

            // Service: starts with Windows, restarts itself if stopped.
            if (step != null) step(3);
            bool exists;
            using (var sc = new ServiceControllerLite(Const.ServiceName)) exists = sc.Exists;
            if (!exists)
            {
                int rc = Run("sc.exe", "create " + Const.ServiceName + " binPath= \"\\\"" + target + "\\\" --service\" start= auto DisplayName= \"" + Const.Product + " Agent\"");
                if (rc != 0) throw new InvalidOperationException("Windows didn't create the background service (error " + rc + ").");
            }
            else Run("sc.exe", "config " + Const.ServiceName + " start= auto");
            Run("sc.exe", "description " + Const.ServiceName + " \"Lets the office administrator view this screen, help remotely and exchange files.\"");
            Run("sc.exe", "failure " + Const.ServiceName + " reset= 86400 actions= restart/5000/restart/5000/restart/5000");
            Run("sc.exe", "start " + Const.ServiceName);

            new AuditLog(Path.Combine(DataDir, "audit.log")).Write("Installed version " + Const.Version + " by " + WindowsIdentity.GetCurrent().Name);
            return fw == 0;
        }

        /// <summary>Removes the agent. step(i): 0 stop service, 1 remove rules and firewall, 2 delete files.</summary>
        public static void UninstallCore(Action<int> step)
        {
            if (step != null) step(0);
            RetireLegacyInstall();
            Run("sc.exe", "stop " + Const.ServiceName);
            WaitForServiceStopped();
            Run("sc.exe", "delete " + Const.ServiceName);
            AgentService.KillStrayHelpers();
            if (step != null) step(1);
            Run("netsh", "advfirewall firewall delete rule name=\"" + FirewallRule + "\"");
            try { PolicyEnforcer.RemoveMachineRules(DataDir); } catch { }
            if (step != null) step(2);
            try { File.Delete(KeyFile); } catch { }
            new AuditLog(Path.Combine(DataDir, "audit.log")).Write("Uninstalled by " + WindowsIdentity.GetCurrent().Name);

            bool runningFromInstallDir = Path.GetFullPath(Program.ExePath).StartsWith(Path.GetFullPath(InstallDir), StringComparison.OrdinalIgnoreCase);
            if (runningFromInstallDir)
            {
                // Can't delete our own running exe: let cmd remove the folder after we exit.
                var psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + InstallDir + "\"")
                { CreateNoWindow = true, UseShellExecute = false };
                Process.Start(psi);
            }
            else
            {
                try { Directory.Delete(InstallDir, true); } catch { }
            }
        }

        static void WaitForServiceStopped()
        {
            for (int i = 0; i < 30; i++)
            {
                using (var sc = new ServiceControllerLite(Const.ServiceName))
                    if (!sc.Exists || sc.IsStopped) return;
                Thread.Sleep(500);
            }
        }


        static int Run(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }

    /// <summary>Tiny wrapper over System.ServiceProcess.ServiceController that tolerates a missing service.</summary>
    sealed class ServiceControllerLite : IDisposable
    {
        readonly System.ServiceProcess.ServiceController sc;

        public ServiceControllerLite(string name) { sc = new System.ServiceProcess.ServiceController(name); }

        public bool Exists
        {
            get
            {
                try { var s = sc.Status; return true; }
                catch (InvalidOperationException) { return false; }
            }
        }

        public bool IsRunning
        {
            get { try { sc.Refresh(); return sc.Status == System.ServiceProcess.ServiceControllerStatus.Running; } catch { return false; } }
        }

        public bool IsStopped
        {
            get { try { sc.Refresh(); return sc.Status == System.ServiceProcess.ServiceControllerStatus.Stopped; } catch { return true; } }
        }

        public void Dispose() { sc.Dispose(); }
    }
}
