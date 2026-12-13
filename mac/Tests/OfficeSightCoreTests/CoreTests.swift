import XCTest
@testable import OfficeSightCore

/// Proves the Mac code speaks exactly the same protocol as the Windows apps, using bytes the Windows code produced.
final class CoreTests: XCTestCase {
    func h(_ s: String) -> Data { Crypto.fromHex(s) }

    func testKeyDerivationMatchesWindows() {
        XCTAssertEqual(Crypto.hex(Crypto.deriveKey(Vectors.password)), Vectors.key)
    }

    func testMessageBytesMatchWindows() throws {
        let m = Msg()
        for (k, v) in Vectors.msgFields { m.set(k, v) }
        m.body = h(Vectors.msgBody)
        XCTAssertEqual(Crypto.hex(m.toBytes()), Vectors.msgBytes)

        let back = try Msg.fromBytes(h(Vectors.msgBytes))
        XCTAssertEqual(back.op, "hello")
        XCTAssertEqual(back.int("id"), 7)
        XCTAssertEqual(back.get("text"), "Grüße ✓ ünïcödé")
        XCTAssertEqual(back.get("long")?.count, 200)
        XCTAssertTrue(back.bool("flag"))
        XCTAssertEqual(back.double("half"), 0.5)
        XCTAssertEqual(Crypto.hex(back.body), Vectors.msgBody)
    }

    func testSessionKeysMatchWindows() {
        let key = h(Vectors.key)
        let client = SecureChannel.testChannel(key: key, cn: h(Vectors.cn), sn: h(Vectors.sn), isClient: true)
        let k = client.keysForTest
        XCTAssertEqual(Crypto.hex(k.sendEnc), Vectors.c2senc)
        XCTAssertEqual(Crypto.hex(k.sendMac), Vectors.c2smac)
        XCTAssertEqual(Crypto.hex(k.recvEnc), Vectors.s2cenc)
        XCTAssertEqual(Crypto.hex(k.recvMac), Vectors.s2cmac)
    }

    func testFrameMatchesWindowsAndOpens() throws {
        let key = h(Vectors.key)
        let client = SecureChannel.testChannel(key: key, cn: h(Vectors.cn), sn: h(Vectors.sn), isClient: true)
        let m = try Msg.fromBytes(h(Vectors.msgBytes))
        _ = try client.seal(Msg("auth"))                         // seq 0
        let frame = try client.seal(m, iv: h(Vectors.iv))       // seq 1
        XCTAssertEqual(Crypto.hex(frame), Vectors.frameSeq1)

        // The agent side reads the Windows-made frame (after a first frame, so seq = 1).
        let server = SecureChannel.testChannel(key: key, cn: h(Vectors.cn), sn: h(Vectors.sn), isClient: false)
        let first = try SecureChannel.testChannel(key: key, cn: h(Vectors.cn), sn: h(Vectors.sn), isClient: true).seal(Msg("auth"))
        _ = try server.open(first.dropFirst(4))
        let opened = try server.open(h(Vectors.frameSeq1).dropFirst(4))
        XCTAssertEqual(opened.get("text"), "Grüße ✓ ünïcödé")
    }

    func testTamperedOrReplayedFrameIsRejected() throws {
        let key = h(Vectors.key)
        let server = SecureChannel.testChannel(key: key, cn: h(Vectors.cn), sn: h(Vectors.sn), isClient: false)
        var bad = h(Vectors.frameSeq1).dropFirst(4)
        bad[bad.startIndex + 20] ^= 1
        XCTAssertThrowsError(try server.open(Data(bad)))
        // Right bytes, wrong sequence number (seq 0 expected): replay protection.
        XCTAssertThrowsError(try server.open(h(Vectors.frameSeq1).dropFirst(4)))
        // Wrong password.
        let other = SecureChannel.testChannel(key: Crypto.deriveKey("other"), cn: h(Vectors.cn), sn: h(Vectors.sn), isClient: false)
        XCTAssertThrowsError(try other.open(h(Vectors.frameSeq1).dropFirst(4)))
    }

    func testDirectoryListingMatchesWindows() throws {
        let list = try RemoteEntry.decode(h(Vectors.entries))
        XCTAssertEqual(list.count, 2)
        XCTAssertEqual(list[0].name, "Report é.pdf")
        XCTAssertFalse(list[0].isDir)
        XCTAssertEqual(list[0].size, 123456789012)
        XCTAssertTrue(list[1].isDir)
        XCTAssertNil(list[1].modified)
        XCTAssertEqual(Ticks.from(list[0].modified!), Vectors.entriesTicks)
        XCTAssertEqual(Crypto.hex(RemoteEntry.encode(list)), Vectors.entries)
    }

