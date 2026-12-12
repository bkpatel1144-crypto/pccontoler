using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OfficeConnect
{
    /// <summary>Paths on the employee computer, which may be Windows (C:\Users\…) or Mac (/Users/…).</summary>
    public static class RemotePath
    {
        public static char Sep(string path) { return path != null && path.StartsWith("/") ? '/' : '\\'; }

        public static string Join(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            char s = Sep(dir);
            return dir[dir.Length - 1] == s ? dir + name : dir + s + name;
        }

        /// <summary>Parent folder, or "" at the top (drive list on Windows, volume list on Mac).</summary>
        public static string Parent(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            char s = Sep(path);
            if (s == '/')
            {
                if (path == "/") return "";
                string t = path.TrimEnd('/');
                int i = t.LastIndexOf('/');
                return i <= 0 ? "/" : t.Substring(0, i);
            }
            string w = path.TrimEnd('\\');
            if (w.Length <= 2 && w.EndsWith(":")) return "";   // C:\ -> drive list
            int j = w.LastIndexOf('\\');
            if (j < 0) return "";
            string parent = w.Substring(0, j);
            return parent.EndsWith(":") ? parent + "\\" : parent;
        }

        public static string FileName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string t = path.TrimEnd('/', '\\');
            int i = Math.Max(t.LastIndexOf('/'), t.LastIndexOf('\\'));
            return i < 0 ? t : t.Substring(i + 1);
        }

        public static string Extension(string name)
        {
            int i = name.LastIndexOf('.');
            return i <= 0 ? "" : name.Substring(i + 1);
        }
    }

    /// <summary>A computer the admin has seen: remembered so it stays in the list (and can be woken) while it is off.</summary>
    public sealed class KnownPc
    {
        public string Host;
        public int Port = Const.TcpPort;
        public string Machine = "";
        public string Platform = "windows";
        public string Mac = "";
        public string Group = "";
        public DateTime LastSeen;

        public bool IsMac { get { return Platform == "macos"; } }

        public string ToLine()
        {
            return string.Join("\t", Host, Port.ToString(CultureInfo.InvariantCulture), Clean(Machine), Platform, Mac, Clean(Group),
                LastSeen.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        public static KnownPc FromLine(string line)
        {
            var p = line.Split('\t');
            if (p.Length < 6) return null;
            int port;
            if (!int.TryParse(p[1], out port)) port = Const.TcpPort;
            var k = new KnownPc { Host = p[0], Port = port, Machine = p[2], Platform = p[3] == "macos" ? "macos" : "windows", Mac = p[4], Group = p[5] };
            DateTime seen;
            if (p.Length > 6 && DateTime.TryParseExact(p[6], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out seen)) k.LastSeen = seen;
            return string.IsNullOrEmpty(k.Host) ? null : k;
        }

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' '); }
    }

    public static class WakeOnLan
    {
        static byte[] ParseMac(string mac)
        {
            mac = mac ?? "";
            if (mac.Any(ch => !Uri.IsHexDigit(ch) && ch != ':' && ch != '-' && ch != '.' && ch != ' ')) return null;
            string hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
            if (hex.Length != 12) return null;
            var b = new byte[6];
            for (int i = 0; i < 6; i++) b[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber);
            // All zeros (virtual adapters) or all ones (broadcast) can't wake anything.
            if (b.All(x => x == 0) || b.All(x => x == 0xFF)) return null;
            return b;
        }

        public static bool IsValid(string mac) { return ParseMac(mac) != null; }

        /// <summary>Sends the magic packet to every local broadcast address (and the last known IP), ports 9 and 7.</summary>
        public static void Send(string mac, string lastIp)
        {
            byte[] m = ParseMac(mac);
            if (m == null) throw new ArgumentException("This computer's network address isn't known yet. It is learned the first time the computer is online.");
            var packet = new byte[6 + 16 * 6];
            for (int i = 0; i < 6; i++) packet[i] = 0xFF;
            for (int i = 0; i < 16; i++) Buffer.BlockCopy(m, 0, packet, 6 + i * 6, 6);
            var targets = new List<IPAddress> { IPAddress.Broadcast };
            foreach (var s in LocalNet.Subnets()) targets.Add(s.Broadcast);
            IPAddress last;
            if (IPAddress.TryParse(lastIp ?? "", out last)) targets.Add(last);
            using (var udp = new UdpClient())
            {
                udp.EnableBroadcast = true;
                foreach (var t in targets.Distinct())
                    foreach (int port in new[] { 9, 7 })
                    {
                        try { udp.Send(packet, packet.Length, new IPEndPoint(t, port)); } catch { }
                    }
            }
        }
    }

    public sealed class Subnet
    {
        public IPAddress Address, Mask, Broadcast;
        public uint Network, Size;
    }

    public static class LocalNet
    {
        static uint ToUInt(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        public static IPAddress FromUInt(uint v) { return new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }); }

        /// <summary>This computer's IPv4 networks (Wi-Fi, Ethernet), largest first limited to /22 so a scan stays quick.</summary>
        public static List<Subnet> Subnets()
        {
            var list = new List<Subnet>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        uint ip = ToUInt(ua.Address), mask = ToUInt(ua.IPv4Mask);
                        if (mask == 0 || mask == 0xFFFFFFFF) continue;
                        if (ua.Address.ToString().StartsWith("169.254.")) continue;
                        if (mask < 0xFFFFFC00) mask = 0xFFFFFC00;   // never more than /22 (1022 addresses)
                        uint net = ip & mask;
                        list.Add(new Subnet
                        {
                            Address = ua.Address, Mask = FromUInt(mask), Network = net, Size = ~mask + 1,
                            Broadcast = FromUInt(net | ~mask)
                        });
                    }
                }
            }
            catch { }
            return list.GroupBy(s => s.Network).Select(g => g.First()).ToList();
        }
    }

    /// <summary>A computer or device found on the office network.</summary>
    public sealed class NetDevice
    {
        public string Ip = "", Name = "", Mac = "", Kind = "";
        public bool HasAgent;          // port 47810 answers
        public bool Self;              // this admin computer
        public List<int> Ports = new List<int>();

        public bool PrivateMac
        {
            get
            {
                string hex = new string(Mac.Where(Uri.IsHexDigit).ToArray());
                if (hex.Length < 2) return false;
                return (Convert.ToInt32(hex.Substring(0, 2), 16) & 0x02) != 0;   // locally administered: phones' private Wi-Fi address
            }
        }
    }

    /// <summary>
    /// Finds every device on the local network, with or without OfficeSight: tries a few well-known ports
    /// (which also makes Windows learn their hardware addresses), reads the ARP table, then asks for names
    /// (NetBIOS for Windows, multicast DNS for Macs, then normal DNS).
    /// </summary>
    public static class NetworkScanner
    {
        static readonly int[] Probe = { 445, 3389, 548, 22, 62078, 80, 443, Const.TcpPort };

        public static List<NetDevice> Scan(Action<int, int> progress, CancellationToken cancel)
        {
            var subnets = LocalNet.Subnets();
            var hosts = new List<IPAddress>();
            var mine = new HashSet<string>(subnets.Select(s => s.Address.ToString()));
            foreach (var s in subnets)
                for (uint i = 1; i < s.Size - 1; i++) hosts.Add(LocalNet.FromUInt(s.Network + i));

            var open = new Dictionary<string, List<int>>();
            int done = 0, total = hosts.Count * Probe.Length;
            // Asynchronous connects: 128 in flight at once without tying up a thread for each.
            using (var gate = new SemaphoreSlim(128))
            {
                var tasks = new List<Task>(total);
                foreach (var h in hosts)
                {
                    foreach (int port in Probe)
                    {
                        if (cancel.IsCancellationRequested) break;
                        gate.Wait();
                        var ip = h;
                        int p = port;
                        tasks.Add(TryConnectAsync(ip, p, 500).ContinueWith(t =>
                        {
                            if (t.Status == TaskStatus.RanToCompletion && t.Result)
                                lock (open)
                                {
                                    List<int> l;
                                    if (!open.TryGetValue(ip.ToString(), out l)) open[ip.ToString()] = l = new List<int>();
                                    l.Add(p);
                                }
                            gate.Release();
                            int d = Interlocked.Increment(ref done);
                            if (progress != null && d % 128 == 0) progress(d, total);
                        }, TaskContinuationOptions.ExecuteSynchronously));
                    }
                }
                Task.WaitAll(tasks.ToArray());
            }
            if (progress != null) progress(total, total);

            var devices = new Dictionary<string, NetDevice>();
            foreach (var kv in ArpTable())
            {
                if (!subnets.Any(s => InSubnet(kv.Key, s))) continue;
                devices[kv.Key] = new NetDevice { Ip = kv.Key, Mac = kv.Value };
            }
            foreach (var kv in open)
            {
                NetDevice d;
                if (!devices.TryGetValue(kv.Key, out d)) devices[kv.Key] = d = new NetDevice { Ip = kv.Key };
                d.Ports = kv.Value.OrderBy(x => x).ToList();
            }
            foreach (var ip in mine)
            {
                NetDevice d;
                if (!devices.TryGetValue(ip, out d)) devices[ip] = d = new NetDevice { Ip = ip };
                d.Self = true;
                d.Name = Environment.MachineName;
            }

            Parallel.ForEach(devices.Values, new ParallelOptions { MaxDegreeOfParallelism = 32 }, d =>
            {
                d.HasAgent = d.Ports.Contains(Const.TcpPort);
                if (d.Name.Length == 0) d.Name = NetBiosName(d.Ip) ?? MdnsName(d.Ip) ?? DnsName(d.Ip) ?? "";
                d.Kind = Guess(d);
            });
            return devices.Values.OrderBy(d => IpSortKey(d.Ip)).ToList();
        }

        static long IpSortKey(string ip)
        {
            IPAddress a;
            if (!IPAddress.TryParse(ip, out a)) return 0;
            var b = a.GetAddressBytes();
            return (long)b[0] << 24 | (long)b[1] << 16 | (long)b[2] << 8 | b[3];
        }

        static bool InSubnet(string ip, Subnet s)
        {
            IPAddress a;
            if (!IPAddress.TryParse(ip, out a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = a.GetAddressBytes();
            uint v = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
            return v > s.Network && v < s.Network + s.Size - 1;
        }

        static async Task<bool> TryConnectAsync(IPAddress ip, int port, int timeoutMs)
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                var connect = Task.Factory.FromAsync(sock.BeginConnect, sock.EndConnect, ip, port, null);
                var first = await Task.WhenAny(connect, Task.Delay(timeoutMs)).ConfigureAwait(false);
                if (first != connect)
                {
                    // Closing the socket ends the pending connect; observe its error so it isn't reported as unhandled.
                    var ignored = connect.ContinueWith(t => { var e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    return false;
                }
                return connect.Status == TaskStatus.RanToCompletion && sock.Connected;
            }
            catch { return false; }
            finally
            {
                try { sock.Close(); } catch { }
            }
        }

        static string Guess(NetDevice d)
        {
            var p = d.Ports;
            string n = d.Name.ToLowerInvariant();
            if (p.Contains(62078) || n.Contains("iphone") || n.Contains("ipad")) return "iPhone or iPad";
            if (n.Contains("macbook") || n.Contains("imac") || n.Contains("mac-mini") || n.Contains("macmini") || p.Contains(548)) return "Mac";
            if (p.Contains(445) || p.Contains(3389)) return "Windows PC";
            if (n.Contains("android") || n.Contains("galaxy") || n.Contains("redmi") || n.Contains("oneplus") || n.Contains("vivo") || n.Contains("oppo")) return "Android phone";
            if (p.Contains(22) && n.EndsWith(".local")) return "Mac";
            if (p.Contains(22)) return "Mac or Linux computer";
            if (n.Contains("printer") || n.Contains("hp") || n.Contains("epson") || n.Contains("canon") || n.Contains("brother")) return "Printer";
            if (p.Contains(80) || p.Contains(443)) return "Router, printer or camera";
            if (d.PrivateMac) return "Phone or tablet";
            return "Unknown device";
        }

        // ---------- ARP table ----------

        [StructLayout(LayoutKind.Sequential)]
        struct MIB_IPNETROW
        {
            public int dwIndex;
            public int dwPhysAddrLen;
            public byte mac0, mac1, mac2, mac3, mac4, mac5, mac6, mac7;
            public int dwAddr;
            public int dwType;
        }

        [DllImport("iphlpapi.dll")] static extern int GetIpNetTable(IntPtr table, ref int size, bool order);

        static Dictionary<string, string> ArpTable()
        {
            var r = new Dictionary<string, string>();
            int size = 0;
            GetIpNetTable(IntPtr.Zero, ref size, false);
            if (size <= 0) return r;
            IntPtr buf = Marshal.AllocCoTaskMem(size);
            try
            {
                if (GetIpNetTable(buf, ref size, false) != 0) return r;
                int n = Marshal.ReadInt32(buf);
                IntPtr row = IntPtr.Add(buf, 4);
                int rowSize = Marshal.SizeOf(typeof(MIB_IPNETROW));
                for (int i = 0; i < n; i++)
                {
                    var e = (MIB_IPNETROW)Marshal.PtrToStructure(IntPtr.Add(row, i * rowSize), typeof(MIB_IPNETROW));
                    if (e.dwType == 2 /* invalid */ || e.dwPhysAddrLen != 6) continue;
                    var mac = new[] { e.mac0, e.mac1, e.mac2, e.mac3, e.mac4, e.mac5 };
                    if (mac.All(b => b == 0) || mac.All(b => b == 0xFF) || (mac[0] & 1) == 1) continue;   // empty, broadcast, multicast
                    string ip = new IPAddress(BitConverter.GetBytes(e.dwAddr)).ToString();
                    r[ip] = string.Join(":", mac.Select(b => b.ToString("x2")));
                }
            }
            finally { Marshal.FreeCoTaskMem(buf); }
            return r;
        }

        // ---------- names ----------

        static string NetBiosName(string ip)
        {
            try
            {
                using (var udp = new UdpClient())
                {
                    udp.Client.ReceiveTimeout = 700;
                    // NBSTAT query for "*"
                    var q = new byte[] { 0x13, 0x37, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20,
                        0x43, 0x4B, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41,
                        0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41, 0x41,
                        0, 0, 0x21, 0, 1 };
                    udp.Send(q, q.Length, new IPEndPoint(IPAddress.Parse(ip), 137));
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] r = udp.Receive(ref from);
                    if (r.Length < 57) return null;
                    int count = r[56];
                    for (int i = 0; i < count && 57 + i * 18 + 18 <= r.Length; i++)
                    {
                        int off = 57 + i * 18;
                        byte type = r[off + 15];
                        bool group = (r[off + 16] & 0x80) != 0;
                        if (type == 0x00 && !group) return Encoding.ASCII.GetString(r, off, 15).Trim();
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Asks the device itself over multicast DNS (port 5353, unicast reply) for its name, e.g. "Bhumits-MacBook-Air.local".</summary>
        static string MdnsName(string ip)
        {
            try
            {
                var parts = ip.Split('.');
                string qname = parts[3] + "." + parts[2] + "." + parts[1] + "." + parts[0] + ".in-addr.arpa";
                var q = new List<byte> { 0x12, 0x34, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
                foreach (var label in qname.Split('.'))
                {
                    q.Add((byte)label.Length);
                    q.AddRange(Encoding.ASCII.GetBytes(label));
                }
                q.AddRange(new byte[] { 0, 0, 12, 0, 1 });   // PTR, IN
                using (var udp = new UdpClient())
                {
                    udp.Client.ReceiveTimeout = 700;
                    udp.Send(q.ToArray(), q.Count, new IPEndPoint(IPAddress.Parse(ip), 5353));
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] r = udp.Receive(ref from);
                    int an = r[6] << 8 | r[7];
                    if (an == 0) return null;
                    int pos = 12;
                    int qd = r[4] << 8 | r[5];
                    for (int i = 0; i < qd; i++) { pos = SkipName(r, pos) + 4; }
                    pos = SkipName(r, pos);
                    int type = r[pos] << 8 | r[pos + 1];
                    pos += 10;
                    if (type != 12) return null;
                    string name = ReadName(r, pos, 0);
                    return string.IsNullOrEmpty(name) ? null : name.TrimEnd('.');
                }
            }
            catch { return null; }
        }

        static int SkipName(byte[] b, int pos)
        {
            while (pos < b.Length)
            {
                int len = b[pos];
                if (len == 0) return pos + 1;
                if ((len & 0xC0) == 0xC0) return pos + 2;
                pos += len + 1;
            }
            return pos;
        }

        static string ReadName(byte[] b, int pos, int depth)
        {
            if (depth > 8) return "";
            var sb = new StringBuilder();
            while (pos < b.Length)
            {
                int len = b[pos];
                if (len == 0) break;
                if ((len & 0xC0) == 0xC0)
                {
                    int ptr = (len & 0x3F) << 8 | b[pos + 1];
                    if (sb.Length > 0) sb.Append('.');
                    sb.Append(ReadName(b, ptr, depth + 1));
                    return sb.ToString();
                }
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.UTF8.GetString(b, pos + 1, len));
                pos += len + 1;
            }
            return sb.ToString();
        }

        static string DnsName(string ip)
        {
            try
            {
                var t = Dns.GetHostEntryAsync(ip);
                if (!t.Wait(1200)) return null;
                string n = t.Result.HostName;
                return n == ip ? null : n;
            }
            catch { return null; }
        }
    }
}
