package com.welape.markio.library.git

import com.welape.markio.library.Cargo
import com.welape.markio.library.Digest
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import java.io.ByteArrayOutputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.util.zip.DataFormatException
import java.util.zip.Deflater
import java.util.zip.Inflater

/** 仓库里的一样东西：`commit`、`tree`、`blob`、`tag`。 */
internal class GitItem(val kind: String, val data: ByteArray)

/**
 * git 一次传过来的一包东西。包放在 [Spool] 里，提交和目录拿在手上，文件要哪一个才解开哪一个。
 *
 * 编号是照内容算的，对不上就找不到，所以找得到的一定是对的。
 */
internal class GitPack private constructor(
    private val spool: Spool, private val format: GitFormat,
    /** 改的是包里没有的，去哪里找。平常不需要：请求里说好了不要这样给。 */
    private val elsewhere: (String) -> GitItem?,
    /** 解开以后加起来最多这么大。几 KB 的改动拼得出几个 GB。 */
    private var most: Long,
    /** 单独一样最多这么大，再大这台设备拿不住。 */
    private val largest: Long,
) : AutoCloseable {
    /** 包里的一样：是什么、解开有多大、压着的从哪里开始。[base]、[about] 是照着哪一样改的。 */
    private class Place(val at: Long, val kind: Int, val size: Long, val body: Long, val base: Long? = null, val about: String? = null)

    /** 太大，拿不住。只是这一样，别的照常。 */
    private class Huge : Exception()

    private val end = spool.size - format.size
    private val places = HashMap<Long, Place>()

    /** 编号在哪里，是哪一种。 */
    private val ids = HashMap<String, Pair<String, Long>>()

    /** 手上有的提交和目录，照编号放。 */
    val commits = HashMap<String, ByteArray>()
    val trees = HashMap<String, ByteArray>()
    private var held = 0L

    /** 里面的文件都是哪几个。 */
    val blobs: Set<String> get() = ids.filterValues { it.first == BLOB }.keys

    /** 有一样太大，说不出编号。 */
    var hasHuge = false
        private set

    val size: Int get() = ids.size

    /** 里面的文件解开以后一共多大。 */
    var weight = 0L
        private set

    /** 刚拼出来的几样，别的常照着它们改。 */
    private val fresh = LinkedHashMap<Long, GitItem>(16, 0.75f, true)
    private var freshSize = 0L

    override fun close() = spool.close()

    /** 没有这一样就是空的。太大拿不住的抛出来。 */
    @Synchronized
    fun read(id: String): GitItem? {
        val (_, at) = ids[id] ?: return null
        val item = try {
            whole(at)
        } catch (_: Huge) {
            throw Web.tooLarge("对面的文件")
        }
        // 是从磁盘上再读一遍的，再核对一次。
        return if (format.id(item.kind, item.data) == id) item else throw bad("读不通")
    }

    // 从头看一遍

    private fun survey() {
        val head = ByteArray(12)
        if (end < 12 || spool.read(0, head) < 12 || !"PACK".indices.all { head[it].toInt() == "PACK"[it].code } || word(head, 4) != 2L) throw bad("不是 git 的包")
        // 数目是对面说的，一样记一笔也要两三百个字节：先看数目。空的一样也占九个字节，装不下那么多的是坏了。
        if (word(head, 8) > (end - 12) / 9) throw bad("读不通")
        if (word(head, 8) > MOST_ITEMS) throw GitTree.tooMany()
        val sum = format.digest()
        val input = Input(0, sum)
        repeat(12) { input.next() }
        val patches = ArrayList<Place>()
        val inflater = Inflater()
        try {
            for (turn in 0 until word(head, 8)) {
                val place = one(input)
                places[place.at] = place
                if (place.kind >= OFFSET) {
                    inflate(input, place.size, inflater) { _, _ -> }
                    patches += place
                } else if (place.kind <= TREE) {
                    holding(place.size)
                    // 照说好的大小一次要够。边收边长的话，最后那一下要占三份。
                    val out = ByteArray(place.size.toInt())
                    var filled = 0
                    inflate(input, place.size, inflater) { bytes, count ->
                        bytes.copyInto(out, filled, 0, count)
                        filled += count
                    }
                    keep(place.at, GitItem(KINDS[place.kind]!!, out))
                } else {
                    // 文件只算编号，不留在内存里。
                    val kind = KINDS[place.kind]!!
                    val id = format.digest(kind, place.size)
                    inflate(input, place.size, inflater) { bytes, count -> id.update(bytes, 0, count) }
                    ids[Digest.hex(id.digest())] = kind to place.at
                    weight += place.size
                }
            }
        } finally {
            inflater.end()
        }
        if (input.place != end) throw bad("读不通")
        val told = ByteArray(format.size)
        if (spool.read(end, told) < told.size || !told.contentEquals(sum.digest())) throw bad("没有收全")
        mend(patches)
    }

    /** 照着别的改的，一样一样拼出来。它照着改的那一样，自己可能也还没拼出来，多转几圈。 */
    private fun mend(patches: ArrayList<Place>) {
        val waiting = patches.mapTo(HashSet()) { it.at }
        val huge = HashSet<Long>()
        while (patches.isNotEmpty()) {
            val isStuck = !patches.removeAll { place ->
                val base = place.base ?: ids[place.about]?.second
                if (base in waiting || base == null && elsewhere(place.about!!) == null || base != null && base !in places) return@removeAll false
                waiting -= place.at
                try {
                    if (base in huge) throw Huge()
                    val item = whole(place.at, ::count)
                    if (item.kind == BLOB || item.kind == TAG) {
                        ids[format.id(item.kind, item.data)] = item.kind to place.at
                        weight += item.data.size
                    } else {
                        holding(item.data.size.toLong())
                        keep(place.at, item)
                    }
                } catch (_: Huge) {
                    hasHuge = true
                    huge += place.at
                }
                true
            }
            if (isStuck) throw bad("拼不齐")
        }
    }

    private fun keep(at: Long, item: GitItem) {
        val id = format.id(item.kind, item.data)
        ids[id] = item.kind to at
        (if (item.kind == "tree") trees else commits)[id] = item.data
    }

    /** 目录要拿在手上，加起来也有个限度。 */
    private fun holding(size: Long) {
        held += size
        if (held > largest) throw GitTree.tooMany()
    }

    private fun count(size: Long) {
        most -= size
        if (most < 0) throw Web.tooLarge("对面的内容")
    }

    /** 开头几个字节：是什么、多大、照着谁改的。 */
    private fun one(input: Input): Place {
        val start = input.place
        var more = input.next()
        val kind = more shr 4 and 7
        var size = (more and 15).toLong()
        var shift = 4
        while (more and 128 != 0) {
            more = input.next()
            if (shift > 32) throw bad("读不通")
            size = size or ((more and 127).toLong() shl shift)
            shift += 7
        }
        var base: Long? = null
        var about: String? = null
        when (kind) {
            0, 5 -> throw bad("读不通")
            OFFSET -> {
                more = input.next()
                var back = (more and 127).toLong()
                while (more and 128 != 0) {
                    more = input.next()
                    back = (back + 1 shl 7) or (more and 127).toLong()
                    if (back > start) throw bad("读不通")
                }
                base = start - back
            }
            NAMED -> about = Digest.hex(ByteArray(format.size) { input.next().toByte() })
        }
        // 压得再狠也就一千倍，说得太大的多半是坏了。
        if (size > (end - input.place) * 1_040 + 64) throw bad("读不通")
        count(size)
        return Place(start, kind, size, input.place, base, about)
    }

    // 解开

    /** 一段一段往后读。`sum` 是边读边算的散列。 */
    private inner class Input(private var at: Long, private val sum: MessageDigest? = null) {
        private val bytes = ByteArray(32_768)
        private var from = 0
        private var count = 0

        /** 读到了包的哪里。 */
        val place: Long get() = at - (count - from)

        private fun fill() {
            count = spool.read(at, bytes, count = minOf(bytes.size.toLong(), end - at).toInt().coerceAtLeast(0))
            if (count <= 0) throw bad("读不通")
            sum?.update(bytes, 0, count)
            at += count
            from = 0
        }

        fun next(): Int {
            if (from == count) fill()
            return bytes[from++].toInt() and 0xff
        }

        fun give(inflater: Inflater) {
            if (from == count) fill()
            inflater.setInput(bytes, from, count - from)
            from = count
        }

        /** 多给的拿回来：一样东西压完在哪里，只有解压器说得清。 */
        fun takeBack(inflater: Inflater) {
            from -= inflater.remaining
        }
    }

    private fun inflate(input: Input, size: Long, inflater: Inflater, take: (ByteArray, Int) -> Unit) {
        inflater.reset()
        val out = ByteArray(minOf(size + 1, 16_384).toInt())
        var done = 0L
        try {
            while (true) {
                val count = inflater.inflate(out)
                done += count
                if (done > size) throw bad("读不通")
                if (count > 0) take(out, count)
                if (inflater.finished()) break
                if (inflater.needsDictionary()) throw bad("读不通")
                if (count == 0 && inflater.needsInput()) input.give(inflater)
            }
        } catch (error: DataFormatException) {
            throw bad("读不通", error)
        }
        input.takeBack(inflater)
        if (done != size) throw bad("读不通")
    }

    private fun inflated(place: Place): ByteArray {
        if (place.size > largest) throw Huge()
        val out = ByteArray(place.size.toInt())
        var filled = 0
        val inflater = Inflater()
        try {
            inflate(Input(place.body), place.size, inflater) { bytes, count ->
                bytes.copyInto(out, filled, 0, count)
                filled += count
            }
        } finally {
            inflater.end()
        }
        return out
    }

    /** 这个位置上的一样。一层照着一层改的，先走到底，再一层一层拼回来。 */
    private fun whole(start: Long, count: (Long) -> Unit = {}): GitItem {
        val chain = ArrayList<Place>()
        var at: Long? = start
        var item: GitItem? = null
        while (item == null) {
            fresh[at]?.let { item = it }
            if (item != null) break
            val place = places[at] ?: throw bad("拼不齐")
            if (place.kind < OFFSET) {
                item = GitItem(KINDS[place.kind]!!, inflated(place))
            } else {
                chain += place
                // 绕成一圈的永远走不到底。
                if (chain.size > places.size) throw bad("拼不齐")
                at = place.base ?: ids[place.about]?.second
                if (at == null) item = elsewhere(place.about!!) ?: throw bad("拼不齐")
            }
        }
        var done = item!!
        for (place in chain.asReversed()) done = GitItem(done.kind, patched(done.data, inflated(place), if (place.at == start) count else { _ -> }))
        remember(start, done)
        return done
    }

    private fun remember(at: Long, item: GitItem) {
        if (item.data.size > FRESH / 4 || fresh.put(at, item) != null) return
        freshSize += item.data.size
        val oldest = fresh.entries.iterator()
        while (freshSize > FRESH) {
            freshSize -= oldest.next().value.data.size
            oldest.remove()
        }
    }

    /** 照改动从 `old` 拼出新的：从旧的里抄一段，或者把新写的放进去。动手之前先报拼出来有多大。 */
    private fun patched(old: ByteArray, patch: ByteArray, count: (Long) -> Unit): ByteArray {
        var at = 0
        fun next(): Int = if (at < patch.size) patch[at++].toInt() and 0xff else throw bad("拼不齐")
        fun size(): Long {
            var value = 0L
            var shift = 0
            while (true) {
                val more = next()
                if (shift > 42) throw bad("拼不齐")
                value = value or ((more and 127).toLong() shl shift)
                if (more and 128 == 0) return value
                shift += 7
            }
        }
        if (size() != old.size.toLong()) throw bad("拼不齐")
        val size = size()
        count(size)
        if (size > largest) throw Huge()
        val out = ByteArray(size.toInt())
        var filled = 0
        while (at < patch.size) {
            val head = next()
            if (head == 0) throw bad("拼不齐")
            if (head and 128 == 0) {
                if (head > out.size - filled || head > patch.size - at) throw bad("拼不齐")
                patch.copyInto(out, filled, at, at + head)
                at += head
                filled += head
                continue
            }
            var from = 0L
            var length = 0
            for (part in 0 until 4) if (head shr part and 1 != 0) from = from or (next().toLong() shl 8 * part)
            for (part in 0 until 3) if (head shr 4 + part and 1 != 0) length = length or (next() shl 8 * part)
            if (length == 0) length = 0x1_0000
            if (from + length > old.size || length > out.size - filled) throw bad("拼不齐")
            old.copyInto(out, filled, from.toInt(), from.toInt() + length)
            filled += length
        }
        return if (filled == out.size) out else throw bad("拼不齐")
    }

    companion object {
        private const val TREE = 2
        private const val OFFSET = 6
        private const val NAMED = 7
        private const val BLOB = "blob"
        private const val TAG = "tag"
        private const val FRESH = 8L shl 20

        /** 一包里最多这么多样。二十万个文件加上它们的文件夹放得下，内存小的手机再少一些。 */
        private val MOST_ITEMS = minOf(400_000L, Web.roomy() / 256)
        private val KINDS = listOf(null, "commit", "tree", BLOB, TAG)

        private fun bad(why: String, error: Exception? = null) = Trouble(Trouble.Code.BadServer, "服务器给的内容$why", error)

        private fun word(bytes: ByteArray, at: Int): Long = (0 until 4).fold(0L) { sum, step -> sum shl 8 or (bytes[at + step].toLong() and 0xff) }

        /** 整包看一遍，核对过散列。[spool] 从此归它管。 */
        fun open(spool: Spool, format: GitFormat, elsewhere: (String) -> GitItem? = { null }, most: Long = Spool.MOST, largest: Long = Web.roomy()): GitPack {
            val pack = GitPack(spool, format, elsewhere, most, largest)
            try {
                pack.survey()
            } catch (trouble: Trouble) {
                spool.close()
                throw trouble
            }
            return pack
        }
    }
}

