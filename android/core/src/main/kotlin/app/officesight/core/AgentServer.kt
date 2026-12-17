package app.officesight.core

import java.io.File
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URI
import java.util.Date
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit

/** What the employee is doing right now. */
data class Activity(val idleSeconds: Int, val app: String, val title: String, val screenOn: Boolean)

/** A screen picture: JPEG bytes (null when it can't be taken now; [note] says why), and its size. */
class Capture(val jpeg: ByteArray?, val w: Int, val h: Int, val note: String = "")

/** Folders the admin uses on this device: the employee's main folder, "From Admin" and "Send to Admin". */
data class Folders(val desktop: String, val fromAdmin: String, val outbox: String)

/** The device-specific half of the employee app: screen, touch, files, notices. The Android app implements it. */
interface AgentPlatform {
    val platform: String
    fun machineName(): String
    fun osText(): String
    fun primaryMac(): String
    fun machineId(): String
    fun userName(): String
    fun screenSize(): Pair<Int, Int>
    fun network(): NetInfo
    fun activity(): Activity
    fun capture(maxWidth: Int, quality: Int): Capture
    fun info(): Msg
    fun openUrl(url: String)
    fun showMessage(text: String)
    fun notify(text: String)
    /** "view", "control" or "none": drives the notice the employee always sees while the admin watches. */
    fun setMode(mode: String)
    fun setLock(on: Boolean)
    fun input(m: Msg)
    /** Restart and the like; throw [RemoteException] with a clear reason when the device can't do it. */
    fun power(action: String)
    fun folders(): Folders
    fun roots(): List<String>
    fun filesDeniedHint(): String
    fun policyChanged(p: Policy)
    fun fileArrived(path: String)
    fun fileCollected(name: String)
}

class AgentOptions(
    val test: Boolean = false,
    val port: Int = Const.TCP_PORT,
    val udpPort: Int = Const.UDP_PORT,
    val bind: String? = null,
    val hubs: List<String> = emptyList(),
)

/**
 * The network side of the employee app: answers the admin apps (same protocol as the Windows and Mac agents),
 * answers discovery, connects out to admin apps on other Wi-Fi networks, keeps the activity log and screenshots.
 */
class AgentServer(private val p: AgentPlatform, dataDir: File, private val key: ByteArray, private val opt: AgentOptions = AgentOptions()) {
    val store = AgentStore(dataDir)
    val inbox = TextQueue()
    val alerts = TextQueue()
    private val files = FileAccess({ p.roots() }, p.filesDeniedHint())
    private val lock = Any()
    private val modes = HashMap<Int, String>()
    private val guard = ConnectionGuard()
    private var shownMode = "none"
    private var locked = File(dataDir, "locked").exists()   // a restart must not unlock the screen
    private var policy = Policy.load(store.policyFile)
    private var lastShot = 0L
    private var nextConn = 0
    private val connHubs = HashMap<Int, String>()
    private val hubStates = HashMap<String, HubState>()
    private val hubsFile = File(dataDir, "hubs.txt")
    @Volatile private var stopped = false
    private var tcp: ServerSocket? = null
    private var udp: DatagramSocket? = null
    private val openSockets = HashSet<Socket>()
    private var timers: ScheduledExecutorService? = null
    @Volatile var onAdminsChanged: ((Int) -> Unit)? = null
    private var admins = 0

    private class HubState { var active = false; var nextTry = 0L; var byeUntil = 0L; var failures = 0 }

    val currentPolicy: Policy get() = synchronized(lock) { policy }
    val isLocked: Boolean get() = synchronized(lock) { locked }
    val mode: String get() = synchronized(lock) { shownMode }
    val connectedAdmins: Int get() = synchronized(lock) { admins }

    fun start() {
        store.audit("OfficeSight started (version ${Const.VERSION})")
        p.policyChanged(currentPolicy)
        p.setLock(isLocked)
        thread("tcp") { tcpLoop() }
        thread("discovery") { discoveryLoop() }
        thread("callback") { callbackLoop() }
        val t = Executors.newSingleThreadScheduledExecutor { r -> Thread(r, "OfficeSight timers").apply { isDaemon = true } }
        timers = t
        t.scheduleWithFixedDelay({ safe { recordMinute() } }, 60 - (System.currentTimeMillis() / 1000 % 60), 60, TimeUnit.SECONDS)
        t.scheduleWithFixedDelay({ safe { takeShotIfDue() } }, 20, 30, TimeUnit.SECONDS)
        t.scheduleWithFixedDelay({ safe { store.pruneActivity(); store.pruneShots(currentPolicy.keepDays) } }, 30, 3600, TimeUnit.SECONDS)
    }

