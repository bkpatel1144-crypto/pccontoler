package app.officesight.core

import java.io.InputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.text.SimpleDateFormat
import java.util.Locale

/** Paths on the other computer, which may be Windows (C:\Users\…), Mac (/Users/…) or Android (/storage/…). */
object RemotePath {
    fun sep(path: String): Char = if (path.startsWith("/")) '/' else '\\'

    fun join(dir: String, name: String): String {
        if (dir.isEmpty()) return name
        val s = sep(dir)
        return if (dir.last() == s) dir + name else dir + s + name
    }

    /** Parent folder, or "" at the top (drive list on Windows, disk list on Mac and Android). */
    fun parent(path: String): String {
        if (path.isEmpty()) return ""
        if (sep(path) == '/') {
            if (path == "/") return ""
            var t = path
            while (t.length > 1 && t.endsWith("/")) t = t.dropLast(1)
            val i = t.lastIndexOf('/')
            if (i < 0) return "/"
            return if (i == 0) "/" else t.substring(0, i)
        }
        var w = path
        while (w.endsWith("\\")) w = w.dropLast(1)
        if (w.length <= 2 && w.endsWith(":")) return ""
        val j = w.lastIndexOf('\\')
        if (j < 0) return ""
        val p = w.substring(0, j)
        return if (p.endsWith(":")) "$p\\" else p
    }

    fun fileName(path: String): String {
        var t = path
        while (t.length > 1 && (t.endsWith("/") || t.endsWith("\\"))) t = t.dropLast(1)
        val i = t.indexOfLast { it == '/' || it == '\\' }
        return if (i >= 0) t.substring(i + 1) else t
    }

    fun ext(name: String): String {
        val i = name.lastIndexOf('.')
        return if (i <= 0) "" else name.substring(i + 1)
    }
}

/**
 * A computer the admin has seen: remembered so it stays in the list (and can be woken) while it is off.
 * Saved as tab-separated lines, the same format as the Windows admin's computers.txt.
 */
data class KnownPc(
    var host: String,
    var port: Int = Const.TCP_PORT,
    var machine: String = "",
    var platform: String = "windows",
    var mac: String = "",
    var group: String = "",
    var lastSeen: Long? = null,
    var aid: String = "",
    var net: String = "",
    var wifi: String = "",
    var ip: String = "",
) {
    val isMac: Boolean get() = platform == "macos"
    val isAndroid: Boolean get() = platform == "android"
    /** On another network: it connects to the admin app, never the other way round. */
    val isCallback: Boolean get() = host.startsWith(CALLBACK_PREFIX)

    fun toLine(): String = listOf(
        host, port.toString(), clean(machine), platform, mac, clean(group),
        lastSeen?.let { dateFormat().format(java.util.Date(it)) } ?: "0001-01-01 00:00",
        clean(aid), clean(net), clean(wifi), clean(ip),
    ).joinToString("\t")

    companion object {
        const val CALLBACK_PREFIX = "id:"
        private fun dateFormat() = SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.ROOT)
        private fun clean(s: String) = s.replace('\t', ' ').replace('\n', ' ').replace('\r', ' ')

        fun normPlatform(p: String?): String = when (p) { "macos", "android" -> p; else -> "windows" }

        fun fromLine(line: String): KnownPc? {
            val p = line.split("\t")
            if (p.size < 2 || p[0].isEmpty()) return null
            val port = p[1].toIntOrNull() ?: return null
            if (port !in 1..65535) return null
            val k = KnownPc(p[0], port)
            if (p.size > 2) k.machine = p[2]
            if (p.size > 3) k.platform = normPlatform(p[3])
            if (p.size > 4) k.mac = p[4]
            if (p.size > 5) k.group = p[5]
            if (p.size > 6) k.lastSeen = try { dateFormat().parse(p[6])?.time?.takeIf { it > 0 } } catch (e: Exception) { null }
            if (p.size > 7) k.aid = p[7]
            if (p.size > 8) k.net = p[8]
            if (p.size > 9) k.wifi = p[9]
            if (p.size > 10) k.ip = p[10]
            return k
        }
    }
}

