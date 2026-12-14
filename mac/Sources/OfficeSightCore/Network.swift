import Foundation
import Darwin

/// Paths on the other computer, which may be Windows (C:\Users\…) or Mac (/Users/…).
public enum RemotePath {
    public static func sep(_ path: String) -> Character { path.hasPrefix("/") ? "/" : "\\" }

    public static func join(_ dir: String, _ name: String) -> String {
        if dir.isEmpty { return name }
        let s = sep(dir)
        return dir.last == s ? dir + name : dir + String(s) + name
    }

    /// Parent folder, or "" at the top (drive list on Windows, disk list on Mac).
    public static func parent(_ path: String) -> String {
        if path.isEmpty { return "" }
        if sep(path) == "/" {
            if path == "/" { return "" }
            var t = path
            while t.count > 1 && t.hasSuffix("/") { t.removeLast() }
            guard let i = t.lastIndex(of: "/") else { return "/" }
            return i == t.startIndex ? "/" : String(t[..<i])
        }
        var w = path
        while w.hasSuffix("\\") { w.removeLast() }
        if w.count <= 2 && w.hasSuffix(":") { return "" }
        guard let j = w.lastIndex(of: "\\") else { return "" }
        let p = String(w[..<j])
        return p.hasSuffix(":") ? p + "\\" : p
    }

    public static func fileName(_ path: String) -> String {
        var t = path
        while t.count > 1 && (t.hasSuffix("/") || t.hasSuffix("\\")) { t.removeLast() }
        if let i = t.lastIndex(where: { $0 == "/" || $0 == "\\" }) { return String(t[t.index(after: i)...]) }
        return t
    }

    public static func ext(_ name: String) -> String {
        guard let i = name.lastIndex(of: "."), i != name.startIndex else { return "" }
        return String(name[name.index(after: i)...])
    }
}

/// A computer the admin has seen: remembered so it stays in the list (and can be woken) while it is off.
/// Saved as tab-separated lines, the same format as the Windows admin's computers.txt.
public struct KnownPc: Equatable {
    public var host: String
    public var port: UInt16 = Const.tcpPort
    public var machine = ""
    public var platform = "windows"
    public var mac = ""
    public var group = ""
    public var lastSeen: Date?
    public var aid = ""     // the computer's own id, from its hello
    public var net = ""     // its network, like 192.168.0.x
    public var wifi = ""    // its Wi-Fi name, when it could tell
    public var ip = ""      // its own address on that network

    public init(host: String, port: UInt16 = Const.tcpPort) { self.host = host; self.port = port }

    public var isMac: Bool { platform == "macos" }
    public var isAndroid: Bool { platform == "android" }
    /// "windows", "macos" or "android" (anything else is treated as Windows, like older admin apps did).
    public static func normPlatform(_ p: String?) -> String { p == "macos" || p == "android" ? p! : "windows" }
    /// On another network: it connects to the admin app, never the other way round.
    public var isCallback: Bool { host.hasPrefix(KnownPc.callbackPrefix) }
    public static let callbackPrefix = "id:"

    static let dateFormat: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm"
        return f
    }()

    static func clean(_ s: String) -> String { s.replacingOccurrences(of: "\t", with: " ").replacingOccurrences(of: "\n", with: " ").replacingOccurrences(of: "\r", with: " ") }

    public func toLine() -> String {
        [host, String(port), KnownPc.clean(machine), platform, mac, KnownPc.clean(group),
         lastSeen.map { KnownPc.dateFormat.string(from: $0) } ?? "0001-01-01 00:00", KnownPc.clean(aid), KnownPc.clean(net), KnownPc.clean(wifi), KnownPc.clean(ip)].joined(separator: "\t")
    }

    public static func fromLine(_ line: String) -> KnownPc? {
        let p = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
        guard p.count >= 2, !p[0].isEmpty, let port = UInt16(p[1]), port > 0 else { return nil }
        var k = KnownPc(host: p[0], port: port)
        if p.count > 2 { k.machine = p[2] }
        if p.count > 3 { k.platform = KnownPc.normPlatform(p[3]) }
        if p.count > 4 { k.mac = p[4] }
        if p.count > 5 { k.group = p[5] }
        if p.count > 6, let d = dateFormat.date(from: p[6]), d.timeIntervalSince1970 > 0 { k.lastSeen = d }
        if p.count > 7 { k.aid = p[7] }
        if p.count > 8 { k.net = p[8] }
        if p.count > 9 { k.wifi = p[9] }
        if p.count > 10 { k.ip = p[10] }
        return k
    }
}