    fun stop() {
        stopped = true
        timers?.shutdownNow()
        try { tcp?.close() } catch (_: Exception) {}
        try { udp?.close() } catch (_: Exception) {}
        synchronized(openSockets) { openSockets.forEach { try { it.close() } catch (_: Exception) {} }; openSockets.clear() }
    }

    private fun safe(body: () -> Unit) = try { body() } catch (_: Throwable) {}

    private fun thread(name: String, body: () -> Unit) = Thread({ safe(body) }, "OfficeSight $name").apply { isDaemon = true }.start()

    private fun sleep(ms: Long) = try { Thread.sleep(ms) } catch (_: InterruptedException) {}

    // ---------- admin connections ----------

    private fun tcpLoop() {
        var l: ServerSocket? = null
        while (l == null && !stopped) {
            try {
                l = ServerSocket().apply { reuseAddress = true; bind(InetSocketAddress(opt.bind?.let { InetAddress.getByName(it) }, opt.port), 50) }
            } catch (e: Exception) {
                store.audit("Could not open TCP port ${opt.port}: ${e.message}. Trying again.")
                sleep(10_000)
            }
        }
        tcp = l ?: return
        val slots = Semaphore(64)
        while (!stopped) {
            val s = try { l.accept() } catch (e: Exception) { if (stopped) return; sleep(200); continue }
            val from = s.remoteText()
            if (!guard.tryEnter(from)) { try { s.close() } catch (_: Exception) {}; continue }
            if (!slots.tryAcquire()) { guard.leave(from); try { s.close() } catch (_: Exception) {}; continue }
            val id = synchronized(lock) { ++nextConn }
            thread("admin $id") { try { serve(s, id, null) } finally { slots.release(); guard.leave(from) } }
        }
    }

    /** Serves one admin connection. Returns true when the admin proved the office password. */
    private fun serve(s: Socket, connId: Int, hub: String?): Boolean {
        val ip = s.remoteText()
        synchronized(openSockets) { openSockets.add(s) }
        if (hub != null) synchronized(lock) { connHubs[connId] = hub }
        try {
            val ch = try { SecureChannel.accept(s, key) } catch (e: Exception) {
                if (e is AuthException) {
                    store.audit(if (hub != null) "The admin app at $hub uses a different office password" else "Refused a connection with a wrong office password from $ip")
                    if (hub == null && guard.failed(ip)) store.audit("Too many wrong passwords from $ip: connections from there are refused for 15 minutes")
                }
                try { s.close() } catch (_: Exception) {}
                return false
            }
            if (hub == null) guard.succeeded(ip)
            changeAdmins(+1)
            try {
                ch.send(hello(if (hub != null) "callback" else "direct"))
                if (hub != null) store.audit("Connected to the admin app at $hub")
                while (!stopped) {
                    val m = try { ch.receive() } catch (e: Exception) { break }
                    val reply: Msg? = try { handle(m, connId, ip) } catch (e: OfficeSightException) {
                        Msg(m.op).set("err", e.message ?: "Error")
                    } catch (e: Exception) {
                        Msg(m.op).set("err", "Something went wrong on this phone: ${e.message ?: e.javaClass.simpleName}")
                    }
                    val id = m["id"]
                    if (reply != null && id != null) {
                        reply.set("id", id)
                        try { ch.send(reply) } catch (e: Exception) { break }
                    }
                }
            } finally {
                setMode(connId, "none", ip)
                ch.close()
                changeAdmins(-1)
            }
            return true
        } finally {
            synchronized(openSockets) { openSockets.remove(s) }
            if (hub != null) synchronized(lock) { connHubs.remove(connId) }
        }
    }

    private fun changeAdmins(d: Int) {
        val n = synchronized(lock) { admins += d; admins }
        onAdminsChanged?.invoke(n)
    }

