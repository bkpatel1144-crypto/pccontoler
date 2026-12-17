import Foundation
import OfficeSightCore

struct ServiceOptions {
    var test = false
    var dataDir = Paths.dataDir
    var port = Const.tcpPort
    var udpPort = Const.udpPort
    var bind: String?
    var password: String?
    var socketPath = Paths.socketPath
    var hubs: [String] = []

    /// `service [--test] [--data DIR] [--port N] [--udp N] [--bind IP] [--password P] [--hub HOST:PORT]`.
    /// Test mode runs without root: key from --password, socket in the data folder, no power, hosts or USB changes,
    /// and any local helper may connect.
    init(_ args: [String]) {
        func value(_ name: String) -> String? {
            guard let i = args.firstIndex(of: name), i + 1 < args.count else { return nil }
            return args[i + 1]
        }
        test = args.contains("--test")
        if let d = value("--data") { dataDir = d }
        if let p = value("--port"), let n = UInt16(p) { port = n }
        if let p = value("--udp"), let n = UInt16(p) { udpPort = n }
        bind = value("--bind")
        password = value("--password")
        if let h = value("--hub") { hubs = [h] }
        if test { socketPath = dataDir + "/helper.sock" }
    }
}

/// The root service. Owns the network side and everything an employee must not be able to switch off.
final class Service {
    let opt: ServiceOptions
    let store: Store
    let inbox = Queue()
    let alerts = Queue()
    var key = Data()

    private let lock = NSLock()
    private var helper: LocalLink?
    private var helperUid: uid_t = 0
    private var helperUser = ""
    private var screenW = 0, screenH = 0
    private var everHadHelper: Set<uid_t> = []
    private var helperMissingSince: Date?
    private var modes: [Int: String] = [:]
    private let guardIn = ConnectionGuard()
    private var shownMode = "none"
    private var locked = false
    private var policy = Policy()
    private var hostsActive: Bool?
    private var lastShot = Date.distantPast
    private var shutdownProcess: Process?
    private var nextConn = 0
    private var ejected: [String: Date] = [:]
    private let timers = DispatchQueue(label: "officesight.service.timers")
    private var sources: [DispatchSourceTimer] = []

    init(options: ServiceOptions) {
        opt = options
        store = Store(dir: options.dataDir)
    }

    func run() -> Never {
        if let pw = opt.password {
            key = Crypto.deriveKey(pw)
        } else if let k = FileManager.default.contents(atPath: opt.dataDir + "/key"), k.count == 32 {
            key = k
        } else {
            FileHandle.standardError.write(Data("OfficeSight: no office key in \(opt.dataDir). Run the setup window again.\n".utf8))
            sleep(30)   // launchd restarts us; don't spin
            exit(2)
        }
        signal(SIGPIPE, SIG_IGN)
        policy = Policy.load(from: URL(fileURLWithPath: store.policyFile))
        locked = FileManager.default.fileExists(atPath: store.dir + "/locked")   // a restart must not unlock the screen
        store.audit("OfficeSight service started (version \(Const.version))")

        thread("tcp") { self.tcpLoop() }
        thread("discovery") { self.discoveryLoop() }
        thread("local") { self.localLoop() }
        thread("callback") { self.callbackLoop() }
        every(5) { self.watchHelper() }
        every(30) { self.applyHostsIfNeeded(); self.takeShotIfDue() }
        every(3) { self.enforceUsb() }
        every(3600) { self.store.pruneActivity(); self.store.pruneShots(keepDays: self.currentPolicy.keepDays) }
        timers.async { self.applyHostsIfNeeded(force: true) }
        dispatchMain()
    }

    private func thread(_ name: String, _ body: @escaping () -> Void) {
        let t = Thread(block: body)
        t.name = "OfficeSight " + name
        t.start()
    }

    private func every(_ seconds: Int, _ body: @escaping () -> Void) {
        let t = DispatchSource.makeTimerSource(queue: timers)
        t.schedule(deadline: .now() + .seconds(min(seconds, 10)), repeating: .seconds(seconds))
        t.setEventHandler(handler: body)
        t.resume()
        sources.append(t)
    }

    var currentPolicy: Policy { lock.lock(); defer { lock.unlock() }; return policy }
    var currentHelper: LocalLink? { lock.lock(); defer { lock.unlock() }; return helper }

