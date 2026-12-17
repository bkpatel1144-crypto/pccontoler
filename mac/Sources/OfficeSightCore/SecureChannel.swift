import Foundation

/// Encrypted, authenticated connection keyed by the office password. Byte-compatible with the Windows apps
/// (see PROTOCOL.md): "OCv1" + nonces, per-direction AES-256-CBC + HMAC-SHA256 keys, encrypt-then-MAC with a sequence number.
public final class SecureChannel {
    static let magic = Data("OCv1".utf8)
    public let socket: StreamSocket
    var sendEnc = Data(), sendMac = Data(), recvEnc = Data(), recvMac = Data()
    var sendSeq: Int64 = 0, recvSeq: Int64 = 0
    var maxFrame = Const.maxHandshakeFrame
    let sendLock = NSLock(), recvLock = NSLock()

    public var remoteAddress: String { socket.remoteAddress }

    init(_ s: StreamSocket) { socket = s }

    /// Admin side. Returns the channel and the agent's `hello`.
    public static func connect(host: String, port: UInt16, key: Data, timeout: TimeInterval = 6) throws -> (SecureChannel, Msg) {
        let s = try StreamSocket.connect(host: host, port: port, timeout: timeout)
        return try connectOn(s, host: host, key: key, timeout: timeout)
    }

    /// Admin side on a connection that is already open: a computer on another network dialled the admin app
    /// (see `Callback`). The admin still proves the office password first, exactly as in `connect`.
    public static func connectOn(_ s: StreamSocket, host: String, key: Data, timeout: TimeInterval = 10) throws -> (SecureChannel, Msg) {
        do {
            s.setTimeouts(receive: timeout, send: timeout)
            let ch = SecureChannel(s)
            let cn = Crypto.random(32)
            try s.writeAll(magic + cn)
            let resp = try s.readExact(36)
            guard resp.prefix(4) == magic else { throw ProtocolError("\(host) is not an OfficeSight computer") }
            let sn = resp.subdata(in: 4..<36)
            ch.deriveKeys(key: key, cn: cn, sn: sn, isClient: true)
            try ch.send(Msg("auth").set("v", Const.version))
            let first: Msg
            // Updated agents close the connection on a wrong password; older ones answer with a frame we can't verify.
            do { first = try ch.receive() }
            catch is MacError { throw AuthError("Wrong office password for \(host)") }
            catch { throw AuthError("Wrong office password for \(host) (or it refused the connection)") }
            guard first.op == "hello" else { throw AuthError("Connection refused by \(host)") }
            ch.maxFrame = Const.maxFrame
            s.setTimeouts(receive: 0, send: 60)
            return (ch, first)
        } catch {
            s.close()
            throw error
        }
    }

    /// Agent side. Throws AuthError when the admin used a different office password.
    public static func accept(_ s: StreamSocket, key: Data) throws -> SecureChannel {
        s.setTimeouts(receive: 10, send: 15)
        let ch = SecureChannel(s)
        let first = try s.readExact(36)
        guard first.prefix(4) == magic else { throw ProtocolError("Not OfficeSight") }
        let cn = first.subdata(in: 4..<36)
        let sn = Crypto.random(32)
        try s.writeAll(magic + sn)
        ch.deriveKeys(key: key, cn: cn, sn: sn, isClient: false)
        let auth: Msg
        do { auth = try ch.receive() } catch is MacError {
            // Just close. Never answer an unproven peer with anything sealed under the office key: such a frame
            // would let whoever connected test password guesses offline.
            throw AuthError("Wrong password")
        }
        guard auth.op == "auth" else { throw AuthError("Bad handshake") }
        ch.maxFrame = Const.maxFrame
        s.setTimeouts(receive: 90, send: 60)
        return ch
    }

    /// For the test vectors only.
    public static func testChannel(key: Data, cn: Data, sn: Data, isClient: Bool) -> SecureChannel {
        let ch = SecureChannel(StreamSocket(fd: -1, remote: "test"))
        ch.deriveKeys(key: key, cn: cn, sn: sn, isClient: isClient)
        return ch
    }

    func deriveKeys(key: Data, cn: Data, sn: Data, isClient: Bool) {
        let c2sE = Crypto.hmac(key, Data("c2s-enc".utf8), cn, sn)
        let c2sM = Crypto.hmac(key, Data("c2s-mac".utf8), cn, sn)
        let s2cE = Crypto.hmac(key, Data("s2c-enc".utf8), cn, sn)
        let s2cM = Crypto.hmac(key, Data("s2c-mac".utf8), cn, sn)
        if isClient { sendEnc = c2sE; sendMac = c2sM; recvEnc = s2cE; recvMac = s2cM }
        else { sendEnc = s2cE; sendMac = s2cM; recvEnc = c2sE; recvMac = c2sM }
    }

