import Foundation
import Darwin

/// Blocking stream socket (TCP or local unix socket) with timeouts. Thread-safe close; one reader and one writer at a time.
public final class StreamSocket {
    public let fd: Int32
    public let remoteAddress: String
    private let closeLock = NSLock()
    private var closed = false

    init(fd: Int32, remote: String) {
        self.fd = fd
        self.remoteAddress = remote
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
    }

    deinit { close() }

    public var isClosed: Bool { closeLock.lock(); defer { closeLock.unlock() }; return closed }

    /// Connects with a timeout. `host` may be an IPv4 address or a name.
    public static func connect(host: String, port: UInt16, timeout: TimeInterval) throws -> StreamSocket {
        var hints = addrinfo()
        hints.ai_family = AF_INET
        hints.ai_socktype = SOCK_STREAM
        var res: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(host, String(port), &hints, &res) == 0, let first = res else {
            throw ProtocolError("Could not find \(host) on the network")
        }
        defer { freeaddrinfo(res) }
        var lastError = "Could not reach \(host)"
        var p: UnsafeMutablePointer<addrinfo>? = first
        while let ai = p {
            p = ai.pointee.ai_next
            let fd = socket(ai.pointee.ai_family, ai.pointee.ai_socktype, ai.pointee.ai_protocol)
            if fd < 0 { continue }
            let flags = fcntl(fd, F_GETFL, 0)
            _ = fcntl(fd, F_SETFL, flags | O_NONBLOCK)
            var rc = Darwin.connect(fd, ai.pointee.ai_addr, ai.pointee.ai_addrlen)
            if rc != 0 && errno == EINPROGRESS {
                var pfd = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
                let n = Darwin.poll(&pfd, 1, Int32(max(1, timeout * 1000)))
                if n == 1 {
                    var err: Int32 = 0
                    var len = socklen_t(MemoryLayout<Int32>.size)
                    getsockopt(fd, SOL_SOCKET, SO_ERROR, &err, &len)
                    rc = err == 0 ? 0 : -1
                    if err != 0 { lastError = "Could not reach \(host): " + String(cString: strerror(err)) }
                } else {
                    rc = -1
                    lastError = "Could not reach \(host)"
                }
            }
            if rc == 0 {
                _ = fcntl(fd, F_SETFL, flags & ~O_NONBLOCK)
                var one: Int32 = 1
                setsockopt(fd, Int32(IPPROTO_TCP), TCP_NODELAY, &one, socklen_t(MemoryLayout<Int32>.size))
                return StreamSocket(fd: fd, remote: host)
            }
            Darwin.close(fd)
        }
        throw ProtocolError(lastError)
    }

