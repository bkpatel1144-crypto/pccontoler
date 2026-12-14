package app.officesight.selftest

import app.officesight.core.Activity
import app.officesight.core.AgentClient
import app.officesight.core.AgentOptions
import app.officesight.core.AgentPlatform
import app.officesight.core.AgentServer
import app.officesight.core.Callback
import app.officesight.core.Capture
import app.officesight.core.Const
import app.officesight.core.Crypto
import app.officesight.core.DayReport
import app.officesight.core.DiscoveryClient
import app.officesight.core.DiscoveryReply
import app.officesight.core.Folders
import app.officesight.core.Msg
import app.officesight.core.NetInfo
import app.officesight.core.Policy
import app.officesight.core.RemotePath
import app.officesight.core.RemoteException
import app.officesight.core.Ticks
import java.io.File
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.system.exitProcess

/**
 * Two tools for testing OfficeSight from any computer with Java:
 *
 *   selftest HOST PORT UDPPORT PASSWORD [--platform P] [--files] [--hub-port N] [--hub-host H] [--outbox-file NAME] [--no-discovery] [--need-picture]
 *       The admin side: checks every request against an employee app (Windows, Mac or Android) in test mode.
 *   agent --password P [--port N] [--udp N] [--data DIR] [--hub HOST:PORT]
 *       A pretend phone that runs the real Android agent code (without screen and touch), for testing admin apps.
 *   rule HOST PORT PASSWORD block-app APP | block-site SITE | expect-alert TEXT | clear
 *       One step of a rules test, for scripts that open the blocked app or site on the device in between.
 */
fun main(args: Array<String>) {
    when (args.firstOrNull()) {
        "selftest" -> SelfTest.run(args.drop(1))
        "agent" -> FakeAgent.run(args.drop(1))
        "rule" -> RuleCheck.run(args.drop(1))
        else -> { println("usage: selftest HOST PORT UDPPORT PASSWORD [...] | agent --password P [...]"); exitProcess(2) }
    }
}

private fun value(args: List<String>, name: String): String? = args.indexOf(name).takeIf { it >= 0 && it + 1 < args.size }?.let { args[it + 1] }

object SelfTest {
    private var failures = 0

    class Fail(text: String) : Exception(text)

    private fun check(name: String, body: () -> String) {
        try {
            println("PASS  $name  —  ${body()}")
        } catch (e: Throwable) {
            failures++
            println("FAIL  $name  —  ${e.message ?: e.javaClass.simpleName}")
        }
    }

    private fun expect(ok: Boolean, why: () -> String) { if (!ok) throw Fail(why()) }

    private fun expectError(contains: String, body: () -> Unit): String {
        try { body() } catch (e: Exception) {
            val text = e.message ?: ""
            expect(text.lowercase().contains(contains.lowercase())) { "unexpected error: $text" }
            return text
        }
        throw Fail("no error")
    }

