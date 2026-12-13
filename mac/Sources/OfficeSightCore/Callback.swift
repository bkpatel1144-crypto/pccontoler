import Foundation
import SystemConfiguration

/// Computers on another network (behind a second router) can't be reached by the admin app, but they can reach it.
/// They connect to the admin's callback port and say who they are in one plain line:
/// "OCREV1 <agent id> <token>\n" (token "-" for the main connection, or the token of a "dial" request).
/// Then the normal handshake runs with the admin in the client role, so the office password still protects everything.
/// Same format as the Windows apps (src/Common/Network.cs, class Callback).
public enum Callback {
    public static let magic = "OCREV1"

    public struct Arrival {
        public let aid: String
        public let token: String
    }

    public struct Hub: Equatable {
        public let host: String
        public let port: UInt16
        public var text: String { "\(host):\(port)" }
    }

    static let idChars = Set("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.:-")

    public static func isValidId(_ s: String?) -> Bool {
        guard let s = s, !s.isEmpty, s.count <= 64 else { return false }
        return s.allSatisfy { idChars.contains($0) }
    }

    public static func preamble(aid: String, token: String) -> Data {
        Data("\(magic) \(aid) \(token)\n".utf8)
    }

    /// Reads the first line from a connection (at most 160 bytes).
    public static func readPreamble(_ s: StreamSocket) -> Arrival? {
        var bytes = [UInt8]()
        while bytes.count < 160 {
            guard let d = try? s.readExact(1), let b = d.first else { return nil }
            if b == 10 { break }
            bytes.append(b)
        }
        return parsePreamble(String(decoding: bytes, as: UTF8.self))
    }

    public static func parsePreamble(_ line: String) -> Arrival? {
        let p = line.split(separator: " ", omittingEmptySubsequences: false).map(String.init)
        guard p.count == 3, p[0] == magic, isValidId(p[1]), isValidId(p[2]) else { return nil }
        return Arrival(aid: p[1], token: p[2])
    }

    /// "192.168.29.50" or "192.168.29.50:47812" or "office-pc.local".
    public static func parseHub(_ text: String) -> Hub? {
        var t = text.trimmingCharacters(in: .whitespaces)
        var port = Const.callbackPort
        if let c = t.lastIndex(of: ":"), t.firstIndex(of: ":") == c, c != t.startIndex {
            guard let p = Int(t[t.index(after: c)...]), p > 0, p <= 65535 else { return nil }
            port = UInt16(p)
            t = String(t[..<c])
        }
        guard !t.isEmpty, t.count <= 253,
              t.allSatisfy({ $0.isLetter || $0.isNumber || $0 == "." || $0 == "-" }),
              t.unicodeScalars.allSatisfy({ $0.isASCII }) else { return nil }
        return Hub(host: t, port: port)
    }

    /// Valid, de-duplicated "host:port" entries, newest first, at most eight.
    public static func cleanHubs(_ items: [String]) -> [String] {
        var list = [String]()
        for raw in items {
            for part in raw.split(whereSeparator: { $0 == "," || $0 == ";" || $0 == "\n" || $0 == "\r" }) {
                guard let h = parseHub(String(part)) else { continue }
                let norm = "\(h.host.lowercased()):\(h.port)"
                if !list.contains(norm) { list.append(norm) }
            }
        }
        return Array(list.prefix(8))
    }
}

extension AgentClient {
    /// A computer on another network dialled the admin app: run the admin side of the handshake on that connection.
    public static func fromCallback(_ s: StreamSocket, key: Data) throws -> AgentClient {
        let host = s.remoteAddress
        let (ch, hello) = try SecureChannel.connectOn(s, host: host, key: key, timeout: 10)
        return AgentClient(channel: ch, hello: hello, host: host, port: 0)
    }

    /// The computer's own id (stays the same when its address or network changes).
    public var agentId: String { hello.get("aid") ?? "" }
}

/// Which network a computer is on: its address and the network (like 192.168.0.x). The Wi-Fi name is filled in
/// by the agent where macOS allows it.
public struct NetInfo {
    public var ip = ""
    public var net = ""
    public var wifi = ""

    public init() {}

    static let cacheLock = NSLock()
    static var cached: NetInfo?
    static var cachedAt = Date.distantPast

    struct Address {
        let interface: String
        let ip: [UInt8]
        let mask: [UInt8]
    }

    /// The network this computer reaches the internet through (cached for a minute).
    public static func current() -> NetInfo {
        cacheLock.lock()
        if let c = cached, Date().timeIntervalSince(cachedAt) < 60 { cacheLock.unlock(); return c }
        cacheLock.unlock()
        var n = NetInfo()
        let all = addresses()
        let primary = primaryInterface()
        if let a = all.first(where: { $0.interface == primary }) ?? all.first(where: { $0.interface.hasPrefix("en") }) ?? all.first {
            n.ip = a.ip.map(String.init).joined(separator: ".")
            n.net = label(ip: a.ip, mask: a.mask)
            let tag = routerTag(gatewayMac())
            if !tag.isEmpty { n.net += "#" + tag }
        }
        cacheLock.lock()
        cached = n
        cachedAt = Date()
        cacheLock.unlock()
        return n
    }