object WakeOnLan {
    fun parse(mac: String): ByteArray? {
        if (mac.any { !it.isHexDigitAscii() && it != ':' && it != '-' && it != '.' && it != ' ' }) return null
        val hex = mac.filter { it.isHexDigitAscii() }
        if (hex.length != 12) return null
        val b = ByteArray(6) { hex.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
        if (b.all { it.toInt() == 0 } || b.all { it.toInt() and 0xFF == 0xFF }) return null
        return b
    }

    fun isValid(mac: String): Boolean = parse(mac) != null

    /** Magic packet to every local broadcast address and the last known address, ports 9 and 7. */
    fun send(mac: String, lastIp: String?) {
        val m = parse(mac) ?: throw RemoteException("This computer's network address isn't known yet. It is learned the first time it connects.")
        val packet = ByteArray(6 + 16 * 6) { 0xFF.toByte() }
        for (i in 0 until 16) System.arraycopy(m, 0, packet, 6 + i * 6, 6)
        DatagramSocket().use { udp ->
            udp.broadcast = true
            val targets = LinkedHashSet<String>()
            targets.add("255.255.255.255")
            LocalNet.interfaces().forEach { targets.add(it.broadcast) }
            if (lastIp != null && LocalNet.isIpv4(lastIp)) targets.add(lastIp)
            for (t in targets) for (port in intArrayOf(9, 7)) {
                try { udp.send(DatagramPacket(packet, packet.size, InetAddress.getByName(t), port)) } catch (_: Exception) {}
            }
        }
    }
}

private fun Char.isHexDigitAscii() = this in '0'..'9' || this in 'a'..'f' || this in 'A'..'F'

data class LocalInterface(val name: String, val ip: String, val prefix: Int, val broadcast: String)

object LocalNet {
    fun isIpv4(s: String): Boolean {
        val p = s.split(".")
        return p.size == 4 && p.all { it.isNotEmpty() && it.length <= 3 && it.all(Char::isDigit) && it.toInt() <= 255 }
    }

    /** This device's own IPv4 networks (not loopback or self-assigned). */
    fun interfaces(): List<LocalInterface> {
        val list = ArrayList<LocalInterface>()
        try {
            for (ni in NetworkInterface.getNetworkInterfaces()?.toList() ?: emptyList()) {
                if (!ni.isUp || ni.isLoopback) continue
                for (ia in ni.interfaceAddresses) {
                    val a = ia.address as? Inet4Address ?: continue
                    val b = a.address
                    if (b[0].toInt() and 0xFF == 169 && b[1].toInt() and 0xFF == 254) continue
                    val prefix = ia.networkPrefixLength.toInt().coerceIn(0, 32)
                    val bc = ia.broadcast?.hostAddress ?: broadcastOf(b, prefix)
                    list.add(LocalInterface(ni.name, a.hostAddress, prefix, bc))
                }
            }
        } catch (_: Exception) {}
        // Wi-Fi first: it is the network the office uses.
        return list.sortedBy { if (it.name.startsWith("wlan")) 0 else if (it.name.startsWith("eth")) 1 else 2 }
    }

