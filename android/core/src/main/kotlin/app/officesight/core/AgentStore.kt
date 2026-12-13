package app.officesight.core

import java.io.File
import java.io.RandomAccessFile
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale

object Clock {
    fun format(pattern: String, date: Date = Date()): String = SimpleDateFormat(pattern, Locale.ROOT).format(date)
    fun day(date: Date = Date()): String = format("yyyy-MM-dd", date)
    fun minute(date: Date = Date()): String = format("HH:mm", date)
}

/**
 * Everything the employee app keeps on the device (in its private folder): audit log, minute-by-minute activity,
 * screenshot history. Same file formats as the Windows and Mac agents.
 */
class AgentStore(val dir: File) {
    private val lock = Any()
    val activityDir = File(dir, "activity")
    val shotsDir = File(dir, "shots")
    val auditFile = File(dir, "audit.log")
    val policyFile = File(dir, "policy.txt")

    init {
        listOf(dir, activityDir, shotsDir).forEach { it.mkdirs() }
    }

    // ---------- audit ----------

    fun audit(text: String) {
        append(auditFile, Clock.format("yyyy-MM-dd HH:mm:ss") + "  " + text.replace('\n', ' ') + "\n")
        trim(auditFile, 2_000_000)
    }

    fun auditTail(lines: Int = 200): List<String> = synchronized(lock) {
        try { auditFile.readLines(Charsets.UTF_8).takeLast(lines) } catch (e: Exception) { emptyList() }
    }

    private fun append(f: File, text: String) = synchronized(lock) {
        try { f.appendText(text, Charsets.UTF_8) } catch (_: Exception) {}
    }

    /** Keeps the newest half of a file once it grows past [max] bytes. */
    private fun trim(f: File, max: Long) = synchronized(lock) {
        if (f.length() <= max) return@synchronized
        try {
            val data = f.readBytes()
            var start = data.size - (max / 2).toInt()
            while (start < data.size && data[start] != '\n'.code.toByte()) start++
            f.writeBytes(data.copyOfRange(minOf(start + 1, data.size), data.size))
        } catch (_: Exception) {}
    }

    // ---------- activity: activity/yyyy-MM-dd.tsv, one line per minute: HH:mm \t a|i \t app \t title ----------

    fun recordMinute(day: String, minute: String, active: Boolean, app: String, title: String) {
        if (!dayOk(day) || minute.length != 5) return
        fun clean(s: String) = s.replace('\t', ' ').replace('\n', ' ').replace('\r', ' ').take(200)
        append(File(activityDir, "$day.tsv"), "$minute\t${if (active) "a" else "i"}\t${clean(app)}\t${clean(title)}\n")
    }

    fun report(day: String): DayReport {
        if (!dayOk(day)) throw RemoteException("Bad date")
        val r = DayReport(day)
        val text = try { File(activityDir, "$day.tsv").readText(Charsets.UTF_8) } catch (e: Exception) { return r }
        val apps = HashMap<String, Int>()
        val sites = HashMap<String, Int>()
        val seen = HashSet<String>()
        for (line in text.split('\n', '\r')) {
            val p = line.split("\t")
            if (p.size < 2 || p[0].length != 5 || !seen.add(p[0])) continue
            val hour = p[0].take(2).toIntOrNull() ?: continue
            if (hour !in 0..23) continue
            if (p[1] == "a") {
                r.activeMinutes++
                r.hours[hour]++
                if (r.first.isEmpty()) r.first = p[0]
                r.last = p[0]
                val app = p.getOrElse(2) { "" }
                apps.merge(app.ifEmpty { "Other" }, 1, Int::plus)
                if (app.lowercase() in BROWSERS && p.size > 3 && p[3].isNotBlank()) sites.merge(pageName(p[3], app), 1, Int::plus)
            } else {
                r.idleMinutes++
            }
        }
        fun top(d: Map<String, Int>) = d.entries.sortedWith(compareBy<Map.Entry<String, Int>>({ -it.value }, { it.key })).take(20).map { it.key to it.value }
        r.apps = top(apps)
        r.sites = top(sites)
        return r
    }

