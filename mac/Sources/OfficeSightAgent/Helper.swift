import AppKit
import ApplicationServices
import OfficeSightCore

/// Runs in the signed-in person's session (LaunchAgent). Does everything that needs their screen or their files.
final class Helper: NSObject, NSApplicationDelegate {
    let test: Bool
    let socketPath: String
    let ui = HelperUI()

    private let lock = NSLock()
    private var link: LocalLink?
    private var policy = Policy()
    private var current = (app: "", title: "", idle: 0)
    private var samples: [(app: String, title: String, idle: Int)] = []
    private var sampleMinute = ""
    private var closedApps: [pid_t: Date] = [:]
    private var timers: [Timer] = []

    init(test: Bool) {
        self.test = test
        let args = CommandLine.arguments
        if let i = args.firstIndex(of: "--socket"), i + 1 < args.count { socketPath = args[i + 1] } else { socketPath = Paths.socketPath }
        super.init()
    }

    var userName: String { let n = NSFullUserName(); return n.isEmpty ? NSUserName() : n }

    func applicationDidFinishLaunching(_ notification: Notification) {
        signal(SIGPIPE, SIG_IGN)
        ui.onMessageToAdmin = { [weak self] text, help in
            self?.currentLink?.post(Msg("ev.inbox").set("text", (help ? "[HELP] " : "") + text))
        }
        ui.onScreensChanged = { [weak self] in
            guard let self = self else { return }
            let (w, h) = Capture.nativeSize()
            SCKForget.now()
            self.currentLink?.post(Msg("ev.user").set("user", self.userName).set("sw", w).set("sh", h))
        }
        ui.install()
        _ = try? ensureFolders()

        // Ask once for the two permissions macOS requires; the setup window explains them.
        if !test && !CGPreflightScreenCaptureAccess() { _ = CGRequestScreenCaptureAccess() }
        if !test && !AXIsProcessTrusted() {
            let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
            _ = AXIsProcessTrustedWithOptions(opts)
        }

        timers.append(Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in self?.sample() })
        timers.append(Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in self?.enforceApps() })
        for t in timers { RunLoop.main.add(t, forMode: .common) }
        let nc = NSWorkspace.shared.notificationCenter
        nc.addObserver(self, selector: #selector(appChanged), name: NSWorkspace.didActivateApplicationNotification, object: nil)
        nc.addObserver(self, selector: #selector(appChanged), name: NSWorkspace.didLaunchApplicationNotification, object: nil)
        sample()

        let t = Thread { [weak self] in self?.connectLoop() }
        t.name = "OfficeSight helper link"
        t.start()
    }

    @objc private func appChanged(_ n: Notification) { enforceApps() }

    private var currentLink: LocalLink? { lock.lock(); defer { lock.unlock() }; return link }

    // MARK: connection to the service

    private func connectLoop() {
        while true {
            if let s = try? StreamSocket.connectUnix(path: socketPath) {
                let ch = LocalChannel(s)
                let (w, h) = Capture.nativeSize()
                let hello = Msg("hello").set("user", userName).set("uid", Int(getuid())).set("sw", w).set("sh", h).set("v", Const.version)
                if (try? ch.send(hello)) != nil {
                    let l = LocalLink(ch)
                    let closed = DispatchSemaphore(value: 0)
                    l.onRequest = { [weak self, weak l] m in
                        guard let self = self, let l = l else { return }
                        self.handle(m, l)
                    }
                    l.onPost = { [weak self] m in self?.command(m) }
                    l.onClosed = { closed.signal() }
                    lock.lock(); link = l; lock.unlock()
                    l.start()
                    closed.wait()
                    lock.lock(); if link === l { link = nil }; lock.unlock()
                    DispatchQueue.main.async {
                        self.ui.setMode("none")
                        Input.releaseAll()
                    }
                } else {
                    s.close()
                }
            }
            sleep(3)
        }
    }

    /// Commands without an answer, in order: input, notices, rules.
    private func command(_ m: Msg) {
        switch m.op {
        case "mouse":
            Input.mouse(x: m.double("x"), y: m.double("y"), action: m.get("a") ?? "move", button: m.get("b") ?? "left")
        case "wheel":
            Input.wheel(m.int("d"))
        case "key":
            Input.key(vk: m.int("vk"), down: m.bool("down"))
        case "mode":
            let mode = m.get("m") ?? "none"
            DispatchQueue.main.async {
                self.ui.setMode(mode)
                if mode != "control" { Input.releaseAll() }
            }
        case "lock":
            let on = m.bool("on")
            DispatchQueue.main.async { self.ui.setLocked(on) }
        case "policy":
            let p = Policy.fromMsg(m)
            lock.lock(); policy = p; lock.unlock()
            DispatchQueue.main.async { self.enforceApps() }
        case "notify":
            let text = m.get("text") ?? ""
            DispatchQueue.main.async { self.ui.toast(text) }
        default:
            break
        }
    }

    /// Requests that need an answer. Runs on a background queue.
    private func handle(_ m: Msg, _ l: LocalLink) {
        do {
            l.answer(m, with: try answer(m))
        } catch {
            l.answer(m, error: error)
        }
    }

    private func answer(_ m: Msg) throws -> Msg {
        switch m.op {
        case "frame", "status", "capture":
            let r = Msg(m.op == "capture" ? "capture" : "frame")
            var w = 0, h = 0
            if m.op != "status" {
                let maxW = min(3840, max(160, m.int("w", 1600)))
                let q = min(95, max(10, m.int("q", 60)))
                if let shot = Capture.jpeg(maxWidth: maxW, quality: q) { r.body = shot.0; w = shot.1; h = shot.2 }
            }
            let c = onMain { self.current }
            r.set("w", w).set("h", h).set("idle", c.idle).set("app", c.app).set("title", String(c.title.prefix(150)))
                .set("signedIn", true).set("user", userName)
            if m.op != "status" && r.body.isEmpty && !Capture.hasPermission { r.set("note", "screen-recording-off") }
            return r

        case "msg":
            let text = m.get("text") ?? ""
            DispatchQueue.main.async { self.ui.showMessage(text) }
            return Msg("ok")

        case "open":
            let text = m.get("url") ?? ""
            guard let url = URL(string: text), let s = url.scheme?.lowercased(), s == "http" || s == "https", url.host != nil else {
                throw RemoteError("Only web addresses that start with http:// or https:// can be opened.")
            }
            DispatchQueue.main.async { NSWorkspace.shared.open(url) }
            return Msg("ok")

        case "paths":
            let f = try ensureFolders()
            return Msg("paths").set("user", userName).set("signedIn", true).set("desktop", f.desktop)
                .set("fromAdmin", f.fromAdmin).set("outbox", f.outbox).set("sep", "/")

        case "ls":
            return try Files.list(m.get("path") ?? "")

        case "get":
            return try Files.get(m.get("path") ?? "", offset: m.int64("off"), length: m.int("len", Const.chunkSize))

        case "put":
            let r = try Files.put(m.get("path") ?? "", offset: m.int64("off"), final: m.bool("final"), data: m.body)
            if m.bool("final"), let saved = r.get("saved"), let f = try? ensureFolders(), saved.hasPrefix(f.fromAdmin + "/") {
                let name = (saved as NSString).lastPathComponent
                DispatchQueue.main.async { self.ui.toast("\(name) from your administrator was saved in the \"\(Const.fromAdminFolder)\" folder on your Desktop.") }
            }
            return r

        case "outdone":
            let f = try ensureFolders()
            try Files.moveToSent(m.get("name") ?? "", outbox: f.outbox)
            let name = m.get("name") ?? ""
            DispatchQueue.main.async { self.ui.toast("\(name) was delivered to your administrator. It is now in \(Const.outboxFolder)/Sent.") }
            return Msg("ok")

        default:
            throw RemoteError("Unknown command: \(m.op)")
        }
    }

    @discardableResult
    private func ensureFolders() throws -> (desktop: String, fromAdmin: String, outbox: String) {
        let desktop = (NSHomeDirectory() as NSString).appendingPathComponent("Desktop")
        let fromAdmin = desktop + "/" + Const.fromAdminFolder
        let outbox = desktop + "/" + Const.outboxFolder
        for d in [fromAdmin, outbox] {
            try FileManager.default.createDirectory(atPath: d, withIntermediateDirectories: true, attributes: nil)
        }
        return (desktop, fromAdmin, outbox)
    }

    private func onMain<T>(_ body: @escaping () -> T) -> T {
        if Thread.isMainThread { return body() }
        let box = Box<T?>(nil)
        DispatchQueue.main.sync { box.value = body() }
        return box.value!
    }

    // MARK: activity

    private func sample() {
        let front = NSWorkspace.shared.frontmostApplication
        let app = front?.localizedName ?? ""
        let title = front.map { Helper.windowTitle($0.processIdentifier) } ?? ""
        let any = CGEventType(rawValue: ~0) ?? .null
        let idle = Int(CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: any))
        current = (app, title, idle)

        let now = Date()
        let key = Clock.day(now) + " " + Clock.minute(now)
        if key != sampleMinute {
            flushMinute()
            sampleMinute = key
        }
        samples.append((app, title, idle))
    }

    private func flushMinute() {
        guard !samples.isEmpty, sampleMinute.count == 16 else { samples.removeAll(); return }
        let parts = sampleMinute.split(separator: " ").map(String.init)
        let screenLocked = samples.allSatisfy { $0.app == "loginwindow" || $0.app.isEmpty }
        let activeSamples = samples.filter { $0.idle < 60 }
        let active = !activeSamples.isEmpty && !screenLocked
        let pool = activeSamples.isEmpty ? samples : activeSamples
        var counts: [String: Int] = [:]
        for s in pool { counts[s.app, default: 0] += 1 }
        let app = counts.max { $0.value < $1.value }?.key ?? ""
        let title = pool.last(where: { $0.app == app })?.title ?? ""
        currentLink?.post(Msg("ev.activity").set("day", parts[0]).set("min", parts[1]).set("active", active).set("app", app).set("title", title))
        samples.removeAll()
    }

    static func windowTitle(_ pid: pid_t) -> String {
        guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else { return "" }
        for w in list {
            guard (w[kCGWindowOwnerPID as String] as? Int).map({ pid_t($0) }) == pid,
                  (w[kCGWindowLayer as String] as? Int) == 0 else { continue }
            if let name = w[kCGWindowName as String] as? String, !name.isEmpty {
                return name.replacingOccurrences(of: "\t", with: " ").replacingOccurrences(of: "\n", with: " ")
            }
        }
        return ""
    }

    // MARK: blocked apps

    static let neverBlock: Set<String> = ["com.apple.loginwindow", "com.apple.dock", "com.apple.systemuiserver", "com.apple.finder",
                                          "com.apple.systempreferences", "com.apple.systemsettings", "app.officesight.agent"]

    private func enforceApps() {
        lock.lock(); let p = policy; lock.unlock()
        guard !p.blockedApps.isEmpty, p.blocksActive() else { return }
        let blocked = Set(p.blockedApps.map { $0.lowercased() })
        let me = getpid()
        for app in NSWorkspace.shared.runningApplications {
            guard app.processIdentifier != me, app.activationPolicy == .regular, !app.isTerminated else { continue }
            let bid = (app.bundleIdentifier ?? "").lowercased()
            if Helper.neverBlock.contains(bid) { continue }
            let name = (app.localizedName ?? "").lowercased()
            let exe = (app.executableURL?.lastPathComponent ?? "").lowercased()
            let lastPart = bid.split(separator: ".").last.map(String.init) ?? ""
            let candidates: Set<String> = [name, name.replacingOccurrences(of: " ", with: ""), exe, bid, lastPart]
            guard !candidates.isDisjoint(with: blocked.subtracting([""])) else { continue }
            let pid = app.processIdentifier
            if let t = closedApps[pid], Date().timeIntervalSince(t) < 5 { continue }
            closedApps[pid] = Date()
            app.terminate()
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { if !app.isTerminated { app.forceTerminate() } }
            let shown = app.localizedName ?? exe
            currentLink?.post(Msg("ev.alert").set("kind", "app").set("text", "Closed \(shown) (blocked app)"))
            ui.toast("\(shown) is blocked by your administrator during work hours.")
        }
        closedApps = closedApps.filter { Date().timeIntervalSince($0.value) < 60 }
    }
}

