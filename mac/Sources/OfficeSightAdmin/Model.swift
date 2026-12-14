import AppKit
import Foundation
import OfficeSightCore
import ServiceManagement
import UserNotifications

/// Where the admin app keeps its files (same names as the Windows admin where it makes sense).
enum AdminFiles {
    static let dir: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let d = base.appendingPathComponent("OfficeSight Admin", isDirectory: true)
        try? FileManager.default.createDirectory(at: d, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        return d
    }()
    static var key: URL { dir.appendingPathComponent("key") }
    static var computers: URL { dir.appendingPathComponent("computers.txt") }
    static var hosts: URL { dir.appendingPathComponent("hosts.txt") }
    static var networks: URL { dir.appendingPathComponent("networks.txt") }
    static var policy: URL { dir.appendingPathComponent("policy.txt") }
    static var activity: URL { dir.appendingPathComponent("activity.log") }
    static var received: URL {
        let docs = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
        return docs.appendingPathComponent("OfficeSight", isDirectory: true).appendingPathComponent("Received", isDirectory: true)
    }
}

enum SidebarItem: Hashable {
    case all, windows, macs, phones, ungrouped, other
    case group(String)
    case network(String)
    case computer(UUID)
    case device(String)
}

struct AlertItem: Identifiable {
    let id = UUID()
    let time: Date
    let computer: String
    let kind: String
    let text: String
}

struct Banner: Identifiable, Equatable {
    let id = UUID()
    let title: String
    let text: String
    let computerId: UUID?
    let urgent: Bool
}

/// Everything the admin window shows. Lives on the main thread; computers talk to the network on their own threads.
final class AppModel: ObservableObject {
    static let shared = AppModel()

    @Published var hasKey = false
    @Published var computers: [Computer] = []
    @Published var devices: [NetDevice] = []
    @Published var scanning = false
    @Published var scanProgress: Double = 0
    @Published var lastScan: Date?
    @Published var selection: SidebarItem? = .all
    @Published var alerts: [AlertItem] = []
    @Published var unseenAlerts = 0
    @Published var banner: Banner?
    @Published var policy = Policy()
    @Published var appActive = true
    @Published var startAtLogin = false
    @Published var networkNames: [String: String] = [:]
    var callbacks: CallbackServer?

    private(set) var key = Data()
    private var discovery: DiscoveryClient?
    private var manualHosts: [String] = []
    private var bannerTimer: Timer?

    init() {
        if let k = try? Data(contentsOf: AdminFiles.key), k.count == 32 { key = k; hasKey = true }
        policy = Policy.load(from: AdminFiles.policy)
        if #available(macOS 13.0, *) { startAtLogin = SMAppService.mainApp.status == .enabled }
    }

    // MARK: start

    func createPassword(_ password: String) throws {
        let k = Crypto.deriveKey(password)
        try saveKey(k)
        key = k
        hasKey = true
        log("Office password created")
        start()
    }

    func changePassword(current: String, new: String) throws {
        guard Crypto.equal(Crypto.deriveKey(current), key) else { throw RemoteError("That isn't the current office password.") }
        let k = Crypto.deriveKey(new)
        try saveKey(k)
        key = k
        log("Office password changed")
        for c in computers { c.reconnect() }
    }

    private func saveKey(_ k: Data) throws {
        try k.write(to: AdminFiles.key, options: .atomic)
        chmod(AdminFiles.key.path, 0o600)
    }

    private var started = false

