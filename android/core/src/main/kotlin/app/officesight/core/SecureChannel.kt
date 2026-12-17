package app.officesight.core

import java.io.BufferedInputStream
import java.io.DataInputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket

/** Address of the other side, without the IPv6 wrapping Java adds to IPv4 addresses. */
fun Socket.remoteText(): String {
    val a = inetAddress?.hostAddress ?: return "?"
    return a.removePrefix("::ffff:").substringBefore('%')
}

/** Opens a TCP connection with a time limit. */
fun openSocket(host: String, port: Int, timeoutMs: Int): Socket {
    val s = Socket()
    try {
        s.tcpNoDelay = true
        s.keepAlive = true
        s.connect(InetSocketAddress(host, port), timeoutMs)
        return s
    } catch (e: Exception) {
        try { s.close() } catch (_: Exception) {}
        throw OfficeSightException("Can't reach $host (${e.message ?: "no answer"})")
    }
}

fun InputStream.readExact(n: Int): ByteArray {
    val b = ByteArray(n)
    var off = 0
    while (off < n) {
        val r = read(b, off, n - off)
        if (r < 0) throw EOFException("Connection closed")
        off += r
    }
    return b
}

/**
 * Encrypted, authenticated connection keyed by the office password. Byte-compatible with the Windows and Mac apps
 * (see PROTOCOL.md): "OCv1" + nonces, per-direction AES-256-CBC + HMAC-SHA256 keys, encrypt-then-MAC with a sequence number.
 */
class SecureChannel private constructor(val socket: Socket?) {
    private val input: InputStream? = socket?.let { DataInputStream(BufferedInputStream(it.getInputStream(), 65536)) }
    private val output: OutputStream? = socket?.getOutputStream()
    private var sendEnc = ByteArray(0)
    private var sendMac = ByteArray(0)
    private var recvEnc = ByteArray(0)
    private var recvMac = ByteArray(0)
    private var sendSeq = 0L
    private var recvSeq = 0L
    private var maxFrame = Const.MAX_HANDSHAKE_FRAME
    private val sendLock = Any()
    private val recvLock = Any()

    val remoteAddress: String get() = socket?.remoteText() ?: "test"

    private fun deriveKeys(key: ByteArray, cn: ByteArray, sn: ByteArray, isClient: Boolean) {
        val c2sE = Crypto.hmac(key, "c2s-enc".toByteArray(), cn, sn)
        val c2sM = Crypto.hmac(key, "c2s-mac".toByteArray(), cn, sn)
        val s2cE = Crypto.hmac(key, "s2c-enc".toByteArray(), cn, sn)
        val s2cM = Crypto.hmac(key, "s2c-mac".toByteArray(), cn, sn)
        if (isClient) { sendEnc = c2sE; sendMac = c2sM; recvEnc = s2cE; recvMac = s2cM } else { sendEnc = s2cE; sendMac = s2cM; recvEnc = c2sE; recvMac = c2sM }
    }

    /** For the test vectors only: sendEnc, sendMac, recvEnc, recvMac. */
    val keysForTest: List<ByteArray> get() = listOf(sendEnc, sendMac, recvEnc, recvMac)

    /** Builds one frame (length prefix included). The IV is random unless given (test vectors). */
    fun seal(m: Msg, fixedIv: ByteArray? = null): ByteArray = synchronized(sendLock) { sealLocked(m, fixedIv) }

    private fun sealLocked(m: Msg, fixedIv: ByteArray?): ByteArray {
        val iv = fixedIv ?: Crypto.random(16)
        val ct = Crypto.encrypt(sendEnc, iv, m.toBytes())
        val mac = Crypto.hmac(sendMac, longToLE(sendSeq), iv, ct)
        sendSeq++
        val frame = ByteArray(4 + 16 + ct.size + 32)
        System.arraycopy(intToLE(16 + ct.size + 32), 0, frame, 0, 4)
        System.arraycopy(iv, 0, frame, 4, 16)
        System.arraycopy(ct, 0, frame, 20, ct.size)
        System.arraycopy(mac, 0, frame, 20 + ct.size, 32)
        return frame
    }

    /** Sealing and writing under one lock keeps the sequence numbers in order on the wire. */
    fun send(m: Msg) {
        val out = output ?: throw IOException("No connection")
        synchronized(sendLock) {
            val f = sealLocked(m, null)
            out.write(f)
            out.flush()
        }
    }