    fun pruneActivity(keepDays: Int = 60) = prune(activityDir, keepDays) { if (it.endsWith(".tsv")) it.dropLast(4) else null }

    // ---------- screenshots: shots/yyyy-MM-dd/HHmmss.jpg ----------

    fun saveShot(jpeg: ByteArray, date: Date = Date()) {
        val d = File(shotsDir, Clock.day(date))
        d.mkdirs()
        try { File(d, Clock.format("HHmmss", date) + ".jpg").writeBytes(jpeg) } catch (_: Exception) {}
    }

    fun shots(day: String): List<String> {
        if (!dayOk(day)) throw RemoteException("Bad date")
        return (File(shotsDir, day).list() ?: emptyArray()).filter { it.endsWith(".jpg") }.map { it.dropLast(4) }.filter { nameOk(it) }.sorted()
    }

    fun shot(day: String, name: String): ByteArray {
        if (!dayOk(day) || !nameOk(name)) throw RemoteException("Bad screenshot name")
        val f = File(File(shotsDir, day), "$name.jpg")
        if (!f.isFile) throw RemoteException("That screenshot was deleted.")
        return f.readBytes()
    }

    fun pruneShots(keepDays: Int) = prune(shotsDir, maxOf(1, keepDays)) { if (dayOk(it)) it else null }

    private fun prune(folder: File, keepDays: Int, day: (String) -> String?) {
        val c = Calendar.getInstance().apply { add(Calendar.DAY_OF_YEAR, -keepDays) }
        val limit = Clock.day(c.time)
        for (name in folder.list() ?: emptyArray()) {
            val d = day(name) ?: continue
            if (d < limit) File(folder, name).deleteRecursively()
        }
    }

    companion object {
        val BROWSERS = setOf(
            "chrome", "google chrome", "firefox", "microsoft edge", "edge", "brave", "brave browser", "opera", "samsung internet",
            "safari", "vivaldi", "chromium", "arc", "duckduckgo", "mi browser",
        )
        private val dayRe = Regex("^\\d{4}-\\d{2}-\\d{2}$")
        private val nameRe = Regex("^\\d{6}$")
        fun dayOk(s: String) = dayRe.matches(s)
        fun nameOk(s: String) = nameRe.matches(s)

        /** "YouTube – Google Chrome – Anna" → "YouTube"; on Android the title is already the site (youtube.com). */
        fun pageName(title: String, app: String): String {
            var t = title.trim()
            val suffixes = listOf(" - $app", " — $app", " – $app", " - Google Chrome", " - Microsoft Edge", " — Mozilla Firefox",
                " - Mozilla Firefox", " - Brave", " - Opera", " - Vivaldi")
            var changed = true
            while (changed) {
                changed = false
                for (s in suffixes) if (t.lowercase().endsWith(s.lowercase())) { t = t.dropLast(s.length).trim(); changed = true }
                val m = Regex(" - Person \\d+$").find(t)
                if (m != null) { t = t.removeRange(m.range); changed = true }
            }
            return t.ifEmpty { "(new tab)" }
        }
    }
}

/** Messages and alerts waiting for the admin, cleared when the admin reads them. */
class TextQueue(private val limit: Int = 200) {
    private val items = ArrayList<String>()
    fun add(line: String) = synchronized(items) { items.add(line); while (items.size > limit) items.removeAt(0) }
    val count: Int get() = synchronized(items) { items.size }
    fun take(): String = synchronized(items) { val s = items.joinToString("\n"); items.clear(); s }
}