    // MARK: admin connections

    private func tcpLoop() {
        var listener: StreamListener?
        while listener == nil {
            do { listener = try StreamListener(port: opt.port, bindAddress: opt.bind) } catch {
                store.audit("Could not open TCP port \(opt.port): \(errorText(error)). Trying again.")
                sleep(10)
            }
        }
        guard let l = listener else { return }
        let slots = DispatchSemaphore(value: 64)
        while true {
            guard let s = try? l.accept() else { usleep(200_000); continue }
            let from = s.remoteAddress
            if !guardIn.tryEnter(from) { s.close(); continue }
            if slots.wait(timeout: .now()) == .timedOut { guardIn.leave(from); s.close(); continue }
            lock.lock(); nextConn += 1; let id = nextConn; lock.unlock()
            thread("admin \(id)") {
                self.serve(s, id)
                slots.signal()
                self.guardIn.leave(from)
            }
        }
    }

    /// Serves one admin connection. Returns true when the admin proved the office password.
    @discardableResult
    private func serve(_ s: StreamSocket, _ connId: Int, hub: String? = nil) -> Bool {
        let ip = s.remoteAddress
        let ch: SecureChannel
        if let h = hub { lock.lock(); connHubs[connId] = h; lock.unlock() }
        defer { lock.lock(); connHubs[connId] = nil; lock.unlock() }
        do { ch = try SecureChannel.accept(s, key: key) } catch {
            if error is AuthError {
                store.audit(hub != nil ? "The admin app at \(hub ?? "") uses a different office password" : "Refused a connection with a wrong office password from \(ip)")
                if hub == nil && guardIn.failed(ip) { store.audit("Too many wrong passwords from \(ip): connections from there are refused for 15 minutes") }
            }
            s.close()
            return false
        }
        if hub == nil { guardIn.succeeded(ip) }
        defer {
            setMode(connId, "none", ip)
            ch.close()
        }
        do { try ch.send(hello(via: hub != nil ? "callback" : "direct")) } catch { return true }
        if let h = hub { store.audit("Connected to the admin app at \(h)") }
        while true {
            guard let m = try? ch.receive() else { return true }
            var reply: Msg?
            do { reply = try handle(m, connId, ip) } catch { reply = Msg(m.op).set("err", errorText(error)) }
            if let r = reply, let id = m.get("id") {
                r.set("id", id)
                do { try ch.send(r) } catch { return true }
            }
        }
    }

    private func hello(via: String) -> Msg {
        lock.lock()
        let user = helperUser, w = screenW, h = screenH, pv = policy.version
        lock.unlock()
        let net = Inventory.network
        return Msg("hello")
            .set("machine", Inventory.computerName)
            .set("user", user)
            .set("os", Inventory.osText)
            .set("platform", "macos")
            .set("mac", Inventory.primaryMac)
            .set("v", Const.version)
            .set("sw", w).set("sh", h)
            .set("pv", pv)
            .set("aid", Inventory.machineId)
            .set("ip", net.ip).set("net", net.net).set("wifi", net.wifi)
            .set("via", via)
    }

    // MARK: computers on another Wi-Fi: connect out to the admin app

    final class HubState {
        var active = false
        var nextTry = Date.distantPast
        var byeUntil = Date.distantPast
        var failures = 0
    }
    private var hubStates: [String: HubState] = [:]
    private var connHubs: [Int: String] = [:]
    var hubsFile: String { opt.dataDir + "/hubs.txt" }

    /// Admin addresses from setup (hubs.txt), the ones admin apps sent, and --hub for tests.
    func hubs() -> [String] {
        var list = opt.hubs
        if let text = try? String(contentsOfFile: hubsFile, encoding: .utf8) { list.append(text) }
        return Callback.cleanHubs(list)
    }

    /// Keeps one connection open to every admin app this Mac knows about.
    private func callbackLoop() {
        while true {
            for hub in hubs() {
                lock.lock()
                let s = hubStates[hub] ?? HubState()
                hubStates[hub] = s
                let start = !s.active && Date() >= s.nextTry
                if start { s.active = true }
                lock.unlock()
                if start { thread("callback \(hub)") { self.callHub(hub, token: "-") } }
            }
            sleep(2)
        }
    }

