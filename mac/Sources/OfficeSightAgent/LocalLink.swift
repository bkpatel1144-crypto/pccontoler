import Foundation
import OfficeSightCore

/// The helper ↔ service connection on top of `LocalChannel`.
/// Requests carry `rid`; the answer carries the same `rid` and `re=1`. Messages without `rid` are events or
/// fire-and-forget commands (mouse, keys, notices) and are handed to `onPost` in order, on the read thread.
final class LocalLink {
    final class Pending {
        let done = DispatchSemaphore(value: 0)
        var reply: Msg?
    }

    let channel: LocalChannel
    private let lock = NSLock()
    private var pending: [Int64: Pending] = [:]
    private var nextId: Int64 = 0
    private var closedFlag = false

    /// A request from the other side (has `rid`). Runs on a background queue; answer with `answer(_:with:)`.
    var onRequest: ((Msg) -> Void)?
    /// An event or command without an answer. Runs on the read thread, in order.
    var onPost: ((Msg) -> Void)?
    var onClosed: (() -> Void)?

    init(_ channel: LocalChannel) { self.channel = channel }

    var isClosed: Bool { lock.lock(); defer { lock.unlock() }; return closedFlag }

    func start() {
        let t = Thread { [weak self] in self?.readLoop() }
        t.name = "OfficeSight local link"
        t.start()
    }

    private func readLoop() {
        while true {
            guard let m = try? channel.receive() else { break }
            if m.get("re") == "1" {
                let rid = m.int64("rid", -1)
                lock.lock()
                let p = pending.removeValue(forKey: rid)
                lock.unlock()
                if let p = p { p.reply = m; p.done.signal() }
            } else if m.get("rid") != nil {
                let handler = onRequest
                DispatchQueue.global(qos: .userInitiated).async { handler?(m) }
            } else {
                onPost?(m)
            }
        }
        close()
    }

    /// Sends a request and waits for the answer. Throws RemoteError when the other side answered with `err`.
    func request(_ m: Msg, timeout: TimeInterval) throws -> Msg {
        lock.lock()
        if closedFlag { lock.unlock(); throw ProtocolError("Not connected") }
        nextId += 1
        let id = nextId
        let p = Pending()
        pending[id] = p
        lock.unlock()
        m.set("rid", id)
        do { try channel.send(m) } catch {
            lock.lock(); pending.removeValue(forKey: id); lock.unlock()
            close()
            throw ProtocolError("Not connected")
        }
        if p.done.wait(timeout: .now() + timeout) == .timedOut {
            lock.lock(); pending.removeValue(forKey: id); lock.unlock()
            throw ProtocolError("No answer in time")
        }
        guard let r = p.reply else { throw ProtocolError("Not connected") }
        if let err = r.get("err") { throw RemoteError(err) }
        return r
    }

    func answer(_ request: Msg, with reply: Msg) {
        reply.set("rid", request.get("rid") ?? "0")
        reply.set("re", "1")
        do { try channel.send(reply) } catch { close() }
    }

    func answer(_ request: Msg, error: Error) {
        answer(request, with: Msg(request.op).set("err", errorText(error)))
    }

    func post(_ m: Msg) {
        if isClosed { return }
        do { try channel.send(m) } catch { close() }
    }

    func close() {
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

/// Text for an error that the admin or the employee will read.
func errorText(_ error: Error) -> String {
    if let e = error as? RemoteError { return e.message }
    if let e = error as? ProtocolError { return e.message }
    if let e = error as? AuthError { return e.message }
    let ns = error as NSError
    if ns.domain == NSCocoaErrorDomain {
        switch ns.code {
        case NSFileNoSuchFileError, NSFileReadNoSuchFileError: return "That file or folder doesn't exist."
        case NSFileReadNoPermissionError, NSFileWriteNoPermissionError: return "macOS doesn't allow OfficeSight to open that file or folder."
        case NSFileWriteOutOfSpaceError: return "The disk is full."
        default: break
        }
    }
    return error.localizedDescription
}

/// Today's date as yyyy-MM-dd, time as HH:mm, in the Mac's own time zone.
enum Clock {
    static func format(_ pattern: String, _ date: Date = Date()) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = pattern
        return f.string(from: date)
    }
    static func day(_ d: Date = Date()) -> String { format("yyyy-MM-dd", d) }
    static func minute(_ d: Date = Date()) -> String { format("HH:mm", d) }
}