    /// Connects to a local unix socket.
    public static func connectUnix(path: String) throws -> StreamSocket {
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { throw ProtocolError("socket() failed") }
        var addr = makeUnixAddress(path)
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.connect(fd, $0, socklen_t(MemoryLayout<sockaddr_un>.size)) }
        }
        if rc != 0 { Darwin.close(fd); throw ProtocolError("The OfficeSight service isn't running") }
        return StreamSocket(fd: fd, remote: "local")
    }

    /// Receive and send timeouts in seconds; 0 = wait for ever.
    public func setTimeouts(receive: TimeInterval, send: TimeInterval) {
        var r = timeval(tv_sec: Int(receive), tv_usec: Int32((receive - floor(receive)) * 1_000_000))
        var s = timeval(tv_sec: Int(send), tv_usec: Int32((send - floor(send)) * 1_000_000))
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &r, socklen_t(MemoryLayout<timeval>.size))
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &s, socklen_t(MemoryLayout<timeval>.size))
    }

    public func readExact(_ n: Int) throws -> Data {
        if n == 0 { return Data() }
        var buf = [UInt8](repeating: 0, count: n)
        var got = 0
        while got < n {
            let r = buf.withUnsafeMutableBytes { p in Darwin.recv(fd, p.baseAddress! + got, n - got, 0) }
            if r > 0 { got += r; continue }
            if r == 0 { throw ProtocolError("Connection closed") }
            if errno == EINTR { continue }
            if errno == EAGAIN || errno == EWOULDBLOCK { throw ProtocolError("No answer in time") }
            throw ProtocolError("Connection lost")
        }
        return Data(buf)
    }

    public func writeAll(_ data: Data) throws {
        try data.withUnsafeBytes { (p: UnsafeRawBufferPointer) in
            var sent = 0
            while sent < data.count {
                let r = Darwin.send(fd, p.baseAddress! + sent, data.count - sent, 0)
                if r > 0 { sent += r; continue }
                if r < 0 && errno == EINTR { continue }
                throw ProtocolError("Connection lost")
            }
        }
    }

    public func close() {
        closeLock.lock()
        defer { closeLock.unlock() }
        if closed { return }
        closed = true
        Darwin.shutdown(fd, SHUT_RDWR)
        Darwin.close(fd)
    }

    /// For local sockets: the user id and process id of the other side.
    public func peer() -> (uid: uid_t, pid: pid_t)? {
        var uid: uid_t = 0, gid: gid_t = 0
        guard getpeereid(fd, &uid, &gid) == 0 else { return nil }
        var pid: pid_t = 0
        var len = socklen_t(MemoryLayout<pid_t>.size)
        let solLocal: Int32 = 0, localPeerPid: Int32 = 2   // SOL_LOCAL, LOCAL_PEERPID from <sys/un.h>
        if getsockopt(fd, solLocal, localPeerPid, &pid, &len) != 0 { pid = 0 }
        return (uid, pid)
    }
}

func makeUnixAddress(_ path: String) -> sockaddr_un {
    var addr = sockaddr_un()
    addr.sun_family = sa_family_t(AF_UNIX)
    let bytes = Array(path.utf8.prefix(103))
    withUnsafeMutableBytes(of: &addr.sun_path) { raw in
        for (i, b) in bytes.enumerated() { raw[i] = b }
        raw[bytes.count] = 0
    }
    addr.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
    return addr
}

/// IPv4 text of a socket address.
public func ipString(_ sa: UnsafePointer<sockaddr>) -> String {
    if sa.pointee.sa_family == sa_family_t(AF_INET) {
        return sa.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { sin in
            var a = sin.pointee.sin_addr
            var buf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
            inet_ntop(AF_INET, &a, &buf, socklen_t(INET_ADDRSTRLEN))
            return String(cString: buf)
        }
    }
    return "?"
}

public func ipv4Address(_ ip: String, port: UInt16) -> sockaddr_in? {
    var addr = sockaddr_in()
    addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
    addr.sin_family = sa_family_t(AF_INET)
    addr.sin_port = port.bigEndian
    guard inet_pton(AF_INET, ip, &addr.sin_addr) == 1 else { return nil }
    return addr
}

/// Listening TCP or unix socket.
public final class StreamListener {
    public let fd: Int32
    let unixPath: String?