    /// Opens a connection to an admin app and then serves it exactly like one the admin opened.
    private func callHub(_ hub: String, token: String) {
        var served = false
        if let h = Callback.parseHub(hub), let s = try? StreamSocket.connect(host: h.host, port: h.port, timeout: 5) {
            s.setTimeouts(receive: 10, send: 10)
            if (try? s.writeAll(Callback.preamble(aid: Inventory.machineId, token: token))) != nil {
                lock.lock(); nextConn += 1; let id = nextConn; lock.unlock()
                served = serve(s, id, hub: hub)
            } else {
                s.close()
            }
        }
        guard token == "-" else { return }
        lock.lock()
        if let st = hubStates[hub] {
            st.active = false
            st.failures = served ? 0 : min(st.failures + 1, 6)
            // Quick retry after a dropped connection; slower and slower while the admin can't be reached.
            let wait = served ? 3.0 : min(60.0, 5.0 * pow(2.0, Double(st.failures - 1)))
            st.nextTry = max(Date().addingTimeInterval(wait), st.byeUntil)
        }
        lock.unlock()
    }

    private func hubOf(_ connId: Int) -> String? {
        lock.lock(); defer { lock.unlock() }
        return connHubs[connId]
    }

    static let nobody = "Nobody is signed in on this Mac right now."