public enum WakeOnLan {
    static func parse(_ mac: String) -> [UInt8]? {
        if mac.contains(where: { !$0.isHexDigit && $0 != ":" && $0 != "-" && $0 != "." && $0 != " " }) { return nil }
        let hex = mac.filter { $0.isHexDigit }
        guard hex.count == 12 else { return nil }
        var b: [UInt8] = []
        var i = hex.startIndex
        for _ in 0..<6 {
            let j = hex.index(i, offsetBy: 2)
            guard let v = UInt8(hex[i..<j], radix: 16) else { return nil }
            b.append(v)
            i = j
        }
        if b.allSatisfy({ $0 == 0 }) || b.allSatisfy({ $0 == 0xFF }) { return nil }
        return b
    }

    public static func isValid(_ mac: String) -> Bool { parse(mac) != nil }

    /// Magic packet to every local broadcast address and the last known address, ports 9 and 7.
    public static func send(mac: String, lastIp: String?) throws {
        guard let m = parse(mac) else { throw ProtocolError("This computer's network address isn't known yet. It is learned the first time it connects.") }
        var packet = Data(repeating: 0xFF, count: 6)
        for _ in 0..<16 { packet.append(contentsOf: m) }
        let udp = try UDPSocket(port: 0, broadcast: true)
        var targets = ["255.255.255.255"] + LocalNet.interfaces().map { $0.broadcast }
        if let ip = lastIp, ipv4Address(ip, port: 9) != nil { targets.append(ip) }
        for t in Set(targets) { for port: UInt16 in [9, 7] { udp.send(packet, to: t, port: port) } }
    }
}

public struct LocalInterface {
    public let name: String
    public let ip: String
    public let netmask: String
    public let broadcast: String
    public let network: UInt32
    public let size: UInt32
}

public enum LocalNet {
    static func u32(_ ip: String) -> UInt32? {
        var a = in_addr()
        guard inet_pton(AF_INET, ip, &a) == 1 else { return nil }
        return UInt32(bigEndian: a.s_addr)
    }

    public static func ipText(_ v: UInt32) -> String { "\(v >> 24 & 255).\(v >> 16 & 255).\(v >> 8 & 255).\(v & 255)" }

