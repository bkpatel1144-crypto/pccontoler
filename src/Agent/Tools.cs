using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// The PC checks itself: disk space, antivirus, firewall, waiting updates and memory. Plain words, few kinds,
    /// so the admin gets a short list instead of a wall of warnings.
    /// </summary>
    static class PcHealth
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        public static Msg Check()
        {
            var issues = new List<HealthIssue>();
            var r = new Msg("health");

            long freeGb = -1, totalGb = -1;
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
                freeGb = d.AvailableFreeSpace / (1024L * 1024 * 1024);
                totalGb = d.TotalSize / (1024L * 1024 * 1024);
                if (d.AvailableFreeSpace < 5L * 1024 * 1024 * 1024 || d.AvailableFreeSpace * 10 < d.TotalSize)
                    issues.Add(new HealthIssue { Kind = HealthIssue.Disk, Text = "Only " + freeGb + " GB free of " + totalGb + " GB on " + d.Name.TrimEnd('\\') + ". Delete old files or empty the Recycle Bin; a full disk makes Windows slow and stops updates." });
            }
            catch { }
            r.Set("diskFreeGB", freeGb).Set("diskGB", totalGb);

            string avName;
            int avOn, avCurrent;
            Antivirus(out avName, out avOn, out avCurrent);
            r.Set("av", avName).Set("avOn", avOn).Set("avCurrent", avCurrent);
            if (avOn == 0) issues.Add(new HealthIssue { Kind = HealthIssue.Antivirus, Text = (avName.Length > 0 ? avName : "Antivirus") + " is turned off. Turn it back on in Windows Security → Virus & threat protection." });
            else if (avCurrent == 0) issues.Add(new HealthIssue { Kind = HealthIssue.Antivirus, Text = (avName.Length > 0 ? avName : "Antivirus") + " is out of date. Connect the PC to the internet and run Windows Update." });

            int fw = FirewallOn();
            r.Set("fw", fw);
            if (fw == 0) issues.Add(new HealthIssue { Kind = HealthIssue.Firewall, Text = "Windows Firewall is off. Turn it on in Windows Security → Firewall & network protection." });

            long uptimeMin = (long)(GetTickCount64() / 60000);
            bool reboot = RebootPending();
            r.Set("reboot", reboot).Set("uptimeMin", uptimeMin);
            if (reboot) issues.Add(new HealthIssue { Kind = HealthIssue.Restart, Text = "Windows updates are waiting for a restart. Restart the PC at the end of the day." });
            else if (uptimeMin > 14 * 24 * 60) issues.Add(new HealthIssue { Kind = HealthIssue.Restart, Text = "Not restarted for " + (uptimeMin / (24 * 60)) + " days. A restart clears slowdowns and finishes updates." });

            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            int load = GlobalMemoryStatusEx(ref mem) ? (int)mem.dwMemoryLoad : -1;
            r.Set("ram", load).Set("ramMB", mem.ullTotalPhys / (1024 * 1024));
            if (load >= 92) issues.Add(new HealthIssue { Kind = HealthIssue.Memory, Text = "Memory is " + load + "% full. Close apps that aren't needed, or add more memory (RAM) to this PC." });

            r.Set("issues", issues.Count);
            r.Body = Tsv.Encode(issues.Select(i => new[] { i.Kind, i.Text }));
            return r;
        }

        /// <summary>Antivirus from Windows Security Center: on (1/0/-1 unknown) and up to date (1/0/-1).</summary>
        static void Antivirus(out string name, out int on, out int current)
        {
            name = "";
            on = -1;
            current = -1;
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                {
                    var names = new List<string>();
                    bool anyOn = false, anyCurrent = false, any = false;
                    foreach (System.Management.ManagementObject o in s.Get())
                    {
                        any = true;
                        names.Add(Convert.ToString(o["displayName"]));
                        uint state = Convert.ToUInt32(o["productState"]);
                        // Bits 12-15: 1 = scanning on. Bits 4-7: 0 = signatures up to date.
                        bool enabled = ((state >> 12) & 0xF) == 1;
                        if (enabled) { anyOn = true; if (((state >> 4) & 0xF) == 0) anyCurrent = true; }
                    }
                    if (any)
                    {
                        name = string.Join(", ", names.Distinct());
                        on = anyOn ? 1 : 0;
                        current = anyOn ? (anyCurrent ? 1 : 0) : -1;
                    }
                }
            }
            catch { }
        }

        static int FirewallOn()
        {
            try
            {
                const string root = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
                int on = 0, known = 0;
                foreach (var p in new[] { "StandardProfile", "PublicProfile", "DomainProfile" })
                    using (var k = Registry.LocalMachine.OpenSubKey(root + p))
                    {
                        object v = k != null ? k.GetValue("EnableFirewall") : null;
                        if (v == null) continue;
                        known++;
                        if (Convert.ToInt32(v) != 0) on++;
                    }
                if (known == 0) return -1;
                // Off only when the private and public networks are both unprotected (another firewall app may stand in).
                return on > 0 || ThirdPartyFirewall() ? 1 : 0;
            }
            catch { return -1; }
        }

        static bool ThirdPartyFirewall()
        {
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT productState FROM FirewallProduct"))
                    foreach (System.Management.ManagementObject o in s.Get())
                        if (((Convert.ToUInt32(o["productState"]) >> 12) & 0xF) == 1) return true;
            }
            catch { }
            return false;
        }

        static bool RebootPending()
        {
            foreach (var path in new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"
            })
            {
                try { using (var k = Registry.LocalMachine.OpenSubKey(path)) if (k != null) return true; } catch { }
            }
            return false;
        }

        /// <summary>Checks every 15 minutes and raises one alert per kind per day (memory only when it stays full).</summary>
        public static void Monitor(Action<string, string> alert)
        {
            var lastSent = new Dictionary<string, DateTime>();
            int memoryStreak = 0;
            Thread.Sleep(TimeSpan.FromMinutes(3));
            while (true)
            {
                try
                {
                    var r = Check();
                    var kinds = new HashSet<string>();
                    foreach (var row in Tsv.Decode(r.Body))
                    {
                        if (row.Length < 2 || !kinds.Add(row[0])) continue;
                        if (row[0] == HealthIssue.Memory && ++memoryStreak < 3) continue;
                        DateTime last;
                        if (lastSent.TryGetValue(row[0], out last) && (DateTime.Now - last).TotalHours < 24) continue;
                        lastSent[row[0]] = DateTime.Now;
                        alert("health", HealthIssue.Title(row[0]) + ": " + row[1]);
                    }
                    if (!kinds.Contains(HealthIssue.Memory)) memoryStreak = 0;
                }
                catch { }
                Thread.Sleep(TimeSpan.FromMinutes(15));
            }
        }
    }

    /// <summary>
    /// Fixing things without taking over the screen: running apps, services, installed apps and a command.
    /// Every change shows a short notice to the employee and goes into this PC's activity log.
    /// </summary>
    static class FixTools
    {
        static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost",
            "dwm", "registry", "memory compression", "secure system", "officesightagent"
        };

        public static Msg Processes()
        {
            var procs = Process.GetProcesses();
            var before = new Dictionary<int, TimeSpan>();
            foreach (var p in procs) { try { before[p.Id] = p.TotalProcessorTime; } catch { } }
            var sw = Stopwatch.StartNew();
            Thread.Sleep(700);
            double ms = sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
            var rows = new List<string[]>();
            foreach (var p in procs)
            {
                try
                {
                    if (p.Id == 0) continue;
                    string cpu = "0";
                    TimeSpan t0;
                    try
                    {
                        if (before.TryGetValue(p.Id, out t0))
                            cpu = Math.Max(0, Math.Min(100, (p.TotalProcessorTime - t0).TotalMilliseconds * 100 / ms)).ToString("0.0", CultureInfo.InvariantCulture);
                    }
                    catch { }
                    string title = "";
                    try { title = p.MainWindowTitle; } catch { }
                    rows.Add(new[]
                    {
                        p.Id.ToString(CultureInfo.InvariantCulture), p.ProcessName, cpu,
                        (p.WorkingSet64 / (1024 * 1024)).ToString(CultureInfo.InvariantCulture),
                        p.SessionId.ToString(CultureInfo.InvariantCulture), title
                    });
                }
                catch { }
                finally { p.Dispose(); }
            }
            return new Msg("procs") { Body = Tsv.Encode(rows) };
        }

        public static string Kill(int pid)
        {
            using (var p = Process.GetProcessById(pid))
            {
                string name = p.ProcessName;
                if (Protected.Contains(name) || pid == Process.GetCurrentProcess().Id)
                    throw new InvalidOperationException(name + " is part of Windows (or OfficeSight) and can't be closed from here.");
                p.Kill();
                p.WaitForExit(5000);
                return name;
            }
        }

        public static Msg Services()
        {
            var rows = new List<string[]>();
            foreach (var s in ServiceController.GetServices())
            {
                try
                {
                    string start;
                    try { start = s.StartType.ToString(); } catch { start = ""; }
                    rows.Add(new[] { s.ServiceName, s.DisplayName, s.Status.ToString(), start });
                }
                catch { }
                finally { s.Dispose(); }
            }
            return new Msg("services") { Body = Tsv.Encode(rows.OrderBy(r => r[1], StringComparer.OrdinalIgnoreCase)) };
        }

        public static string Service(string name, string action)
        {
            if (string.Equals(name, Const.ServiceName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("OfficeSight itself can't be stopped from here.");
            using (var s = new ServiceController(name))
            {
                string display = s.DisplayName;
                var wait = TimeSpan.FromSeconds(30);
                switch (action)
                {
                    case "start":
                        if (s.Status != ServiceControllerStatus.Running) { s.Start(); s.WaitForStatus(ServiceControllerStatus.Running, wait); }
                        break;
                    case "stop":
                        if (s.Status != ServiceControllerStatus.Stopped) { s.Stop(); s.WaitForStatus(ServiceControllerStatus.Stopped, wait); }
                        break;
                    case "restart":
                        if (s.Status != ServiceControllerStatus.Stopped) { s.Stop(); s.WaitForStatus(ServiceControllerStatus.Stopped, wait); }
                        s.Start();
                        s.WaitForStatus(ServiceControllerStatus.Running, wait);
                        break;
                    default:
                        throw new ArgumentException("Unknown action");
                }
                return display;
            }
        }

        /// <summary>Installed programs from the registry (both 64- and 32-bit lists), without Windows updates.</summary>
        public static Msg InstalledApps()
        {
            var rows = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var root = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (root == null) continue;
                        foreach (var sub in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var k = root.OpenSubKey(sub))
                                {
                                    string name = Convert.ToString(k.GetValue("DisplayName") ?? "").Trim();
                                    if (name.Length == 0 || Convert.ToInt32(k.GetValue("SystemComponent") ?? 0) == 1 || k.GetValue("ParentKeyName") != null) continue;
                                    string version = Convert.ToString(k.GetValue("DisplayVersion") ?? "");
                                    string publisher = Convert.ToString(k.GetValue("Publisher") ?? "");
                                    string date = Convert.ToString(k.GetValue("InstallDate") ?? "");
                                    if (date.Length == 8) date = date.Substring(0, 4) + "-" + date.Substring(4, 2) + "-" + date.Substring(6, 2); else date = "";
                                    long kb = 0;
                                    try { kb = Convert.ToInt64(k.GetValue("EstimatedSize") ?? 0); } catch { }
                                    string mb = kb > 0 ? Math.Max(1, kb / 1024).ToString(CultureInfo.InvariantCulture) : "";
                                    rows[name + "|" + version] = new[] { name, version, publisher, date, mb };
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
            return new Msg("apps") { Body = Tsv.Encode(rows.Values.OrderBy(r => r[0], StringComparer.OrdinalIgnoreCase)) };
        }

        /// <summary>Runs one command line (cmd.exe /c) hidden, for at most 60 seconds, and returns what it printed.</summary>
        public static Msg Run(string command, int timeoutSec)
        {
            command = (command ?? "").Trim();
            if (command.Length == 0) throw new ArgumentException("Type a command first.");
            if (command.Length > 2000) throw new ArgumentException("The command is too long.");
            timeoutSec = Math.Max(5, Math.Min(60, timeoutSec));
            var psi = new ProcessStartInfo("cmd.exe", "/d /c " + command)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                StandardErrorEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            };
            var output = new StringBuilder();
            const int max = 256 * 1024;
            DataReceivedEventHandler add = (s, e) =>
            {
                if (e.Data == null) return;
                lock (output) if (output.Length < max) output.AppendLine(e.Data);
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += add;
                p.ErrorDataReceived += add;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                bool done = p.WaitForExit(timeoutSec * 1000);
                if (!done) { try { p.Kill(); } catch { } }
                else p.WaitForExit();
                string text;
                lock (output) text = output.ToString();
                if (text.Length >= max) text += "\r\n(output cut at 256 KB)";
                var r = new Msg("run").Set("exit", done ? p.ExitCode : -1).Set("timedOut", !done);
                r.Body = Encoding.UTF8.GetBytes(text);
                return r;
            }
        }
    }
}
