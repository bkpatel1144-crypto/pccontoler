package app.officesight.core

import java.io.ByteArrayOutputStream
import java.math.BigDecimal
import java.math.MathContext
import java.nio.ByteBuffer
import java.nio.charset.CodingErrorAction
import java.util.Locale
import java.util.TimeZone

object Const {
    const val PRODUCT = "OfficeSight"
    const val VERSION = "1.3.0"
    const val TCP_PORT = 47810
    const val UDP_PORT = 47811
    /** The admin app listens here for computers on other Wi-Fi networks, which connect out to it. */
    const val CALLBACK_PORT = 47812
    const val MAX_FRAME = 32 * 1024 * 1024
    const val MAX_HANDSHAKE_FRAME = 64 * 1024
    const val CHUNK_SIZE = 1024 * 1024
    /** Widest screen picture an agent sends while no viewing notice is showing (the admin's small preview). */
    const val PREVIEW_MAX_WIDTH = 640
    /** Shortest office password accepted for a new password (older 8-character ones still work). */
    const val MIN_NEW_PASSWORD_LENGTH = 12
    const val WEBSITE = "https://officesight-app.web.app"
    const val FROM_ADMIN = "From Admin"
    const val OUTBOX = "Send to Admin"
    const val DISCOVERY_QUERY = "OCDISCOVER1"
    const val DISCOVERY_REPLY_PREFIX = "OCAGENT1|"
}

/** Errors whose message is meant for the person using the app. */
open class OfficeSightException(message: String) : Exception(message)

/** Bad bytes from the other side. */
class ProtocolException(message: String) : OfficeSightException(message)

/** The other side answered with `err`, or a request was refused: text for the admin. */
class RemoteException(message: String) : OfficeSightException(message)

/** Wrong office password (or not an OfficeSight computer). */
class AuthException(message: String) : OfficeSightException(message)

/** A frame that fails verification: wrong password, or tampered with. */
class MacException : OfficeSightException("The connection could not be verified")

// ---------- .NET BinaryWriter / BinaryReader compatible encoding (little-endian) ----------

class BinWriter {
    private val out = ByteArrayOutputStream()
    val bytes: ByteArray get() = out.toByteArray()

    fun int32(v: Int) {
        out.write(v and 0xFF); out.write(v ushr 8 and 0xFF); out.write(v ushr 16 and 0xFF); out.write(v ushr 24 and 0xFF)
    }

    fun int64(v: Long) {
        for (i in 0 until 8) out.write((v ushr (8 * i)).toInt() and 0xFF)
    }

    fun bool(v: Boolean) = out.write(if (v) 1 else 0)
    fun bytes(d: ByteArray) = out.write(d, 0, d.size)

    /** 7-bit length-prefixed UTF-8, exactly like BinaryWriter.Write(string). */
    fun string(s: String) {
        val utf8 = s.toByteArray(Charsets.UTF_8)
        var n = utf8.size
        while (n >= 0x80) {
            out.write((n and 0x7F) or 0x80)
            n = n ushr 7
        }
        out.write(n)
        out.write(utf8, 0, utf8.size)
    }
}

class BinReader(private val data: ByteArray) {
    var pos = 0
        private set
    val remaining: Int get() = data.size - pos

    private fun take(n: Int): ByteArray {
        if (n < 0 || remaining < n) throw ProtocolException("Bad message")
        val d = data.copyOfRange(pos, pos + n)
        pos += n
        return d
    }

    fun int32(): Int {
        if (remaining < 4) throw ProtocolException("Bad message")
        val v = (data[pos].toInt() and 0xFF) or ((data[pos + 1].toInt() and 0xFF) shl 8) or
            ((data[pos + 2].toInt() and 0xFF) shl 16) or ((data[pos + 3].toInt() and 0xFF) shl 24)
        pos += 4
        return v
    }

    fun int64(): Long {
        if (remaining < 8) throw ProtocolException("Bad message")
        var v = 0L
        for (i in 0 until 8) v = v or ((data[pos + i].toLong() and 0xFF) shl (8 * i))
        pos += 8
        return v
    }

    fun bool(): Boolean = take(1)[0].toInt() != 0
    fun bytes(n: Int): ByteArray = take(n)

    fun string(): String {
        var n = 0
        var shift = 0
        while (true) {
            val b = take(1)[0].toInt() and 0xFF
            n = n or ((b and 0x7F) shl shift)
            if (b and 0x80 == 0) break
            shift += 7
            if (shift > 28) throw ProtocolException("Bad string length")
        }
        val d = take(n)
        val dec = Charsets.UTF_8.newDecoder()
            .onMalformedInput(CodingErrorAction.REPORT)
            .onUnmappableCharacter(CodingErrorAction.REPORT)
        return try { dec.decode(ByteBuffer.wrap(d)).toString() } catch (e: Exception) { throw ProtocolException("Bad text") }
    }
}

fun ByteArray.int32LE(): Int = BinReader(this).int32()
fun intToLE(v: Int): ByteArray = BinWriter().apply { int32(v) }.bytes
fun longToLE(v: Long): ByteArray = BinWriter().apply { int64(v) }.bytes

/** Numbers as invariant text ("0.5", never "0,5" or "5E-1"). */
fun invariant(v: Double): String {
    if (v == Math.rint(v) && Math.abs(v) < 1e15) return v.toLong().toString()
    if (v.isNaN() || v.isInfinite()) return "0"
    return BigDecimal(v).round(MathContext(6)).stripTrailingZeros().toPlainString()
}

// ---------- .NET DateTime ticks (local time), used for file dates ----------

object Ticks {
    const val UNIX_EPOCH_TICKS = 621_355_968_000_000_000L

    fun from(epochMillis: Long): Long {
        val offset = TimeZone.getDefault().getOffset(epochMillis).toLong()
        return UNIX_EPOCH_TICKS + (epochMillis + offset) * 10_000L
    }

    fun toMillis(ticks: Long): Long? {
        if (ticks <= 0) return null
        val local = (ticks - UNIX_EPOCH_TICKS) / 10_000L
        return local - TimeZone.getDefault().getOffset(local)
    }

    /** UTC ticks, used for the rules version. */
    fun utcNow(): Long = UNIX_EPOCH_TICKS + System.currentTimeMillis() * 10_000L
}

fun hex(d: ByteArray): String = d.joinToString("") { String.format(Locale.ROOT, "%02x", it.toInt() and 0xFF) }

fun fromHex(s: String): ByteArray {
    val out = ByteArrayOutputStream()
    var i = 0
    while (i + 1 < s.length) {
        s.substring(i, i + 2).toIntOrNull(16)?.let { out.write(it) }
        i += 2
    }
    return out.toByteArray()
}
