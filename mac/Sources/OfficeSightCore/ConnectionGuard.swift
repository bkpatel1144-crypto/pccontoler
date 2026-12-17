import Foundation

/// Limits how many connections one address may hold, and shuts out an address for a while after repeated wrong
/// passwords, so one machine can neither fill every connection slot nor keep guessing. Same rules as the Windows agent.
public final class ConnectionGuard {
    private final class Entry { var open = 0; var failures = 0; var firstFailure = Date.distantPast; var blockedUntil = Date.distantPast }

    private var map: [String: Entry] = [:]
    private let lock = NSLock()
    private let maxPerAddress: Int, maxFailures: Int
    private let window: TimeInterval, block: TimeInterval

    public init(maxPerAddress: Int = 16, maxFailures: Int = 5, windowMinutes: Double = 10, blockMinutes: Double = 15) {
        self.maxPerAddress = maxPerAddress
        self.maxFailures = maxFailures
        window = windowMinutes * 60
        block = blockMinutes * 60
    }

    private func entry(_ ip: String) -> Entry {
        if let e = map[ip] { return e }
        if map.count > 4096 {
            let now = Date()
            map = map.filter { $0.value.open > 0 || $0.value.blockedUntil > now || now.timeIntervalSince($0.value.firstFailure) <= window }
        }
        let e = Entry()
        map[ip] = e
        return e
    }

    /// False when this address is shut out or already holds its share of connections.
    public func tryEnter(_ ip: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        let e = entry(ip)
        if Date() < e.blockedUntil || e.open >= maxPerAddress { return false }
        e.open += 1
        return true
    }

    public func leave(_ ip: String) {
        lock.lock(); defer { lock.unlock() }
        if let e = map[ip], e.open > 0 { e.open -= 1 }
    }

    /// A wrong password from this address. Returns true when the address is now shut out.
    @discardableResult
    public func failed(_ ip: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        let e = entry(ip)
        let now = Date()
        if now.timeIntervalSince(e.firstFailure) > window { e.failures = 0; e.firstFailure = now }
        e.failures += 1
        if e.failures < maxFailures { return false }
        e.failures = 0
        e.blockedUntil = now.addingTimeInterval(block)
        return true
    }

    public func succeeded(_ ip: String) {
        lock.lock(); defer { lock.unlock() }
        map[ip]?.failures = 0
    }
}
