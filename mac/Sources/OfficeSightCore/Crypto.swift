import Foundation
import CommonCrypto
import Security

public enum Crypto {
    static let salt = Data("HCL-OfficeConnect/v1/office-password".utf8)   // fixed for compatibility, never rename
    public static let iterations: UInt32 = 200_000

    /// PBKDF2-HMAC-SHA256 of the office password, 32 bytes. Same result as the Windows apps.
    public static func deriveKey(_ password: String) -> Data {
        let pw = Array(password.utf8)
        let pwLen = pw.count
        let pwChars: [CChar] = pwLen == 0 ? [0] : pw.map { CChar(bitPattern: $0) }   // never a nil pointer
        let saltBytes = [UInt8](salt)
        var out = [UInt8](repeating: 0, count: 32)
        let rc = CCKeyDerivationPBKDF(CCPBKDFAlgorithm(kCCPBKDF2), pwChars, pwLen, saltBytes, saltBytes.count,
                                      CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), iterations, &out, out.count)
        precondition(rc == kCCSuccess, "PBKDF2 failed")
        return Data(out)
    }

    public static func hmac(_ key: Data, _ parts: Data...) -> Data { hmac(key, parts: parts) }

    public static func hmac(_ key: Data, parts: [Data]) -> Data {
        var ctx = CCHmacContext()
        key.withUnsafeBytes { CCHmacInit(&ctx, CCHmacAlgorithm(kCCHmacAlgSHA256), $0.baseAddress, key.count) }
        for p in parts where !p.isEmpty {
            p.withUnsafeBytes { CCHmacUpdate(&ctx, $0.baseAddress, p.count) }
        }
        var out = [UInt8](repeating: 0, count: Int(CC_SHA256_DIGEST_LENGTH))
        CCHmacFinal(&ctx, &out)
        return Data(out)
    }

    public static func random(_ n: Int) -> Data {
        var b = [UInt8](repeating: 0, count: n)
        let rc = SecRandomCopyBytes(kSecRandomDefault, n, &b)
        precondition(rc == errSecSuccess, "No random numbers")
        return Data(b)
    }

    static func aes(_ op: CCOperation, key: Data, iv: Data, _ input: Data) throws -> Data {
        var out = [UInt8](repeating: 0, count: input.count + kCCBlockSizeAES128)
        var moved = 0
        let rc = key.withUnsafeBytes { k in
            iv.withUnsafeBytes { v in
                input.withUnsafeBytes { i in
                    CCCrypt(op, CCAlgorithm(kCCAlgorithmAES), CCOptions(kCCOptionPKCS7Padding),
                            k.baseAddress, key.count, v.baseAddress, i.baseAddress, input.count,
                            &out, out.count, &moved)
                }
            }
        }
        guard rc == kCCSuccess else { throw ProtocolError("Decryption failed") }
        return Data(out.prefix(moved))
    }

    public static func encrypt(key: Data, iv: Data, _ plain: Data) throws -> Data { try aes(CCOperation(kCCEncrypt), key: key, iv: iv, plain) }
    public static func decrypt(key: Data, iv: Data, _ cipher: Data) throws -> Data { try aes(CCOperation(kCCDecrypt), key: key, iv: iv, cipher) }

    public static func equal(_ a: Data, _ b: Data) -> Bool {
        guard a.count == b.count else { return false }
        var d: UInt8 = 0
        for (x, y) in zip(a, b) { d |= x ^ y }
        return d == 0
    }

    public static func hex(_ d: Data) -> String { d.map { String(format: "%02x", $0) }.joined() }

    public static func fromHex(_ s: String) -> Data {
        var out = Data()
        var it = s.makeIterator()
        while let a = it.next(), let b = it.next() {
            if let v = UInt8(String([a, b]), radix: 16) { out.append(v) }
        }
        return out
    }

    public static func int64LE(_ v: Int64) -> Data {
        var le = v.littleEndian
        return withUnsafeBytes(of: &le) { Data($0) }
    }
}