    private fun broadcastOf(ip: ByteArray, prefix: Int): String {
        val v = ((ip[0].toInt() and 0xFF) shl 24) or ((ip[1].toInt() and 0xFF) shl 16) or ((ip[2].toInt() and 0xFF) shl 8) or (ip[3].toInt() and 0xFF)
        val mask = if (prefix == 0) 0 else (-1 shl (32 - prefix))
        val bc = v or mask.inv()
        return "${bc ushr 24 and 255}.${bc ushr 16 and 255}.${bc ushr 8 and 255}.${bc and 255}"
    }
}

/** Which network a device is on: its address and the network (like 192.168.0.x), and the Wi-Fi name where known. */
data class NetInfo(var ip: String = "", var net: String = "", var wifi: String = "") {
    companion object {
        /** 192.168.0.x for the usual home and office networks, otherwise 10.1.0.0/16. */
        fun label(ip: IntArray, mask: IntArray): String {
            if (ip.size != 4 || mask.size != 4) return ""
            var prefix = 0
            for (b in mask) for (i in 7 downTo 0) if ((b shr i) and 1 == 1) prefix++
            if (prefix == 24) return "${ip[0]}.${ip[1]}.${ip[2]}.x"
            return (0 until 4).joinToString(".") { (ip[it] and mask[it]).toString() } + "/$prefix"
        }

        fun labelFor(ip: String, prefix: Int): String {
            val p = ip.split(".").mapNotNull { it.toIntOrNull() }
            if (p.size != 4) return ""
            val maskInt = if (prefix == 0) 0 else (-1 shl (32 - prefix))
            val mask = IntArray(4) { (maskInt ushr (24 - 8 * it)) and 0xFF }
            return label(p.toIntArray(), mask)
        }

        /**
         * Two routers often hand out the same addresses (192.168.0.x). A short code from the router's hardware address
         * tells them apart: the network key is "192.168.0.x#a1b2c3". Same formula as the Windows and Mac apps.
         */
        fun routerTag(mac: String): String {
            var parts = mac.lowercase().split(':', '-')
            parts = if (parts.size == 6) parts.map { if (it.length == 1) "0$it" else it } else listOf(mac.lowercase())
            val h = parts.joinToString("").filter { it.isHexDigitAscii() }
            if (h.length != 12 || h == "000000000000" || h == "ffffffffffff") return ""
            return hex(Crypto.hmac("officesight-router".toByteArray(), h.toByteArray()).copyOfRange(0, 3))
        }

        /** The address range part of a network key, for showing: "192.168.0.x#a1b2c3" gives "192.168.0.x". */
        fun range(key: String): String = key.substringBefore('#')

        /** This device's main network (Wi-Fi first). Android can't read the router's hardware address, so no router code. */
        fun current(wifiName: String = ""): NetInfo {
            val i = LocalNet.interfaces().firstOrNull() ?: return NetInfo(wifi = wifiName)
            return NetInfo(i.ip, labelFor(i.ip, i.prefix), wifiName)
        }
    }
}

// ---------- Computers on another network: they connect out to the admin app ----------

/**
 * Computers on another network (behind a second router) can't be reached by the admin app, but they can reach it.
 * They connect to the admin's callback port and say who they are in one plain line:
 * "OCREV1 <agent id> <token>\n" (token "-" for the main connection, or the token of a "dial" request).
 * Then the normal handshake runs with the admin in the client role, so the office password still protects everything.
 */
object Callback {
    const val MAGIC = "OCREV1"

    data class Arrival(val aid: String, val token: String)
    data class Hub(val host: String, val port: Int) { val text: String get() = "$host:$port" }

    private val idChars = ("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.:-").toSet()

    fun isValidId(s: String?): Boolean = s != null && s.isNotEmpty() && s.length <= 64 && s.all { it in idChars }

    fun preamble(aid: String, token: String): ByteArray = "$MAGIC $aid $token\n".toByteArray(Charsets.UTF_8)

    /** Reads the first line from a connection (at most 160 bytes). */
    fun readPreamble(input: InputStream): Arrival? {
        val bytes = java.io.ByteArrayOutputStream()
        while (bytes.size() < 160) {
            val b = try { input.read() } catch (e: Exception) { -1 }
            if (b < 0) return null
            if (b == 10) break
            bytes.write(b)
        }
        return parsePreamble(String(bytes.toByteArray(), Charsets.UTF_8))
    }

    fun parsePreamble(line: String): Arrival? {
        val p = line.split(" ")
        if (p.size != 3 || p[0] != MAGIC || !isValidId(p[1]) || !isValidId(p[2])) return null
        return Arrival(p[1], p[2])
    }

    /** "192.168.29.50" or "192.168.29.50:47812" or "office-pc.local". */
    fun parseHub(text: String): Hub? {
        var t = text.trim()
        var port = Const.CALLBACK_PORT
        val c = t.lastIndexOf(':')
        if (c > 0 && t.indexOf(':') == c) {
            val p = t.substring(c + 1).toIntOrNull() ?: return null
            if (p !in 1..65535) return null
            port = p
            t = t.substring(0, c)
        }
        if (t.isEmpty() || t.length > 253) return null
        if (!t.all { (it in 'a'..'z') || (it in 'A'..'Z') || (it in '0'..'9') || it == '.' || it == '-' }) return null
        return Hub(t, port)
    }