    private fun hello(via: String): Msg {
        val net = p.network()
        val (w, h) = p.screenSize()
        return Msg("hello")
            .set("machine", p.machineName())
            .set("user", p.userName())
            .set("os", p.osText())
            .set("platform", p.platform)
            .set("mac", p.primaryMac())
            .set("v", Const.VERSION)
            .set("sw", w).set("sh", h)
            .set("pv", currentPolicy.version)
            .set("aid", p.machineId())
            .set("ip", net.ip).set("net", net.net).set("wifi", net.wifi)
            .set("via", via)
    }

    // ---------- devices on another Wi-Fi: connect out to the admin app ----------

    /** Admin addresses from setup (hubs.txt), the ones admin apps sent, and --hub for tests. */
    fun hubs(): List<String> {
        val list = ArrayList(opt.hubs)
        try { list.add(hubsFile.readText()) } catch (_: Exception) {}
        return Callback.cleanHubs(list)
    }

    /** Adds an admin address (setup's "Admin on another Wi-Fi"), newest first. */
    fun addHub(address: String): Boolean {
        val h = Callback.cleanHubs(listOf(address))
        if (h.isEmpty()) return false
        val merged = Callback.cleanHubs(h + hubs())
        hubsFile.writeText(merged.joinToString("\n") + "\n")
        return true
    }

    private fun callbackLoop() {
        while (!stopped) {
            for (hub in hubs()) {
                val start = synchronized(lock) {
                    val st = hubStates.getOrPut(hub) { HubState() }
                    val go = !st.active && System.currentTimeMillis() >= st.nextTry
                    if (go) st.active = true
                    go
                }
                if (start) thread("callback $hub") { callHub(hub, "-") }
            }
            sleep(2000)
        }
    }

    /** Opens a connection to an admin app and then serves it exactly like one the admin opened. */
    private fun callHub(hub: String, token: String) {
        var served = false
        val h = Callback.parseHub(hub)
        if (h != null) {
            val s = try { openSocket(h.host, h.port, 5000) } catch (e: Exception) { null }
            if (s != null) {
                try {
                    s.soTimeout = 10_000
                    s.getOutputStream().apply { write(Callback.preamble(p.machineId(), token)); flush() }
                    val id = synchronized(lock) { ++nextConn }
                    served = serve(s, id, hub)
                } catch (e: Exception) {
                    try { s.close() } catch (_: Exception) {}
                }
            }
        }
        if (token != "-") return
        synchronized(lock) {
            val st = hubStates[hub] ?: return
            st.active = false
            st.failures = if (served) 0 else minOf(st.failures + 1, 6)
            // Quick retry after a dropped connection; slower and slower while the admin can't be reached.
            val wait = if (served) 3000L else minOf(60_000L, (5000.0 * Math.pow(2.0, (st.failures - 1).toDouble())).toLong())
            st.nextTry = maxOf(System.currentTimeMillis() + wait, st.byeUntil)
        }
    }

    private fun hubOf(connId: Int): String? = synchronized(lock) { connHubs[connId] }

    // ---------- requests ----------

