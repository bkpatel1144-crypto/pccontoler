import Foundation

/// Admin-side connection to one computer. Thread-safe: any thread may call request/post. Calls block, so use them off the main thread.
public final class AgentClient {
    final class Pending {
        let done = DispatchSemaphore(value: 0)
        var reply: Msg?
    }

    let channel: SecureChannel
    public let hello: Msg
    public let host: String
    public let port: UInt16
    let lock = NSLock()
    var pending: [Int64: Pending] = [:]
    var nextId: Int64 = 0
    var closedFlag = false
    public var onClosed: (() -> Void)?

    init(channel: SecureChannel, hello: Msg, host: String, port: UInt16) {
        self.channel = channel
        self.hello = hello
        self.host = host
        self.port = port
        let t = Thread { [weak self] in self?.readLoop() }
        t.name = "AgentClient \(host)"
        t.start()
    }

    public static func connect(host: String, port: UInt16 = Const.tcpPort, key: Data) throws -> AgentClient {
        let (ch, hello) = try SecureChannel.connect(host: host, port: port, key: key, timeout: 6)
        return AgentClient(channel: ch, hello: hello, host: host, port: port)
    }

    public var isClosed: Bool { lock.lock(); defer { lock.unlock() }; return closedFlag }
    public var machine: String { hello.get("machine") ?? host }
    public var user: String { hello.get("user") ?? "" }
    public var platform: String { KnownPc.normPlatform(hello.get("platform")) }
    public var isMac: Bool { platform == "macos" }
    public var isAndroid: Bool { platform == "android" }

    func readLoop() {
        defer { close() }
        while true {
            guard let m = try? channel.receive() else { return }
            let id = m.int64("id", -1)
            lock.lock()
            let p = pending.removeValue(forKey: id)
            lock.unlock()
            if let p = p { p.reply = m; p.done.signal() }
        }
    }

    @discardableResult
    public func request(_ m: Msg, timeout: TimeInterval = 20) throws -> Msg {
        lock.lock()
        if closedFlag { lock.unlock(); throw ProtocolError("Disconnected from \(host)") }
        nextId += 1
        let id = nextId
        let p = Pending()
        pending[id] = p
        lock.unlock()
        m.set("id", id)
        do { try channel.send(m) } catch {
            lock.lock(); pending.removeValue(forKey: id); lock.unlock()
            close()
            throw ProtocolError("Disconnected from \(host)")
        }
        if p.done.wait(timeout: .now() + timeout) == .timedOut {
            lock.lock(); pending.removeValue(forKey: id); lock.unlock()
            throw ProtocolError("No answer from \(host)")
        }
        guard let r = p.reply else { throw ProtocolError("Disconnected from \(host)") }
        if let err = r.get("err") { throw RemoteError(err) }
        return r
    }

    /// Fire and forget (mouse and keyboard).
    public func post(_ m: Msg) {
        if isClosed { return }
        do { try channel.send(m) } catch { close() }
    }

    public func list(_ path: String, asUser: Bool) throws -> [RemoteEntry] {
        let r = try request(Msg("ls").set("path", path).set("user", asUser), timeout: 30)
        return try RemoteEntry.decode(r.body)
    }

    public func download(_ remotePath: String, to local: URL, asUser: Bool, progress: ((Int64, Int64) -> Void)? = nil) throws {
        let partial = local.appendingPathExtension("ocpart")
        FileManager.default.createFile(atPath: partial.path, contents: nil)
        do {
            let fh = try FileHandle(forWritingTo: partial)
            defer { try? fh.close() }
            var off: Int64 = 0, size: Int64 = -1
            while size < 0 || off < size {
                let r = try request(Msg("get").set("path", remotePath).set("off", off).set("len", Const.chunkSize).set("user", asUser), timeout: 60)
                size = r.int64("size", 0)
                if r.body.isEmpty && off < size { throw ProtocolError("The file changed while it was being copied") }
                fh.write(r.body)
                off += Int64(r.body.count)
                progress?(off, size)
                if size == 0 { break }
            }
            try fh.close()
            _ = try? FileManager.default.removeItem(at: local)
            try FileManager.default.moveItem(at: partial, to: local)
        } catch {
            _ = try? FileManager.default.removeItem(at: partial)
            throw error
        }
    }

