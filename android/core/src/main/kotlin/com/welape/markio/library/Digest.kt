package com.welape.markio.library

import java.security.MessageDigest
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/** 认内容和给请求签名用。 */
internal object Digest {
    fun sha256(data: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").digest(data)

    fun hex(bytes: ByteArray): String {
        val out = CharArray(bytes.size * 2)
        for ((at, byte) in bytes.withIndex()) {
            out[at * 2] = DIGITS[byte.toInt() shr 4 and 15]
            out[at * 2 + 1] = DIGITS[byte.toInt() and 15]
        }
        return String(out)
    }

    /** 内容相同就是同一版，不看时间。 */
    fun version(data: ByteArray): String = hex(sha256(data))

    fun hmac(key: ByteArray, text: String): ByteArray =
        Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }.doFinal(text.toByteArray())

    fun md5(text: String): String = hex(MessageDigest.getInstance("MD5").digest(text.toByteArray()))

    private const val DIGITS = "0123456789abcdef"
}