    private func handle(_ m: Msg, _ connId: Int, _ ip: String) throws -> Msg? {
        switch m.op {
        case "ping":
            return Msg("pong")

        case "frame", "status":
            guard let h = currentHelper else {
                return Msg("frame").set("w", 0).set("h", 0).set("idle", 0).set("app", "").set("title", "")
                    .set("signedIn", false).set("user", "").set("inbox", inbox.count).set("alerts", alerts.count)
                    .set("ip", Inventory.network.ip).set("net", Inventory.network.net).set("wifi", Inventory.network.wifi)
            }
            // A readable picture only while the employee sees the viewing notice; otherwise the small preview they were told about.
            lock.lock(); let noticeShown = modes[connId] == "view" || modes[connId] == "control"; lock.unlock()
            if m.op == "frame" && !noticeShown { m.set("w", min(m.int("w", 1600), Const.previewMaxWidth)) }
            let r = try forward(h, m, timeout: 15)
            let net = Inventory.network
            r.set("inbox", inbox.count).set("alerts", alerts.count).set("ip", net.ip).set("net", net.net).set("wifi", net.wifi)
            return r

        case "inbox":
            let r = Msg("inbox"); r.body = Data(inbox.take().utf8); return r

        case "alerts":
            let r = Msg("alerts"); r.body = Data(alerts.take().utf8); return r

        case "info":
            lock.lock(); let u = helperUser; lock.unlock()
            return Inventory.build(user: u)

        case "open":
            let url = m.get("url") ?? ""
            guard Service.webAddressOk(url) else { throw RemoteError("Only web addresses that start with http:// or https:// can be opened.") }
            let r = try forward(try needHelper(), m, timeout: 15)
            store.audit("Admin opened a website on this Mac: \(url) (\(ip))")
            return r

        case "report":
            let r = try store.report(m.get("date") ?? "").toMsg()
            lock.lock(); r.set("user", helperUser); lock.unlock()
            return r

        case "shots":
            let r = Msg("shots"); r.body = Data(try store.shots(m.get("date") ?? "").joined(separator: "\n").utf8); return r

        case "shot":
            let r = Msg("shot"); r.body = try store.shot(m.get("date") ?? "", m.get("name") ?? ""); return r

        case "getpolicy":
            return currentPolicy.toMsg("policy")

        case "setpolicy":
            var p = Policy.fromMsg(m)
            if p.version == 0 { p.version = Ticks.utcNow() }
            lock.lock(); policy = p; lock.unlock()
            try? p.save(to: URL(fileURLWithPath: store.policyFile))
            store.audit("Rules changed by admin (\(ip))")
            currentHelper?.post(p.toMsg("policy"))
            timers.async { self.applyHostsIfNeeded(force: true); self.enforceUsb() }
            return Msg("ok")

        case "power":
            return try power(m.get("a") ?? "", ip)

        case "mouse", "wheel", "key":
            lock.lock(); let allowed = modes[connId] == "control"; lock.unlock()
            if allowed { currentHelper?.post(m.copy().remove("id")) }
            return nil

        case "mode":
            var mode = m.get("m") ?? "none"
            if mode != "view" && mode != "control" { mode = "none" }
            setMode(connId, mode, ip)
            return Msg("ok")

        case "lock":
            let on = m.bool("lock") || m.bool("on")
            lock.lock(); locked = on; lock.unlock()
            let flag = store.dir + "/locked"
            if on { FileManager.default.createFile(atPath: flag, contents: Data()) } else { try? FileManager.default.removeItem(atPath: flag) }
            currentHelper?.post(Msg("lock").set("on", on))
            store.audit((on ? "Screen locked" : "Screen unlocked") + " by admin (\(ip))")
            return Msg("ok")

        case "msg":
            var text = m.get("text") ?? ""
            if text.count > 2000 { text = String(text.prefix(2000)) }
            _ = try forward(try needHelper(), Msg("msg").set("text", text), timeout: 10)
            store.audit("Admin sent a message (\(ip))")
            return Msg("ok")

        case "paths", "ls", "get":
            if m.op == "get" && m.int64("off") == 0 { store.audit("Admin copied \(m.get("path") ?? "") from this Mac (\(ip))") }
            return try forward(try needHelper(), m, timeout: 60)

        case "put":
            let r = try forward(try needHelper(), m, timeout: 60)
            if m.bool("final") { store.audit("Admin sent a file to this Mac: \(r.get("saved") ?? "") (\(ip))") }
            return r

        case "outdone":
            let r = try forward(try needHelper(), m, timeout: 30)
            store.audit("Admin collected \(m.get("name") ?? "") from the \(Const.outboxFolder) folder (\(ip))")
            return r

        case "hubs":
            // The admin app's own addresses: remembered so this Mac can still reach it from another Wi-Fi.
            let sent = Callback.cleanHubs([m.get("list") ?? ""])
            if !sent.isEmpty {
                let old = Callback.cleanHubs([(try? String(contentsOfFile: hubsFile, encoding: .utf8)) ?? ""])
                let merged = Callback.cleanHubs(sent + old)
                if merged != old { try? (merged.joined(separator: "\n") + "\n").write(toFile: hubsFile, atomically: true, encoding: .utf8) }
            }
            return Msg("ok").set("n", sent.count)

        case "dial":
            // The admin app wants another connection to this Mac on another Wi-Fi.
            guard let hub = hubOf(connId) else { throw RemoteError("Only computers that connect to the admin app can do this.") }
            let token = m.get("token") ?? ""
            guard Callback.isValidId(token), token != "-" else { throw RemoteError("Bad request") }
            thread("dial") { self.callHub(hub, token: token) }
            return Msg("ok")

        case "bye":
            // The admin app already reaches this Mac directly: try again later instead of right away.
            if let hub = hubOf(connId) {
                let retry = Double(max(10, min(900, m.int("retry", 120))))
                lock.lock(); hubStates[hub]?.byeUntil = Date().addingTimeInterval(retry); lock.unlock()
            }
            return nil

        case "wol":
            // Wake another computer on this Mac's network (the admin is on a different one).
            let mac = m.get("mac") ?? ""
            guard WakeOnLan.isValid(mac) else { throw RemoteError("That isn't a network (MAC) address.") }
            try WakeOnLan.send(mac: mac, lastIp: m.get("ip"))
            store.audit("Sent a wake-up to \(mac) for the admin (\(ip))")
            return Msg("ok")

        default:
            throw RemoteError("Unknown command: \(m.op)")
        }
    }

    static func webAddressOk(_ text: String) -> Bool {
        guard text.count <= 2000, let u = URL(string: text), let scheme = u.scheme?.lowercased(),
              scheme == "http" || scheme == "https", let host = u.host, !host.isEmpty else { return false }
        return true
    }

    private func needHelper() throws -> LocalLink {
        guard let h = currentHelper else { throw RemoteError(Service.nobody) }
        return h
    }

    /// Sends an admin request to the helper and returns its answer, ready for the admin.
    private func forward(_ h: LocalLink, _ m: Msg, timeout: TimeInterval) throws -> Msg {
        let req = m.copy()
        req.remove("id")
        do {
            let r = try h.request(req, timeout: timeout)
            r.remove("rid").remove("re")
            return r
        } catch let e as RemoteError {
            throw e
        } catch {
            if h.isClosed { throw RemoteError(Service.nobody) }
            throw RemoteError("This Mac didn't answer in time. Try again.")
        }
    }

