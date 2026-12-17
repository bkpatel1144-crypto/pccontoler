import AppKit
import Foundation
import OfficeSightCore

/// One office computer: its remembered details, its connection and what its card shows.
/// The connection loop runs on its own thread; everything @Published is changed on the main thread.
final class Computer: ObservableObject, Identifiable {
    enum State { case connecting, online, offline, wrongPassword }

    let id = UUID()
    weak var model: AppModel?

    @Published var known: KnownPc
    @Published var state: State = .connecting
    @Published var thumbnail: NSImage?
    @Published var user = ""
    @Published var app = ""
    @Published var title = ""
    @Published var idle = 0
    @Published var signedIn = true
    @Published var screenRecordingOff = false
    @Published var locked = false
    @Published var os = ""

    /// Set by the card while it's on screen; thumbnails are only fetched then.
    var cardVisible = false

    private let lock = NSLock()
    private var client: AgentClient?
    private var stopped = false
    private var running = false
    private let kick = DispatchSemaphore(value: 0)
    private var offered: AgentClient?
    private var lastCollect = Date.distantPast

    init(known: KnownPc, model: AppModel) {
        self.known = known
        self.model = model
    }

    var isMac: Bool { known.isMac }
    var isAndroid: Bool { known.isAndroid }
    var displayName: String { known.machine.isEmpty ? known.host : known.machine }
    /// Its own address. A computer on another network shows its address there, or "another network".
    var address: String {
        if known.isCallback { return known.ip.isEmpty ? "another network" : known.ip }
        return known.port == Const.tcpPort ? known.host : "\(known.host):\(known.port)"
    }
    var isCallback: Bool { known.isCallback }

    var statusText: String {
        switch state {
        case .connecting: return "Connecting"
        case .offline: return "Off"
        case .wrongPassword: return "Wrong password"
        case .online:
            if !signedIn { return "Signed out" }
            if idle >= 300 { return "Away \(Computer.short(idle))" }
            return "Working"
        }
    }

    static func short(_ seconds: Int) -> String {
        let m = seconds / 60
        return m >= 60 ? "\(m / 60)h \(m % 60)m" : "\(max(1, m))m"
    }

    /// Green / amber / grey / red.
    var dotColor: NSColor {
        switch state {
        case .online: return !signedIn || idle >= 300 ? .systemOrange : .systemGreen
        case .wrongPassword: return .systemRed
        default: return .tertiaryLabelColor
        }
    }

    var subtitle: String {
        switch state {
        case .offline:
            if let d = known.lastSeen { return "Last seen " + Computer.relative(d) + (known.isCallback ? " · connects to this Mac when it's on" : "") }
            return known.isCallback ? "Connects to this Mac when it's on" : "Switched off or not on the network"
        case .wrongPassword: return "Set up with a different office password"
        case .connecting: return address
        case .online:
            if !signedIn { return isMac ? "At the Mac login window" : "Nobody is signed in" }
            let doing = [app, title].filter { !$0.isEmpty }.joined(separator: " – ")
            return doing.isEmpty ? user : doing
        }
    }

    static func relative(_ d: Date) -> String {
        let f = RelativeDateTimeFormatter()
        f.unitsStyle = .full
        return f.localizedString(for: d, relativeTo: Date())
    }

    // MARK: connection loop

    func start() {
        lock.lock()
        if running { lock.unlock(); return }
        running = true
        stopped = false
        lock.unlock()
        let t = Thread { [weak self] in self?.loop() }
        t.name = "OfficeSight \(known.host)"
        t.start()
    }

    func stop() {
        lock.lock()
        stopped = true
        let c = client
        client = nil
        lock.unlock()
        c?.close()
        kick.signal()
    }

    /// Drops the connection so the loop connects again (new password, new address).
    func reconnect() {
        lock.lock(); let c = client; client = nil; lock.unlock()
        c?.close()
        kick.signal()
    }

    /// A computer on another network connected to this Mac: use that connection.
    func offer(_ c: AgentClient) {
        lock.lock()
        if stopped { lock.unlock(); c.close(); return }
        let old = offered
        offered = c
        let current = client
        if current != nil { client = nil }
        lock.unlock()
        old?.close()
        current?.close()
        kick.signal()
    }

    /// Wakes the loop early (the card became visible, the window came to the front).
    func poke() { kick.signal() }

    func move(to host: String, port: UInt16) {
        known.host = host
        known.port = port
        reconnect()
    }

    private var isStopped: Bool { lock.lock(); defer { lock.unlock() }; return stopped }

    var currentClient: AgentClient? {
        lock.lock(); defer { lock.unlock() }
        if let c = client, !c.isClosed { return c }
        return nil
    }