/// Lets the screen-change handler drop cached display lists on macOS 14+.
enum SCKForget {
    static func now() {
        if #available(macOS 14.0, *) { SCKCapture.forget() }
    }
}

/// File operations as the signed-in person (macOS privacy rules keep even root out of Desktop and Documents).
enum Files {
    static func list(_ path: String) throws -> Msg {
        var entries: [RemoteEntry] = []
        let fm = FileManager.default
        if path.isEmpty {
            entries.append(RemoteEntry(name: "/", isDir: true))
            entries.append(RemoteEntry(name: NSHomeDirectory(), isDir: true))
            for v in (try? fm.contentsOfDirectory(atPath: "/Volumes")) ?? [] {
                let full = "/Volumes/" + v
                if let dest = try? fm.destinationOfSymbolicLink(atPath: full), dest == "/" { continue }
                if v.hasPrefix(".") { continue }
                entries.append(RemoteEntry(name: full, isDir: true))
            }
        } else {
            guard path.hasPrefix("/") else { throw RemoteError("Invalid folder") }
            var isDir: ObjCBool = false
            guard fm.fileExists(atPath: path, isDirectory: &isDir), isDir.boolValue else { throw RemoteError("That folder doesn't exist.") }
            let names = try fm.contentsOfDirectory(atPath: path)
            for n in names where !n.hasPrefix(".") {
                let full = RemotePath.join(path, n)
                var d: ObjCBool = false
                guard fm.fileExists(atPath: full, isDirectory: &d) else { continue }
                let attrs = try? fm.attributesOfItem(atPath: full)
                let size = d.boolValue ? 0 : ((attrs?[.size] as? NSNumber)?.int64Value ?? 0)
                entries.append(RemoteEntry(name: n, isDir: d.boolValue, size: size, modified: attrs?[.modificationDate] as? Date))
            }
            entries.sort { $0.isDir != $1.isDir ? $0.isDir : $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        }
        let r = Msg("list")
        r.body = RemoteEntry.encode(entries)
        return r
    }

    static func get(_ path: String, offset: Int64, length: Int) throws -> Msg {
        guard path.hasPrefix("/") else { throw RemoteError("Invalid file path") }
        let fm = FileManager.default
        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: path, isDirectory: &isDir), !isDir.boolValue else { throw RemoteError("That file doesn't exist.") }
        guard let h = FileHandle(forReadingAtPath: path) else { throw RemoteError("macOS doesn't allow OfficeSight to open that file.") }
        defer { h.closeFile() }
        let size = Int64(h.seekToEndOfFile())
        let off = max(0, min(offset, size))
        h.seek(toFileOffset: UInt64(off))
        let r = Msg("data").set("size", size)
        r.body = h.readData(ofLength: max(0, min(length, Const.chunkSize)))
        return r
    }