    /// 192.168.0.x for the usual home and office networks, otherwise 10.1.0.0/16.
    public static func label(ip: [UInt8], mask: [UInt8]) -> String {
        guard ip.count == 4, mask.count == 4 else { return "" }
        var prefix = 0
        for b in mask { for i in (0..<8).reversed() where (b >> UInt8(i)) & 1 == 1 { prefix += 1 } }
        if prefix == 24 { return "\(ip[0]).\(ip[1]).\(ip[2]).x" }
        let net = (0..<4).map { ip[$0] & mask[$0] }
        return net.map(String.init).joined(separator: ".") + "/\(prefix)"
    }

    /// Every network label this computer is on.
    public static func allLabels() -> [String] {
        var seen = [String]()
        for a in addresses() {
            let l = label(ip: a.ip, mask: a.mask)
            if !seen.contains(l) { seen.append(l) }
        }
        return seen
    }

    /// This computer's own IPv4 addresses (not loopback or self-assigned ones).
    public static func ownAddresses() -> [String] {
        var seen = [String]()
        for a in addresses() {
            let s = a.ip.map(String.init).joined(separator: ".")
            if !seen.contains(s) { seen.append(s) }
        }
        return seen
    }

    static func addresses() -> [Address] {
        var list = [Address]()
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddr) == 0 else { return list }
        defer { freeifaddrs(ifaddr) }
        var p = ifaddr
        while let cur = p {
            let i = cur.pointee
            p = i.ifa_next
            guard let a = i.ifa_addr, let m = i.ifa_netmask, a.pointee.sa_family == UInt8(AF_INET),
                  (i.ifa_flags & UInt32(IFF_UP)) != 0, (i.ifa_flags & UInt32(IFF_LOOPBACK)) == 0 else { continue }
            let ipValue = a.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { UInt32(bigEndian: $0.pointee.sin_addr.s_addr) }
            let maskValue = m.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { UInt32(bigEndian: $0.pointee.sin_addr.s_addr) }
            let ip = [UInt8(ipValue >> 24 & 255), UInt8(ipValue >> 16 & 255), UInt8(ipValue >> 8 & 255), UInt8(ipValue & 255)]
            let mask = [UInt8(maskValue >> 24 & 255), UInt8(maskValue >> 16 & 255), UInt8(maskValue >> 8 & 255), UInt8(maskValue & 255)]
            if ip[0] == 169 && ip[1] == 254 { continue }
            list.append(Address(interface: String(cString: i.ifa_name), ip: ip, mask: mask))
        }
        return list
    }

    /// Two routers often hand out the same addresses (192.168.0.x). A short code from the router's hardware address
    /// tells them apart: the network key is "192.168.0.x#a1b2c3". Same formula as the Windows apps.
    public static func routerTag(_ mac: String) -> String {
        var parts = mac.lowercased().split(whereSeparator: { $0 == ":" || $0 == "-" }).map(String.init)
        if parts.count == 6 { parts = parts.map { $0.count == 1 ? "0" + $0 : $0 } } else { parts = [mac.lowercased()] }
        let hex = String(parts.joined().filter { $0.isHexDigit })
        guard hex.count == 12, hex != "000000000000", hex != "ffffffffffff" else { return "" }
        return Crypto.hmac(Data("officesight-router".utf8), Data(hex.utf8)).prefix(3).map { String(format: "%02x", $0) }.joined()
    }

    /// The address range part of a network key, for showing: "192.168.0.x#a1b2c3" gives "192.168.0.x".
    public static func range(_ key: String) -> String {
        guard let i = key.firstIndex(of: "#") else { return key }
        return String(key[..<i])
    }

    /// The router's hardware address, from the ARP table.
    static func gatewayMac() -> String {
        guard let v = SCDynamicStoreCopyValue(nil, "State:/Network/Global/IPv4" as CFString) as? [String: Any],
              let router = v["Router"] as? String, router.allSatisfy({ $0.isNumber || $0 == "." }) else { return "" }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/arp")
        p.arguments = ["-n", router]
        let out = Pipe()
        p.standardOutput = out
        p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return "" }
        let data = out.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        // "? (192.168.0.1) at 0:1a:2b:3c:4d:5e on en0 ifscope [ethernet]"
        let words = String(decoding: data, as: UTF8.self).split(separator: " ").map(String.init)
        guard let i = words.firstIndex(of: "at"), i + 1 < words.count else { return "" }
        return words[i + 1]
    }

    /// The interface macOS uses for the internet, like en0.
    static func primaryInterface() -> String {
        guard let v = SCDynamicStoreCopyValue(nil, "State:/Network/Global/IPv4" as CFString) as? [String: Any],
              let name = v["PrimaryInterface"] as? String else { return "" }
        return name
    }
}