    fun run(args: List<String>) {
        if (args.size < 4) { println("usage: selftest HOST PORT UDPPORT PASSWORD [--platform P] [--files] [--hub-port N] [--hub-host H] [--outbox-file NAME] [--no-discovery] [--need-picture]"); exitProcess(2) }
        val host = args[0]
        val port = args[1].toInt()
        val udp = args[2].toInt()
        // "-" asks for the office password instead of taking it on the command line.
        val password = when (args[3]) {
            "-" -> { print("Office password: "); System.out.flush(); System.console()?.readPassword()?.let { String(it) } ?: readLine().orEmpty() }
            "-window" -> askInWindow() ?: run { println("No password given."); kotlin.system.exitProcess(2) }
            else -> args[3]
        }
        val platform = value(args, "--platform") ?: "android"
        val withFiles = "--files" in args
        // The address the device uses to reach this test's admin side (10.0.2.2 from an Android emulator).
        val hubHost = value(args, "--hub-host") ?: "127.0.0.1"
        val key = Crypto.deriveKey(password)
        var client: AgentClient? = null

        check("Wrong password is refused") {
            expectError("wrong") { AgentClient.connect(host, port, Crypto.deriveKey(password + "x")) }
        }
        check("Connect and hello") {
            val c = AgentClient.connect(host, port, key)
            client = c
            expect(c.platform == platform) { "platform ${c.platform}" }
            expect(c.hello["v"] == Const.VERSION) { "version ${c.hello["v"]}" }
            expect(c.machine.isNotEmpty()) { "no machine name" }
            expect(Callback.isValidId(c.agentId)) { "bad id ${c.agentId}" }
            "machine=${c.machine} os=${c.hello["os"]} screen=${c.hello["sw"]}x${c.hello["sh"]} id=${c.agentId}"
        }
        val c = client ?: run { println("Cannot continue without a connection"); exitProcess(1) }

        check("Ping") { expect(c.request(Msg("ping")).op == "pong") { "no pong" }; "pong" }

        value(args, "--hub-port")?.toIntOrNull()?.let { hubPort ->
            check("Device on another Wi-Fi connects to the admin") {
                val aid = c.agentId
                expect(c.hello["via"] == "direct") { "hello has no via" }
                ServerSocket().use { l ->
                    l.reuseAddress = true
                    l.bind(InetSocketAddress(InetAddress.getByName("0.0.0.0"), hubPort))
                    l.soTimeout = 75_000   // the agent waits longer between tries while nobody answers
                    val s: Socket = try { l.accept() } catch (e: Exception) { throw Fail("it didn't connect") }
                    s.soTimeout = 10_000
                    val arrival = Callback.readPreamble(s.getInputStream()) ?: run { s.close(); throw Fail("bad first line") }
                    expect(arrival.aid == aid && arrival.token == "-") { "first line ${arrival.aid} ${arrival.token}" }
                    val rc = AgentClient.fromCallback(s, key)
                    try {
                        expect(rc.agentId == aid) { "id differs" }
                        expect(rc.hello["via"] == "callback") { "via ${rc.hello["via"]}" }
                        expect(rc.request(Msg("ping")).op == "pong") { "no pong" }
                        val status = rc.request(Msg("status"), 15_000)
                        expect(status["net"] == c.hello["net"]) { "status has no network" }
                        val h = rc.request(Msg("hubs").set("list", "$hubHost:$hubPort"))
                        expect(h.int("n") == 1) { "hubs not taken" }
                        rc.post(Msg("bye").set("retry", 10))
                    } finally { rc.close() }
                }
                "network ${NetInfo.range(c.hello["net"] ?: "")}"
            }
        }

        check("Device details") {
            val m = c.request(Msg("info"), 40_000)
            expect(m["platform"] == platform) { "platform ${m["platform"]}" }
            expect(m.int("cores") > 0 && m.int("ramMB") > 0) { "cores/ram missing: $m" }
            "${m["os"]} | ${m["model"]} | ${m["cpu"]} x${m.int("cores")} | ${m.int("ramMB")} MB | disk ${m.int("diskFreeGB")}/${m.int("diskGB")} GB | battery ${m["battery"]}"
        }
        check("Rules round trip") {
            val before = Policy.fromMsg(c.request(Msg("getpolicy")))
            val p = Policy(blockedApps = listOf("chess", "com.example.game"), blockedSites = listOf("youtube.com"), hoursOn = true,
                from = "22:00", to = "06:00", days = listOf(1, 3, 5), version = Ticks.utcNow())
            c.request(p.toMsg("setpolicy"))
            val back = Policy.fromMsg(c.request(Msg("getpolicy")))
            expect(back == p) { "policy differs: $back vs $p" }
            // Put the device's own rules back (a newer version, so the admin apps don't overwrite them with the test rules).
            c.request(before.copy(version = Ticks.utcNow()).toMsg("setpolicy"))
            expect(Policy.fromMsg(c.request(Msg("getpolicy"))).copy(version = 0) == before.copy(version = 0)) { "rules not restored" }
            back.hoursText
        }
        check("Report for today") {
            val r = DayReport.fromMsg(c.request(Msg("report").set("date", SimpleDateFormat("yyyy-MM-dd", Locale.ROOT).format(Date()))))
            "working ${r.activeMinutes}m idle ${r.idleMinutes}m, top app ${r.apps.firstOrNull()?.first ?: "-"}"
        }
        check("Bad report date and screenshot name are refused") {
            expectError("date") { c.request(Msg("report").set("date", "../../etc")) }
            expectError("name") { c.request(Msg("shot").set("date", "2026-01-01").set("name", "../key")) }
        }
        check(if (platform == "android") "Restart is refused (phones can't be restarted remotely)" else "Restart refused in test mode") {
            // A real phone refuses because Android doesn't allow it; a computer or emulator under test refuses in test mode.
            val e = expectError("") { c.request(Msg("power").set("a", "restart")) }
            expect(e.contains("test mode") || e.contains("restarted")) { "unexpected answer: $e" }
            e
        }
        check("Open website refuses non-web addresses") {
            for (bad in listOf("file:///etc/passwd", "javascript:alert(1)", "ftp://x.com", "", "http://", "smb://server/share")) {
                expectError("http") { c.request(Msg("open").set("url", bad)) }
            }
            "6 of 6 refused"
        }
        check("Inbox and alerts can be read") {
            val i = c.request(Msg("inbox"))
            val a = c.request(Msg("alerts"))
            "inbox ${i.body.size} bytes, alerts ${a.body.size} bytes"
        }
        if ("--no-discovery" !in args) check("Discovery answers with the platform") {
            val got = CountDownLatch(1)
            var reply: DiscoveryReply? = null
            val d = DiscoveryClient(udp) { r -> if (reply == null && r.port == port) { reply = r; got.countDown() } }
            d.addTarget(host)
            d.scanNow()
            got.await(8, TimeUnit.SECONDS)
            d.stop()
            val r = reply ?: throw Fail("no reply")
            expect(r.platform == platform) { "reply $r" }
            "${r.machine} / ${r.platform} / tcp ${r.port}"
        }
        check("Status") {
            val m = c.request(Msg("status"))
            expect(m.bool("signedIn")) { "signedIn=0" }
            "user=${m["user"]} app=${m["app"]} idle=${m["idle"]}s"
        }
        check("Screen frame") {
            val m = c.request(Msg("frame").set("w", 640).set("q", 50), 20_000)
            if (m.body.isEmpty() && "--need-picture" in args) throw Fail("no picture: ${m["note"]}")
            if (m.body.isEmpty()) return@check "no picture (${m["note"] ?: "not allowed on this device"}), answered correctly"
            expect(m.body.size > 2 && m.body[0] == 0xFF.toByte() && m.body[1] == 0xD8.toByte()) { "not a JPEG" }
            "${m.int("w")}x${m.int("h")}, ${m.body.size / 1024} KB"
        }
        check("View and control modes, touch and keys") {
            c.request(Msg("mode").set("m", "view"))
            c.request(Msg("mode").set("m", "control"))
            c.post(Msg("mouse").set("x", 0.5).set("y", 0.5).set("a", "move").set("b", "left"))
            c.post(Msg("key").set("vk", 0x41).set("down", true))
            c.post(Msg("key").set("vk", 0x41).set("down", false))
            c.request(Msg("mode").set("m", "none"))
            "ok"
        }
        check("Message and lock round trip") {
            c.request(Msg("msg").set("text", "OfficeSight self-test: you can ignore this message."))
            c.request(Msg("lock").set("on", true))
            c.request(Msg("lock").set("on", false))
            "ok"
        }

        if (withFiles) {
            var desktop = ""
            var outbox = ""
            check("Employee folders") {
                val m = c.request(Msg("paths"))
                desktop = m["desktop"] ?: ""
                outbox = m["outbox"] ?: ""
                val sep = if (platform == "windows") "\\" else "/"
                expect(m["sep"] == sep && (desktop.startsWith("/") || platform == "windows")) { "paths ${m.fields}" }
                desktop
            }
            check("List storage and a folder") {
                val roots = c.list("", true)
                expect(roots.isNotEmpty()) { "no storage" }
                val first = c.list(roots[0].name, true)
                "${roots.joinToString { it.name }}; ${first.size} entries in ${roots[0].name}"
            }
            check("Upload + download 3.5 MB, byte-for-byte") {
                val tmp = File.createTempFile("os-selftest", ".bin")
                val back = File.createTempFile("os-selftest-back", ".bin")
                try {
                    tmp.writeBytes(Crypto.random(3_500_000))
                    val remote = RemotePath.join(RemotePath.join(desktop, Const.FROM_ADMIN), "OfficeSight selftest.bin")
                    val saved = c.upload(tmp, remote)
                    c.download(saved, back)
                    expect(tmp.readBytes().contentEquals(back.readBytes())) { "bytes differ" }
                    val again = c.upload(tmp, remote)
                    expect(again != saved) { "second upload overwrote the first" }
                    "ok; second copy saved as ${RemotePath.fileName(again)}"
                } finally { tmp.delete(); back.delete() }
            }
            value(args, "--outbox-file")?.let { name ->
                check("Collect from Send to Admin") {
                    val list = c.list(outbox, true)
                    expect(list.any { it.name == name }) { "$name not listed in $outbox" }
                    c.request(Msg("outdone").set("name", name))
                    val sent = c.list(RemotePath.join(outbox, "Sent"), true)
                    expect(sent.any { it.name == name }) { "not moved to Sent" }
                    "moved to Sent"
                }
            }
            check("Missing file gives a clear error") {
                expectError("exist") { c.request(Msg("get").set("path", "/does-not-exist/nothing.txt").set("off", 0).set("len", 100).set("user", true)) }
            }
        }

        c.close()
        println(if (failures == 0) "ALL PASSED" else "$failures FAILED")
        exitProcess(if (failures == 0) 0 else 1)
    }
}