    private fun handle(m: Msg, connId: Int, ip: String): Msg? {
        when (m.op) {
            "ping" -> return Msg("pong")

            "frame", "status" -> {
                val a = p.activity()
                val net = p.network()
                val r = Msg("frame")
                if (m.op == "frame") {
                    // A readable picture only while the employee sees the viewing notice; otherwise the small preview they were told about.
                    val noticeShown = synchronized(lock) { modes[connId] == "view" || modes[connId] == "control" }
                    val maxW = if (noticeShown) 3840 else Const.PREVIEW_MAX_WIDTH
                    val c = p.capture(m.int("w", 1280).coerceIn(160, maxW), m.int("q", 60).coerceIn(10, 95))
                    r.set("w", c.w).set("h", c.h)
                    c.jpeg?.let { r.body = it }
                    if (c.note.isNotEmpty()) r.set("note", c.note)
                } else {
                    r.set("w", 0).set("h", 0)
                }
                return r.set("idle", a.idleSeconds).set("app", a.app).set("title", a.title.take(150))
                    .set("signedIn", true).set("user", p.userName())
                    .set("inbox", inbox.count).set("alerts", alerts.count)
                    .set("ip", net.ip).set("net", net.net).set("wifi", net.wifi)
            }

            "inbox" -> return Msg("inbox").also { it.body = inbox.take().toByteArray(Charsets.UTF_8) }
            "alerts" -> return Msg("alerts").also { it.body = alerts.take().toByteArray(Charsets.UTF_8) }
            "info" -> return p.info()

            "open" -> {
                val url = m["url"] ?: ""
                if (!webAddressOk(url)) throw RemoteException("Only web addresses that start with http:// or https:// can be opened.")
                p.openUrl(url)
                store.audit("Admin opened a website on this phone: $url ($ip)")
                return Msg("ok")
            }

            "report" -> return store.report(m["date"] ?: "").toMsg().set("user", p.userName())
            "shots" -> return Msg("shots").also { it.body = store.shots(m["date"] ?: "").joinToString("\n").toByteArray() }
            "shot" -> return Msg("shot").also { it.body = store.shot(m["date"] ?: "", m["name"] ?: "") }
            "getpolicy" -> return currentPolicy.toMsg("policy")

            "setpolicy" -> {
                val np = Policy.fromMsg(m)
                if (np.version == 0L) np.version = Ticks.utcNow()
                synchronized(lock) { policy = np }
                try { np.save(store.policyFile) } catch (_: Exception) {}
                store.audit("Rules changed by admin ($ip)")
                p.policyChanged(np)
                return Msg("ok")
            }

            "power" -> {
                if (opt.test) throw RemoteException("Restart and shut down are turned off in test mode.")
                p.power(m["a"] ?: "")
                store.audit("Admin asked this phone to ${m["a"]} ($ip)")
                return Msg("ok")
            }

            "mouse", "wheel", "key" -> {
                val allowed = synchronized(lock) { modes[connId] == "control" }
                if (allowed) p.input(m)
                return null
            }

            "mode" -> {
                val mode = (m["m"] ?: "none").let { if (it == "view" || it == "control") it else "none" }
                setMode(connId, mode, ip)
                return Msg("ok")
            }

            "lock" -> {
                val on = m.bool("lock") || m.bool("on")
                synchronized(lock) { locked = on }
                val flag = File(store.dir, "locked")
                if (on) flag.createNewFile() else flag.delete()
                p.setLock(on)
                store.audit((if (on) "Screen locked" else "Screen unlocked") + " by admin ($ip)")
                return Msg("ok")
            }

            "msg" -> {
                p.showMessage((m["text"] ?: "").take(2000))
                store.audit("Admin sent a message ($ip)")
                return Msg("ok")
            }

            "paths" -> {
                val f = p.folders()
                return Msg("paths").set("user", p.userName()).set("signedIn", true).set("desktop", f.desktop)
                    .set("fromAdmin", f.fromAdmin).set("outbox", f.outbox).set("sep", "/")
            }

            "ls" -> return files.list(m["path"] ?: "")

            "get" -> {
                if (m.long("off") == 0L) store.audit("Admin copied ${m["path"]} from this phone ($ip)")
                return files.get(m["path"] ?: "", m.long("off"), m.int("len", Const.CHUNK_SIZE))
            }

            "put" -> {
                val r = files.put(m["path"] ?: "", m.long("off"), m.bool("final"), m.body)
                if (m.bool("final")) {
                    val saved = r["saved"] ?: ""
                    store.audit("Admin sent a file to this phone: $saved ($ip)")
                    p.fileArrived(saved)
                }
                return r
            }

            "outdone" -> {
                val f = p.folders()
                val name = m["name"] ?: ""
                files.moveToSent(name, File(f.outbox))
                store.audit("Admin collected $name from the ${Const.OUTBOX} folder ($ip)")
                p.fileCollected(RemotePath.fileName(name))
                return Msg("ok")
            }

            "hubs" -> {
                // The admin app's own addresses: remembered so this phone can still reach it from another Wi-Fi.
                val sent = Callback.cleanHubs(listOf(m["list"] ?: ""))
                if (sent.isNotEmpty()) {
                    val old = Callback.cleanHubs(listOf(try { hubsFile.readText() } catch (e: Exception) { "" }))
                    val merged = Callback.cleanHubs(sent + old)
                    if (merged != old) hubsFile.writeText(merged.joinToString("\n") + "\n")
                }
                return Msg("ok").set("n", sent.size)
            }

            "dial" -> {
                val hub = hubOf(connId) ?: throw RemoteException("Only computers that connect to the admin app can do this.")
                val token = m["token"] ?: ""
                if (!Callback.isValidId(token) || token == "-") throw RemoteException("Bad request")
                thread("dial") { callHub(hub, token) }
                return Msg("ok")
            }

            "bye" -> {
                // The admin app already reaches this phone directly: try again later instead of right away.
                hubOf(connId)?.let { hub ->
                    val retry = m.int("retry", 120).coerceIn(10, 900) * 1000L
                    synchronized(lock) { hubStates[hub]?.byeUntil = System.currentTimeMillis() + retry }
                }
                return null
            }

            "wol" -> {
                val mac = m["mac"] ?: ""
                if (!WakeOnLan.isValid(mac)) throw RemoteException("That isn't a network (MAC) address.")
                WakeOnLan.send(mac, m["ip"])
                store.audit("Sent a wake-up to $mac for the admin ($ip)")
                return Msg("ok")
            }

            else -> throw RemoteException("Unknown command: ${m.op}")
        }
    }