    private func loop() {
        var wait: TimeInterval = 2
        while !isStopped {
            if currentClient == nil {
                wait = connect() ? 0 : wait
                if currentClient == nil {
                    _ = kick.wait(timeout: .now() + wait)
                    wait = min(wait * 2, 20)
                    continue
                }
                wait = 2
            }
            guard let c = currentClient else { continue }
            let (visible, active) = DispatchQueue.main.sync { (self.cardVisible, self.model?.appActive ?? true) }
            let wantPicture = visible && active
            do {
                let m = try c.request(Msg(wantPicture ? "frame" : "status").set("w", 480).set("q", 55), timeout: 15)
                let img = m.body.isEmpty ? nil : NSImage(data: m.body)
                DispatchQueue.main.async { self.apply(m, image: img, wanted: wantPicture) }
                if m.int("inbox") > 0, let r = try? c.request(Msg("inbox"), timeout: 10) {
                    let lines = String(decoding: r.body, as: UTF8.self).components(separatedBy: "\n").filter { !$0.isEmpty }
                    DispatchQueue.main.async {
                        for l in lines {
                            let p = l.components(separatedBy: "\t")
                            self.model?.employeeMessage(from: self, time: p.first ?? "", text: p.dropFirst().joined(separator: " "))
                        }
                    }
                }
                if m.int("alerts") > 0, let r = try? c.request(Msg("alerts"), timeout: 10) {
                    let lines = String(decoding: r.body, as: UTF8.self).components(separatedBy: "\n").filter { !$0.isEmpty }
                    DispatchQueue.main.async { self.model?.addAlerts(from: self, lines: lines) }
                }
            } catch {
                if c.isClosed { markOffline() }
            }
            if Date().timeIntervalSince(lastCollect) >= 30 {
                lastCollect = Date()
                collectOutbox(c)
            }
            _ = kick.wait(timeout: .now() + (wantPicture ? 2 : 5))
        }
        lock.lock(); running = false; lock.unlock()
    }

    private func connect() -> Bool {
        let (host, port) = DispatchQueue.main.sync { (self.known.host, self.known.port) }
        guard let key = DispatchQueue.main.sync(execute: { self.model?.key }) else { return false }
        do {
            let c: AgentClient
            if host.hasPrefix(KnownPc.callbackPrefix) {
                // It connects to us; wait for it.
                lock.lock(); let o = offered; offered = nil; lock.unlock()
                guard let got = o, !got.isClosed else { throw ProtocolError("Not connected") }
                c = got
            } else {
                c = try AgentClient.connect(host: host, port: port, key: key)
            }
            c.onClosed = { [weak self, weak c] in
                guard let self = self else { return }
                self.lock.lock(); let isCurrent = c == nil || self.client === c || self.client == nil; self.lock.unlock()
                if isCurrent { self.markOffline() }
            }
            lock.lock()
            if stopped { lock.unlock(); c.close(); return false }
            client = c
            lock.unlock()
            let hello = c.hello
            DispatchQueue.main.async { self.connected(hello) }
            return true
        } catch is AuthError {
            DispatchQueue.main.async { self.state = .wrongPassword }
            _ = kick.wait(timeout: .now() + 30)
            return false
        } catch {
            DispatchQueue.main.async { if self.state != .offline { self.state = .offline; self.thumbnail = nil } }
            return false
        }
    }

    private func connected(_ hello: Msg) {
        state = .online
        user = hello.get("user") ?? ""
        os = hello.get("os") ?? ""
        known.machine = hello.get("machine") ?? known.machine
        known.platform = KnownPc.normPlatform(hello.get("platform"))
        if let mac = hello.get("mac"), WakeOnLan.isValid(mac) { known.mac = mac }
        if let aid = hello.get("aid"), Callback.isValidId(aid) { known.aid = aid }
        noteNetwork(hello)
        known.lastSeen = Date()
        model?.sortComputers()
        model?.saveComputers()
        model?.log("Connected to \(displayName) (\(address))")
        // Tell it where this Mac is, so it can still connect from another Wi-Fi later.
        if let hubs = model?.hubList, !hubs.isEmpty { send(Msg("hubs").set("list", hubs)) { _ in } }
        // Bring rules up to date on computers that were off when they were saved.
        if let p = model?.policy, p.version != 0, hello.int64("pv") != p.version {
            send(p.toMsg("setpolicy")) { _ in }
        }
    }

    /// Its network, address and Wi-Fi name from a hello or status reply (computers move between Wi-Fi networks).
    private func noteNetwork(_ m: Msg) {
        var k = known
        if let ip = m.get("ip"), !ip.isEmpty { k.ip = ip }
        if let net = m.get("net"), !net.isEmpty { k.net = net }
        if let wifi = m.get("wifi") { k.wifi = wifi }
        guard k != known else { return }
        let netChanged = k.net != known.net || k.wifi != known.wifi
        known = k
        if netChanged { model?.saveComputers(); model?.objectWillChange.send() }
    }

    private func markOffline() {
        DispatchQueue.main.async {
            guard self.state == .online || self.state == .connecting else { return }
            self.state = .offline
            self.thumbnail = nil
            self.known.lastSeen = Date()
            self.model?.saveComputers()
        }
    }

