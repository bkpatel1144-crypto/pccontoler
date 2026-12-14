package app.officesight.signer

import com.android.apksig.ApkSigner
import com.android.apksig.ApkVerifier
import java.io.File
import java.security.KeyStore
import java.security.PrivateKey
import java.security.cert.X509Certificate
import kotlin.system.exitProcess

/**
 * sign KEYSTORE PASSWORD_FILE IN.apk OUT.apk   (alias "officesight")
 * verify FILE.apk
 * Same result as Android's apksigner: v1, v2 and v3 signatures, so phones accept updates signed with the same key.
 */
fun main(args: Array<String>) {
    when (args.firstOrNull()) {
        "sign" -> {
            if (args.size != 5) usage()
            val pass = File(args[2]).readText().trim().toCharArray()
            val ks = KeyStore.getInstance("PKCS12")
            File(args[1]).inputStream().use { ks.load(it, pass) }
            val key = ks.getKey("officesight", pass) as PrivateKey
            val certs = ks.getCertificateChain("officesight").map { it as X509Certificate }
            val cfg = ApkSigner.SignerConfig.Builder("officesight", key, certs).build()
            val out = File(args[4])
            ApkSigner.Builder(listOf(cfg))
                .setInputApk(File(args[3]))
                .setOutputApk(out)
                .setV1SigningEnabled(true)
                .setV2SigningEnabled(true)
                .setV3SigningEnabled(true)
                .setMinSdkVersion(26)
                .build()
                .sign()
            verify(out)
        }
        "verify" -> { if (args.size != 2) usage(); verify(File(args[1])) }
        else -> usage()
    }
}

private fun verify(f: File) {
    val r = ApkVerifier.Builder(f).build().verify()
    if (!r.isVerified) {
        r.errors.forEach { println("error: $it") }
        println("NOT VERIFIED: ${f.name}")
        exitProcess(1)
    }
    val cert = r.signerCertificates.first()
    val sha = java.security.MessageDigest.getInstance("SHA-256").digest(cert.encoded).joinToString(":") { "%02X".format(it) }
    println("OK ${f.name}: v1=${r.isVerifiedUsingV1Scheme} v2=${r.isVerifiedUsingV2Scheme} v3=${r.isVerifiedUsingV3Scheme} ${cert.subjectX500Principal.name}")
    println("   certificate SHA-256 $sha")
}

private fun usage(): Nothing {
    println("usage: sign KEYSTORE PASSWORD_FILE IN.apk OUT.apk | verify FILE.apk")
    exitProcess(2)
}
