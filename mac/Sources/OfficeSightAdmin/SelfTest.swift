import AppKit
import Foundation
import OfficeSightCore

/// `OfficeSight Admin --selftest HOST PORT UDPPORT PASSWORD [--helper] [--hub-port N] [--platform macos|android]`
/// End-to-end check against an agent started with `service --test` (and optionally `helper --test`), used by CI.
enum SelfTest {
    static var failures = 0

    static func check(_ name: String, _ body: () throws -> String) {
        do {
            let detail = try body()
            print("PASS  \(name)  —  \(detail)")
        } catch {
            failures += 1
            print("FAIL  \(name)  —  \(error.localizedDescription)")
        }
    }

    struct Fail: Error, LocalizedError {
        let text: String
        init(_ t: String) { text = t }
        var errorDescription: String? { text }
    }

    static func expect(_ ok: Bool, _ why: @autoclosure () -> String) throws {
        if !ok { throw Fail(why()) }
    }

    static func expectError(_ body: () throws -> Void, contains: String) throws -> String {
        do { try body() } catch {
            let text = error.localizedDescription
            try expect(contains.isEmpty || text.lowercased().contains(contains.lowercased()), "unexpected error: \(text)")
            return text
        }
        throw Fail("no error")
    }

    static func run(_ args: [String]) -> Never {
        setvbuf(stdout, nil, _IOLBF, 0)
        guard args.count >= 4, let port = UInt16(args[1]), let udp = UInt16(args[2]) else {
            print("usage: --selftest HOST PORT UDPPORT PASSWORD [--helper] [--hub-port N]")
            exit(2)
        }
        let host = args[0], password = args[3], withHelper = args.contains("--helper")
        // The kind of device under test: this Mac's agent (default) or a phone (the pretend phone from android/selftest).
        let platform = args.firstIndex(of: "--platform").flatMap { $0 + 1 < args.count ? args[$0 + 1] : nil } ?? "macos"
        let phone = platform == "android"
        let key = Crypto.deriveKey(password)
        var client: AgentClient?

        check("Wrong password is refused") {
            try expectError({ _ = try AgentClient.connect(host: host, port: port, key: Crypto.deriveKey(password + "x")) }, contains: "wrong")
        }
        check("Connect and hello") {
            let c = try AgentClient.connect(host: host, port: port, key: key)
            client = c
            try expect(c.platform == platform, "platform \(c.platform)")
            try expect(c.hello.get("v") == Const.version, "version \(c.hello.get("v") ?? "")")
            try expect(!c.machine.isEmpty, "no machine name")
            return "machine=\(c.machine) os=\(c.hello.get("os") ?? "") mac=\(c.hello.get("mac") ?? "")"
        }
        guard let c = client else { print("Cannot continue without a connection"); exit(1) }

        check("Ping") { try expect(try c.request(Msg("ping")).op == "pong", "no pong"); return "pong" }
        if let i = args.firstIndex(of: "--hub-port"), i + 1 < args.count, let hubPort = UInt16(args[i + 1]) {
            check("Computer on another Wi-Fi connects to the admin") {
                let aid = c.agentId
                try expect(Callback.isValidId(aid) && aid.hasPrefix(phone ? "a-" : "m-"), "id \(aid)")
                try expect(!(c.hello.get("net") ?? "").isEmpty && c.hello.get("via") == "direct", "hello has no network")
                let l = try StreamListener(port: hubPort, bindAddress: "127.0.0.1")
                defer { l.close() }
                let got = Box<StreamSocket?>(nil)
                let done = DispatchSemaphore(value: 0)
                Thread { got.value = try? l.accept(); done.signal() }.start()
                // The agent waits longer between tries while nobody answers, so allow it up to 75 seconds.
                guard done.wait(timeout: .now() + 75) == .success, let s = got.value else { throw Fail("it didn't connect") }
                s.setTimeouts(receive: 10, send: 10)
                guard let arrival = Callback.readPreamble(s) else { s.close(); throw Fail("bad first line") }
                try expect(arrival.aid == aid && arrival.token == "-", "first line \(arrival.aid) \(arrival.token)")
                let rc = try AgentClient.fromCallback(s, key: key)
                defer { rc.close() }
                try expect(rc.agentId == aid, "id differs")
                try expect(rc.hello.get("via") == "callback", "via \(rc.hello.get("via") ?? "")")
                try expect(rc.hello.get("net") == c.hello.get("net"), "network differs")
                try expect(try rc.request(Msg("ping")).op == "pong", "no pong")
                let status = try rc.request(Msg("status"), timeout: 15)
                try expect(status.get("net") == c.hello.get("net"), "status has no network")
                let h = try rc.request(Msg("hubs").set("list", "127.0.0.1:\(hubPort)"))
                try expect(h.int("n") == 1, "hubs not taken")
                rc.post(Msg("bye").set("retry", 10))
                return "network \(NetInfo.range(rc.hello.get("net") ?? ""))" + ((rc.hello.get("wifi") ?? "").isEmpty ? "" : " (\(rc.hello.get("wifi")!))")
            }
        }
        check("PC details") {
            let m = try c.request(Msg("info"), timeout: 40)
            try expect(m.get("platform") == platform, "platform")
            try expect(m.int("cores") > 0 && m.int("ramMB") > 0, "cores/ram missing")
            return "\(m.get("os") ?? "") | \(m.get("model") ?? "") | \(m.get("cpu") ?? "") x\(m.int("cores")) | \(m.int("ramMB")) MB | disk \(m.int("diskFreeGB"))/\(m.int("diskGB")) GB"
        }
        check("Rules round trip") {
            var p = Policy()
            p.blockedApps = ["chess", "com.example.game"]
            p.blockedSites = ["youtube.com"]
            p.hoursOn = true
            p.from = "22:00"; p.to = "06:00"; p.days = [1, 3, 5]
            p.version = Ticks.utcNow()
            _ = try c.request(p.toMsg("setpolicy"))
            let back = Policy.fromMsg(try c.request(Msg("getpolicy")))
            try expect(back == p, "policy differs: \(back) vs \(p)")
            return back.hoursText
        }
        check("Report for today") {
            let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyy-MM-dd"
            let r = DayReport.fromMsg(try c.request(Msg("report").set("date", f.string(from: Date()))))
            return "working \(r.activeMinutes)m idle \(r.idleMinutes)m"
        }
        check("Bad report date and screenshot name are refused") {
            _ = try expectError({ _ = try c.request(Msg("report").set("date", "../../etc")) }, contains: "date")
            return try expectError({ _ = try c.request(Msg("shot").set("date", "2026-01-01").set("name", "../key")) }, contains: "name")
        }
        check("Restart refused in test mode") {
            // A real phone refuses because Android doesn't allow it; a device in test mode refuses because of test mode.
            let e = try expectError({ _ = try c.request(Msg("power").set("a", "restart")) }, contains: "")
            try expect(e.contains("test mode") || (phone && e.contains("restarted")), "unexpected answer: \(e)")
            return e
        }
        check("Open website refuses non-web addresses") {
            for bad in ["file:///etc/passwd", "javascript:alert(1)", "ftp://x.com", "", "http://", "smb://server/share"] {
                _ = try expectError({ _ = try c.request(Msg("open").set("url", bad)) }, contains: "http")
            }
            return "6 of 6 refused"
        }
        check("Inbox and alerts are empty") {
            let i = try c.request(Msg("inbox")), a = try c.request(Msg("alerts"))
            try expect(i.body.isEmpty && a.body.isEmpty, "not empty")
            return "ok"
        }
        check("Discovery answers with the platform") {
            let d = try DiscoveryClient(agentPort: udp)
            let got = DispatchSemaphore(value: 0)
            let box = Box<DiscoveryReply?>(nil)
            d.onFound = { r in if box.value == nil { box.value = r; got.signal() } }
            d.addTarget(host)
            d.scanNow()
            _ = got.wait(timeout: .now() + 8)
            d.stop()
            guard let r = box.value else { throw Fail("no reply") }
            try expect(r.platform == platform && r.port == port, "reply \(r)")
            return "\(r.machine) / \(r.platform) / tcp \(r.port)"
        }

        if withHelper {
            Thread.sleep(forTimeInterval: 2)
            check("Status with someone signed in") {
                let m = try c.request(Msg("status"))
                try expect(m.bool("signedIn") || phone, "signedIn=0")
                return "user=\(m.get("user") ?? "") app=\(m.get("app") ?? "")"
            }
            check("Screen frame") {
                let m = try c.request(Msg("frame").set("w", 640).set("q", 50), timeout: 20)
                if m.body.isEmpty { return "no picture (\(m.get("note") ?? "no permission on this machine")), answered correctly" }
                try expect(NSImage(data: m.body) != nil, "not a picture")
                return "\(m.int("w"))x\(m.int("h")), \(m.body.count / 1024) KB"
            }
            var desktop = ""
            check("Employee folders") {
                let m = try c.request(Msg("paths"))
                desktop = m.get("desktop") ?? ""
                try expect(m.get("sep") == "/" && desktop.hasPrefix("/"), "paths \(m.fields)")
                return desktop
            }
            check("List disks and a folder") {
                let roots = try c.list("", asUser: true)
                try expect(phone ? !roots.isEmpty : roots.contains { $0.name == "/" }, "no roots")
                let folder = phone ? desktop : "/Applications"
                let home = try c.list(folder, asUser: true)
                return "\(roots.count) roots, \(home.count) entries in \(folder)"
            }
            check("Upload + download 3.5 MB, byte-for-byte") {
                let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("os-selftest-\(UUID().uuidString)")
                try FileManager.default.createDirectory(at: tmp, withIntermediateDirectories: true)
                defer { try? FileManager.default.removeItem(at: tmp) }
                let src = tmp.appendingPathComponent("upload.bin")
                try Crypto.random(3_500_000).write(to: src)
                let remote = RemotePath.join(RemotePath.join(desktop, Const.fromAdminFolder), "OfficeSight selftest.bin")
                let saved = try c.upload(src, to: remote, asUser: true)
                let back = tmp.appendingPathComponent("back.bin")
                try c.download(saved, to: back, asUser: true)
                try expect(try Data(contentsOf: src) == Data(contentsOf: back), "bytes differ")
                let again = try c.upload(src, to: remote, asUser: true)
                try expect(again != saved, "second upload overwrote the first")
                try? FileManager.default.removeItem(atPath: saved)
                try? FileManager.default.removeItem(atPath: again)
                return "ok; second copy saved as \((again as NSString).lastPathComponent)"
            }
            check("Collect from Send to Admin") {
                let outbox = RemotePath.join(desktop, Const.outboxFolder)
                let name = "selftest-\(Int(Date().timeIntervalSince1970)).txt"
                try Data("hello".utf8).write(to: URL(fileURLWithPath: RemotePath.join(outbox, name)))
                let list = try c.list(outbox, asUser: true)
                try expect(list.contains { $0.name == name }, "file not listed")
                _ = try c.request(Msg("outdone").set("name", name))
                try expect(FileManager.default.fileExists(atPath: RemotePath.join(RemotePath.join(outbox, "Sent"), name)), "not moved to Sent")
                return "moved to Sent"
            }
            check("Missing file gives a clear error") {
                try expectError({ _ = try c.request(Msg("get").set("path", "/does-not-exist/nothing.txt").set("off", 0).set("len", 100).set("user", true)) }, contains: "exist")
            }
            check("View and control modes") {
                _ = try c.request(Msg("mode").set("m", "view"))
                _ = try c.request(Msg("mode").set("m", "control"))
                c.post(Msg("mouse").set("x", 0.5).set("y", 0.5).set("a", "move").set("b", "left"))
                _ = try c.request(Msg("mode").set("m", "none"))
                return "ok"
            }
            check("Message and lock round trip") {
                _ = try c.request(Msg("lock").set("on", true))
                _ = try c.request(Msg("lock").set("on", false))
                return "ok"
            }
        } else {
            check("Frame with nobody signed in") {
                let m = try c.request(Msg("frame").set("w", 480).set("q", 50))
                try expect(!m.bool("signedIn") && m.body.isEmpty, "expected signed out")
                return "signedIn=0, empty picture"
            }
            check("File access needs someone signed in") {
                try expectError({ _ = try c.list("/", asUser: true) }, contains: "signed in")
            }
        }

        c.close()
        print(failures == 0 ? "ALL PASSED" : "\(failures) FAILED")
        exit(failures == 0 ? 0 : 1)
    }
}