/** A pretend Android phone: the real agent code with a folder instead of storage and a grey picture instead of a screen. */
object FakeAgent {
    fun run(args: List<String>) {
        val password = value(args, "--password") ?: run { println("--password needed"); exitProcess(2) }
        // Paths start with "/" like on a phone (on Windows they land on the current drive).
        val data = File(value(args, "--data") ?: "/officesight-test-phone/data")
        val storage = File(value(args, "--storage") ?: "/officesight-test-phone/storage").apply { mkdirs() }
        val platform = object : AgentPlatform {
            override val platform = "android"
            override fun machineName() = "Test phone"
            override fun osText() = "Android 15 (test)"
            override fun primaryMac() = ""
            override fun machineId() = "a-test-0123456789abcdef-00c0ffee"
            override fun userName() = "Tester"
            override fun screenSize() = 1080 to 2400
            override fun network() = NetInfo.current("Test Wi-Fi")
            override fun activity() = Activity(5, "Chrome", "example.com", true)
            override fun capture(maxWidth: Int, quality: Int): Capture {
                val w = minOf(maxWidth, 540)
                val h = w * 2400 / 1080
                val img = java.awt.image.BufferedImage(w, h, java.awt.image.BufferedImage.TYPE_INT_RGB)
                val g = img.createGraphics(); g.color = java.awt.Color(60, 60, 64); g.fillRect(0, 0, w, h); g.dispose()
                val out = java.io.ByteArrayOutputStream()
                javax.imageio.ImageIO.write(img, "jpg", out)
                return Capture(out.toByteArray(), w, h)
            }
            override fun info() = Msg("info").set("platform", "android").set("os", osText()).set("osBuild", "test").set("model", "Test phone")
                .set("cpu", "test").set("cores", Runtime.getRuntime().availableProcessors()).set("ramMB", 4096).set("diskGB", 64).set("diskFreeGB", 32)
                .set("uptimeMin", 1).set("ips", network().ip).set("macs", "").set("battery", 80).set("user", userName()).set("machine", machineName()).set("v", Const.VERSION)
            override fun openUrl(url: String) = println("open $url")
            override fun showMessage(text: String) = println("message: $text")
            override fun notify(text: String) = println("notify: $text")
            override fun setMode(mode: String) = println("mode: $mode")
            override fun setLock(on: Boolean) = println("lock: $on")
            override fun input(m: Msg) = println("input: $m")
            override fun power(action: String) = throw RemoteException("Phones can't be restarted from the admin app.")
            override fun folders(): Folders {
                val base = roots()[0] + "/Download/OfficeSight"
                val f = Folders(base, "$base/${Const.FROM_ADMIN}", "$base/${Const.OUTBOX}")
                File(f.fromAdmin).mkdirs(); File(f.outbox).mkdirs()
                return f
            }
            override fun roots() = listOf(value(args, "--storage") ?: "/officesight-test-phone/storage")
            override fun filesDeniedHint() = ""
            override fun policyChanged(p: Policy) = println("rules: ${p.hoursText}, apps ${p.blockedApps}, sites ${p.blockedSites}")
            override fun fileArrived(path: String) = println("file arrived: $path")
            override fun fileCollected(name: String) = println("file collected: $name")
        }
        val hub = value(args, "--hub")
        val server = AgentServer(platform, data, Crypto.deriveKey(password), AgentOptions(
            test = true,
            port = value(args, "--port")?.toInt() ?: Const.TCP_PORT,
            udpPort = value(args, "--udp")?.toInt() ?: Const.UDP_PORT,
            hubs = listOfNotNull(hub),
        ))
        server.start()
        println("Pretend phone running on port ${value(args, "--port") ?: Const.TCP_PORT}, files in ${storage.path}")
        Thread.sleep(Long.MAX_VALUE)
    }
}

