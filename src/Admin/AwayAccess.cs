using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>
    /// Using the admin app away from the office. Two ways, both without our own server:
    /// a remote desktop app to the office admin PC, or this app on a laptop joined to the office through a
    /// private network (Tailscale, ZeroTier, WireGuard, router VPN). Over a VPN the "is anyone there?" broadcast
    /// doesn't reach the office, so the app also asks every address in the office networks listed here.
    /// </summary>
    static class AwayAccess
    {
        /// <summary>The admin data folder (set when the main window starts).</summary>
        public static string Dir = "";
        static string FilePath { get { return Path.Combine(Dir, "vpn-networks.txt"); } }

        public static List<string> Ranges()
        {
            try
            {
                if (File.Exists(FilePath))
                    return File.ReadAllLines(FilePath).Select(l => l.Trim()).Where(l => Parse(l) != null).Distinct().ToList();
            }
            catch { }
            return new List<string>();
        }

        /// <summary>"192.168.1.0/24", "192.168.1.x" or "192.168.1.5" → the addresses to ask (at most a /24 each).</summary>
        public static List<IPAddress> Parse(string s)
        {
            s = (s ?? "").Trim().ToLowerInvariant();
            if (s.Length == 0) return null;
            int bits = 24;
            if (s.EndsWith(".x") || s.EndsWith(".*")) s = s.Substring(0, s.Length - 2) + ".0";
            else if (s.Contains("/"))
            {
                var p = s.Split('/');
                if (p.Length != 2 || !int.TryParse(p[1], out bits) || bits < 24 || bits > 32) return null;
                s = p[0];
            }
            else bits = 32;
            IPAddress ip;
            if (!IPAddress.TryParse(s, out ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;
            var b = ip.GetAddressBytes();
            uint v = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
            if (bits == 32) return new List<IPAddress> { ip };
            uint mask = bits == 0 ? 0 : 0xFFFFFFFF << (32 - bits);
            uint net = v & mask, size = ~mask + 1;
            var list = new List<IPAddress>();
            for (uint i = 1; i + 1 < size; i++) list.Add(LocalNet.FromUInt(net + i));
            return list;
        }

        public static IEnumerable<IPEndPoint> Targets(int udpPort)
        {
            foreach (var r in Ranges())
                foreach (var ip in Parse(r)) yield return new IPEndPoint(ip, udpPort);
        }

        static string OfficeRange()
        {
            var s = LocalNet.Subnets().FirstOrDefault();
            if (s == null) return "192.168.1.0/24";
            var b = s.Address.GetAddressBytes();
            return b[0] + "." + b[1] + "." + b[2] + ".0/24";
        }

        public static void Show(MainForm main)
        {
            using (var d = new DialogForm("Use from outside the office", 620))
            {
                d.AddHeading("Use OfficeSight from outside the office", Ico.Globe, Status.Info);
                d.AddText("OfficeSight has no cloud server, so nothing about your office goes over the internet unless you set it up. Pick one way:");
                d.AddText("1. Easiest – reach the office admin PC.  Leave this PC on (Settings › Start with Windows is on), install a free remote desktop app such as Chrome Remote Desktop on it, and open it from your phone or laptop. You then use this app exactly as in the office.", false);
                d.AddText("2. This app on your laptop – through a private network.  Install a private network app such as Tailscale or ZeroTier on one office PC (set it to share the office network, called a “subnet router”) and on your laptop. Then type the office network below on the laptop. Everything stays encrypted between your own devices.", false);
                var box = d.AddField("Office networks to search (one per line, like " + OfficeRange() + ")", new TextField(true, false) { Height = UiUtil.S(72) });
                box.Text = string.Join("\r\n", Ranges());
                d.AddText("In the office you don't need this: PCs are found by themselves. Each line covers up to 254 addresses.", true, Theme.Small);
                d.AddAction("Save", ButtonKind.Tinted, DialogResult.None, delegate
                {
                    var lines = box.Text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                    var bad = lines.FirstOrDefault(l => Parse(l) == null);
                    if (bad != null) { d.ShowError("“" + bad + "” isn't a network. Write it like " + OfficeRange() + "."); return; }
                    if (lines.Count > 8) { d.ShowError("Up to 8 networks."); return; }
                    try
                    {
                        Directory.CreateDirectory(Dir);
                        File.WriteAllLines(FilePath, lines.Distinct().ToArray(), Encoding.UTF8);
                    }
                    catch (Exception ex) { d.ShowError("Couldn't save: " + ex.Message); return; }
                    main.AddDiscoveryTargets(Targets(main.DiscoveryPort));
                    main.Settings.Log.Write("Office networks to search over VPN: " + (lines.Count == 0 ? "none" : string.Join(", ", lines)));
                    main.SearchNowPublic();
                    d.DialogResult = DialogResult.OK;
                });
                d.AddAction("How to set up", ButtonKind.Tonal, DialogResult.None, delegate { try { Process.Start(Const.Website + "/setup#away"); } catch { } });
                d.AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel);
                d.AcceptButton = null;
                if (d.ShowDialog(main) == DialogResult.OK)
                    main.SetStatus(Ranges().Count == 0 ? "Searching only the office network" : "Also searching " + string.Join(", ", Ranges()), Status.Success);
            }
        }
    }
}
