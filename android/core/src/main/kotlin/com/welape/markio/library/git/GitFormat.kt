package com.welape.markio.library.git

import com.welape.markio.library.Digest
import java.security.MessageDigest

/** 一个仓库用哪一种散列。编号都写成小写的十六进制，长度由它定，别处不写死。 */
internal enum class GitFormat(val label: String, /** 编号有几个字节，写出来是两倍的字。 */ val size: Int, private val algorithm: String) {
    Sha1("sha1", 20, "SHA-1"), Sha256("sha256", 32, "SHA-256");

    /** 没有这个分支的时候，旧编号这么写。 */
    val zero: String = "0".repeat(size * 2)

    fun digest(): MessageDigest = MessageDigest.getInstance(algorithm)

    /** 编号就是内容的散列，前面接上是什么、有多长。内容由叫的人接着喂。 */
    fun digest(kind: String, size: Long): MessageDigest = digest().apply { update("$kind $size\u0000".toByteArray()) }

    fun id(kind: String, data: ByteArray): String = Digest.hex(digest(kind, data.size.toLong()).digest(data))

    fun isId(text: String): Boolean = text.length == size * 2 && text.all { it in '0'..'9' || it in 'a'..'f' }

    companion object {
        fun named(name: String): GitFormat? = entries.firstOrNull { it.label == name }
    }
}

/** `0a1f` 换回字节。 */
internal fun unhex(text: String): ByteArray = ByteArray(text.length / 2) { (Character.digit(text[it * 2], 16) shl 4 or Character.digit(text[it * 2 + 1], 16)).toByte() }