/** Asks for the office password in a small window, so it never appears on a command line or in a log. */
private fun askInWindow(): String? {
    val field = javax.swing.JPasswordField(20)
    val panel = javax.swing.JPanel(java.awt.BorderLayout(0, 8)).apply {
        add(javax.swing.JLabel("Type the office password you set on the phone:"), java.awt.BorderLayout.NORTH)
        add(field, java.awt.BorderLayout.CENTER)
    }
    val frame = javax.swing.JFrame("OfficeSight phone check").apply { isUndecorated = true; isVisible = true; setLocationRelativeTo(null); isAlwaysOnTop = true }
    val pane = javax.swing.JOptionPane(panel, javax.swing.JOptionPane.PLAIN_MESSAGE, javax.swing.JOptionPane.OK_CANCEL_OPTION)
    val dialog = pane.createDialog(frame, "OfficeSight phone check")
    dialog.isAlwaysOnTop = true
    dialog.addWindowFocusListener(object : java.awt.event.WindowAdapter() {
        override fun windowGainedFocus(e: java.awt.event.WindowEvent?) { field.requestFocusInWindow() }
    })
    dialog.isVisible = true
    val ok = pane.value == javax.swing.JOptionPane.OK_OPTION
    dialog.dispose(); frame.dispose()
    return if (ok) String(field.password).takeIf { it.isNotEmpty() } else null
}