    private fun setMode(connId: Int, mode: String, ip: String) {
        val before: String
        val show: String
        val changed: Boolean
        synchronized(lock) {
            before = modes[connId] ?: "none"
            if (mode == "none") modes.remove(connId) else modes[connId] = mode
            val all = modes.values
            show = if ("control" in all) "control" else if ("view" in all) "view" else "none"
            changed = show != shownMode
            shownMode = show
        }
        if (changed) p.setMode(show)
        if (before != mode) when (mode) {
            "view" -> store.audit("Admin started viewing the screen ($ip)")
            "control" -> store.audit("Admin took control of the screen ($ip)")
            else -> store.audit("Admin stopped viewing ($ip)")
        }
    }

    // ---------- things the employee does in the app ----------

    /** "Ask for help" and short notes from the employee. */
    fun addInbox(text: String, help: Boolean) {
        val clean = text.replace('\n', ' ').replace('\t', ' ').trim().take(2000)
        if (clean.isEmpty()) return
        inbox.add(Clock.minute() + "\t" + (if (help) "[HELP] " else "") + clean)
        store.audit(if (help) "Asked the admin for help" else "Sent a note to the admin")
    }

    fun addAlert(kind: String, text: String) {
        val clean = text.replace('\n', ' ').replace('\t', ' ')
        alerts.add(Clock.format("yyyy-MM-dd HH:mm") + "\t" + kind + "\t" + clean)
        store.audit("Alert: $clean")
    }

    // ---------- discovery ----------

    private fun discoveryLoop() {
        var u: DatagramSocket? = null
        while (u == null && !stopped) {
            try {
                u = DatagramSocket(null).apply { reuseAddress = true; broadcast = true; bind(InetSocketAddress(opt.bind?.let { InetAddress.getByName(it) }, opt.udpPort)) }
            } catch (e: Exception) { sleep(10_000) }
        }
        udp = u ?: return
        val buf = ByteArray(512)
        while (!stopped) {
            val pk = DatagramPacket(buf, buf.size)
            try { u.receive(pk) } catch (e: Exception) { if (stopped) return; sleep(100); continue }
            val text = String(pk.data, 0, pk.length, Charsets.US_ASCII)
            if (text != Const.DISCOVERY_QUERY) continue
            // No user name: anyone on the network can ask. The admin learns it after proving the password.
            val reply = DiscoveryReply.make(p.machineName(), "", opt.port, p.platform).toByteArray(Charsets.UTF_8)
            try { u.send(DatagramPacket(reply, reply.size, pk.address, pk.port)) } catch (_: Exception) {}
        }
    }

    // ---------- activity log and screenshot history ----------

    private fun recordMinute() {
        val a = p.activity()
        if (!a.screenOn) return   // a phone in a pocket is neither working nor idle
        val now = Date()
        store.recordMinute(Clock.day(now), Clock.minute(now), a.idleSeconds < 120, a.app, a.title)
    }

    private fun takeShotIfDue() {
        val pol = currentPolicy
        if (pol.shotMinutes <= 0) return
        if (System.currentTimeMillis() - lastShot < pol.shotMinutes * 60_000L - 15_000) return
        if (!p.activity().screenOn) return
        val c = p.capture(1280, 50)
        val jpeg = c.jpeg ?: return
        lastShot = System.currentTimeMillis()
        store.saveShot(jpeg)
    }

    companion object {
        fun webAddressOk(text: String): Boolean {
            if (text.length > 2000) return false
            val u = try { URI(text) } catch (e: Exception) { return false }
            val scheme = u.scheme?.lowercase() ?: return false
            return (scheme == "http" || scheme == "https") && !u.host.isNullOrEmpty()
        }
    }
}