    public var keysForTest: (sendEnc: Data, sendMac: Data, recvEnc: Data, recvMac: Data) { (sendEnc, sendMac, recvEnc, recvMac) }

    /// Builds one frame (length prefix included). `iv` is random unless given (test vectors).
    public func seal(_ m: Msg, iv fixedIv: Data? = nil) throws -> Data {
        sendLock.lock()
        defer { sendLock.unlock() }
        let iv = fixedIv ?? Crypto.random(16)
        let ct = try Crypto.encrypt(key: sendEnc, iv: iv, m.toBytes())
        let mac = Crypto.hmac(sendMac, Crypto.int64LE(sendSeq), iv, ct)
        sendSeq += 1
        var len = Int32(16 + ct.count + 32).littleEndian
        var frame = withUnsafeBytes(of: &len) { Data($0) }
        frame.append(iv)
        frame.append(ct)
        frame.append(mac)
        return frame
    }

    public func send(_ m: Msg) throws {
        // Sealing and writing under one lock keeps sequence numbers in order on the wire.
        sendLock.lock()
        let iv = Crypto.random(16)
        let frame: Data
        do {
            let ct = try Crypto.encrypt(key: sendEnc, iv: iv, m.toBytes())
            let mac = Crypto.hmac(sendMac, Crypto.int64LE(sendSeq), iv, ct)
            sendSeq += 1
            var len = Int32(16 + ct.count + 32).littleEndian
            var f = withUnsafeBytes(of: &len) { Data($0) }
            f.append(iv); f.append(ct); f.append(mac)
            frame = f
            try socket.writeAll(frame)
        } catch {
            sendLock.unlock()
            throw error
        }
        sendLock.unlock()
    }

    public func receive() throws -> Msg {
        recvLock.lock()
        defer { recvLock.unlock() }
        let lenData = try socket.readExact(4)
        let len = Int(lenData.withUnsafeBytes { Int32(littleEndian: $0.loadUnaligned(as: Int32.self)) })
        guard len >= 64, len <= maxFrame, (len - 48) % 16 == 0 else { throw MacError() }
        let buf = try socket.readExact(len)
        return try open(buf)
    }

    /// Verifies and decrypts one frame body (without the length prefix).
    public func open(_ input: Data) throws -> Msg {
        let buf = Data(input)   // re-number from 0: a slice (e.g. dropFirst(4)) keeps its old indices and would crash subdata(in: 0..<16)
        let len = buf.count
        guard len >= 64, (len - 48) % 16 == 0 else { throw MacError() }
        let iv = buf.subdata(in: 0..<16)
        let ct = buf.subdata(in: 16..<(len - 32))
        let mac = buf.subdata(in: (len - 32)..<len)
        let expect = Crypto.hmac(recvMac, Crypto.int64LE(recvSeq), iv, ct)
        guard Crypto.equal(mac, expect) else { throw MacError() }
        recvSeq += 1
        guard let pt = try? Crypto.decrypt(key: recvEnc, iv: iv, ct) else { throw MacError() }
        return try Msg.fromBytes(pt)
    }

    public func close() { socket.close() }
}

/// A frame that fails verification: wrong password, or tampered with.
public struct MacError: Error {}

/// Plain local framing for the helper ↔ service connection (same machine, no encryption needed): int32 length + Msg bytes.
public final class LocalChannel {
    public let socket: StreamSocket
    let sendLock = NSLock(), recvLock = NSLock()

    public init(_ s: StreamSocket) { socket = s }

    public func send(_ m: Msg) throws {
        let b = m.toBytes()
        var len = Int32(b.count).littleEndian
        var f = withUnsafeBytes(of: &len) { Data($0) }
        f.append(b)
        sendLock.lock()
        defer { sendLock.unlock() }
        try socket.writeAll(f)
    }

    public func receive() throws -> Msg {
        recvLock.lock()
        defer { recvLock.unlock() }
        let lenData = try socket.readExact(4)
        let len = Int(lenData.withUnsafeBytes { Int32(littleEndian: $0.loadUnaligned(as: Int32.self)) })
        guard len >= 8, len <= Const.maxFrame else { throw ProtocolError("Bad local frame") }
        return try Msg.fromBytes(try socket.readExact(len))
    }

    public func close() { socket.close() }
}
