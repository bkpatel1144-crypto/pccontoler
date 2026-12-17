using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace OfficeConnect.Agent
{
    /// <summary>Applies the office rules on this PC: closes blocked apps, blocks websites (hosts file) and USB drives.</summary>
    sealed class PolicyEnforcer
    {
        readonly string policyPath;
        readonly string statePath;
        readonly bool machineWide;      // false in test mode: never touch the hosts file or registry
        readonly AuditLog audit;
        readonly Action<string> notify;
        volatile Policy current;
        readonly object applyLock = new object();
        const string HostsBegin = "# BEGIN OfficeSight (managed - do not edit)";
        const string HostsEnd = "# END OfficeSight";
        const string LegacyHostsBegin = "# BEGIN HCL Office Connect (managed - do not edit)";
        const string LegacyHostsEnd = "# END HCL Office Connect";

        static readonly HashSet<string> NeverBlock = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "winlogon", "csrss", "lsass", "services", "svchost", "smss", "wininit", "dwm", "system", "idle",
            "taskmgr", "sihost", "ctfmon", "fontdrvhost", "lsaiso", "logonui", "lockapp", "searchhost", "startmenuexperiencehost",
            "shellexperiencehost", "runtimebroker", "conhost", "officeconnectagent", "officeconnectadmin", "officesightagent", "officesightadmin", "msmpeng", "securityhealthservice"
        };

        public PolicyEnforcer(string dataDir, bool machineWide, AuditLog audit, Action<string> notify)
        {
            policyPath = Path.Combine(dataDir, "policy.txt");
            statePath = Path.Combine(dataDir, "policy-state.txt");
            this.machineWide = machineWide;
            this.audit = audit;
            this.notify = notify;
            current = Policy.Load(policyPath);
        }

        public Policy Current { get { return current; } }

        /// <summary>Called with (kind, text) when something the admin should know about happens, e.g. a blocked app was closed.</summary>
        public Action<string, string> OnAlert;
        /// <summary>Called after the admin saves new rules (the employee's notice may need showing again).</summary>
        public Action OnChanged;
        bool blocksWereActive = true;

        public void Start()
        {
            ApplyMachineRules(current);
            var t = new Thread(AppLoop) { IsBackground = true, Name = "rules" };
            t.Start();
        }

        public void Update(Policy p)
        {
            lock (applyLock)
            {
                p.BlockedApps = p.BlockedApps.Where(a => !NeverBlock.Contains(a)).ToList();
                p.Save(policyPath);
                current = p;
                ApplyMachineRules(p);
            }
            audit.Write("Office rules updated: " + p.BlockedApps.Count + " blocked apps, " + p.BlockedSites.Count +
                        " blocked websites, USB drives " + (p.BlockUsb ? "blocked" : "allowed") + ", screenshots every " + p.ShotMinutes + " min");
            var changed = OnChanged;
            if (changed != null) try { changed(); } catch { }
        }

        void AppLoop()
        {
            int mySession = Process.GetCurrentProcess().SessionId;
            var lastNotice = new Dictionary<string, DateTime>();
            while (true)
            {
                try
                {
                    var pol = current;
                    bool active = pol.BlocksActive(DateTime.Now);
                    if (active != blocksWereActive)
                    {
                        blocksWereActive = active;
                        lock (applyLock) ApplyMachineRules(pol);
                        audit.Write(active ? "Work hours started: app and website blocks are on" : "Outside work hours: app and website blocks are off");
                    }
                    var blocked = pol.BlockedApps;
                    if (active && blocked.Count > 0)
                    {
                        foreach (var p in Process.GetProcesses())
                        {
                            try
                            {
                                if (p.SessionId != mySession) continue;
                                string name = p.ProcessName.ToLowerInvariant();
                                if (NeverBlock.Contains(name) || !blocked.Contains(name)) continue;
                                p.Kill();
                                DateTime last;
                                if (!lastNotice.TryGetValue(name, out last) || (DateTime.Now - last).TotalMinutes > 2)
                                {
                                    lastNotice[name] = DateTime.Now;
                                    audit.Write("Closed blocked app: " + p.ProcessName);
                                    notify(p.ProcessName + " is not allowed on this PC by your administrator.");
                                    var alert = OnAlert;
                                    if (alert != null) alert("app", "Closed " + ActivityTracker.FriendlyApp(p.ProcessName) + " (blocked app)");
                                }
                            }
                            catch { }
                            finally { p.Dispose(); }
                        }
                    }
                }
                catch { }
                Thread.Sleep(3000);
            }
        }

        void ApplyMachineRules(Policy p)
        {
            if (!machineWide) return;
            try { ApplyHosts(p.BlocksActive(DateTime.Now) ? p.BlockedSites : new List<string>()); }
            catch (Exception ex) { audit.Write("Could not update website blocking: " + ex.Message); }
            try { ApplyUsb(p.BlockUsb); }
            catch (Exception ex) { audit.Write("Could not update USB blocking: " + ex.Message); }
        }

        static string HostsPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts"); }
        }

        void ApplyHosts(List<string> sites)
        {
            string path = HostsPath;
            var utf8 = new UTF8Encoding(false);
            string text = File.Exists(path) ? File.ReadAllText(path, utf8) : "";
            var kept = new List<string>();
            bool inside = false;
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim() == HostsBegin || line.Trim() == LegacyHostsBegin) { inside = true; continue; }
                if (line.Trim() == HostsEnd || line.Trim() == LegacyHostsEnd) { inside = false; continue; }
                if (!inside) kept.Add(line);
            }
            while (kept.Count > 0 && kept[kept.Count - 1].Trim() == "") kept.RemoveAt(kept.Count - 1);
            var sb = new StringBuilder(string.Join("\r\n", kept));
            if (sites.Count > 0)
            {
                sb.Append("\r\n\r\n").Append(HostsBegin).Append("\r\n");
                foreach (var s in sites)
                    foreach (var prefix in new[] { "", "www.", "m." })
                        sb.Append("0.0.0.0 ").Append(prefix).Append(s).Append("\r\n");
                sb.Append(HostsEnd);
            }
            sb.Append("\r\n");
            string updated = sb.ToString();
            if (updated == text) return;
            // UTF-8 without a BOM: keeps any non-English comments in the file intact (ASCII turned them into "?").
            File.WriteAllText(path, updated, utf8);
            try
            {
                using (var proc = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false }))
                    proc.WaitForExit(5000);
            }
            catch { }
        }

        void ApplyUsb(bool block)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\USBSTOR", true))
            {
                if (key == null) return;
                int now = Convert.ToInt32(key.GetValue("Start", 3));
                bool weBlocked = File.Exists(statePath) && File.ReadAllText(statePath).Contains("usb=1");
                if (block && now != 4)
                {
                    key.SetValue("Start", 4, RegistryValueKind.DWord);
                    File.WriteAllText(statePath, "usb=1");
                }
                else if (!block && now == 4 && weBlocked)
                {
                    // Only undo a block we set ourselves; leave an IT department's own setting alone.
                    key.SetValue("Start", 3, RegistryValueKind.DWord);
                    File.WriteAllText(statePath, "usb=0");
                }
            }
        }

        /// <summary>Removes our website and USB blocks (used when uninstalling).</summary>
        public static void RemoveMachineRules(string dataDir)
        {
            var e = new PolicyEnforcer(dataDir, true, new AuditLog(Path.Combine(dataDir, "audit.log")), s => { });
            e.ApplyMachineRules(new Policy());
        }
    }
}
