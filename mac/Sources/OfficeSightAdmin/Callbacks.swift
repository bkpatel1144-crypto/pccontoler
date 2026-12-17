import Foundation
import OfficeSightCore

/// Listens for computers on other Wi-Fi networks. They connect out to this Mac (see `Callback` in OfficeSightCore),
/// the admin side of the handshake runs on that connection, and the computer gets a card like any other.
/// Same port and format as the Windows admin app.
final class CallbackServer {
    static var port = Const.callbackPort
    static var bindAddress: String?

    weak var model: AppModel?
    private let lock = NSLock()
    private var listening = false
    private var problem = ""
    private var wrongPasswordLogged = Set<String>()
    private var acceptNewUntil = Date.distantPast

    /// Lets computers this app hasn't seen before connect for a while. Outside that window only known computers get a
    /// handshake, so a stranger can't collect password-checkable replies from this Mac.
    func acceptNewComputers(for seconds: TimeInterval) {
        lock.lock(); acceptNewUntil = Date().addingTimeInterval(seconds); lock.unlock()
    }

    var acceptingNew: Bool { lock.lock(); defer { lock.unlock() }; return Date() < acceptNewUntil }

    init(model: AppModel) { self.model = model }

    var isListening: Bool { lock.lock(); defer { lock.unlock() }; return listening }
    var problemText: String { lock.lock(); defer { lock.unlock() }; return problem }

    func start() {
        let t = Thread { [weak self] in self?.listenLoop() }
        t.name = "OfficeSight callbacks"
        t.start()
    }

    private func listenLoop() {
        while true {
            let l: StreamListener
            do { l = try StreamListener(port: CallbackServer.port, bindAddress: CallbackServer.bindAddress) } catch {
                lock.lock(); listening = false; problem = error.localizedDescription; lock.unlock()
                sleep(10)
                continue
            }
            lock.lock(); listening = true; problem = ""; lock.unlock()
            let slots = DispatchSemaphore(value: 128)
            while true {
                guard let s = try? l.accept() else { usleep(200_000); continue }
                if slots.wait(timeout: .now()) == .timedOut { s.close(); continue }
                let t = Thread { [weak self] in
                    self?.serve(s)
                    slots.signal()
                }
                t.name = "OfficeSight callback"
                t.start()
            }
        }
    }

    private func serve(_ s: StreamSocket) {
        s.setTimeouts(receive: 10, send: 10)
        guard let arrival = Callback.readPreamble(s), arrival.token == "-" else { s.close(); return }
        let openToNew = acceptingNew
        // Only answer a computer we know, or anyone while "accept new computers" is open.
        let found: Data? = DispatchQueue.main.sync {
            guard let m = self.model, m.hasKey else { return nil }
            guard openToNew || m.computers.contains(where: { $0.known.aid == arrival.aid }) else { return nil }
            return m.key
        }
        guard let key = found else { s.close(); return }
        let ip = s.remoteAddress
        let client: AgentClient
        do { client = try AgentClient.fromCallback(s, key: key) } catch {
            if error is AuthError {
                lock.lock()
                let first = wrongPasswordLogged.insert(arrival.aid).inserted
                lock.unlock()
                if first { DispatchQueue.main.async { self.model?.log("A computer at \(ip) on another network uses a different office password") } }
            }
            s.close()
            return
        }
        // The id in the first line must be the one the computer proves in its hello.
        guard client.agentId == arrival.aid else { client.close(); return }
        DispatchQueue.main.async {
            guard let m = self.model else { client.close(); return }
            m.acceptCallback(client)
        }
    }
}