/** Steps of a rules test; the script that calls it opens the blocked app or site on the device in between. */
object RuleCheck {
    fun run(args: List<String>) {
        if (args.size < 4) { println("usage: rule HOST PORT PASSWORD block-app APP | block-site SITE | expect-alert TEXT | clear"); exitProcess(2) }
        val c = AgentClient.connect(args[0], args[1].toInt(), Crypto.deriveKey(args[2]))
        val what = args.getOrNull(4) ?: ""
        try {
            when (args[3]) {
                "block-app" -> c.request(Policy(blockedApps = listOf(what.lowercase()), version = Ticks.utcNow()).toMsg("setpolicy"))
                "block-site" -> c.request(Policy(blockedSites = Policy.splitSites(what), version = Ticks.utcNow()).toMsg("setpolicy"))
                "clear" -> c.request(Policy(version = Ticks.utcNow()).toMsg("setpolicy"))
                "expect-alert" -> {
                    val lines = String(c.request(Msg("alerts")).body, Charsets.UTF_8).split('\n').filter { it.isNotBlank() }
                    val hit = lines.firstOrNull { it.lowercase().contains(what.lowercase()) }
                    if (hit == null) { println("FAIL  no alert containing '$what' (alerts: ${lines.joinToString(" / ")})"); exitProcess(1) }
                    println("PASS  alert: ${hit.replace('\t', ' ')}")
                }
                else -> { println("unknown step ${args[3]}"); exitProcess(2) }
            }
            if (args[3] != "expect-alert") println("PASS  ${args[3]} $what")
        } finally { c.close() }
        exitProcess(0)
    }
}
