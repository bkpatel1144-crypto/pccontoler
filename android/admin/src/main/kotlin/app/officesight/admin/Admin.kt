package app.officesight.admin

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.wifi.WifiManager
import androidx.core.app.NotificationCompat
import app.officesight.core.AgentClient
import app.officesight.core.Callback
import app.officesight.core.Clock
import app.officesight.core.Const
import app.officesight.core.Crypto
import app.officesight.core.DiscoveryClient
import app.officesight.core.KnownPc
import app.officesight.core.Msg
import app.officesight.core.Policy
import app.officesight.core.Ticks
import app.officesight.core.fromHex
import app.officesight.core.hex
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.File
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.util.concurrent.ConcurrentHashMap

class AdminApp : Application() {
    override fun onCreate() {
        super.onCreate()
        Admin.init(this)
    }
}

/** One computer or phone as the list shows it. */
data class DeviceState(
    val id: String,                 // aid when known, else host
    val pc: KnownPc,
    val online: Boolean = false,
    val connecting: Boolean = false,
    val user: String = "",
    val app: String = "",
    val title: String = "",
    val idle: Int = 0,
    val error: String = "",
    val inbox: Int = 0,
    val version: String = "",
) {
    val name: String get() = pc.machine.ifBlank { pc.host }
    val isAndroid get() = pc.isAndroid
    val isMac get() = pc.isMac
    val status: String
        get() = when {
            online && app == "Screen off" -> "Screen off"
            online && app == "Lock screen" -> "Locked"
            online && idle >= 120 -> "Away ${idle / 60} min"
            online -> if (app.isNotBlank()) app else "Active"
            connecting -> "Connecting…"
            else -> "Offline"
        }
}

/** A help request, note or alert from a device. */
data class Note(val time: String, val device: String, val text: String, val help: Boolean, val alert: Boolean)

/** Settings, the device list and connections of the admin app. */
object Admin {
    lateinit var app: Context
        private set

    private val prefs get() = app.getSharedPreferences("officesight-admin", Context.MODE_PRIVATE)
    val isSetUp: Boolean get() = prefs.getString("key", null) != null
    @Volatile var key: ByteArray? = null
        private set

    private val _devices = MutableStateFlow<List<DeviceState>>(emptyList())
    val devices: StateFlow<List<DeviceState>> = _devices
    private val _notes = MutableStateFlow<List<Note>>(emptyList())
    val notes: StateFlow<List<Note>> = _notes

    private val clients = ConcurrentHashMap<String, AgentClient>()
    private val monitors = ConcurrentHashMap<String, Thread>()
    private val lock = Any()
    private var discovery: DiscoveryClient? = null
    private var hub: ServerSocket? = null
    private var multicast: WifiManager.MulticastLock? = null
    @Volatile private var started = false

    private val knownFile get() = File(app.filesDir, "known.txt")
    val policyFile get() = File(app.filesDir, "policy.txt")

    fun init(ctx: Context) {
        app = ctx.applicationContext
        key = prefs.getString("key", null)?.let { fromHex(it) }
        val nm = app.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.createNotificationChannel(NotificationChannel("help", "Help requests and alerts", NotificationManager.IMPORTANCE_HIGH).apply {
            description = "When an employee asks for help or a device reports a problem."
        })
        val list = try { knownFile.readLines().mapNotNull { KnownPc.fromLine(it) } } catch (e: Exception) { emptyList() }
        _devices.value = list.map { DeviceState(idOf(it), it) }
    }

    private fun idOf(pc: KnownPc) = pc.aid.ifBlank { pc.host.lowercase() }

    /** Slow (200,000 rounds): call off the main thread. */
    fun setPassword(password: String) {
        val k = Crypto.deriveKey(password)
        prefs.edit().putString("key", hex(k)).apply()
        key = k
        clients.values.forEach { it.close() }
    }

    // ---------- start and stop ----------

    fun start() {
        if (started || key == null) return
        started = true
        val wm = app.getSystemService(Context.WIFI_SERVICE) as WifiManager
        multicast = wm.createMulticastLock("OfficeSight admin").apply { setReferenceCounted(false); acquire() }
        discovery = try { DiscoveryClient { r -> found(r.ip, r.port, r.machine, r.platform) } } catch (e: Exception) { null }
        Thread({ hubLoop() }, "OfficeSight callback").apply { isDaemon = true }.start()
        for (d in _devices.value) ensureMonitor(d.id)
    }

    fun scanNow() { Thread { discovery?.scanNow() }.start() }

    // ---------- the list ----------

    private fun update(id: String, f: (DeviceState) -> DeviceState) = synchronized(lock) {
        _devices.value = _devices.value.map { if (it.id == id) f(it) else it }
    }

    private fun save() = synchronized(lock) {
        try { knownFile.writeText(_devices.value.joinToString("\n") { it.pc.toLine() } + "\n") } catch (_: Exception) {}
    }

    fun device(id: String): DeviceState? = _devices.value.firstOrNull { it.id == id }