    /** Valid, de-duplicated "host:port" entries, newest first, at most eight. */
    fun cleanHubs(items: List<String>): List<String> {
        val list = ArrayList<String>()
        for (raw in items) for (part in raw.split(',', ';', '\n', '\r')) {
            val h = parseHub(part) ?: continue
            val norm = "${h.host.lowercase()}:${h.port}"
            if (norm !in list) list.add(norm)
        }
        return list.take(8)
    }
}

// ---------- Discovery ----------

data class DiscoveryReply(val ip: String, val machine: String, val user: String, val port: Int, val version: String, val platform: String) {
    companion object {
        /** "OCAGENT1|machine|user|port|version|platform" */
        fun parse(text: String, ip: String): DiscoveryReply? {
            if (!text.startsWith(Const.DISCOVERY_REPLY_PREFIX)) return null
            val p = text.substring(Const.DISCOVERY_REPLY_PREFIX.length).split("|")
            if (p.size < 3) return null
            val port = p[2].toIntOrNull() ?: return null
            if (port !in 1..65535) return null
            return DiscoveryReply(ip, p[0], p[1], port, p.getOrElse(3) { "" }, KnownPc.normPlatform(p.getOrNull(4)))
        }

        fun make(machine: String, user: String, port: Int, platform: String): String {
            fun clean(s: String) = s.replace("|", " ")
            return "${Const.DISCOVERY_REPLY_PREFIX}${clean(machine)}|${clean(user)}|$port|${Const.VERSION}|$platform"
        }
    }
}

/** Finds computers by UDP broadcast every few seconds. */
class DiscoveryClient(private val agentPort: Int = Const.UDP_PORT, private val onFound: (DiscoveryReply) -> Unit) {
    private val udp = DatagramSocket(InetSocketAddress(0)).apply { broadcast = true; soTimeout = 1000 }
    private val extra = ArrayList<String>()
    @Volatile private var stopped = false

    init {
        Thread({ receiveLoop() }, "OfficeSight discovery").apply { isDaemon = true }.start()
        Thread({ while (!stopped) { scanNow(); try { Thread.sleep(5000) } catch (_: InterruptedException) {} } }, "OfficeSight discovery scan")
            .apply { isDaemon = true }.start()
    }

    fun addTarget(ip: String) = synchronized(extra) { extra.add(ip) }

    fun scanNow() {
        val q = Const.DISCOVERY_QUERY.toByteArray(Charsets.US_ASCII)
        val targets = LinkedHashSet<String>()
        targets.add("255.255.255.255")
        LocalNet.interfaces().forEach { targets.add(it.broadcast) }
        synchronized(extra) { targets.addAll(extra) }
        for (t in targets) try { udp.send(DatagramPacket(q, q.size, InetAddress.getByName(t), agentPort)) } catch (_: Exception) {}
    }

    private fun receiveLoop() {
        val buf = ByteArray(2048)
        while (!stopped) {
            val p = DatagramPacket(buf, buf.size)
            try { udp.receive(p) } catch (e: Exception) { if (stopped) break else continue }
            val text = String(p.data, 0, p.length, Charsets.UTF_8)
            val ip = p.address.hostAddress.removePrefix("::ffff:")
            DiscoveryReply.parse(text, ip)?.let { onFound(it) }
        }
    }

    fun stop() { stopped = true; try { udp.close() } catch (_: Exception) {} }
}

/**
 * Limits how many connections one address may hold, and shuts out an address for a while after repeated wrong
 * passwords, so one machine can neither fill every connection slot nor keep guessing. Same rules as the Windows agent.
 */
class ConnectionGuard(
    private val maxPerAddress: Int = 16,
    private val maxFailures: Int = 5,
    private val windowMs: Long = 10 * 60_000L,
    private val blockMs: Long = 15 * 60_000L,
) {
    private class Entry { var open = 0; var failures = 0; var firstFailure = 0L; var blockedUntil = 0L }

    private val map = HashMap<String, Entry>()

    private fun entry(ip: String): Entry {
        map[ip]?.let { return it }
        if (map.size > 4096) {
            val now = System.currentTimeMillis()
            map.entries.removeAll { it.value.open == 0 && it.value.blockedUntil < now && now - it.value.firstFailure > windowMs }
        }
        return Entry().also { map[ip] = it }
    }

    /** False when this address is shut out or already holds its share of connections. */
    @Synchronized fun tryEnter(ip: String): Boolean {
        val e = entry(ip)
        if (System.currentTimeMillis() < e.blockedUntil || e.open >= maxPerAddress) return false
        e.open++
        return true
    }

    @Synchronized fun leave(ip: String) {
        val e = map[ip] ?: return
        if (e.open > 0) e.open--
    }

    /** A wrong password from this address. Returns true when the address is now shut out. */
    @Synchronized fun failed(ip: String): Boolean {
        val e = entry(ip)
        val now = System.currentTimeMillis()
        if (now - e.firstFailure > windowMs) { e.failures = 0; e.firstFailure = now }
        if (++e.failures < maxFailures) return false
        e.failures = 0
        e.blockedUntil = now + blockMs
        return true
    }

    @Synchronized fun succeeded(ip: String) { map[ip]?.failures = 0 }
}