    /// Up, non-loopback IPv4 interfaces. Big networks are limited to the /22 around this computer.
    public static func interfaces() -> [LocalInterface] {
        var out: [LocalInterface] = []
        var ifap: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifap) == 0, let first = ifap else { return out }
        defer { freeifaddrs(ifap) }
        var p: UnsafeMutablePointer<ifaddrs>? = first
        while let ifa = p {
            p = ifa.pointee.ifa_next
            let flags = Int32(ifa.pointee.ifa_flags)
            guard flags & IFF_UP != 0, flags & IFF_LOOPBACK == 0, let addr = ifa.pointee.ifa_addr, let mask = ifa.pointee.ifa_netmask,
                  addr.pointee.sa_family == sa_family_t(AF_INET) else { continue }
            let name = String(cString: ifa.pointee.ifa_name)
            if name.hasPrefix("utun") || name.hasPrefix("awdl") || name.hasPrefix("llw") || name.hasPrefix("bridge") { continue }
            let ip = ipString(addr), m = ipString(mask)
            guard let ipv = u32(ip), var mv = u32(m), mv != 0xFFFF_FFFF else { continue }
            if mv < 0xFFFF_FC00 { mv = 0xFFFF_FC00 }   // /22 at most
            let network = ipv & mv
            let size = ~mv &+ 1
            out.append(LocalInterface(name: name, ip: ip, netmask: m, broadcast: ipText(network | ~mv), network: network, size: size))
        }
        return out
    }

    /// Hardware addresses of the network adapters, "aa:bb:cc:dd:ee:ff". The first is the main one.
    public static func macAddresses() -> [String] {
        var out: [(String, String)] = []
        var ifap: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifap) == 0, let first = ifap else { return [] }
        defer { freeifaddrs(ifap) }
        var p: UnsafeMutablePointer<ifaddrs>? = first
        while let ifa = p {
            p = ifa.pointee.ifa_next
            guard let addr = ifa.pointee.ifa_addr, addr.pointee.sa_family == sa_family_t(AF_LINK) else { continue }
            let name = String(cString: ifa.pointee.ifa_name)
            guard name.hasPrefix("en") else { continue }
            let mac: String? = addr.withMemoryRebound(to: sockaddr_dl.self, capacity: 1) { dl in
                let nlen = Int(dl.pointee.sdl_nlen), alen = Int(dl.pointee.sdl_alen)
                guard alen == 6, let off = MemoryLayout<sockaddr_dl>.offset(of: \sockaddr_dl.sdl_data) else { return nil }
                // sdl_data runs past the declared 12 bytes, so read it in place rather than copying the field.
                let b = (UnsafeRawPointer(dl) + off).assumingMemoryBound(to: UInt8.self)
                return (0..<6).map { String(format: "%02x", b[nlen + $0]) }.joined(separator: ":")
            }
            if let m = mac, WakeOnLan.isValid(m), !out.contains(where: { $0.1 == m }) { out.append((name, m)) }
        }
        // en0 first (built-in Wi-Fi or Ethernet).
        return out.sorted { ($0.0 == "en0" ? 0 : 1, $0.0) < ($1.0 == "en0" ? 0 : 1, $1.0) }.map { $0.1 }
    }
}

/// A device found by the network scan.
public final class NetDevice: Identifiable {
    public var id: String { ip }
    public let ip: String
    public var name = ""
    public var mac = ""
    public var kind = "Unknown device"
    public var hasAgent = false
    public var isSelf = false
    public var ports: [Int] = []

    public init(ip: String) { self.ip = ip }

    /// Phones and newer laptops use a random ("private") hardware address.
    public var privateMac: Bool {
        guard let first = mac.split(separator: ":").first, let b = UInt8(first, radix: 16) else { return false }
        return b & 0x02 != 0
    }
}

/// Finds every device on the local network, with or without OfficeSight (same method as the Windows admin).
public enum NetworkScanner {
    public static let probePorts = [445, 3389, 548, 22, 62078, 80, 443, Int(Const.tcpPort)]

    public static func scan(progress: ((Int, Int) -> Void)? = nil, cancelled: (() -> Bool)? = nil) -> [NetDevice] {
        let nets = LocalNet.interfaces()
        var hosts: [String] = []
        for n in nets where n.size > 2 { for i in 1..<(n.size - 1) { hosts.append(LocalNet.ipText(n.network + i)) } }
        let mine = Set(nets.map { $0.ip })
        let total = hosts.count * probePorts.count
        let open = Box([String: [Int]]())
        let lock = NSLock()
        let gate = DispatchSemaphore(value: 96)
        let group = DispatchGroup()
        let done = Box(0)
        let queue = DispatchQueue(label: "scan", attributes: .concurrent)
        outer: for h in hosts {
            for port in probePorts {
                if cancelled?() == true { break outer }
                gate.wait()
                group.enter()
                queue.async {
                    let ok = tryConnect(h, UInt16(port), timeoutMs: 400)
                    lock.lock()
                    if ok { open.value[h, default: []].append(port) }
                    done.value += 1
                    let d = done.value
                    lock.unlock()
                    if d % 128 == 0 { progress?(d, total) }
                    gate.signal()
                    group.leave()
                }
            }
        }
        group.wait()
        progress?(total, total)

        var devices: [String: NetDevice] = [:]
        for (ip, mac) in arpTable() where nets.contains(where: { inNet(ip, $0) }) {
            let d = NetDevice(ip: ip); d.mac = mac; devices[ip] = d
        }
        for (ip, ports) in open.value {
            let d = devices[ip] ?? NetDevice(ip: ip)
            d.ports = ports.sorted()
            devices[ip] = d
        }
        for ip in mine {
            let d = devices[ip] ?? NetDevice(ip: ip)
            d.isSelf = true
            d.name = Host.current().localizedName ?? ProcessInfo.processInfo.hostName
            devices[ip] = d
        }
        let list = Array(devices.values)
        DispatchQueue.concurrentPerform(iterations: list.count) { i in
            let d = list[i]
            d.hasAgent = d.ports.contains(Int(Const.tcpPort))
            if d.name.isEmpty { d.name = reverseName(d.ip) ?? "" }
            d.kind = guess(d)
        }
        return list.sorted { (LocalNet.u32($0.ip) ?? 0) < (LocalNet.u32($1.ip) ?? 0) }
    }

