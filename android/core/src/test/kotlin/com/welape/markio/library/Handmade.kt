package com.welape.markio.library

import com.welape.markio.library.git.GitFormat
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.MessageDigest
import java.util.zip.DeflaterOutputStream
import kotlin.concurrent.thread

/** 真的 git 造不出来的那些回应，一个字节一个字节地拼：说得太大的、多得离谱的。 */
internal object Handmade {
    private val format = GitFormat.Sha1

    fun packet(data: ByteArray): ByteArray = "%04x".format(data.size + 4).toByteArray() + data
    fun packet(text: String): ByteArray = packet("$text\n".toByteArray())
    val end: ByteArray get() = "0000".toByteArray()
    val greeting: ByteArray get() = packet("version 2") + packet("ls-refs=unborn") + packet("fetch=shallow filter") + packet("object-format=sha1") + end

    /** 一包：每一样是种类、多大、内容（一段段给，不整个拿着）。 */
    class Pack(count: Int) {
        private val sum = format.digest()
        private val out = ByteArrayOutputStream()

        init {
            put("PACK".toByteArray() + byteArrayOf(0, 0, 0, 2) + ByteArray(4) { (count shr 24 - 8 * it).toByte() })
        }

        private fun put(data: ByteArray) {
            sum.update(data)
            out.write(data)
        }

        fun add(kind: Int, size: Long, pour: (OutputStream) -> Unit): Pack {
            var head = kind shl 4 or (size and 15).toInt()
            var left = size shr 4
            while (left > 0) {
                put(byteArrayOf((head or 128).toByte()))
                head = (left and 127).toInt()
                left = left shr 7
            }
            put(byteArrayOf(head.toByte()))
            put(ByteArrayOutputStream().also { bytes -> DeflaterOutputStream(bytes).use(pour) }.toByteArray())
            return this
        }

        fun done(): ByteArray = out.toByteArray() + sum.digest()
    }

    /** 装在取东西的回应里。 */
    fun reply(pack: ByteArray): ByteArray = ByteArrayOutputStream().also { out ->
        out.write(packet("packfile"))
        for (at in pack.indices step 65_000) out.write(packet(byteArrayOf(1) + pack.copyOfRange(at, minOf(pack.size, at + 65_000))))
        out.write(end)
    }.toByteArray()

    /** 一个仓库，只有一个文件夹，里面 `count` 项全是一样的。几百 KB 就说得出几百万项。 */
    fun flat(count: Int): Transport {
        val entry = "100644 a\u0000".toByteArray() + ByteArray(20) { 7 }
        val size = entry.size.toLong() * count
        fun pour(take: (ByteArray) -> Unit) = repeat(count) { take(entry) }
        val tree = Digest.hex(format.digest("tree", size).also { sum: MessageDigest -> pour(sum::update) }.digest())
        val commit = "tree $tree\nauthor a <a@a> 1 +0000\ncommitter a <a@a> 1 +0000\n\nx\n".toByteArray()
        val pack = Pack(2).add(1, commit.size.toLong()) { it.write(commit) }.add(2, size) { out -> pour(out::write) }.done()
        val refs = format.id("commit", commit).let { packet("$it HEAD symref-target:refs/heads/main") + packet("$it refs/heads/main") + end }
        val trees = reply(pack)
        return Transport { ask -> HttpReply(200, body = if (ask.method == "GET") greeting else if (ask.isRefs) refs else trees) }
    }

    /** 端口上真的开一扇门，来一个请求，照 `answer` 往外写。 */
    class Door(private val answer: (OutputStream) -> Unit) : AutoCloseable {
        private val door = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
        val at = "http://127.0.0.1:${door.localPort}"

        init {
            thread(isDaemon = true) {
                while (true) {
                    val one = try {
                        door.accept()
                    } catch (_: IOException) {
                        return@thread
                    }
                    thread(isDaemon = true) { runCatching { one.use(::serve) } }
                }
            }
        }

        private fun serve(one: Socket) {
            val input = BufferedInputStream(one.getInputStream())
            val head = StringBuilder()
            while (!head.endsWith("\r\n\r\n")) input.read().let { if (it < 0) return else head.append(it.toChar()) }
            input.readNBytes(Regex("(?i)content-length: (\\d+)").find(head)?.groupValues?.get(1)?.toInt() ?: 0)
            BufferedOutputStream(one.getOutputStream()).use(answer)
        }

        override fun close() = door.close()
    }
}
