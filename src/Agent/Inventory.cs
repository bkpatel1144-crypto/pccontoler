using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OfficeConnect.Agent
{
    /// <summary>PC details for the admin: Windows version, model, processor, memory, disk, network, battery.</summary>
    static class Inventory
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        public static Msg Build(string user)
        {
            var r = new Msg("info")
                .Set("platform", "windows")
                .Set("os", OsName())
                .Set("osBuild", Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild") + "." + Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR"))
                .Set("model", (Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer") + " " + Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName")).Trim())
                .Set("cpu", Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString").Trim())
                .Set("cores", Environment.ProcessorCount)
                .Set("uptimeMin", (long)(GetTickCount64() / 60000))
                .Set("user", user)
                .Set("machine", Environment.MachineName)
                .Set("v", Const.Version);

            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            r.Set("ramMB", GlobalMemoryStatusEx(ref mem) ? (long)(mem.ullTotalPhys / (1024 * 1024)) : 0);

            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
                r.Set("diskGB", d.TotalSize / (1024L * 1024 * 1024)).Set("diskFreeGB", d.AvailableFreeSpace / (1024L * 1024 * 1024));
            }
            catch { r.Set("diskGB", 0).Set("diskFreeGB", 0); }

            var ips = new List<string>();
            var macs = new List<string>();
            foreach (var ni in Adapters())
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork) ips.Add(ua.Address.ToString());
                string mac = FormatMac(ni.GetPhysicalAddress());
                if (mac != null && !macs.Contains(mac)) macs.Add(mac);
            }
            r.Set("ips", string.Join(",", ips)).Set("macs", string.Join(",", macs));

            var ps = SystemInformation.PowerStatus;
            r.Set("battery", ps.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery) || ps.BatteryLifePercent > 1f
                ? -1 : (int)Math.Round(ps.BatteryLifePercent * 100));
            return r;
        }

        /// <summary>Working network adapters, the one with a gateway (the one that reaches the office network) first.</summary>
        static IEnumerable<NetworkInterface> Adapters()
        {
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); }
            catch { yield break; }
            foreach (var ni in all
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                         && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)))
                yield return ni;
        }

        /// <summary>MAC address of the adapter that reaches the office network, for Wake-on-LAN.</summary>
        /// <summary>
        /// This PC's own id: Windows' machine id plus a short hash of the computer name (so a copied disk image that
        /// was renamed still counts as a different PC). It doesn't change when the PC moves to another Wi-Fi.
        /// </summary>
        public static string MachineId()
        {
            string name = Environment.MachineName.ToLowerInvariant();
            string hash;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                hash = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(name)).Take(4).Select(b => b.ToString("x2")));
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default))
                using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    string g = k == null ? null : k.GetValue("MachineGuid") as string;
                    if (!string.IsNullOrEmpty(g) && Callback.IsValidId(g)) return "w-" + g.ToLowerInvariant() + "-" + hash;
                }
            }
            catch { }
            string mac = PrimaryMac().Replace(":", "");
            return "w-" + (mac.Length > 0 ? mac : "pc") + "-" + hash;
        }

        public static string PrimaryMac()
        {
            try
            {
                foreach (var ni in Adapters())
                {
                    string m = FormatMac(ni.GetPhysicalAddress());
                    if (m != null) return m;
                }
            }
            catch { }
            return "";
        }

        static string FormatMac(PhysicalAddress a)
        {
            var b = a == null ? null : a.GetAddressBytes();
            if (b == null || b.Length != 6 || b.All(x => x == 0)) return null;
            return string.Join(":", b.Select(x => x.ToString("x2")));
        }

        static string OsName()
        {
            string name = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
            int build;
            int.TryParse(Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild"), out build);
            // Windows 11 still says "Windows 10" in ProductName.
            if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
            string ver = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
            return (name + (ver.Length > 0 ? " " + ver : "")).Trim();
        }

        static string Reg(string key, string value)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(key))
                {
                    var v = k == null ? null : k.GetValue(value);
                    return v == null ? "" : Convert.ToString(v);
                }
            }
            catch { return ""; }
        }

        /// <summary>Opens a web page in the employee's own browser, as them (never as SYSTEM).</summary>
        public static void OpenUrl(string url, UserContext user)
        {
            Uri u;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https"))
                throw new ArgumentException("Only web addresses starting with http:// or https:// can be opened.");
            string safe = u.AbsoluteUri;
            if (!user.SignedIn) throw new InvalidOperationException("Nobody is signed in on this PC right now.");
            if (user.Token == IntPtr.Zero)
            {
                Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true }).Dispose();
                return;
            }
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            UserLauncher.Start(user.Token, "\"" + explorer + "\" \"" + safe.Replace("\"", "%22") + "\"");
        }
    }

    /// <summary>Starts a program as the signed-in employee, on their desktop.</summary>
    static class UserLauncher
    {
        public static void Start(IntPtr userToken, string commandLine)
        {
            IntPtr dup = IntPtr.Zero, env = IntPtr.Zero;
            try
            {
                if (!Native.DuplicateTokenEx(userToken, 0x02000000 /* MAXIMUM_ALLOWED */, IntPtr.Zero, 2, 1 /* Primary */, out dup))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Native.CreateEnvironmentBlock(out env, dup, false);
                var si = new Native.STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                si.lpDesktop = @"winsta0\default";
                Native.PROCESS_INFORMATION pi;
                if (!Native.CreateProcessAsUser(dup, null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false,
                        0x00000400 /* UNICODE_ENVIRONMENT */, env, null, ref si, out pi))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Native.CloseHandle(pi.hThread);
                Native.CloseHandle(pi.hProcess);
            }
            finally
            {
                if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
                if (dup != IntPtr.Zero) Native.CloseHandle(dup);
            }
        }
    }
}
