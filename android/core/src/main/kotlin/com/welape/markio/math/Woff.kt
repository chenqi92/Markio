package com.welape.markio.math

import java.io.ByteArrayInputStream
import java.io.DataInputStream
import java.util.zip.InflaterInputStream

/** 按大端读数的一段。 */
internal class Bytes(private val data: ByteArray, var at: Int = 0) {
    fun u8() = data[at++].toInt() and 0xFF
    fun s8() = data[at++].toInt()
    fun u16() = (u8() shl 8) or u8()
    fun s16() = u16().toShort().toInt()
    fun u32() = (u16() shl 16) or u16()
    fun name() = String(data, at, 4, Charsets.ISO_8859_1).also { at += 4 }

    /** 往后 `length` 个字节，自己另读。 */
    fun part(length: Int) = Bytes(data, at).also { at += length }

    /** 一个字节放得下七位，最高位说后面还有没有。 */
    fun long(): Int {
        var value = 0
        while (true) {
            val one = u8()
            value = value shl 7 or (one and 0x7F)
            if (one < 0x80) return value
        }
    }

    /** 小的一个字节，大的两三个。 */
    fun short() = when (val one = u8()) { 253 -> u16(); 254 -> 506 + u8(); 255 -> 253 + u8(); else -> one }
}

/** 解开一个字体：各张表，和每个字的形状。格式是 WOFF2，只是里面那一段换了压法，前面多了来历，见 `unpack-math.mjs`。 */
internal class Woff(file: ByteArray) {
    /** 按字体单位，往上是正的。 */
    class Box(val left: Int, val bottom: Int, val right: Int, val top: Int)

    /** 一圈：每个点在哪里，在不在线上。 */
    private class Loop(val xs: IntArray, val ys: IntArray, val on: BooleanArray) {
        val size get() = xs.size
        fun moved(x: Int, y: Int) = Loop(IntArray(size) { xs[it] + x }, IntArray(size) { ys[it] + y }, on)
    }

    private class Piece(val glyph: Int, val x: Int, val y: Int)

    /** 转过写法的那一张不在里面，见 [shapes]。 */
    val tables = HashMap<String, ByteArray>()
    val shapes: List<Outline>
    val boxes: List<Box>

    init {
        val head = Bytes(file, ORIGIN)
        require(head.name() == "wOF2") { "不是 WOFF2" }
        head.at = ORIGIN + 12
        val count = head.u16()
        head.at = ORIGIN + 48
        val list = List(count) {
            val flags = head.u8()
            val (index, turn) = (flags and 0x3F) to (flags shr 6)
            val tag = if (index == 0x3F) head.name() else TAGS.getOrElse(index) { "#$index" }
            val length = head.long()
            // 字形那两张默认就是转过写法的，别的默认没转。
            val isTurned = if (tag == "glyf" || tag == "loca") turn != 3 else turn != 0
            require(isTurned == (tag == "glyf" || tag == "loca")) { "$tag 的写法不认得" }
            tag to if (isTurned) head.long() else length
        }
        DataInputStream(InflaterInputStream(ByteArrayInputStream(file, head.at, file.size - head.at))).use { for ((tag, length) in list) tables[tag] = ByteArray(length).also(it::readFully) }
        val loops = read(Bytes(tables.getValue("glyf")))
        shapes = loops.map(::drawn)
        boxes = loops.map(::around)
    }

    private fun read(head: Bytes): List<List<Loop>> {
        head.at = 4
        val count = head.u16()
        head.at = 8
        val sizes = IntArray(7) { head.u32() }
        val (contours, points, flags, places) = List(4) { head.part(sizes[it]) }
        val parts = head.part(sizes[4])
        val pieces = HashMap<Int, List<Piece>>()
        val loops = List(count) { glyph ->
            val lines = contours.s16()
            if (lines == 0) return@List ArrayList()
            if (lines < 0) {
                pieces[glyph] = pieces(parts, places)
                return@List ArrayList()
            }
            val lengths = IntArray(lines) { points.short() }
            var (x, y) = 0 to 0
            ArrayList(lengths.map { length ->
                val loop = Loop(IntArray(length), IntArray(length), BooleanArray(length))
                for (at in 0 until length) {
                    val flag = flags.u8()
                    move(flag and 0x7F, places) { dx, dy -> x += dx; y += dy }
                    loop.xs[at] = x
                    loop.ys[at] = y
                    loop.on[at] = flag < 0x80
                }
                loop
            }).also { places.short() }
        }
        // 由别的字拼成的，等都读出来了再拼。
        for ((glyph, all) in pieces.toSortedMap()) for (piece in all) loops.getOrNull(piece.glyph)?.toList()?.mapTo(loops[glyph]) { it.moved(piece.x, piece.y) }
        return loops
    }

