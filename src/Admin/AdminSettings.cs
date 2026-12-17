using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace OfficeConnect.Admin
{
    sealed class AdminSettings
    {
        public readonly string Dir;
        public byte[] Key;
        public readonly List<string> ManualHosts = new List<string>();
        public readonly AuditLog Log;
        public bool Ephemeral; // test mode: never write the key to disk

        AdminSettings(string dir)
        {
            Dir = dir;
            Directory.CreateDirectory(dir);
            Log = new AuditLog(Path.Combine(dir, "admin-audit.log"));
        }

        string KeyPath { get { return Path.Combine(Dir, "office.key"); } }
        string HostsPath { get { return Path.Combine(Dir, "pcs.txt"); } }

        public static string ReceivedDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Const.Product, "Received"); }
        }

        /// <summary>Version 1.2 and older were called "HCL Office Connect": keep their password, PC list, rules and received files.</summary>
        static void MigrateLegacy()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var moves = new[]
            {
                new[] { Path.Combine(appData, Const.LegacyProduct + " Admin"), Path.Combine(appData, Const.Product + " Admin") },
                new[] { Path.Combine(docs, Const.LegacyProduct), Path.Combine(docs, Const.Product) }
            };
            foreach (var m in moves)
            {
                try { if (Directory.Exists(m[0]) && !Directory.Exists(m[1])) Directory.Move(m[0], m[1]); } catch { }
            }
        }

        public static AdminSettings Load(string dir)
        {
            if (dir == null) MigrateLegacy();
            var s = new AdminSettings(dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Const.Product + " Admin"));
            try
            {
                if (File.Exists(s.KeyPath))
                    s.Key = ProtectedData.Unprotect(File.ReadAllBytes(s.KeyPath), null, DataProtectionScope.CurrentUser);
            }
            catch (Exception ex)
            {
                // Usually a key saved by another Windows user or on another PC: the app asks for the password again.
                s.Key = null;
                s.Log.Write("The saved office password couldn't be opened (" + ex.GetType().Name + "); asking for it again");
            }
            try
            {
                if (File.Exists(s.HostsPath))
                    s.ManualHosts.AddRange(File.ReadAllLines(s.HostsPath).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct());
            }
            catch { }
            return s;
        }

        public void SetPassword(string password)
        {
            Key = CryptoUtil.DeriveKey(password);
            if (!Ephemeral)
                File.WriteAllBytes(KeyPath, ProtectedData.Protect(Key, null, DataProtectionScope.CurrentUser));
        }

        public void SaveHosts()
        {
            try { File.WriteAllLines(HostsPath, ManualHosts.Distinct().ToArray()); } catch { }
        }

        // ---------- computers seen before (kept while they are off, for the tree and Wake-on-LAN) ----------

        string KnownPath { get { return Path.Combine(Dir, "computers.txt"); } }
        List<KnownPc> known;
        readonly object knownLock = new object();

        public List<KnownPc> Known
        {
            get
            {
                lock (knownLock)
                {
                    if (known == null)
                    {
                        known = new List<KnownPc>();
                        try
                        {
                            if (File.Exists(KnownPath))
                                foreach (var line in File.ReadAllLines(KnownPath))
                                {
                                    var k = KnownPc.FromLine(line);
                                    if (k != null && !known.Any(x => x.Host == k.Host)) known.Add(k);
                                }
                        }
                        catch { }
                    }
                    return known.ToList();
                }
            }
        }

        /// <summary>Adds or updates one computer, keyed by its address; a computer found at a new address replaces its old entry.</summary>
        public KnownPc Remember(string host, int port, Action<KnownPc> change)
        {
            lock (knownLock)
            {
                var list = Known;   // makes sure it's loaded
                var k = known.FirstOrDefault(x => string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase));
                if (k == null) { k = new KnownPc { Host = host, Port = port }; known.Add(k); }
                if (change != null) change(k);
                if (!string.IsNullOrEmpty(k.Machine))
                    known.RemoveAll(x => x != k && string.Equals(x.Machine, k.Machine, StringComparison.OrdinalIgnoreCase) && x.Platform == k.Platform);
                SaveKnown();
                return k;
            }
        }

        public void Forget(string host)
        {
            lock (knownLock)
            {
                var list = Known;
                known.RemoveAll(x => string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase));
                SaveKnown();
            }
        }

        void SaveKnown()
        {
            if (Ephemeral) return;
            try { File.WriteAllLines(KnownPath, known.Select(k => k.ToLine()).ToArray()); } catch { }
        }

        public IEnumerable<string> Groups
        {
            get { return Known.Select(k => k.Group).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g); }
        }

        // ---------- names the admin gave to networks (192.168.0.x → "Reception Wi-Fi") ----------

        string NetworksPath { get { return Path.Combine(Dir, "networks.txt"); } }
        Dictionary<string, string> networkNames;

        public Dictionary<string, string> NetworkNames
        {
            get
            {
                if (networkNames != null) return networkNames;
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(NetworksPath))
                        foreach (var line in File.ReadAllLines(NetworksPath))
                        {
                            int i = line.IndexOf('\t');
                            if (i > 0 && i < line.Length - 1) d[line.Substring(0, i)] = line.Substring(i + 1);
                        }
                }
                catch { }
                return networkNames = d;
            }
        }

        public void SetNetworkName(string net, string name)
        {
            name = (name ?? "").Replace('\t', ' ').Replace('\n', ' ').Trim();
            if (name.Length > 40) name = name.Substring(0, 40);
            if (name.Length == 0) NetworkNames.Remove(net); else NetworkNames[net] = name;
            if (Ephemeral) return;
            try { File.WriteAllLines(NetworksPath, NetworkNames.Select(kv => kv.Key + "\t" + kv.Value).ToArray()); } catch { }
        }

        string PolicyPath { get { return Path.Combine(Dir, "policy.txt"); } }

        Policy policy;

        /// <summary>The office rules every employee PC should have (Version 0 = never set).</summary>
        public Policy Policy
        {
            get { return policy ?? (policy = Policy.Load(PolicyPath)); }
        }

        public void SavePolicy(Policy p)
        {
            p.Version = DateTime.UtcNow.Ticks;
            policy = p;
            p.Save(PolicyPath);
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "OfficeSight Admin";
        const string LegacyRunValue = "HCL Office Connect Admin";

        public static bool StartWithWindows
        {
            get
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunValue) != null;
            }
            set
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(RunValue, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --tray");
                    else k.DeleteValue(RunValue, false);
                    k.DeleteValue(LegacyRunValue, false);
                }
            }
        }

        string FirstRunFlag { get { return Path.Combine(Dir, "first-run-done"); } }

        /// <summary>Turns on "Start with Windows" the first time the app runs.</summary>
        public void FirstRunDefaults()
        {
            if (Ephemeral || File.Exists(FirstRunFlag)) return;
            try { StartWithWindows = true; } catch { }
            try { File.WriteAllText(FirstRunFlag, DateTime.Now.ToString("o")); } catch { }
        }
    }
}