    func testReportAndPolicyMatchWindows() throws {
        let rm = try Msg.fromBytes(h(Vectors.reportBytes))
        let r = DayReport.fromMsg(rm)
        XCTAssertEqual(r.activeMinutes, 400)
        XCTAssertEqual(r.hours[9], 58)
        XCTAssertEqual(r.apps.first?.0, "Google Chrome")
        XCTAssertEqual(r.sites.first?.1, 15)
        XCTAssertEqual(Crypto.hex(r.toMsg().toBytes()), Vectors.reportBytes)

        let pm = try Msg.fromBytes(h(Vectors.policyBytes))
        let p = Policy.fromMsg(pm)
        XCTAssertEqual(p.blockedApps, ["whatsapp", "steam"])
        XCTAssertTrue(p.blockUsb)
        XCTAssertEqual(p.days, [1, 3, 5])
        XCTAssertEqual(Crypto.hex(p.toMsg("setpolicy").toBytes()), Vectors.policyBytes)
    }

    func testWorkHours() {
        var p = Policy()
        p.hoursOn = true; p.from = "22:00"; p.to = "06:00"; p.days = [1]
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: "UTC")!
        func d(_ day: Int, _ hour: Int) -> Date { cal.date(from: DateComponents(year: 2026, month: 12, day: day, hour: hour))! }
        XCTAssertTrue(p.blocksActive(d(14, 23), calendar: cal))   // Monday night
        XCTAssertTrue(p.blocksActive(d(15, 3), calendar: cal))    // after midnight, still Monday's shift
        XCTAssertFalse(p.blocksActive(d(14, 12), calendar: cal))
        XCTAssertFalse(p.blocksActive(d(16, 23), calendar: cal))
        XCTAssertTrue(Policy().blocksActive(d(14, 12), calendar: cal))
        XCTAssertEqual(Policy.cleanTime("9:05", "x"), "09:05")
        XCTAssertEqual(Policy.cleanTime("25:00", "x"), "x")
    }

    func testSitesAndApps() {
        XCTAssertEqual(Policy.splitSites("https://www.YouTube.com/watch\nfacebook.com, bad_site"), ["youtube.com", "facebook.com"])
        XCTAssertEqual(Policy.splitApps("WhatsApp.exe\n Steam \nSafari.app"), ["whatsapp", "steam", "safari"])
    }

    func testRemotePaths() {
        XCTAssertEqual(RemotePath.join("", "C:\\"), "C:\\")
        XCTAssertEqual(RemotePath.join("C:\\Users", "a.txt"), "C:\\Users\\a.txt")
        XCTAssertEqual(RemotePath.join("/Users/anna/", "x.pdf"), "/Users/anna/x.pdf")
        XCTAssertEqual(RemotePath.join("/", "Users"), "/Users")
        XCTAssertEqual(RemotePath.parent("C:\\Users"), "C:\\")
        XCTAssertEqual(RemotePath.parent("C:\\"), "")
        XCTAssertEqual(RemotePath.parent("/Users/anna"), "/Users")
        XCTAssertEqual(RemotePath.parent("/Users"), "/")
        XCTAssertEqual(RemotePath.parent("/"), "")
        XCTAssertEqual(RemotePath.fileName("C:\\a\\b.txt"), "b.txt")
        XCTAssertEqual(RemotePath.ext("report.final.PDF"), "PDF")
        XCTAssertEqual(RemotePath.ext(".bashrc"), "")
    }

    func testKnownComputersFileMatchesWindows() {
        let k = KnownPc.fromLine(Vectors.knownLine)
        XCTAssertNotNil(k)
        XCTAssertEqual(k?.machine, "RECEPTION-1")
        XCTAssertEqual(k?.isMac, true)
        XCTAssertEqual(k?.group, "Front desk")
        XCTAssertEqual(k?.toLine(), Vectors.knownLine)
        XCTAssertNil(KnownPc.fromLine("garbage"))
        XCTAssertTrue(WakeOnLan.isValid("A4-83-E7-12-34-56"))
        XCTAssertFalse(WakeOnLan.isValid("00:00:00:00:00:00"))
        XCTAssertFalse(WakeOnLan.isValid("zz:83:e7:12:34:56"))
    }

    func testComputersOnOtherWifiMatchWindows() {
        let k = KnownPc.fromLine(Vectors.knownLine)
        XCTAssertEqual(k?.aid.hasPrefix("m-"), true)
        XCTAssertEqual(k?.net, "192.168.0.x")
        XCTAssertEqual(k?.wifi, "Mayank")
        XCTAssertEqual(k?.isCallback, false)
        XCTAssertEqual(KnownPc(host: "id:w-1", port: 0).isCallback, true)
        XCTAssertEqual(NetInfo.routerTag(Vectors.routerMac), Vectors.routerTag)
        XCTAssertEqual(NetInfo.routerTag("0:83:e7:2:34:56"), NetInfo.routerTag("00-83-E7-02-34-56"))
        XCTAssertEqual(NetInfo.routerTag("00:00:00:00:00:00"), "")
        XCTAssertEqual(NetInfo.range("192.168.0.x#a1b2c3"), "192.168.0.x")
        XCTAssertEqual(String(decoding: Callback.preamble(aid: "w-abc-123", token: "-"), as: UTF8.self), Vectors.callbackLine)
        let a = Callback.parsePreamble("OCREV1 w-abc-123 -")
        XCTAssertEqual(a?.aid, "w-abc-123")
        XCTAssertNil(Callback.parsePreamble("OCREV1 bad id! -"))
        XCTAssertEqual(Callback.cleanHubs(["192.168.29.50", "bad host!", "PC.local:9000; 192.168.29.50:47812"]), ["192.168.29.50:47812", "pc.local:9000"])
        XCTAssertNil(Callback.parseHub("a:b:c"))
        XCTAssertEqual(NetInfo.label(ip: [10, 1, 2, 3], mask: [255, 255, 0, 0]), "10.1.0.0/16")
        XCTAssertEqual(NetInfo.label(ip: [192, 168, 0, 7], mask: [255, 255, 255, 0]), "192.168.0.x")
    }

    func testDiscoveryReply() {
        let s = DiscoveryReply.make(machine: "Anna's MacBook", user: "Anna", port: 47810, platform: "macos")
        let r = DiscoveryReply.parse(s, from: "192.168.1.9")
        XCTAssertEqual(r?.platform, "macos")
        XCTAssertEqual(r?.port, 47810)
        XCTAssertEqual(DiscoveryReply.parse("OCAGENT1|PC|u|47810", from: "1.2.3.4")?.platform, "windows")
        XCTAssertNil(DiscoveryReply.parse("junk", from: "1.2.3.4"))
    }

    /// A real encrypted connection over loopback: Mac admin code talking to Mac agent code.
    func testLoopbackHandshakeAndRequest() throws {
        let key = Crypto.deriveKey("loop-test")
        let listener = try StreamListener(port: 47990, bindAddress: "127.0.0.1")
        defer { listener.close() }
        let served = expectation(description: "served")
        Thread {
            guard let s = try? listener.accept(), let ch = try? SecureChannel.accept(s, key: key) else { return }
            try? ch.send(Msg("hello").set("machine", "LOOP").set("platform", "macos"))
            if let req = try? ch.receive() {
                let r = Msg("pong").set("id", req.get("id") ?? "")
                r.body = Data(repeating: 7, count: 300_000)
                try? ch.send(r)
            }
            served.fulfill()
            Thread.sleep(forTimeInterval: 0.5)
        }.start()
        let c = try AgentClient.connect(host: "127.0.0.1", port: 47990, key: key)
        XCTAssertEqual(c.machine, "LOOP")
        XCTAssertTrue(c.isMac)
        let r = try c.request(Msg("ping"))
        XCTAssertEqual(r.op, "pong")
        XCTAssertEqual(r.body.count, 300_000)
        wait(for: [served], timeout: 5)
        c.close()

        // Wrong password is reported as such.
        let l2 = try StreamListener(port: 47991, bindAddress: "127.0.0.1")
        defer { l2.close() }
        Thread { if let s = try? l2.accept() { _ = try? SecureChannel.accept(s, key: key); s.close() } }.start()
        XCTAssertThrowsError(try AgentClient.connect(host: "127.0.0.1", port: 47991, key: Crypto.deriveKey("wrong"))) { e in
            XCTAssertTrue(e is AuthError, "\(e)")
        }
    }
}