    static func put(_ path: String, offset: Int64, final: Bool, data: Data) throws -> Msg {
        guard path.hasPrefix("/"), !(path as NSString).lastPathComponent.isEmpty, !path.hasSuffix("/") else {
            throw RemoteError("Invalid destination path")
        }
        let fm = FileManager.default
        let dir = (path as NSString).deletingLastPathComponent
        try fm.createDirectory(atPath: dir, withIntermediateDirectories: true, attributes: nil)
        let partial = path + ".ocpart"
        if offset == 0 {
            guard fm.createFile(atPath: partial, contents: nil, attributes: nil) else {
                throw RemoteError("macOS doesn't allow OfficeSight to save files in that folder.")
            }
        }
        guard let h = FileHandle(forWritingAtPath: partial) else { throw RemoteError("Upload interrupted; please send the file again.") }
        let end = h.seekToEndOfFile()
        guard Int64(end) == offset else { h.closeFile(); throw RemoteError("Upload interrupted; please send the file again.") }
        h.write(data)
        h.closeFile()
        var saved = path
        if final {
            saved = unique(path)
            try fm.moveItem(atPath: partial, toPath: saved)
        }
        return Msg("ok").set("saved", saved)
    }

    static func moveToSent(_ rawName: String, outbox: String) throws {
        let name = (rawName as NSString).lastPathComponent
        guard !name.isEmpty, name != ".", name != ".." else { throw RemoteError("Missing file name") }
        let sent = outbox + "/Sent"
        try FileManager.default.createDirectory(atPath: sent, withIntermediateDirectories: true, attributes: nil)
        try FileManager.default.moveItem(atPath: outbox + "/" + name, toPath: unique(sent + "/" + name))
    }

    /// "report.pdf" → "report (2).pdf" when the name is taken.
    static func unique(_ path: String) -> String {
        let fm = FileManager.default
        if !fm.fileExists(atPath: path) { return path }
        let ns = path as NSString
        let dir = ns.deletingLastPathComponent
        let ext = ns.pathExtension
        let base = (ns.lastPathComponent as NSString).deletingPathExtension
        var i = 2
        while true {
            let name = ext.isEmpty ? "\(base) (\(i))" : "\(base) (\(i)).\(ext)"
            let p = (dir as NSString).appendingPathComponent(name)
            if !fm.fileExists(atPath: p) { return p }
            i += 1
        }
    }
}