    private func setMode(_ connId: Int, _ mode: String, _ ip: String) {
        lock.lock()
        let before = modes[connId] ?? "none"
        if mode == "none" { modes.removeValue(forKey: connId) } else { modes[connId] = mode }
        let all = Array(modes.values)
        let show = all.contains("control") ? "control" : (all.contains("view") ? "view" : "none")
        let changed = show != shownMode
        shownMode = show
        let h = helper
        lock.unlock()
        if changed { h?.post(Msg("mode").set("m", show)) }
        if before != mode {
            switch mode {
            case "view": store.audit("Admin started viewing the screen (\(ip))")
            case "control": store.audit("Admin took control of the mouse and keyboard (\(ip))")
            default: store.audit("Admin stopped viewing (\(ip))")
            }
        }
    }

    // MARK: power

    private func power(_ action: String, _ ip: String) throws -> Msg {
        if opt.test { throw RemoteError("Restart and shut down are turned off in test mode.") }
        switch action {
        case "restart", "shutdown":
            cancelShutdown()
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/sbin/shutdown")
            p.arguments = [action == "restart" ? "-r" : "-h", "+1"]
            p.standardOutput = FileHandle.nullDevice
            p.standardError = FileHandle.nullDevice
            do { try p.run() } catch { throw RemoteError("Could not \(action == "restart" ? "restart" : "shut down") this Mac.") }
            lock.lock(); shutdownProcess = p; lock.unlock()
            let text = action == "restart"
                ? "Your administrator is restarting this Mac in 1 minute. Please save your work."
                : "Your administrator is shutting down this Mac in 1 minute. Please save your work."
            currentHelper?.post(Msg("notify").set("text", text))
            store.audit("Admin asked this Mac to \(action == "restart" ? "restart" : "shut down") in 1 minute (\(ip))")
        case "cancel":
            cancelShutdown()
            currentHelper?.post(Msg("notify").set("text", "Your administrator cancelled the restart."))
            store.audit("Admin cancelled the restart or shut down (\(ip))")
        case "logoff":
            lock.lock(); let uid = helperUid; lock.unlock()
            guard uid != 0 else { throw RemoteError(Service.nobody) }
            store.audit("Admin signed out the user (\(ip))")
            Inventory.status("/bin/launchctl", ["bootout", "user/\(uid)"])
        default:
            throw RemoteError("Unknown power action")
        }
        return Msg("ok")
    }

    private func cancelShutdown() {
        lock.lock(); let p = shutdownProcess; shutdownProcess = nil; lock.unlock()
        if let p = p, p.isRunning { p.terminate() }
        Inventory.status("/usr/bin/killall", ["shutdown"])
    }

    // MARK: discovery

    private func discoveryLoop() {
        var udp: UDPSocket?
        while udp == nil {
            do { udp = try UDPSocket(port: opt.udpPort, bindAddress: opt.bind) } catch { sleep(10) }
        }
        guard let u = udp else { return }
        u.setReceiveTimeout(2)
        let query = Data(Const.discoveryQuery.utf8)
        while true {
            guard let got = u.receiveFrom() else { continue }
            let (data, ip, port) = got
            guard data == query else { continue }
            // No user name: anyone on the network can ask. The admin learns it after proving the password.
            let reply = DiscoveryReply.make(machine: Inventory.computerName, user: "", port: opt.port, platform: "macos")
            u.send(Data(reply.utf8), to: ip, port: port)
        }
    }

    // MARK: helper

    private func localLoop() {
        var listener: StreamListener?
        while listener == nil {
            do { listener = try StreamListener(unixPath: opt.socketPath, mode: 0o666) } catch { sleep(5) }
        }
        guard let l = listener else { return }
        while true {
            guard let s = try? l.accept() else { usleep(200_000); continue }
            thread("helper hello") { self.adopt(s) }
        }
    }