/** File requests from the admin (ls, get, put, outdone) on this device's own storage. Same rules as the Mac agent. */
class FileAccess(private val roots: () -> List<String>, private val deniedHint: String) {
    fun list(path: String): Msg {
        val entries = ArrayList<RemoteEntry>()
        if (path.isEmpty()) {
            for (r in roots()) entries.add(RemoteEntry(r, true))
        } else {
            if (!path.startsWith("/")) throw RemoteException("Invalid folder")
            val d = File(path)
            if (!d.isDirectory) throw RemoteException("That folder doesn't exist.")
            val names = d.list() ?: throw RemoteException("This phone doesn't allow OfficeSight to open that folder. $deniedHint")
            for (n in names) {
                if (n.startsWith(".") || n.endsWith(".ocpart")) continue
                val f = File(d, n)
                if (!f.exists()) continue
                entries.add(RemoteEntry(n, f.isDirectory, if (f.isDirectory) 0 else f.length(), f.lastModified().takeIf { it > 0 }))
            }
            entries.sortWith(compareBy<RemoteEntry>({ !it.isDir }, { it.name.lowercase() }))
        }
        return Msg("list").also { it.body = RemoteEntry.encode(entries) }
    }

    fun get(path: String, offset: Long, length: Int): Msg {
        if (!path.startsWith("/")) throw RemoteException("Invalid file path")
        val f = File(path)
        if (!f.exists() || f.isDirectory) throw RemoteException("That file doesn't exist.")
        val raf = try { RandomAccessFile(f, "r") } catch (e: Exception) { throw RemoteException("This phone doesn't allow OfficeSight to open that file. $deniedHint") }
        raf.use {
            val size = it.length()
            val off = offset.coerceIn(0, size)
            it.seek(off)
            val n = minOf(length.coerceIn(0, Const.CHUNK_SIZE).toLong(), size - off).toInt()
            val b = ByteArray(n)
            it.readFully(b)
            return Msg("data").set("size", size).also { m -> m.body = b }
        }
    }

    fun put(path: String, offset: Long, final: Boolean, data: ByteArray): Msg {
        val name = RemotePath.fileName(path)
        if (!path.startsWith("/") || name.isEmpty() || path.endsWith("/") || name == "." || name == "..") throw RemoteException("Invalid destination path")
        val target = File(path)
        val dir = target.parentFile ?: throw RemoteException("Invalid destination path")
        dir.mkdirs()
        val partial = File(path + ".ocpart")
        try {
            if (offset == 0L) {
                partial.delete()
                if (!partial.createNewFile()) throw RemoteException("This phone doesn't allow OfficeSight to save files in that folder. $deniedHint")
            }
            if (!partial.exists() || partial.length() != offset) throw RemoteException("Upload interrupted; please send the file again.")
            java.io.FileOutputStream(partial, true).use { it.write(data) }
        } catch (e: RemoteException) {
            throw e
        } catch (e: Exception) {
            throw RemoteException("This phone doesn't allow OfficeSight to save files in that folder. $deniedHint")
        }
        var saved = path
        if (final) {
            val u = unique(target)
            if (!partial.renameTo(u)) throw RemoteException("Could not save the file on this phone.")
            saved = u.path.replace(File.separatorChar, '/')
        }
        return Msg("ok").set("saved", saved)
    }

    fun moveToSent(rawName: String, outbox: File): String {
        val name = RemotePath.fileName(rawName)
        if (name.isEmpty() || name == "." || name == "..") throw RemoteException("Missing file name")
        val src = File(outbox, name)
        if (!src.exists()) throw RemoteException("That file doesn't exist.")
        val sent = File(outbox, "Sent")
        sent.mkdirs()
        val dest = unique(File(sent, name))
        if (!src.renameTo(dest)) {
            src.copyTo(dest)
            src.delete()
        }
        return dest.path.replace(File.separatorChar, '/')
    }

    companion object {
        /** "report.pdf" → "report (2).pdf" when the name is taken. */
        fun unique(f: File): File {
            if (!f.exists()) return f
            val dir = f.parentFile
            val ext = RemotePath.ext(f.name)
            val base = if (ext.isEmpty()) f.name else f.name.dropLast(ext.length + 1)
            var i = 2
            while (true) {
                val c = File(dir, if (ext.isEmpty()) "$base ($i)" else "$base ($i).$ext")
                if (!c.exists()) return c
                i++
            }
        }
    }
}
