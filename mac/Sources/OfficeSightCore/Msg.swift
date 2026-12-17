import Foundation

public enum Const {
    public static let product = "OfficeSight"
    public static let version = "1.3.0"
    public static let tcpPort: UInt16 = 47810
    public static let udpPort: UInt16 = 47811
    /// The admin app listens here for computers on other Wi-Fi networks, which connect out to it.
    public static let callbackPort: UInt16 = 47812
    public static let maxFrame = 32 * 1024 * 1024
    public static let maxHandshakeFrame = 64 * 1024
    public static let chunkSize = 1024 * 1024
    /// Widest screen picture an agent sends while no viewing notice is showing (the admin's small preview).
    public static let previewMaxWidth = 640
    /// Shortest office password accepted for a new password (older 8-character ones still work).
    public static let minNewPasswordLength = 12
    public static let website = "https://officesight-app.web.app"
    public static let fromAdminFolder = "From Admin"
    public static let outboxFolder = "Send to Admin"
    public static let discoveryQuery = "OCDISCOVER1"
    public static let discoveryReplyPrefix = "OCAGENT1|"
}

public struct ProtocolError: Error, LocalizedError, CustomStringConvertible {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
    public var description: String { message }
}

/// The other side answered with `err`: a message meant for the person using the admin app.
public struct RemoteError: Error, LocalizedError {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

/// Wrong office password (or not an OfficeSight agent).
public struct AuthError: Error, LocalizedError {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

// MARK: - .NET BinaryWriter / BinaryReader compatible encoding

public struct BinWriter {
    public private(set) var data = Data()
    public init() {}

    public mutating func int32(_ v: Int32) { var le = v.littleEndian; withUnsafeBytes(of: &le) { data.append(contentsOf: $0) } }
    public mutating func int64(_ v: Int64) { var le = v.littleEndian; withUnsafeBytes(of: &le) { data.append(contentsOf: $0) } }
    public mutating func bool(_ v: Bool) { data.append(v ? 1 : 0) }
    public mutating func bytes(_ d: Data) { data.append(d) }

    /// 7-bit length-prefixed UTF-8, exactly like BinaryWriter.Write(string).
    public mutating func string(_ s: String) {
        let utf8 = Data(s.utf8)
        var n = UInt32(utf8.count)
        while n >= 0x80 {
            data.append(UInt8(n & 0x7F) | 0x80)
            n >>= 7
        }
        data.append(UInt8(n))
        data.append(utf8)
    }
}

public struct BinReader {
    let data: Data
    public private(set) var pos: Int

    public init(_ data: Data) { self.data = data; self.pos = data.startIndex }

    public var remaining: Int { data.endIndex - pos }

    mutating func take(_ n: Int) throws -> Data {
        guard n >= 0, remaining >= n else { throw ProtocolError("Bad message") }
        let d = data.subdata(in: pos..<(pos + n))
        pos += n
        return d
    }

    public mutating func int32() throws -> Int32 {
        let d = try take(4)
        return d.withUnsafeBytes { Int32(littleEndian: $0.loadUnaligned(as: Int32.self)) }
    }

    public mutating func int64() throws -> Int64 {
        let d = try take(8)
        return d.withUnsafeBytes { Int64(littleEndian: $0.loadUnaligned(as: Int64.self)) }
    }

    public mutating func bool() throws -> Bool { try take(1)[0] != 0 }

    public mutating func bytes(_ n: Int) throws -> Data { try take(n) }

    public mutating func string() throws -> String {
        var n = 0, shift = 0
        while true {
            let b = try take(1)[0]
            n |= Int(b & 0x7F) << shift
            if b & 0x80 == 0 { break }
            shift += 7
            if shift > 28 { throw ProtocolError("Bad string length") }
        }
        let d = try take(n)
        guard let s = String(data: d, encoding: .utf8) else { throw ProtocolError("Bad text") }
        return s
    }
}

// MARK: - Msg

/// One protocol message: text fields plus an optional binary body. Field order is kept, so the bytes match the Windows apps.
public final class Msg {
    public private(set) var keys: [String] = []
    private var values: [String: String] = [:]
    public var body = Data()

    public init() {}
    public init(_ op: String) { set("op", op) }

    public var op: String { self.get("op") ?? "" }   // "self." so Swift does not read get( as a getter block

    public func get(_ key: String) -> String? { values[key] }

    public func int(_ key: String, _ def: Int = 0) -> Int {
        guard let s = values[key], let v = Int64(s.trimmingCharacters(in: .whitespaces)) else { return def }
        return Int(clamping: v)
    }

    public func int64(_ key: String, _ def: Int64 = 0) -> Int64 {
        guard let s = values[key], let v = Int64(s.trimmingCharacters(in: .whitespaces)) else { return def }
        return v
    }

    public func double(_ key: String, _ def: Double = 0) -> Double {
        guard let s = values[key], let v = Double(s) else { return def }
        return v
    }

    public func bool(_ key: String) -> Bool { values[key] == "1" }

    @discardableResult
    public func set(_ key: String, _ value: String) -> Msg {
        if values[key] == nil { keys.append(key) }
        values[key] = value
        return self
    }

    @discardableResult public func set(_ key: String, _ value: Int) -> Msg { set(key, String(value)) }
    @discardableResult public func set(_ key: String, _ value: Int64) -> Msg { set(key, String(value)) }
    @discardableResult public func set(_ key: String, _ value: Bool) -> Msg { set(key, value ? "1" : "0") }
    @discardableResult public func set(_ key: String, _ value: Double) -> Msg { set(key, invariant(value)) }

    @discardableResult
    public func remove(_ key: String) -> Msg {
        if values.removeValue(forKey: key) != nil { keys.removeAll { $0 == key } }
        return self
    }