/** 要推过去的一包，不做“照哪一样改几处”。文件攒的时候就压好放在 [Spool] 里，送的时候才接起来。 */
internal class Packing(private val format: GitFormat, /** 包前面先送的那几句。 */ private val before: ByteArray = ByteArray(0)) : Cargo {
    private class Piece(val bytes: ByteArray?, val spool: Spool? = null, val at: Long = 0, val size: Long = bytes!!.size.toLong())

    private val pieces = ArrayList<Piece>()

    override val size: Long get() = before.size + 12 + pieces.sumOf { it.size } + format.size

    fun add(item: GitItem) {
        val out = ByteArrayOutputStream()
        squeeze(item.kind, item.data) { bytes, count -> out.write(bytes, 0, count) }
        pieces += Piece(out.toByteArray())
    }

    /** 早就压好了放在那里的。 */
    fun add(spool: Spool, at: Long, size: Long) {
        pieces += Piece(null, spool, at, size)
    }

    override fun pour(out: OutputStream) {
        out.write(before)
        val sum = format.digest()
        fun put(bytes: ByteArray, count: Int = bytes.size) {
            sum.update(bytes, 0, count)
            out.write(bytes, 0, count)
        }
        put("PACK".toByteArray() + word(2) + word(pieces.size))
        val bytes = ByteArray(32_768)
        for (piece in pieces) {
            if (piece.bytes != null) put(piece.bytes) else {
                var done = 0L
                while (done < piece.size) {
                    val count = piece.spool!!.read(piece.at + done, bytes, count = minOf(bytes.size.toLong(), piece.size - done).toInt())
                    if (count == 0) throw Trouble(Trouble.Code.Other, "攒着的内容不见了，再推一次")
                    put(bytes, count)
                    done += count
                }
            }
        }
        out.write(sum.digest())
    }

    companion object {
        private fun word(value: Int) = ByteArray(4) { (value shr 24 - 8 * it).toByte() }

        /** 写成包里的一样：开头是种类和大小，后面是压好的。 */
        fun squeeze(kind: String, data: ByteArray, take: (ByteArray, Int) -> Unit) {
            val head = ByteArrayOutputStream()
            var first = KINDS.getValue(kind) shl 4 or (data.size and 15)
            var left = data.size shr 4
            while (left > 0) {
                head.write(first or 128)
                first = left and 127
                left = left shr 7
            }
            head.write(first)
            take(head.toByteArray(), head.size())
            val deflater = Deflater()
            try {
                deflater.setInput(data)
                deflater.finish()
                val bytes = ByteArray(16_384)
                while (!deflater.finished()) deflater.deflate(bytes).let { if (it > 0) take(bytes, it) }
            } finally {
                deflater.end()
            }
        }

        private val KINDS = mapOf("commit" to 1, "tree" to 2, "blob" to 3, "tag" to 4)
    }
}