    /// Uploads a file; returns the path it was saved to on the other computer.
    @discardableResult
    public func upload(_ local: URL, to remotePath: String, asUser: Bool, progress: ((Int64, Int64) -> Void)? = nil) throws -> String {
        let fh = try FileHandle(forReadingFrom: local)
        defer { try? fh.close() }
        let attrs = try FileManager.default.attributesOfItem(atPath: local.path)
        let size = (attrs[.size] as? NSNumber)?.int64Value ?? 0
        var off: Int64 = 0
        var saved = remotePath
        while true {
            let chunk = fh.readData(ofLength: Const.chunkSize)
            let last = off + Int64(chunk.count) >= size || chunk.isEmpty
            let m = Msg("put").set("path", remotePath).set("off", off).set("final", last).set("user", asUser)
            m.body = chunk
            let r = try request(m, timeout: 60)
            off += Int64(chunk.count)
            progress?(off, size)
            if last { saved = r.get("saved") ?? remotePath; break }
        }
        return saved
    }

    public func close() {
        lock.lock()
        if closedFlag { lock.unlock(); return }
        closedFlag = true
        let all = pending
        pending.removeAll()
        lock.unlock()
        channel.close()
        for p in all.values { p.done.signal() }
        onClosed?()
    }
}

// MARK: - Discovery

public struct DiscoveryReply {
    public let ip: String
    public let machine: String
    public let user: String
    public let port: UInt16
    public let version: String
    public let platform: String

    /// "OCAGENT1|machine|user|port|version|platform"
    public static func parse(_ text: String, from ip: String) -> DiscoveryReply? {
        guard text.hasPrefix(Const.discoveryReplyPrefix) else { return nil }
        let p = text.dropFirst(Const.discoveryReplyPrefix.count).split(separator: "|", omittingEmptySubsequences: false).map(String.init)
        guard p.count >= 3, let port = UInt16(p[2]), port > 0 else { return nil }
        return DiscoveryReply(ip: ip, machine: p[0], user: p[1], port: port,
                              version: p.count > 3 ? p[3] : "", platform: p.count > 4 ? p[4] : "windows")
    }

    public static func make(machine: String, user: String, port: UInt16, platform: String) -> String {
        let clean = { (s: String) in s.replacingOccurrences(of: "|", with: " ") }
        return "\(Const.discoveryReplyPrefix)\(clean(machine))|\(clean(user))|\(port)|\(Const.version)|\(platform)"
    }
}

/// Finds computers by UDP broadcast every few seconds.
public final class DiscoveryClient {
    let udp: UDPSocket
    let agentPort: UInt16
    var extra: [String] = []
    let lock = NSLock()
    var stopped = false
    public var onFound: ((DiscoveryReply) -> Void)?

    public init(agentPort: UInt16 = Const.udpPort) throws {
        self.agentPort = agentPort
        udp = try UDPSocket(port: 0, broadcast: true)
        udp.setReceiveTimeout(1)
        Thread { [weak self] in self?.receiveLoop() }.start()
        Thread { [weak self] in
            while let s = self, !s.isStopped { s.scanNow(); Thread.sleep(forTimeInterval: 5) }
        }.start()
    }

    var isStopped: Bool { lock.lock(); defer { lock.unlock() }; return stopped }

    public func addTarget(_ ip: String) { lock.lock(); extra.append(ip); lock.unlock() }

    public func scanNow() {
        let q = Data(Const.discoveryQuery.utf8)
        var targets = ["255.255.255.255"]
        targets += LocalNet.interfaces().map { $0.broadcast }
        lock.lock(); targets += extra; lock.unlock()
        for t in Set(targets) { udp.send(q, to: t, port: agentPort) }
    }

    func receiveLoop() {
        while !isStopped {
            guard let got = udp.receive() else { continue }
            let (data, ip) = got
            if let text = String(data: data, encoding: .utf8), let r = DiscoveryReply.parse(text, from: ip) { onFound?(r) }
        }
    }

    public func stop() { lock.lock(); stopped = true; lock.unlock() }
}