    public var fields: [(String, String)] { keys.map { ($0, values[$0] ?? "") } }

    public func copy() -> Msg {
        let m = Msg()
        for (k, v) in fields { m.set(k, v) }
        m.body = body
        return m
    }

    public func toBytes() -> Data {
        var w = BinWriter()
        w.int32(Int32(keys.count))
        for k in keys {
            w.string(k)
            w.string(values[k] ?? "")
        }
        w.int32(Int32(body.count))
        w.bytes(body)
        return w.data
    }

    public static func fromBytes(_ data: Data) throws -> Msg {
        var r = BinReader(data)
        let m = Msg()
        let n = try r.int32()
        guard n >= 0, n <= 1000 else { throw ProtocolError("Bad message") }
        for _ in 0..<n {
            let k = try r.string()
            m.set(k, try r.string())
        }
        let len = try r.int32()
        guard len >= 0, Int(len) <= data.count else { throw ProtocolError("Bad message") }
        m.body = try r.bytes(Int(len))
        return m
    }
}

/// Numbers as invariant text ("0.5", never "0,5").
public func invariant(_ v: Double) -> String {
    if v == v.rounded(), abs(v) < 1e15 { return String(Int64(v)) }
    return String(format: "%.6g", locale: Locale(identifier: "en_US_POSIX"), v)
}

// MARK: - .NET DateTime ticks (local time), used for file dates

public enum Ticks {
    static let unixEpochTicks: Int64 = 621_355_968_000_000_000

    public static func from(_ date: Date) -> Int64 {
        let local = date.timeIntervalSince1970 + Double(TimeZone.current.secondsFromGMT(for: date))
        return unixEpochTicks + Int64(local * 10_000_000)
    }

    public static func toDate(_ ticks: Int64) -> Date? {
        guard ticks > 0 else { return nil }
        let localSeconds = Double(ticks - unixEpochTicks) / 10_000_000
        let guess = Date(timeIntervalSince1970: localSeconds)
        return Date(timeIntervalSince1970: localSeconds - Double(TimeZone.current.secondsFromGMT(for: guess)))
    }

    /// UTC ticks, used for the rules version.
    public static func utcNow() -> Int64 { unixEpochTicks + Int64(Date().timeIntervalSince1970 * 10_000_000) }
}

// MARK: - Directory listing

public struct RemoteEntry: Equatable {
    public var name: String
    public var isDir: Bool
    public var size: Int64
    public var modified: Date?

    public init(name: String, isDir: Bool, size: Int64 = 0, modified: Date? = nil) {
        self.name = name; self.isDir = isDir; self.size = size; self.modified = modified
    }

    public static func encode(_ list: [RemoteEntry]) -> Data {
        var w = BinWriter()
        w.int32(Int32(list.count))
        for e in list {
            w.string(e.name)
            w.bool(e.isDir)
            w.int64(e.size)
            w.int64(e.modified.map(Ticks.from) ?? 0)
        }
        return w.data
    }

    public static func decode(_ data: Data) throws -> [RemoteEntry] {
        var r = BinReader(data)
        let n = try r.int32()
        guard n >= 0 else { throw ProtocolError("Bad list") }
        var list: [RemoteEntry] = []
        for _ in 0..<n {
            let name = try r.string()
            let isDir = try r.bool()
            let size = try r.int64()
            let ticks = try r.int64()
            list.append(RemoteEntry(name: name, isDir: isDir, size: size, modified: Ticks.toDate(ticks)))
        }
        return list
    }
}

// MARK: - Day report

public struct DayReport {
    public var date = ""
    public var first = "", last = ""
    public var activeMinutes = 0, idleMinutes = 0
    public var hours = [Int](repeating: 0, count: 24)
    public var apps: [(String, Int)] = []
    public var sites: [(String, Int)] = []

    public init(date: String = "") { self.date = date }

    public func toMsg() -> Msg {
        let m = Msg("report").set("date", date).set("first", first).set("last", last)
            .set("active", activeMinutes).set("idle", idleMinutes)
            .set("hours", hours.map(String.init).joined(separator: ","))
        var w = BinWriter()
        for list in [apps, sites] {
            w.int32(Int32(list.count))
            for (k, v) in list { w.string(k); w.int32(Int32(v)) }
        }
        m.body = w.data
        return m
    }

    public static func fromMsg(_ m: Msg) -> DayReport {
        var r = DayReport(date: m.get("date") ?? "")
        r.first = m.get("first") ?? ""
        r.last = m.get("last") ?? ""
        r.activeMinutes = m.int("active")
        r.idleMinutes = m.int("idle")
        let h = (m.get("hours") ?? "").split(separator: ",", omittingEmptySubsequences: false)
        for i in 0..<min(24, h.count) { r.hours[i] = Int(h[i]) ?? 0 }
        if !m.body.isEmpty {
            var rd = BinReader(m.body)
            var lists: [[(String, Int)]] = []
            for _ in 0..<2 {
                var l: [(String, Int)] = []
                if let n = try? rd.int32(), n > 0 {
                    for _ in 0..<n {
                        guard let k = try? rd.string(), let v = try? rd.int32() else { break }
                        l.append((k, Int(v)))
                    }
                }
                lists.append(l)
            }
            r.apps = lists[0]
            r.sites = lists[1]
        }
        return r
    }

    public static func formatMinutes(_ min: Int) -> String {
        if min <= 0 { return "0m" }
        return min >= 60 ? "\(min / 60)h \(String(format: "%02d", min % 60))m" : "\(min)m"
    }
}

/// A mutable value shared with a closure that may run on another thread (callers guard it with a lock or a semaphore).
public final class Box<T> {
    public var value: T
    public init(_ value: T) { self.value = value }
}