extension AppModel {
    /// A computer on another network connected to this Mac.
    func acceptCallback(_ client: AgentClient) {
        let aid = client.agentId
        // Already connected directly (same Wi-Fi): tell it to stop calling for a while.
        if computers.contains(where: { !$0.known.isCallback && $0.state == .online && $0.known.aid == aid }) {
            client.post(Msg("bye").set("retry", 120))
            DispatchQueue.global().asyncAfter(deadline: .now() + 1) { client.close() }
            return
        }
        let host = KnownPc.callbackPrefix + aid
        var c = computer(host: host, port: 0)
        if c == nil {
            // A computer that was on this Mac's Wi-Fi before keeps its card, name, group and history.
            if let old = computers.first(where: { !$0.known.isCallback && $0.known.aid == aid && $0.state != .online }) {
                old.known.host = host
                old.known.port = 0
                c = old
            } else {
                var pc = KnownPc(host: host, port: 0)
                pc.machine = client.machine
                pc.platform = client.platform
                pc.aid = aid
                c = addComputer(pc, connect: true)
            }
            saveComputers()
        }
        c?.offer(client)
    }

    /// This Mac's addresses that computers on other networks can connect to.
    var hubList: String {
        guard callbacks?.isListening == true else { return "" }
        if let b = CallbackServer.bindAddress, b != "0.0.0.0" { return "\(b):\(CallbackServer.port)" }
        return NetInfo.ownAddresses().prefix(4).map { "\($0):\(CallbackServer.port)" }.joined(separator: ",")
    }

    /// Wakes a computer that is off: directly, and through up to two computers that are on its network.
    @discardableResult
    func sendWake(_ c: Computer) -> Int {
        guard WakeOnLan.isValid(c.known.mac) else { return -1 }
        let lastIp = c.known.isCallback ? (c.known.ip.isEmpty ? nil : c.known.ip) : c.known.host
        try? WakeOnLan.send(mac: c.known.mac, lastIp: lastIp)
        guard !c.known.net.isEmpty else { return 0 }
        let helpers = computers.filter { $0 !== c && $0.state == .online && $0.known.net == c.known.net }.prefix(2)
        for h in helpers {
            let m = Msg("wol").set("mac", c.known.mac)
            if !c.known.ip.isEmpty { m.set("ip", c.known.ip) }
            h.send(m) { _ in }
        }
        return helpers.count
    }

    // MARK: networks

    /// Networks the computers are on, most computers first.
    var networks: [String] {
        var count: [String: Int] = [:]
        for c in computers where !c.known.net.isEmpty { count[c.known.net, default: 0] += 1 }
        return count.keys.sorted { count[$0]! != count[$1]! ? count[$0]! > count[$1]! : $0 < $1 }
    }

    /// Shown when there's more than one network, or a computer connects from another one.
    var showNetworks: Bool { networks.count > 1 || computers.contains { $0.known.isCallback } }

    /// The name the admin gave a network, else its most common Wi-Fi name, else its address range.
    func networkName(_ net: String) -> String {
        if let n = networkNames[net], !n.isEmpty { return n }
        var wifi: [String: Int] = [:]
        for c in computers where c.known.net == net && !c.known.wifi.isEmpty { wifi[c.known.wifi, default: 0] += 1 }
        if let best = wifi.max(by: { $0.value < $1.value })?.key { return best + " Wi-Fi" }
        return "Network " + NetInfo.range(net)
    }

    func renameNetwork(_ net: String, to name: String) {
        let n = String(name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(40))
        networkNames[net] = n.isEmpty ? nil : n
        let lines = networkNames.sorted { $0.key < $1.key }.map { "\($0.key)\t\($0.value)" }
        try? (lines.joined(separator: "\n") + "\n").write(to: AdminFiles.networks, atomically: true, encoding: .utf8)
        objectWillChange.send()
    }

    func loadNetworkNames() {
        guard let text = try? String(contentsOf: AdminFiles.networks, encoding: .utf8) else { return }
        for line in text.components(separatedBy: .newlines) {
            let p = line.components(separatedBy: "\t")
            if p.count == 2, !p[0].isEmpty, !p[1].isEmpty { networkNames[p[0]] = String(p[1].prefix(40)) }
        }
    }
}
