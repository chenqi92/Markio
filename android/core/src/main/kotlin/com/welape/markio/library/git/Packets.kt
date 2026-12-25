package com.welape.markio.library.git

import com.welape.markio.library.Trouble
import java.io.ByteArrayOutputStream

/** git 说话用的分包：四位十六进制的长度，连这四个字节一起算，后面跟着内容。`mark` 空的就是有内容的。 */
internal class Packet(val mark: Mark?, val data: ByteArray = ByteArray(0)) {
    /** 没有内容的三种：结束、分段、回应到此为止。 */
    enum class Mark { End, Split, Close }

    /** 当一行字看，末尾的换行不算内容。 */
    val line: String get() = String(data).trimEnd('\n')

    fun startsWith(text: String): Boolean = data.size >= text.length && text.indices.all { data[it].toInt() == text[it].code }
}

/** 一边来一边拆，拆出一包就交给 `take`。 */
internal class PacketReader(private val take: (Packet) -> Unit) {
    private val head = ByteArray(4)
    private var headed = 0
    private var data: ByteArray? = null
    private var filled = 0

    /** 正好停在两包之间。不是的话，后面还有没来的。 */
    val isWhole: Boolean get() = headed == 0 && data == null

    fun feed(bytes: ByteArray, count: Int = bytes.size) {
        var at = 0
        while (at < count) {
            val now = data
            if (now == null) {
                head[headed++] = bytes[at++]
                if (headed == 4) begin()
            } else {
                val more = minOf(now.size - filled, count - at)
                bytes.copyInto(now, filled, at, at + more)
                at += more
                filled += more
                if (filled == now.size) finish(now)
            }
        }
    }

    private fun begin() {
        val size = head.fold(0) { sum, one -> if (sum < 0) sum else Character.digit((one.toInt() and 0xff).toChar(), 16).let { if (it < 0) -1 else sum * 16 + it } }
        if (size < 0 || size == 3) throw broken()
        if (size < 4) {
            headed = 0
            return take(Packet(Packet.Mark.entries[size]))
        }
        val fresh = ByteArray(size - 4)
        data = fresh
        filled = 0
        if (fresh.isEmpty()) finish(fresh)
    }

    private fun finish(whole: ByteArray) {
        headed = 0
        data = null
        take(Packet(null, whole))
    }

    companion object {
        fun broken() = Trouble(Trouble.Code.BadServer, "服务器的回应不完整")

        /** 断在半截、长度不对的都要报错，不能当成到头了。 */
        fun read(bytes: ByteArray): List<Packet> = scan(bytes).let { (all, isWhole) -> if (isWhole) all else throw broken() }

        /** 读到哪里算哪里，说一声是不是都读通了。 */
        fun scan(bytes: ByteArray): Pair<List<Packet>, Boolean> {
            val all = ArrayList<Packet>()
            val reader = PacketReader { all += it }
            return try {
                reader.feed(bytes)
                all to reader.isWhole
            } catch (_: Trouble) {
                all to false
            }
        }
    }
}

/** 一行一包，末尾带换行。 */
internal fun ByteArrayOutputStream.line(text: String) = pack("$text\n".toByteArray())

internal fun ByteArrayOutputStream.pack(data: ByteArray, from: Int = 0) {
    write("%04x".format(java.util.Locale.ROOT, data.size - from + 4).toByteArray())
    write(data, from, data.size - from)
}

internal fun ByteArrayOutputStream.put(mark: Packet.Mark) = write("000${mark.ordinal}".toByteArray())