    static func inNet(_ ip: String, _ n: LocalInterface) -> Bool {
        guard let v = LocalNet.u32(ip) else { return false }
        return v > n.network && v < n.network &+ n.size &- 1
    }

    static func tryConnect(_ ip: String, _ port: UInt16, timeoutMs: Int) -> Bool {
        guard var addr = ipv4Address(ip, port: port) else { return false }
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        if fd < 0 { return false }
        defer { Darwin.close(fd) }
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
        _ = fcntl(fd, F_SETFL, fcntl(fd, F_GETFL, 0) | O_NONBLOCK)
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.connect(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        if rc == 0 { return true }
        guard errno == EINPROGRESS else { return false }
        var pfd = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
        guard Darwin.poll(&pfd, 1, Int32(timeoutMs)) == 1 else { return false }
        var err: Int32 = 0
        var len = socklen_t(MemoryLayout<Int32>.size)
        getsockopt(fd, SOL_SOCKET, SO_ERROR, &err, &len)
        return err == 0
    }

    /// IP → hardware address, from `arp -an` (the probes above fill the table).
    static func arpTable() -> [(String, String)] {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/arp")
        p.arguments = ["-an"]
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = FileHandle.nullDevice
        guard (try? p.run()) != nil else { return [] }
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        var out: [(String, String)] = []
        // "? (192.168.0.1) at 10:62:eb:12:dd:f9 on en0 ifscope [ethernet]"
        for line in String(decoding: data, as: UTF8.self).split(separator: "\n") {
            guard let o = line.firstIndex(of: "("), let c = line.firstIndex(of: ")"), o < c else { continue }
            let ip = String(line[line.index(after: o)..<c])
            let rest = line[c...].split(separator: " ")
            guard rest.count >= 3, rest[1] == "at" else { continue }
            let parts = rest[2].split(separator: ":")
            guard parts.count == 6 else { continue }
            let mac = parts.map { $0.count == 1 ? "0" + $0 : String($0) }.joined(separator: ":").lowercased()
            if WakeOnLan.isValid(mac) { out.append((ip, mac)) }
        }
        return out
    }

    static func reverseName(_ ip: String) -> String? {
        guard var addr = ipv4Address(ip, port: 0) else { return nil }
        var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                getnameinfo($0, socklen_t(MemoryLayout<sockaddr_in>.size), &host, socklen_t(host.count), nil, 0, NI_NAMEREQD)
            }
        }
        guard rc == 0 else { return nil }
        let n = String(cString: host)
        return n == ip ? nil : n
    }

    static func guess(_ d: NetDevice) -> String {
        let p = d.ports, n = d.name.lowercased()
        if p.contains(62078) || n.contains("iphone") || n.contains("ipad") { return "iPhone or iPad" }
        if n.contains("macbook") || n.contains("imac") || n.contains("mac-mini") || n.contains("macmini") || p.contains(548) { return "Mac" }
        if p.contains(445) || p.contains(3389) { return "Windows PC" }
        if ["android", "galaxy", "redmi", "oneplus", "vivo", "oppo"].contains(where: { n.contains($0) }) { return "Android phone" }
        if p.contains(22) && n.hasSuffix(".local") { return "Mac" }
        if p.contains(22) { return "Mac or Linux computer" }
        if ["printer", "epson", "canon", "brother", "hp-", "laserjet"].contains(where: { n.contains($0) }) { return "Printer" }
        if p.contains(80) || p.contains(443) { return "Router, printer or camera" }
        if d.privateMac { return "Phone or tablet" }
        return "Unknown device"
    }
}
