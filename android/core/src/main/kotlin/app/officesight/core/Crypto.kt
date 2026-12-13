package app.officesight.core

import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

object Crypto {
    private val SALT = "HCL-OfficeConnect/v1/office-password".toByteArray(Charsets.UTF_8)   // fixed for compatibility, never rename
    const val ITERATIONS = 200_000
    private val rng = SecureRandom()

    /** PBKDF2-HMAC-SHA256 of the office password, 32 bytes. Same result as the Windows and Mac apps. */
    fun deriveKey(password: String): ByteArray = pbkdf2(password.toByteArray(Charsets.UTF_8), SALT, ITERATIONS, 32)

    /** Written out so every Android version and JVM gives the same bytes (UTF-8 password, empty password allowed). */
    fun pbkdf2(password: ByteArray, salt: ByteArray, iterations: Int, length: Int): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        // HMAC pads the key with zeros, so an empty key is the same as one zero byte (SecretKeySpec refuses empty keys).
        mac.init(SecretKeySpec(if (password.isEmpty()) byteArrayOf(0) else password, "HmacSHA256"))
        val out = ByteArray(length)
        var block = 1
        var off = 0
        while (off < length) {
            mac.update(salt)
            mac.update(byteArrayOf((block ushr 24).toByte(), (block ushr 16).toByte(), (block ushr 8).toByte(), block.toByte()))
            var u = mac.doFinal()
            val t = u.copyOf()
            for (i in 1 until iterations) {
                u = mac.doFinal(u)
                for (j in t.indices) t[j] = (t[j].toInt() xor u[j].toInt()).toByte()
            }
            val n = minOf(t.size, length - off)
            System.arraycopy(t, 0, out, off, n)
            off += n
            block++
        }
        return out
    }

    fun hmac(key: ByteArray, vararg parts: ByteArray): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(if (key.isEmpty()) byteArrayOf(0) else key, "HmacSHA256"))
        for (p in parts) if (p.isNotEmpty()) mac.update(p)
        return mac.doFinal()
    }

    fun random(n: Int): ByteArray = ByteArray(n).also { synchronized(rng) { rng.nextBytes(it) } }

    fun encrypt(key: ByteArray, iv: ByteArray, plain: ByteArray): ByteArray = aes(Cipher.ENCRYPT_MODE, key, iv, plain)

    fun decrypt(key: ByteArray, iv: ByteArray, cipher: ByteArray): ByteArray =
        try { aes(Cipher.DECRYPT_MODE, key, iv, cipher) } catch (e: Exception) { throw ProtocolException("Decryption failed") }

    private fun aes(mode: Int, key: ByteArray, iv: ByteArray, input: ByteArray): ByteArray {
        val c = Cipher.getInstance("AES/CBC/PKCS5Padding")
        c.init(mode, SecretKeySpec(key, "AES"), IvParameterSpec(iv))
        return c.doFinal(input)
    }

    /** Constant-time compare. */
    fun equal(a: ByteArray, b: ByteArray): Boolean {
        if (a.size != b.size) return false
        var d = 0
        for (i in a.indices) d = d or (a[i].toInt() xor b[i].toInt())
        return d == 0
    }
}
