package com.welape.markio.library.git

import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import java.nio.channels.FileChannel

/**
 * 取来的、要送出去的一大包先放在这里：小的留在内存，大了就写到文件里，读的时候要哪一段读哪一段。
 * 手机给一个应用的内存不多，绝不整个拿着。
 */
internal class Spool(
    /** 内存里最多留这么多。 */
    private val small: Int = 1 shl 20,
    /** 再多就不收了。 */
    private val most: Long = MOST,
    private val folder: File = File(System.getProperty("java.io.tmpdir").orEmpty()),
) : AutoCloseable {
    private class Memory : ByteArrayOutputStream() {
        fun copy(at: Int, into: ByteArray, from: Int, size: Int) {
            buf.copyInto(into, from, at, at + size)
        }
    }

    @Volatile private var memory: Memory? = Memory()
    @Volatile private var file: FileChannel? = null

    /** 关上以后还可能有几个字节晚到：叫停的时候，网络那边正收到一半。 */
    private var isClosed = false

    @Volatile
    var size = 0L
        private set

    val isOnDisk: Boolean get() = file != null

    @Synchronized
    fun write(data: ByteArray, from: Int = 0, count: Int = data.size - from) {
        if (size + count > most) throw Web.tooLarge("对面的内容")
        saving {
            if (isClosed) throw closed()
            if (size + count > small) memory?.let(::spill)
            memory?.write(data, from, count) ?: put(ByteBuffer.wrap(data, from, count), size)
        }
        size += count
    }

    private fun closed() = IOException("已经关上了")

    /** 从 `at` 起读，返回读到几个字节，到头了是零。几个线程一起读也行。 */
    fun read(at: Long, into: ByteArray, from: Int = 0, count: Int = into.size - from): Int {
        val more = minOf(count.toLong(), size - at).toInt()
        if (more <= 0) return 0
        memory?.let {
            it.copy(at.toInt(), into, from, more)
            return more
        }
        val target = ByteBuffer.wrap(into, from, more)
        saving { while (target.hasRemaining()) if ((file ?: throw closed()).read(target, at + target.position() - from) < 0) throw IOException("少了一截") }
        return more
    }

    private fun put(data: ByteBuffer, at: Long) {
        val start = data.position()
        val file = file ?: throw closed()
        while (data.hasRemaining()) file.write(data, at + data.position() - start)
    }

    private fun spill(held: Memory) {
        folder.mkdirs()
        val place = File.createTempFile("markio-", ".pack", folder)
        try {
            file = RandomAccessFile(place, "rw").channel
        } finally {
            // 名字先抹掉，开着的照样能用。应用半路被收走，也不会在磁盘上留下东西。
            place.delete()
        }
        put(ByteBuffer.wrap(held.toByteArray()), 0)
        memory = null
    }

    private fun <T> saving(work: () -> T): T = try {
        work()
    } catch (error: IOException) {
        throw Trouble(Trouble.Code.Other, "这台设备上放不下了：${error.message}", error)
    }

    @Synchronized
    override fun close() {
        isClosed = true
        size = 0
        memory = null
        file?.close()
        file = null
    }

    companion object {
        const val MOST = 2L shl 30
    }
}
