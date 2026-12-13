package app.officesight.core

/** One protocol message: text fields plus an optional binary body. Field order is kept, so the bytes match the Windows apps. */
class Msg() {
    private val values = LinkedHashMap<String, String>()
    var body: ByteArray = ByteArray(0)

    constructor(op: String) : this() { set("op", op) }

    val keys: List<String> get() = values.keys.toList()
    val fields: List<Pair<String, String>> get() = values.entries.map { it.key to it.value }
    val op: String get() = values["op"] ?: ""

    operator fun get(key: String): String? = values[key]

    fun int(key: String, def: Int = 0): Int {
        val v = values[key]?.trim()?.toLongOrNull() ?: return def
        return v.coerceIn(Int.MIN_VALUE.toLong(), Int.MAX_VALUE.toLong()).toInt()
    }

    fun long(key: String, def: Long = 0): Long = values[key]?.trim()?.toLongOrNull() ?: def
    fun double(key: String, def: Double = 0.0): Double = values[key]?.trim()?.toDoubleOrNull()?.takeIf { !it.isNaN() } ?: def
    fun bool(key: String): Boolean = values[key] == "1"

    fun set(key: String, value: String): Msg { values[key] = value; return this }
    fun set(key: String, value: Int): Msg = set(key, value.toString())
    fun set(key: String, value: Long): Msg = set(key, value.toString())
    fun set(key: String, value: Boolean): Msg = set(key, if (value) "1" else "0")
    fun set(key: String, value: Double): Msg = set(key, invariant(value))

    fun remove(key: String): Msg { values.remove(key); return this }

    fun copy(): Msg {
        val m = Msg()
        for ((k, v) in values) m.set(k, v)
        m.body = body
        return m
    }

    fun toBytes(): ByteArray {
        val w = BinWriter()
        w.int32(values.size)
        for ((k, v) in values) { w.string(k); w.string(v) }
        w.int32(body.size)
        w.bytes(body)
        return w.bytes
    }

    override fun toString(): String = fields.joinToString(", ", "Msg(", if (body.isEmpty()) ")" else ", body=${body.size})") { "${it.first}=${it.second.take(60)}" }

    companion object {
        fun fromBytes(data: ByteArray): Msg {
            val r = BinReader(data)
            val m = Msg()
            val n = r.int32()
            if (n < 0 || n > 1000) throw ProtocolException("Bad message")
            repeat(n) {
                val k = r.string()
                m.set(k, r.string())
            }
            val len = r.int32()
            if (len < 0 || len > data.size) throw ProtocolException("Bad message")
            m.body = r.bytes(len)
            return m
        }
    }
}

// ---------- Directory listing ----------

data class RemoteEntry(val name: String, val isDir: Boolean, val size: Long = 0, val modified: Long? = null) {
    companion object {
        fun encode(list: List<RemoteEntry>): ByteArray {
            val w = BinWriter()
            w.int32(list.size)
            for (e in list) {
                w.string(e.name)
                w.bool(e.isDir)
                w.int64(e.size)
                w.int64(e.modified?.let { Ticks.from(it) } ?: 0L)
            }
            return w.bytes
        }

        fun decode(data: ByteArray): List<RemoteEntry> {
            val r = BinReader(data)
            val n = r.int32()
            if (n < 0) throw ProtocolException("Bad list")
            val list = ArrayList<RemoteEntry>(minOf(n, 10_000))
            repeat(n) {
                val name = r.string()
                val isDir = r.bool()
                val size = r.int64()
                val ticks = r.int64()
                list.add(RemoteEntry(name, isDir, size, Ticks.toMillis(ticks)))
            }
            return list
        }
    }
}

// ---------- Day report ----------

class DayReport(var date: String = "") {
    var first = ""
    var last = ""
    var activeMinutes = 0
    var idleMinutes = 0
    var hours = IntArray(24)
    var apps: List<Pair<String, Int>> = emptyList()
    var sites: List<Pair<String, Int>> = emptyList()

    fun toMsg(): Msg {
        val m = Msg("report").set("date", date).set("first", first).set("last", last)
            .set("active", activeMinutes).set("idle", idleMinutes)
            .set("hours", hours.joinToString(","))
        val w = BinWriter()
        for (list in listOf(apps, sites)) {
            w.int32(list.size)
            for ((k, v) in list) { w.string(k); w.int32(v) }
        }
        m.body = w.bytes
        return m
    }

    companion object {
        fun fromMsg(m: Msg): DayReport {
            val r = DayReport(m["date"] ?: "")
            r.first = m["first"] ?: ""
            r.last = m["last"] ?: ""
            r.activeMinutes = m.int("active")
            r.idleMinutes = m.int("idle")
            val h = (m["hours"] ?: "").split(",")
            for (i in 0 until minOf(24, h.size)) r.hours[i] = h[i].trim().toIntOrNull() ?: 0
            if (m.body.isNotEmpty()) {
                val rd = BinReader(m.body)
                val lists = ArrayList<List<Pair<String, Int>>>()
                repeat(2) {
                    val l = ArrayList<Pair<String, Int>>()
                    val n = try { rd.int32() } catch (e: Exception) { 0 }
                    for (i in 0 until n) {
                        val k = try { rd.string() } catch (e: Exception) { null } ?: break
                        val v = try { rd.int32() } catch (e: Exception) { null } ?: break
                        l.add(k to v)
                    }
                    lists.add(l)
                }
                r.apps = lists[0]
                r.sites = lists[1]
            }
            return r
        }

        fun formatMinutes(min: Int): String =
            if (min <= 0) "0m" else if (min >= 60) "${min / 60}h ${String.format("%02d", min % 60)}m" else "${min}m"
    }
}