    fun receive(): Msg {
        val inp = input ?: throw IOException("No connection")
        synchronized(recvLock) {
            val len = inp.readExact(4).int32LE()
            if (len < 64 || len > maxFrame || (len - 48) % 16 != 0) throw MacException()
            return open(inp.readExact(len))
        }
    }

    /** Verifies and decrypts one frame body (without the length prefix). */
    fun open(buf: ByteArray): Msg {
        val len = buf.size
        if (len < 64 || (len - 48) % 16 != 0) throw MacException()
        val iv = buf.copyOfRange(0, 16)
        val ct = buf.copyOfRange(16, len - 32)
        val mac = buf.copyOfRange(len - 32, len)
        val expect = Crypto.hmac(recvMac, longToLE(recvSeq), iv, ct)
        if (!Crypto.equal(mac, expect)) throw MacException()
        recvSeq++
        val pt = try { Crypto.decrypt(recvEnc, iv, ct) } catch (e: Exception) { throw MacException() }
        return Msg.fromBytes(pt)
    }

    fun close() {
        try { socket?.close() } catch (_: Exception) {}
    }

    companion object {
        private val MAGIC = "OCv1".toByteArray(Charsets.US_ASCII)

        /** Admin side. Returns the channel and the agent's `hello`. */
        fun connect(host: String, port: Int, key: ByteArray, timeoutMs: Int = 6000): Pair<SecureChannel, Msg> =
            connectOn(openSocket(host, port, timeoutMs), host, key, timeoutMs)

        /**
         * Admin side on a connection that is already open: a computer on another network dialled the admin app
         * (see [Callback]). The admin still proves the office password first, exactly as in [connect].
         */
        fun connectOn(s: Socket, host: String, key: ByteArray, timeoutMs: Int = 10000): Pair<SecureChannel, Msg> {
            try {
                s.soTimeout = timeoutMs
                s.tcpNoDelay = true
                val ch = SecureChannel(s)
                val cn = Crypto.random(32)
                ch.output!!.write(MAGIC + cn); ch.output.flush()
                val resp = ch.input!!.readExact(36)
                if (!resp.copyOfRange(0, 4).contentEquals(MAGIC)) throw ProtocolException("$host is not an OfficeSight computer")
                val sn = resp.copyOfRange(4, 36)
                ch.deriveKeys(key, cn, sn, isClient = true)
                ch.send(Msg("auth").set("v", Const.VERSION))
                // Updated agents close the connection on a wrong password; older ones answer with a frame we can't verify.
                val first = try { ch.receive() }
                    catch (e: MacException) { throw AuthException("Wrong office password for $host") }
                    catch (e: IOException) { throw AuthException("Wrong office password for $host (or it refused the connection)") }
                if (first.op != "hello") throw AuthException("Connection refused by $host")
                ch.maxFrame = Const.MAX_FRAME
                s.soTimeout = 0
                return ch to first
            } catch (e: Exception) {
                try { s.close() } catch (_: Exception) {}
                if (e is OfficeSightException) throw e
                throw OfficeSightException("Can't connect to $host (${e.message ?: e.javaClass.simpleName})")
            }
        }

        /** Agent side. Throws [AuthException] when the admin used a different office password. */
        fun accept(s: Socket, key: ByteArray): SecureChannel {
            s.soTimeout = 10_000
            s.tcpNoDelay = true
            val ch = SecureChannel(s)
            val first = ch.input!!.readExact(36)
            if (!first.copyOfRange(0, 4).contentEquals(MAGIC)) throw ProtocolException("Not OfficeSight")
            val cn = first.copyOfRange(4, 36)
            val sn = Crypto.random(32)
            ch.output!!.write(MAGIC + sn); ch.output.flush()
            ch.deriveKeys(key, cn, sn, isClient = false)
            val auth = try { ch.receive() } catch (e: MacException) {
                // Just close. Never answer an unproven peer with anything sealed under the office key: such a frame
                // would let whoever connected test password guesses offline.
                throw AuthException("Wrong password")
            }
            if (auth.op != "auth") throw AuthException("Bad handshake")
            ch.maxFrame = Const.MAX_FRAME
            s.soTimeout = 90_000
            return ch
        }

        fun testChannel(key: ByteArray, cn: ByteArray, sn: ByteArray, isClient: Boolean): SecureChannel =
            SecureChannel(null).also { it.deriveKeys(key, cn, sn, isClient) }
    }
}