    private func adopt(_ s: StreamSocket) {
        guard let peer = s.peer() else { s.close(); return }
        if !opt.test {
            let console = Inventory.consoleUser()
            guard peer.uid != 0, peer.uid == console.uid, Service.processPath(peer.pid) == Paths.installedExecutable else {
                s.close()
                return
            }
        }
        let ch = LocalChannel(s)
        s.setTimeouts(receive: 10, send: 10)
        guard let first = try? ch.receive(), first.op == "hello" else { s.close(); return }
        s.setTimeouts(receive: 0, send: 30)
        let link = LocalLink(ch)
        lock.lock()
        let old = helper
        helper = link
        helperUid = peer.uid
        helperUser = first.get("user") ?? ""
        screenW = first.int("sw"); screenH = first.int("sh")
        everHadHelper.insert(peer.uid)
        helperMissingSince = nil
        let p = policy, isLocked = locked, mode = shownMode
        lock.unlock()
        old?.close()
        link.onPost = { [weak self] m in self?.helperEvent(m, from: link) }
        link.onRequest = { m in link.answer(m, with: Msg(m.op).set("err", "Unknown request")) }
        link.onClosed = { [weak self] in self?.helperGone(link) }
        link.start()
        link.post(p.toMsg("policy"))
        link.post(Msg("mode").set("m", mode))
        link.post(Msg("lock").set("on", isLocked))   // always: a restarted service must also be able to unlock
        store.audit("Helper connected for \(helperUserName(peer.uid))")
    }

    private func helperUserName(_ uid: uid_t) -> String {
        if let pw = getpwuid(uid), let n = pw.pointee.pw_name { return String(cString: n) }
        return "user \(uid)"
    }

    private func helperGone(_ link: LocalLink) {
        lock.lock()
        if helper === link {
            helper = nil
            helperUser = ""
            helperMissingSince = Date()
        }
        lock.unlock()
    }

    private func helperEvent(_ m: Msg, from link: LocalLink) {
        guard currentHelper === link else { return }
        switch m.op {
        case "ev.activity":
            store.recordMinute(day: m.get("day") ?? Clock.day(), minute: m.get("min") ?? Clock.minute(),
                               active: m.bool("active"), app: m.get("app") ?? "", title: m.get("title") ?? "")
        case "ev.inbox":
            var text = (m.get("text") ?? "").replacingOccurrences(of: "\n", with: " ").replacingOccurrences(of: "\t", with: " ")
            if text.count > 2000 { text = String(text.prefix(2000)) }
            if !text.isEmpty { inbox.add(Clock.minute() + "\t" + text) }
        case "ev.alert":
            addAlert(m.get("kind") ?? "app", m.get("text") ?? "")
        case "ev.user":
            lock.lock(); helperUser = m.get("user") ?? helperUser; screenW = m.int("sw", screenW); screenH = m.int("sh", screenH); lock.unlock()
        default:
            break
        }
    }

    func addAlert(_ kind: String, _ text: String) {
        let clean = text.replacingOccurrences(of: "\n", with: " ").replacingOccurrences(of: "\t", with: " ")
        alerts.add(Clock.format("yyyy-MM-dd HH:mm") + "\t" + kind + "\t" + clean)
        store.audit("Alert: " + clean)
    }

    /// If someone is at the screen but their helper isn't connected for 20 s, start it again.
    private func watchHelper() {
        if opt.test { return }
        let console = Inventory.consoleUser()
        lock.lock()
        let connected = helper != nil && helperUid == console.uid
        if connected || console.uid == 0 { helperMissingSince = nil; lock.unlock(); return }
        if helperMissingSince == nil { helperMissingSince = Date() }
        let missing = Date().timeIntervalSince(helperMissingSince ?? Date())
        let wasRunning = everHadHelper.contains(console.uid)
        lock.unlock()
        guard missing >= 20 else { return }
        let target = "gui/\(console.uid)"
        if Inventory.status("/bin/launchctl", ["kickstart", "-k", "\(target)/\(Paths.helperLabel)"]) != 0 {
            Inventory.status("/bin/launchctl", ["bootstrap", target, Paths.helperPlist])
        }
        lock.lock(); helperMissingSince = Date(); lock.unlock()
        if wasRunning { addAlert("tamper", "OfficeSight was stopped on this Mac and has been started again") }
    }

    static func processPath(_ pid: pid_t) -> String {
        guard pid > 0 else { return "" }
        var buf = [CChar](repeating: 0, count: 4096)
        let n = proc_pidpath(pid, &buf, UInt32(buf.count))
        return n > 0 ? String(cString: buf) : ""
    }