    private fun pieces(from: Bytes, places: Bytes): List<Piece> {
        val all = ArrayList<Piece>()
        var hasNotes = false
        while (true) {
            val (flags, glyph) = from.u16() to from.u16()
            val (x, y) = if (flags and 1 != 0) from.s16() to from.s16() else from.s8() to from.s8()
            // 缩放过的部件这个字体里没有，跳过那几个数就好。
            from.at += if (flags and 8 != 0) 2 else if (flags and 0x40 != 0) 4 else if (flags and 0x80 != 0) 8 else 0
            all += if (flags and 2 != 0) Piece(glyph, x, y) else Piece(glyph, 0, 0)
            hasNotes = hasNotes || flags and 0x100 != 0
            if (flags and 0x20 == 0) break
        }
        if (hasNotes) places.short()
        return all
    }

    /** 横竖各挪多少。常见的小步子一个字节就够。 */
    private inline fun move(flag: Int, from: Bytes, to: (Int, Int) -> Unit) {
        val one = from.u8()
        if (flag < 10) return to(0, signed(flag, (flag and 14 shl 7) + one))
        if (flag < 20) return to(signed(flag, (flag - 10 and 14 shl 7) + one), 0)
        if (flag < 84) {
            val own = flag - 20
            return to(signed(flag, 1 + (own and 0x30) + (one shr 4)), signed(flag shr 1, 1 + (own and 0x0C shl 2) + (one and 0x0F)))
        }
        val two = from.u8()
        if (flag < 120) {
            val own = flag - 84
            return to(signed(flag, 1 + (own / 12 shl 8) + one), signed(flag shr 1, 1 + (own % 12 shr 2 shl 8) + two))
        }
        val three = from.u8()
        if (flag < 124) return to(signed(flag, (one shl 4) + (two shr 4)), signed(flag shr 1, (two and 0x0F shl 8) + three))
        to(signed(flag, (one shl 8) + two), signed(flag shr 1, (three shl 8) + from.u8()))
    }

    private fun signed(flag: Int, value: Int) = if (flag and 1 != 0) value else -value

    /** 连着两个不在线上的点，中间省掉了一个在线上的。 */
    private fun drawn(loops: List<Loop>): Outline {
        val out = Outline.Maker()
        for (loop in loops) if (loop.size > 1) {
            val size = loop.size
            val from = loop.on.indexOfFirst { it }
            fun x(at: Int) = loop.xs[at].toDouble()
            fun y(at: Int) = loop.ys[at].toDouble()
            val startX = if (from >= 0) x(from) else (x(size - 1) + x(0)) / 2
            val startY = if (from >= 0) y(from) else (y(size - 1) + y(0)) / 2
            out.move(startX, startY)
            var step = 1
            while (step <= size) {
                val own = (from + step + size) % size
                val next = (from + step + 1 + size) % size
                when {
                    loop.on[own] -> out.line(x(own), y(own))
                    step == size -> out.quad(x(own), y(own), startX, startY)
                    loop.on[next] -> { out.quad(x(own), y(own), x(next), y(next)); step++ }
                    else -> out.quad(x(own), y(own), (x(own) + x(next)) / 2, (y(own) + y(next)) / 2)
                }
                step++
            }
            out.close()
        }
        return out.make()
    }

    private fun around(loops: List<Loop>) = if (loops.all { it.size == 0 }) Box(0, 0, 0, 0) else Box(loops.minOf { it.xs.min() }, loops.minOf { it.ys.min() }, loops.maxOf { it.xs.max() }, loops.maxOf { it.ys.max() })

    companion object {
        /** 开头是原来那个文件的摘要，占这么长。 */
        const val ORIGIN = 32
        private val TAGS = listOf(
            "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx",
            "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        )
    }
}