    /// TCP on all IPv4 addresses (or `bindAddress`).
    public init(port: UInt16, bindAddress: String? = nil) throws {
        fd = socket(AF_INET, SOCK_STREAM, 0)
        unixPath = nil
        guard fd >= 0 else { throw ProtocolError("socket() failed") }
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, socklen_t(MemoryLayout<Int32>.size))
        guard var addr = ipv4Address(bindAddress ?? "0.0.0.0", port: port) else { throw ProtocolError("Bad address") }
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        guard rc == 0, Darwin.listen(fd, 64) == 0 else {
            let e = String(cString: strerror(errno))
            Darwin.close(fd)
            throw ProtocolError("Port \(port) is in use: \(e)")
        }
    }

    /// Local unix socket at `path`, readable and writable by `mode`.
    public init(unixPath path: String, mode: mode_t) throws {
        unlink(path)
        fd = socket(AF_UNIX, SOCK_STREAM, 0)
        unixPath = path
        guard fd >= 0 else { throw ProtocolError("socket() failed") }
        var addr = makeUnixAddress(path)
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_un>.size)) }
        }
        guard rc == 0, Darwin.listen(fd, 16) == 0 else { Darwin.close(fd); throw ProtocolError("Could not open \(path)") }
        chmod(path, mode)
    }

    public func accept() throws -> StreamSocket {
        var storage = sockaddr_storage()
        var len = socklen_t(MemoryLayout<sockaddr_storage>.size)
        let c = withUnsafeMutablePointer(to: &storage) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.accept(fd, $0, &len) }
        }
        guard c >= 0 else { throw ProtocolError("accept failed") }
        let remote: String = unixPath != nil ? "local" : withUnsafePointer(to: &storage) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { ipString($0) }
        }
        if unixPath == nil {
            var one: Int32 = 1
            setsockopt(c, Int32(IPPROTO_TCP), TCP_NODELAY, &one, socklen_t(MemoryLayout<Int32>.size))
        }
        return StreamSocket(fd: c, remote: remote)
    }

    public func close() {
        Darwin.close(fd)
        if let p = unixPath { unlink(p) }
    }
}

/// UDP socket for discovery and Wake-on-LAN.
public final class UDPSocket {
    public let fd: Int32

    public init(port: UInt16 = 0, broadcast: Bool = false, bindAddress: String? = nil) throws {
        fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { throw ProtocolError("socket() failed") }
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, socklen_t(MemoryLayout<Int32>.size))
        if broadcast { setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &one, socklen_t(MemoryLayout<Int32>.size)) }
        guard var addr = ipv4Address(bindAddress ?? "0.0.0.0", port: port) else { throw ProtocolError("Bad address") }
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        if rc != 0 { Darwin.close(fd); throw ProtocolError("UDP port \(port) is in use") }
    }

    deinit { Darwin.close(fd) }

    public func setReceiveTimeout(_ seconds: TimeInterval) {
        var tv = timeval(tv_sec: Int(seconds), tv_usec: Int32((seconds - floor(seconds)) * 1_000_000))
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
    }

    @discardableResult
    public func send(_ data: Data, to ip: String, port: UInt16) -> Bool {
        guard var addr = ipv4Address(ip, port: port) else { return false }
        let r = data.withUnsafeBytes { p in
            withUnsafePointer(to: &addr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    sendto(fd, p.baseAddress, data.count, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }
        return r == data.count
    }

    /// Next datagram with the sender's address and port, or nil after the receive timeout.
    public func receiveFrom(max: Int = 2048) -> (Data, String, UInt16)? {
        var buf = [UInt8](repeating: 0, count: max)
        var from = sockaddr_in()
        var len = socklen_t(MemoryLayout<sockaddr_in>.size)
        let n = buf.withUnsafeMutableBytes { p in
            withUnsafeMutablePointer(to: &from) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { recvfrom(fd, p.baseAddress, max, 0, $0, &len) }
            }
        }
        if n < 0 { return nil }
        let ip = withUnsafePointer(to: &from) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { ipString($0) } }
        return (Data(buf.prefix(n)), ip, UInt16(bigEndian: from.sin_port))
    }

    /// Next datagram, or nil after the receive timeout.
    public func receive(max: Int = 2048) -> (Data, String)? {
        var buf = [UInt8](repeating: 0, count: max)
        var from = sockaddr_in()
        var len = socklen_t(MemoryLayout<sockaddr_in>.size)
        let n = buf.withUnsafeMutableBytes { p in
            withUnsafeMutablePointer(to: &from) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { recvfrom(fd, p.baseAddress, max, 0, $0, &len) }
            }
        }
        if n < 0 { return nil }
        let ip = withUnsafePointer(to: &from) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { ipString($0) } }
        return (Data(buf.prefix(n)), ip)
    }
}