    /** Found on the network (discovery) or typed in. */
    fun found(ip: String, port: Int, machine: String, platform: String) {
        val id: String
        synchronized(lock) {
            val existing = _devices.value.firstOrNull { it.pc.host.equals(ip, true) && it.pc.port == port }
                ?: _devices.value.firstOrNull { machine.isNotBlank() && it.pc.machine == machine && !it.online && !it.pc.isCallback }
            if (existing != null) {
                id = existing.id
                if (existing.pc.host != ip || (machine.isNotBlank() && existing.pc.machine != machine)) {
                    val pc = existing.pc.copy(host = ip, port = port, machine = machine.ifBlank { existing.pc.machine }, platform = KnownPc.normPlatform(platform))
                    _devices.value = _devices.value.map { if (it.id == id) it.copy(pc = pc) else it }
                    save()
                }
            } else {
                val pc = KnownPc(ip, port, machine, KnownPc.normPlatform(platform))
                id = idOf(pc)
                _devices.value = _devices.value + DeviceState(id, pc)
                save()
            }
        }
        ensureMonitor(id)
    }

    fun addByAddress(text: String): Boolean {
        val h = Callback.parseHub(text.trim()) ?: return false
        val port = if (text.contains(':')) h.port else Const.TCP_PORT
        found(h.host, port, "", "windows")
        return true
    }

    fun remove(id: String) {
        synchronized(lock) { _devices.value = _devices.value.filterNot { it.id == id } }
        clients.remove(id)?.close()
        monitors.remove(id)?.interrupt()
        save()
    }

    fun rename(id: String, group: String) {
        update(id) { it.copy(pc = it.pc.copy(group = group)) }
        save()
    }

    fun client(id: String): AgentClient? = clients[id]?.takeIf { !it.isClosed }

    // ---------- connections ----------

    private fun ensureMonitor(id: String) {
        if (!started) return
        monitors.compute(id) { _, t -> if (t != null && t.isAlive) t else Thread({ monitor(id) }, "OfficeSight $id").apply { isDaemon = true; start() } }
    }

    /** Keeps one connection to the device and reads its status every few seconds. */
    private fun monitor(startId: String) {
        var id = startId
        var wait = 2000L
        while (started) {
            val d = device(id) ?: return
            val k = key ?: return
            var c = client(id)
            if (c == null) {
                if (d.pc.isCallback) { update(id) { it.copy(online = false, connecting = false) }; sleep(3000); continue }
                update(id) { it.copy(connecting = true) }
                c = try { AgentClient.connect(d.pc.host, d.pc.port, k) } catch (e: Exception) {
                    update(id) { it.copy(online = false, connecting = false, error = e.message ?: "") }
                    sleep(wait); wait = minOf(wait * 2, 30_000); continue
                }
                id = attach(id, c)
            }
            wait = 2000
            try {
                val r = c.request(Msg("status"), 10_000)
                update(id) {
                    it.copy(online = true, connecting = false, error = "", user = r["user"] ?: it.user, app = r["app"] ?: "", title = r["title"] ?: "",
                        idle = r.int("idle"), pc = it.pc.copy(lastSeen = System.currentTimeMillis(), ip = r["ip"] ?: it.pc.ip, net = r["net"] ?: it.pc.net, wifi = r["wifi"] ?: it.pc.wifi))
                }
                if (r.int("inbox") > 0) fetchNotes(id, c, "inbox")
                if (r.int("alerts") > 0) fetchNotes(id, c, "alerts")
            } catch (e: Exception) {
                c.close()
                clients.remove(id, c)
                update(id) { it.copy(online = false, connecting = false, error = e.message ?: "") }
                save()
            }
            sleep(3000)
        }
    }

    /** A new connection: learn the device's id, name and platform from its hello, merge duplicates, apply the office rules. */
    private fun attach(oldId: String, c: AgentClient): String {
        val aid = c.agentId
        val newId: String
        synchronized(lock) {
            val cur = _devices.value.firstOrNull { it.id == oldId }
            val base = cur?.pc ?: KnownPc(c.host)
            val pc = base.copy(machine = c.machine, platform = c.platform, aid = aid.ifBlank { base.aid }, mac = c.hello["mac"]?.takeIf { it.isNotBlank() } ?: base.mac,
                lastSeen = System.currentTimeMillis())
            newId = idOf(pc)
            val others = _devices.value.filterNot { it.id == oldId || (newId != oldId && it.id == newId) }
            val prev = _devices.value.firstOrNull { it.id == newId }
            val group = prev?.pc?.group?.ifBlank { null } ?: pc.group
            _devices.value = others + DeviceState(newId, pc.copy(group = group), online = true, user = c.user, version = c.hello["v"] ?: "")
        }
        if (newId != oldId) { monitors.remove(oldId); clients.remove(oldId)?.close(); monitors[newId] = Thread.currentThread() }
        clients.put(newId, c)?.let { if (it !== c) it.close() }
        save()
        Thread { syncPolicy(c) }.start()
        return newId
    }