    func start() {
        guard hasKey, !started else { return }
        started = true
        UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }
        loadNetworkNames()
        let cb = CallbackServer(model: self)
        callbacks = cb
        cb.start()
        if let text = try? String(contentsOf: AdminFiles.computers, encoding: .utf8) {
            for line in text.components(separatedBy: .newlines) {
                if let pc = KnownPc.fromLine(line) { addComputer(pc, connect: true) }
            }
        }
        if let text = try? String(contentsOf: AdminFiles.hosts, encoding: .utf8) {
            manualHosts = text.components(separatedBy: .newlines).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
            for h in manualHosts where computer(host: h, port: Const.tcpPort) == nil {
                addComputer(KnownPc(host: h), connect: true)
            }
        }
        do {
            let d = try DiscoveryClient()
            for h in manualHosts { d.addTarget(h) }
            d.onFound = { [weak self] reply in DispatchQueue.main.async { self?.found(reply) } }
            discovery = d
        } catch {
            show(Banner(title: "Can't look for computers", text: "UDP port \(Const.udpPort) is busy. Add computers by address.", computerId: nil, urgent: false))
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 8) { [weak self] in self?.scan() }
        Timer.scheduledTimer(withTimeInterval: 15 * 60, repeats: true) { [weak self] _ in self?.scan() }
        log("OfficeSight Admin started")
    }

    // MARK: computers

    func computer(host: String, port: UInt16) -> Computer? {
        computers.first { $0.known.host == host && $0.known.port == port }
    }

    func computer(id: UUID) -> Computer? { computers.first { $0.id == id } }

    @discardableResult
    func addComputer(_ pc: KnownPc, connect: Bool) -> Computer {
        if let c = computer(host: pc.host, port: pc.port) { return c }
        let c = Computer(known: pc, model: self)
        computers.append(c)
        sortComputers()
        if connect { c.start() }
        return c
    }

    private func found(_ r: DiscoveryReply) {
        if computer(host: r.ip, port: r.port) != nil { return }
        // Same computer at a new address: move it instead of adding a second card.
        // A computer that connected from another Wi-Fi and is now reachable directly moves too.
        if let moved = computers.first(where: { !r.machine.isEmpty && $0.known.machine.caseInsensitiveCompare(r.machine) == .orderedSame && ($0.state != .online || $0.known.isCallback) }) {
            moved.move(to: r.ip, port: r.port)
            saveComputers()
            return
        }
        var pc = KnownPc(host: r.ip, port: r.port)
        pc.machine = r.machine
        pc.platform = KnownPc.normPlatform(r.platform)
        addComputer(pc, connect: true)
        saveComputers()
    }

    func addByAddress(_ text: String) {
        var host = text.trimmingCharacters(in: .whitespacesAndNewlines)
        var port = Const.tcpPort
        if let i = host.lastIndex(of: ":"), !host.contains("::"), let p = UInt16(host[host.index(after: i)...]) {
            port = p
            host = String(host[..<i])
        }
        guard !host.isEmpty, host.range(of: "^[A-Za-z0-9.\\-]+$", options: .regularExpression) != nil else {
            show(Banner(title: "That isn't an address", text: "Type an address like 192.168.1.25.", computerId: nil, urgent: false))
            return
        }
        if !manualHosts.contains(host) {
            manualHosts.append(host)
            try? (manualHosts.joined(separator: "\n") + "\n").write(to: AdminFiles.hosts, atomically: true, encoding: .utf8)
        }
        discovery?.addTarget(host)
        let c = addComputer(KnownPc(host: host, port: port), connect: true)
        selection = .computer(c.id)
        saveComputers()
        log("Added \(host) by address")
    }

    func remove(_ c: Computer) {
        c.stop()
        computers.removeAll { $0 === c }
        manualHosts.removeAll { $0 == c.known.host }
        try? (manualHosts.joined(separator: "\n") + "\n").write(to: AdminFiles.hosts, atomically: true, encoding: .utf8)
        saveComputers()
        if selection == .computer(c.id) { selection = .all }
        log("Removed \(c.displayName) from the list")
    }

    func sortComputers() {
        computers.sort { $0.displayName.localizedStandardCompare($1.displayName) == .orderedAscending }
    }

    func saveComputers() {
        let lines = computers.map { $0.known.toLine() }
        try? (lines.joined(separator: "\n") + "\n").write(to: AdminFiles.computers, atomically: true, encoding: .utf8)
    }

    var groups: [String] {
        Array(Set(computers.map { $0.known.group }.filter { !$0.isEmpty })).sorted { $0.localizedStandardCompare($1) == .orderedAscending }
    }

    func setGroup(_ c: Computer, _ group: String) {
        c.known.group = group.trimmingCharacters(in: .whitespacesAndNewlines)
        saveComputers()
        objectWillChange.send()
    }

    /// The computers the grid shows for the sidebar selection.
    var shown: [Computer] {
        switch selection ?? .all {
        case .all, .other, .device: return computers
        case .windows: return computers.filter { !$0.isMac && !$0.isAndroid }
        case .macs: return computers.filter { $0.isMac }
        case .phones: return computers.filter { $0.isAndroid }
        case .ungrouped: return computers.filter { $0.known.group.isEmpty }
        case .group(let g): return computers.filter { $0.known.group == g }
        case .network(let n): return computers.filter { $0.known.net == n }
        case .computer(let id): return computers.filter { $0.id == id }
        }
    }

    var onlineCount: Int { computers.filter { $0.state == .online }.count }

    /// Devices from the network scan that don't run OfficeSight (or run it with another office password).
    var otherDevices: [NetDevice] {
        let known = Set(computers.map { $0.known.host })
        return devices.filter { !$0.isSelf && !known.contains($0.ip) }
    }

    // MARK: everyone

    func everyone(_ op: String, _ build: @escaping (Computer) -> Msg?, done: String) {
        let online = computers.filter { $0.state == .online }
        guard !online.isEmpty else {
            show(Banner(title: "No computers are on", text: "Nothing was sent.", computerId: nil, urgent: false))
            return
        }
        let group = DispatchGroup()
        let failed = Box(0)
        let lock = NSLock()
        for c in online {
            guard let m = build(c) else { continue }
            group.enter()
            c.send(m) { result in
                if case .failure = result { lock.lock(); failed.value += 1; lock.unlock() }
                group.leave()
            }
        }
        group.notify(queue: .main) {
            let n = online.count - failed.value
            self.show(Banner(title: done, text: "\(n) of \(online.count) computers" + (failed.value > 0 ? ". \(failed.value) didn't answer." : "."), computerId: nil, urgent: false))
        }
        log("Everyone: \(op)")
    }

    func saveRules(_ p: Policy) {
        var p = p
        p.version = Ticks.utcNow()
        policy = p
        try? p.save(to: AdminFiles.policy)
        everyone("rules", { _ in p.toMsg("setpolicy") }, done: "Rules sent")
        log("Rules saved: \(p.blockedApps.count) apps, \(p.blockedSites.count) websites, USB \(p.blockUsb ? "blocked" : "allowed")" + (p.hoursOn ? ", \(p.hoursText)" : ""))
    }

    func wakeAll() {
        var n = 0
        for c in computers where c.state != .online && WakeOnLan.isValid(c.known.mac) {
            if sendWake(c) >= 0 { n += 1 }
        }
        show(Banner(title: n > 0 ? "Wake-up sent" : "Nothing to wake up",
                    text: n > 0 ? "Sent to \(n) computers. They take a minute to start." : "Computers that are off and were seen with OfficeSight 1.3 can be woken up.",
                    computerId: nil, urgent: false))
        log("Wake up all: \(n) computers")
    }

    // MARK: scan

    func scan() {
        guard !scanning else { return }
        scanning = true
        scanProgress = 0
        DispatchQueue.global(qos: .utility).async {
            let found = NetworkScanner.scan(progress: { done, total in
                DispatchQueue.main.async { self.scanProgress = total > 0 ? Double(done) / Double(total) : 0 }
            })
            DispatchQueue.main.async {
                self.devices = found
                self.scanning = false
                self.lastScan = Date()
                for d in found where d.hasAgent && !d.isSelf && self.computers.allSatisfy({ $0.known.host != d.ip }) {
                    var pc = KnownPc(host: d.ip)
                    pc.machine = d.name
                    self.addComputer(pc, connect: true)
                }
                self.saveComputers()
            }
        }
    }

    // MARK: messages and alerts

    func employeeMessage(from c: Computer, time: String, text: String) {
        let help = text.hasPrefix("[HELP]")
        let body = help ? String(text.dropFirst(6)).trimmingCharacters(in: .whitespaces) : text
        let title = help ? "\(c.displayName) asks for help" : "Message from \(c.displayName)"
        show(Banner(title: title, text: body.isEmpty ? "I need help" : body, computerId: c.id, urgent: help))
        notify(title, body)
        log("\(title) at \(time): \(body)")
    }

    func addAlerts(from c: Computer, lines: [String]) {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm"
        var newest: AlertItem?
        for line in lines {
            let p = line.components(separatedBy: "\t")
            guard p.count >= 3 else { continue }
            let a = AlertItem(time: f.date(from: p[0]) ?? Date(), computer: c.displayName, kind: p[1], text: p[2...].joined(separator: " "))
            alerts.insert(a, at: 0)
            newest = a
        }
        if alerts.count > 500 { alerts.removeLast(alerts.count - 500) }
        guard let a = newest else { return }
        unseenAlerts += lines.count
        show(Banner(title: "Alert from \(c.displayName)", text: a.text, computerId: c.id, urgent: a.kind == "tamper"))
        notify("Alert from \(c.displayName)", a.text)
        log("Alert from \(c.displayName): \(a.text)")
    }

    func show(_ b: Banner) {
        banner = b
        bannerTimer?.invalidate()
        bannerTimer = Timer.scheduledTimer(withTimeInterval: b.urgent ? 30 : 8, repeats: false) { [weak self] _ in
            if self?.banner?.id == b.id { self?.banner = nil }
        }
    }

    private func notify(_ title: String, _ body: String) {
        guard !NSApp.isActive else { return }
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }

    // MARK: settings

    func setStartAtLogin(_ on: Bool) {
        do {
            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {
            show(Banner(title: "Couldn't change Start at login", text: error.localizedDescription, computerId: nil, urgent: false))
        }
        startAtLogin = SMAppService.mainApp.status == .enabled
    }

    // MARK: activity log

    func log(_ text: String) {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm:ss"
        let line = f.string(from: Date()) + "  " + text.replacingOccurrences(of: "\n", with: " ") + "\n"
        let url = AdminFiles.activity
        if let h = try? FileHandle(forWritingTo: url) {
            h.seekToEndOfFile()
            h.write(Data(line.utf8))
            h.closeFile()
        } else {
            try? Data(line.utf8).write(to: url)
        }
    }

    func activityLines() -> [String] {
        guard let text = try? String(contentsOf: AdminFiles.activity, encoding: .utf8) else { return [] }
        return Array(text.components(separatedBy: .newlines).filter { !$0.isEmpty }.suffix(1000).reversed())
    }
}
