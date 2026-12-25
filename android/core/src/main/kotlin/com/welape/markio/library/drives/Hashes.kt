package com.welape.markio.library.drives

import com.welape.markio.library.Digest
import java.security.MessageDigest
import java.util.Base64

/**
 * OneDrive 给文件算的散列，微软自己定的一种。
 *
 * 隔着 160 个字节对调两处，算出来还是一样，所以只拿来核对取没取全，和认图片这类附件；一篇字换过几行，不能靠它说没变。
 */
internal object QuickXor {
    private const val BITS = 160
    private const val STEP = 11
    private const val SIZE = BITS / 8

    fun of(data: ByteArray): String {
        val stacked = IntArray(BITS)
        var offset = 0
        while (offset + BITS <= data.size) {
            for (i in 0 until BITS) stacked[i] = stacked[i] xor (data[offset + i].toInt() and 0xff)
            offset += BITS
        }
        for (i in 0 until (data.size - offset)) stacked[i] = stacked[i] xor (data[offset + i].toInt() and 0xff)
        val hash = ByteArray(SIZE)
        for (at in 0 until BITS) {
            val bit = (at * STEP) % BITS
            val place = bit / 8
            val shift = bit % 8
            val v = stacked[at]
            hash[place] = (hash[place].toInt() xor ((v shl shift) and 0xff)).toByte()
            if (shift > 0) {
                val next = (place + 1) % SIZE
                hash[next] = (hash[next].toInt() xor (v ushr (8 - shift))).toByte()
            }
        }
        val length = data.size.toLong()
        for (at in 0 until 8) {
            val idx = SIZE - 8 + at
            hash[idx] = (hash[idx].toInt() xor ((length ushr (at * 8)).toInt() and 0xff)).toByte()
        }
        return Base64.getEncoder().encodeToString(hash)
    }

    /** 像是这一种，不是别的。 */
    fun isOne(hash: String?): Boolean {
        if (hash == null || hash.length != 28) return false
        return try {
            Base64.getDecoder().decode(hash).size == SIZE
        } catch (_: IllegalArgumentException) {
            false
        }
    }
}

/** Dropbox 给文件算的散列：每 4 MiB 算一次 SHA-256，拼起来再算一次。 */
internal object ContentHash {
    private const val BLOCK = 4 shl 20

    fun of(data: ByteArray): String {
        val outer = MessageDigest.getInstance("SHA-256")
        val inner = MessageDigest.getInstance("SHA-256")
        var at = 0
        while (at < data.size) {
            val end = minOf(at + BLOCK, data.size)
            inner.reset()
            inner.update(data, at, end - at)
            outer.update(inner.digest())
            at = end
        }
        return Digest.hex(outer.digest())
    }

    fun isOne(hash: String?): Boolean =
        hash != null && hash.length == 64 && hash.all { it in '0'..'9' || it in 'a'..'f' }
}