    private func apply(_ m: Msg, image: NSImage?, wanted: Bool) {
        if state != .online { state = .online }
        signedIn = m.bool("signedIn")
        user = m.get("user") ?? user
        app = m.get("app") ?? ""
        title = m.get("title") ?? ""
        idle = m.int("idle")
        noteNetwork(m)
        screenRecordingOff = m.get("note") == "screen-recording-off"
        if let img = image { thumbnail = img } else if wanted && !signedIn { thumbnail = nil }
        known.lastSeen = Date()
    }

    // MARK: requests

    /// Sends a request on a background thread and calls back on the main thread.
    func send(_ m: Msg, timeout: TimeInterval = 20, done: @escaping (Result<Msg, Error>) -> Void) {
        DispatchQueue.global(qos: .userInitiated).async {
            let result: Result<Msg, Error>
            if let c = self.currentClient {
                do { result = .success(try c.request(m, timeout: timeout)) } catch { result = .failure(error) }
            } else {
                result = .failure(RemoteError("\(self.displayName) is not connected."))
            }
            DispatchQueue.main.async { done(result) }
        }
    }

    func wake() -> Bool {
        guard let m = model, m.sendWake(self) >= 0 else { return false }
        model?.log("Sent wake-up to \(displayName)")
        return true
    }
}

extension Computer {
    /// Brings in files the employee put in "Send to Admin" on their Desktop (runs on the connection thread).
    fileprivate func collectOutbox(_ c: AgentClient) {
        guard let paths = try? c.request(Msg("paths"), timeout: 15), paths.bool("signedIn"),
              let outbox = paths.get("outbox"), !outbox.isEmpty,
              let entries = try? c.list(outbox, asUser: true) else { return }
        let files = entries.filter { !$0.isDir && !$0.name.hasPrefix(".") && !$0.name.hasSuffix(".ocpart") }
        guard !files.isEmpty else { return }
        let name = DispatchQueue.main.sync { self.displayName }
        let folder = Computer.receivedFolder(name)
        var got: [String] = []
        for e in files {
            guard let child = Computer.safeChild(folder, e.name) else { continue }   // never trust the name as a path
            let target = Computer.uniqueURL(child)
            do {
                try c.download(RemotePath.join(outbox, e.name), to: target, asUser: true)
                _ = try? c.request(Msg("outdone").set("name", e.name), timeout: 15)
                got.append(target.lastPathComponent)
            } catch { continue }
        }
        guard !got.isEmpty else { return }
        DispatchQueue.main.async {
            let text = got.count == 1 ? "\(got[0]) is in Documents › OfficeSight › Received › \(name)." : "\(got.count) files are in Documents › OfficeSight › Received › \(name)."
            self.model?.show(Banner(title: "Files from \(name)", text: text, computerId: self.id, urgent: false))
            self.model?.log("Received \(got.joined(separator: ", ")) from \(name)")
        }
    }

    static func receivedFolder(_ computerName: String) -> URL {
        var safe = safeFileName(computerName)
        if safe.hasPrefix(".") { safe = "_" + safe }
        let u = AdminFiles.received.appendingPathComponent(safe, isDirectory: true)
        try? FileManager.default.createDirectory(at: u, withIntermediateDirectories: true)
        return u
    }

    /// A plain file name from a name another computer sent: the last part only, no folders, no control characters.
    static func safeFileName(_ remoteName: String) -> String {
        var s = remoteName
        if let cut = s.lastIndex(where: { $0 == "/" || $0 == "\\" }) { s = String(s[s.index(after: cut)...]) }
        let chars: [Character] = s.unicodeScalars.map { ($0.value < 32 || $0.value == 0x3A) ? Character("_") : Character($0) }
        s = String(chars)
        s = s.trimmingCharacters(in: .whitespaces)
        if s.isEmpty || s == "." || s == ".." { s = "file" }
        while s.utf8.count > 200 { s.removeLast() }
        return s
    }

    /// The URL for a received file inside `folder`, or nil if the name would land anywhere else.
    static func safeChild(_ folder: URL, _ remoteName: String) -> URL? {
        let root = folder.standardizedFileURL.path
        let u = folder.appendingPathComponent(safeFileName(remoteName), isDirectory: false).standardizedFileURL
        guard u.deletingLastPathComponent().path == root else { return nil }
        return u
    }

    static func uniqueURL(_ u: URL) -> URL {
        let fm = FileManager.default
        if !fm.fileExists(atPath: u.path) { return u }
        let base = u.deletingPathExtension().lastPathComponent, ext = u.pathExtension
        var i = 2
        while true {
            let n = ext.isEmpty ? "\(base) (\(i))" : "\(base) (\(i)).\(ext)"
            let c = u.deletingLastPathComponent().appendingPathComponent(n)
            if !fm.fileExists(atPath: c.path) { return c }
            i += 1
        }
    }
}
