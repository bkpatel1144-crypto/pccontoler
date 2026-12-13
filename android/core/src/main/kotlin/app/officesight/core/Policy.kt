package app.officesight.core

import java.io.File
import java.util.Calendar

/** Office rules the admin sets once; every computer and phone keeps a copy and enforces it while the admin app is closed. */
data class Policy(
    var blockedApps: List<String> = emptyList(),
    var blockedSites: List<String> = emptyList(),
    var blockUsb: Boolean = false,
    var shotMinutes: Int = 5,
    var keepDays: Int = 7,
    var version: Long = 0,
    var hoursOn: Boolean = false,
    var from: String = "09:00",
    var to: String = "18:00",
    var days: List<Int> = listOf(1, 2, 3, 4, 5, 6),   // 1 = Monday ... 7 = Sunday
) {
    fun toMsg(op: String): Msg = Msg(op)
        .set("apps", blockedApps.joinToString("\n"))
        .set("sites", blockedSites.joinToString("\n"))
        .set("usb", blockUsb)
        .set("shotMin", shotMinutes)
        .set("keepDays", keepDays)
        .set("pv", version)
        .set("hoursOn", hoursOn)
        .set("from", from)
        .set("to", to)
        .set("days", days.joinToString(","))

    /** True when app and website blocks apply right now (always, unless limited to work hours). */
    fun blocksActive(now: Calendar = Calendar.getInstance()): Boolean {
        if (!hoursOn) return true
        val wd = now.get(Calendar.DAY_OF_WEEK)   // 1 = Sunday
        val day = if (wd == Calendar.SUNDAY) 7 else wd - 1
        val f = minutes(from)
        val t = minutes(to)
        val cur = now.get(Calendar.HOUR_OF_DAY) * 60 + now.get(Calendar.MINUTE)
        if (f == t) return day in days
        if (f < t) return day in days && cur >= f && cur < t
        if (cur >= f) return day in days
        val prev = if (day == 1) 7 else day - 1
        return cur < t && prev in days
    }

    val hoursText: String
        get() {
            if (!hoursOn) return "All the time"
            val names = listOf("", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun")
            val d = if (days.size == 7) "Every day" else days.joinToString(", ") { names[it] }
            return "$d, $from–$to"
        }

    fun save(file: File) {
        val sb = StringBuilder()
        for ((k, v) in toMsg("policy").fields) sb.append(k).append('=').append(v.replace("\\", "\\\\").replace("\n", "\\n")).append('\n')
        val tmp = File(file.path + ".tmp")
        tmp.writeText(sb.toString(), Charsets.UTF_8)
        if (!tmp.renameTo(file)) { file.delete(); tmp.renameTo(file) }
    }

    companion object {
        fun fromMsg(m: Msg): Policy {
            val p = Policy()
            p.blockedApps = splitApps(m["apps"])
            p.blockedSites = splitSites(m["sites"])
            p.blockUsb = m.bool("usb")
            p.shotMinutes = m.int("shotMin", 5).coerceIn(0, 120)
            p.keepDays = m.int("keepDays", 7).coerceIn(1, 90)
            p.version = m.long("pv", 0)
            p.hoursOn = m.bool("hoursOn")
            p.from = cleanTime(m["from"], "09:00")
            p.to = cleanTime(m["to"], "18:00")
            m["days"]?.let { d ->
                p.days = d.split(",").mapNotNull { it.trim().toIntOrNull() }.filter { it in 1..7 }.distinct().sorted()
            }
            return p
        }

        /** "9:5" is refused, "9:05" -> "09:05". */
        fun cleanTime(s: String?, def: String): String {
            val parts = (s ?: "").trim().split(":")
            if (parts.size != 2 || parts[1].length != 2 || parts[0].isEmpty() || parts[0].length > 2) return def
            val h = parts[0].toIntOrNull() ?: return def
            val m = parts[1].toIntOrNull() ?: return def
            if (h !in 0..23 || m !in 0..59) return def
            return String.format("%02d:%02d", h, m)
        }

        fun minutes(hhmm: String): Int {
            val p = hhmm.split(":")
            return (p.getOrNull(0)?.toIntOrNull() ?: 0) * 60 + (p.getOrNull(1)?.toIntOrNull() ?: 0)
        }

        /** "WhatsApp.exe", " Steam " -> "whatsapp", "steam". Android package names like com.whatsapp stay as they are. */
        fun splitApps(text: String?): List<String> {
            val out = ArrayList<String>()
            for (raw in (text ?: "").split('\n', '\r', ',')) {
                var a = raw.trim().lowercase()
                if (a.endsWith(".exe")) a = a.dropLast(4)
                if (a.endsWith(".app")) a = a.dropLast(4)
                if (a.isEmpty() || '/' in a || '\\' in a || ':' in a) continue
                if (a !in out) out.add(a)
            }
            return out
        }

        private val siteOk = Regex("^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$")

        /** "https://www.YouTube.com/watch" -> "youtube.com" */
        fun splitSites(text: String?): List<String> {
            val out = ArrayList<String>()
            for (raw in (text ?: "").split('\n', '\r', ',', ' ')) {
                var s = raw.trim().lowercase()
                val i = s.indexOf("://")
                if (i >= 0) s = s.substring(i + 3)
                val j = s.indexOfFirst { it in "/?#:" }
                if (j >= 0) s = s.substring(0, j)
                if (s.startsWith("www.")) s = s.substring(4)
                if (siteOk.matches(s) && s !in out) out.add(s)
            }
            return out
        }

        fun load(file: File): Policy {
            val text = try { file.readText(Charsets.UTF_8) } catch (e: Exception) { return Policy() }
            val m = Msg()
            for (line in text.split('\n', '\r')) {
                val i = line.indexOf('=')
                if (i <= 0) continue
                m.set(line.substring(0, i), unescape(line.substring(i + 1)))
            }
            return fromMsg(m)
        }

        private fun unescape(s: String): String {
            val sb = StringBuilder()
            var i = 0
            while (i < s.length) {
                val c = s[i]
                if (c == '\\' && i + 1 < s.length) { val n = s[i + 1]; sb.append(if (n == 'n') '\n' else n); i += 2 } else { sb.append(c); i++ }
            }
            return sb.toString()
        }

        /** True when [domain] (like "m.youtube.com") is one of [sites] or below one. */
        fun siteBlocked(domain: String, sites: List<String>): Boolean {
            var d = domain.lowercase().trim().trimEnd('.')
            if (d.startsWith("www.")) d = d.substring(4)
            return sites.any { d == it || d.endsWith(".$it") }
        }
    }
}
