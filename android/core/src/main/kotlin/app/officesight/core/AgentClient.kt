package app.officesight.core

import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** Admin-side connection to one computer or phone. Thread-safe. Calls block, so use them off the main thread. */
class AgentClient private constructor(private val channel: SecureChannel, val hello: Msg, val host: String, val port: Int) {
    private class Pending { val done = CountDownLatch(1); @Volatile var reply: Msg? = null }

    private val lock = Any()
    private val pending = HashMap<Long, Pending>()
    private var nextId = 0L
    @Volatile private var closedFlag = false
    @Volatile var onClosed: (() -> Unit)? = null

    init {
        Thread({ readLoop() }, "AgentClient $host").apply { isDaemon = true }.start()
    }

    val isClosed: Boolean get() = closedFlag
    val machine: String get() = hello["machine"] ?: host
    val user: String get() = hello["user"] ?: ""
    val platform: String get() = KnownPc.normPlatform(hello["platform"])
    val isMac: Boolean get() = platform == "macos"
    val isAndroid: Boolean get() = platform == "android"
    /** The computer's own id (stays the same when its address or network changes). */
    val agentId: String get() = hello["aid"] ?: ""

    private fun readLoop() {
        try {
            while (true) {
                val m = channel.receive()
                val id = m.long("id", -1)
                val p = synchronized(lock) { pending.remove(id) }
                if (p != null) { p.reply = m; p.done.countDown() }
            }
        } catch (_: Exception) {
        } finally {
            close()
        }
    }

    fun request(m: Msg, timeoutMs: Long = 20_000): Msg {
        val p = Pending()
        val id = synchronized(lock) {
            if (closedFlag) throw OfficeSightException("Disconnected from $host")
            nextId++
            pending[nextId] = p
            nextId
        }
        m.set("id", id)
        try { channel.send(m) } catch (e: Exception) {
            synchronized(lock) { pending.remove(id) }
            close()
            throw OfficeSightException("Disconnected from $host")
        }
        if (!p.done.await(timeoutMs, TimeUnit.MILLISECONDS)) {
            synchronized(lock) { pending.remove(id) }
            throw OfficeSightException("No answer from $host")
        }
        val r = p.reply ?: throw OfficeSightException("Disconnected from $host")
        r["err"]?.let { throw RemoteException(it) }
        return r
    }

    /** Fire and forget (mouse and keyboard). */
    fun post(m: Msg) {
        if (closedFlag) return
        try { channel.send(m) } catch (e: Exception) { close() }
    }

    fun list(path: String, asUser: Boolean = true): List<RemoteEntry> =
        RemoteEntry.decode(request(Msg("ls").set("path", path).set("user", asUser), 30_000).body)

    /** Copies a file from the other side into [out]. */
    fun download(remotePath: String, out: OutputStream, asUser: Boolean = true, progress: ((Long, Long) -> Unit)? = null) {
        var off = 0L
        var size = -1L
        while (size < 0 || off < size) {
            val r = request(Msg("get").set("path", remotePath).set("off", off).set("len", Const.CHUNK_SIZE).set("user", asUser), 60_000)
            size = r.long("size", 0)
            if (r.body.isEmpty() && off < size) throw OfficeSightException("The file changed while it was being copied")
            out.write(r.body)
            off += r.body.size
            progress?.invoke(off, size)
            if (size == 0L) break
        }
        out.flush()
    }

    fun download(remotePath: String, local: File, asUser: Boolean = true, progress: ((Long, Long) -> Unit)? = null) {
        val partial = File(local.path + ".ocpart")
        try {
            partial.outputStream().use { download(remotePath, it, asUser, progress) }
            local.delete()
            if (!partial.renameTo(local)) throw OfficeSightException("Could not save ${local.name}")
        } catch (e: Exception) {
            partial.delete()
            throw e
        }
    }

    /** Sends a file; returns the path it was saved to on the other side (made unique there: "name (2).ext"). */
    fun upload(input: InputStream, size: Long, remotePath: String, asUser: Boolean = true, progress: ((Long, Long) -> Unit)? = null): String {
        var off = 0L
        val buf = ByteArray(Const.CHUNK_SIZE)
        while (true) {
            var n = 0
            while (n < buf.size) { val r = input.read(buf, n, buf.size - n); if (r < 0) break; n += r }
            val chunk = buf.copyOf(n)
            val last = n < buf.size || off + n >= size
            val m = Msg("put").set("path", remotePath).set("off", off).set("final", last).set("user", asUser)
            m.body = chunk
            val r = request(m, 60_000)
            off += n
            progress?.invoke(off, maxOf(size, off))
            if (last) return r["saved"] ?: remotePath
        }
    }

    fun upload(local: File, remotePath: String, asUser: Boolean = true, progress: ((Long, Long) -> Unit)? = null): String =
        local.inputStream().use { upload(it, local.length(), remotePath, asUser, progress) }

    fun close() {
        val all: Collection<Pending>
        synchronized(lock) {
            if (closedFlag) return
            closedFlag = true
            all = pending.values.toList()
            pending.clear()
        }
        channel.close()
        all.forEach { it.done.countDown() }
        onClosed?.invoke()
    }

    companion object {
        fun connect(host: String, port: Int = Const.TCP_PORT, key: ByteArray): AgentClient {
            val (ch, hello) = SecureChannel.connect(host, port, key, 6000)
            return AgentClient(ch, hello, host, port)
        }

        /** A computer on another network dialled the admin app: run the admin side of the handshake on that connection. */
        fun fromCallback(s: Socket, key: ByteArray): AgentClient {
            val host = s.remoteText()
            val (ch, hello) = SecureChannel.connectOn(s, host, key, 10_000)
            return AgentClient(ch, hello, host, 0)
        }
    }
}