    // MARK: rules that need root

    private func applyHostsIfNeeded(force: Bool = false) {
        if opt.test { return }
        let p = currentPolicy
        let active = !p.blockedSites.isEmpty && p.blocksActive()
        if !force, hostsActive == active { return }
        hostsActive = active
        writeHosts(active ? p.blockedSites : [])
    }

    private func writeHosts(_ sites: [String]) {
        let path = Paths.hostsFile
        guard let current = try? String(contentsOfFile: path, encoding: .utf8) else { return }
        var lines: [String] = []
        var inside = false
        for line in current.components(separatedBy: "\n") {
            if line.hasPrefix("# BEGIN OfficeSight") { inside = true; continue }
            if line.hasPrefix("# END OfficeSight") { inside = false; continue }
            if !inside { lines.append(line) }
        }
        while let last = lines.last, last.trimmingCharacters(in: .whitespaces).isEmpty { lines.removeLast() }
        if !sites.isEmpty {
            lines.append("")
            lines.append("# BEGIN OfficeSight (websites blocked by your administrator)")
            for s in sites {
                for name in s.hasPrefix("www.") ? [s] : [s, "www." + s] {
                    lines.append("0.0.0.0 \(name)")
                    lines.append("::1 \(name)")
                }
            }
            lines.append("# END OfficeSight")
        }
        let text = lines.joined(separator: "\n") + "\n"
        if text == current { return }
        do {
            try text.write(toFile: path, atomically: true, encoding: .utf8)
            chmod(path, 0o644)
        } catch {
            store.audit("Could not update the hosts file: \(errorText(error))")
            return
        }
        Inventory.status("/usr/bin/dscacheutil", ["-flushcache"])
        Inventory.status("/usr/bin/killall", ["-HUP", "mDNSResponder"])
    }

    /// Ejects USB disks while "Block USB drives" is on.
    private func enforceUsb() {
        if opt.test || !currentPolicy.blockUsb { return }
        let keys: [URLResourceKey] = [.volumeIsInternalKey, .volumeIsRootFileSystemKey, .volumeIsLocalKey, .volumeNameKey]
        let vols = FileManager.default.mountedVolumeURLs(includingResourceValuesForKeys: keys, options: [.skipHiddenVolumes]) ?? []
        for v in vols {
            guard let rv = try? v.resourceValues(forKeys: Set(keys)) else { continue }
            if rv.volumeIsRootFileSystem == true || rv.volumeIsInternal == true || rv.volumeIsLocal == false { continue }
            if !v.path.hasPrefix("/Volumes/") { continue }
            if let t = ejected[v.path], Date().timeIntervalSince(t) < 10 { continue }
            guard let info = Inventory.run("/usr/sbin/diskutil", ["info", "-plist", v.path], timeout: 10),
                  let plist = try? PropertyListSerialization.propertyList(from: Data(info.utf8), options: [], format: nil) as? [String: Any]
            else { continue }
            let proto = (plist["BusProtocol"] as? String) ?? (plist["Protocol"] as? String) ?? ""
            guard proto.uppercased() == "USB" else { continue }
            let whole = (plist["ParentWholeDisk"] as? String) ?? (plist["DeviceIdentifier"] as? String) ?? ""
            ejected[v.path] = Date()
            let name = rv.volumeName ?? v.lastPathComponent
            if whole.isEmpty || Inventory.status("/usr/sbin/diskutil", ["eject", "/dev/" + whole]) != 0 {
                Inventory.status("/usr/sbin/diskutil", ["unmountDisk", "force", whole.isEmpty ? v.path : "/dev/" + whole])
            }
            addAlert("usb", "Blocked a USB drive (\(name))")
            currentHelper?.post(Msg("notify").set("text", "USB drives are blocked on this Mac by your administrator. \"\(name)\" was ejected."))
        }
    }

    // MARK: screenshot history

    private func takeShotIfDue() {
        let p = currentPolicy
        guard p.shotMinutes > 0, let h = currentHelper else { return }
        guard Date().timeIntervalSince(lastShot) >= Double(p.shotMinutes * 60) - 15 else { return }
        lastShot = Date()
        guard let r = try? h.request(Msg("capture").set("w", 1280).set("q", 50), timeout: 20), !r.body.isEmpty else { return }
        store.saveShot(r.body)
    }
}