    private fun fetchNotes(id: String, c: AgentClient, op: String) {
        val r = try { c.request(Msg(op)) } catch (e: Exception) { return }
        val text = r.body.toString(Charsets.UTF_8)
        val name = device(id)?.name ?: id
        val added = ArrayList<Note>()
        for (line in text.split('\n')) {
            if (line.isBlank()) continue
            val p = line.split('\t')
            added += if (op == "alerts") Note(p.getOrElse(0) { "" }.takeLast(5), name, p.getOrElse(2) { line }, false, true)
            else {
                val t = p.getOrElse(1) { line }
                Note(p.getOrElse(0) { "" }, name, t.removePrefix("[HELP] "), t.startsWith("[HELP] "), false)
            }
        }
        if (added.isEmpty()) return
        synchronized(lock) { _notes.value = (added.reversed() + _notes.value).take(300) }
        update(id) { it.copy(inbox = it.inbox + added.size) }
        for (n in added) if (n.help || n.alert) notify(n)
    }

    private var notifyId = 10
    private fun notify(n: Note) {
        val open = PendingIntent.getActivity(app, 0, Intent(app, AdminActivity::class.java).putExtra("page", "notes").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val b = NotificationCompat.Builder(app, "help")
            .setSmallIcon(R.drawable.ic_stat_lens)
            .setContentTitle(if (n.help) "${n.device} asks for help" else "${n.device}: alert")
            .setContentText(n.text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(n.text))
            .setAutoCancel(true)
            .setContentIntent(open)
        try { (app.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).notify(notifyId++, b.build()) } catch (_: SecurityException) {}
    }

    fun clearInbox(id: String) = update(id) { it.copy(inbox = 0) }

    @Volatile private var acceptNewUntil = 0L

    /**
     * Lets devices this app hasn't seen before connect from another network for a while. Outside that window only
     * known devices get a handshake, so a stranger can't collect password-checkable replies from this phone.
     */
    fun acceptNewDevices(ms: Long) { acceptNewUntil = System.currentTimeMillis() + ms }

    /** Devices on another network connect here (port 47812) and are then handled like the rest. */
    private fun hubLoop() {
        val s = try { ServerSocket().apply { reuseAddress = true; bind(InetSocketAddress(Const.CALLBACK_PORT)) } } catch (e: Exception) { return }
        hub = s
        val slots = java.util.concurrent.Semaphore(64)
        while (started) {
            val sock = try { s.accept() } catch (e: Exception) { if (!started) return; sleep(500); continue }
            if (!slots.tryAcquire()) { try { sock.close() } catch (_: Exception) {}; continue }
            Thread {
                try {
                    sock.soTimeout = 15_000
                    val a = Callback.readPreamble(sock.getInputStream())
                    val k = key
                    if (a == null || a.token != "-" || k == null) { sock.close(); return@Thread }
                    // Only answer a device we know, or anyone while "Add by address" has opened the door.
                    val known = synchronized(lock) { _devices.value.any { it.id == a.aid || it.pc.aid == a.aid } }
                    if (!known && System.currentTimeMillis() > acceptNewUntil) { sock.close(); return@Thread }
                    val c = AgentClient.fromCallback(sock, k)
                    // It must be the device it said it was in the first line.
                    if (c.agentId != a.aid) { c.close(); return@Thread }
                    val id = a.aid
                    synchronized(lock) {
                        if (_devices.value.none { it.id == id }) {
                            _devices.value = _devices.value + DeviceState(id, KnownPc(KnownPc.CALLBACK_PREFIX + id, Const.TCP_PORT, c.machine, c.platform, aid = id))
                        }
                    }
                    attach(id, c)
                    ensureMonitor(id)
                } catch (e: Exception) {
                    try { sock.close() } catch (_: Exception) {}
                } finally {
                    slots.release()
                }
            }.start()
        }
    }

    // ---------- office rules ----------

    fun policy(): Policy = try { Policy.load(policyFile) } catch (e: Exception) { Policy() }

    /** Saves the rules and sends them to every device that is online; the others get them when they next connect. */
    fun setPolicy(p: Policy): Int {
        p.version = Ticks.utcNow()
        p.save(policyFile)
        var n = 0
        for ((_, c) in clients) {
            if (c.isClosed) continue
            try { c.request(p.toMsg("setpolicy")); n++ } catch (_: Exception) {}
        }
        return n
    }

    private fun syncPolicy(c: AgentClient) {
        if (!policyFile.exists()) return
        val mine = policy()
        try {
            val theirs = Policy.fromMsg(c.request(Msg("getpolicy")))
            if (mine.version > theirs.version) c.request(mine.toMsg("setpolicy"))
        } catch (_: Exception) {}
    }

    // ---------- helpers ----------

    fun today(): String = Clock.day()

    private fun sleep(ms: Long) { try { Thread.sleep(ms) } catch (_: InterruptedException) {} }
}
