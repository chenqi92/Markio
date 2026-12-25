package com.welape.markio.library

import com.welape.markio.library.git.GitEntry
import com.welape.markio.library.git.GitFormat
import com.welape.markio.library.git.GitItem
import com.welape.markio.library.git.GitMarks
import com.welape.markio.library.git.GitPack
import com.welape.markio.library.git.GitSight
import com.welape.markio.library.git.GitTree
import com.welape.markio.library.git.Packing
import com.welape.markio.library.git.Spool
import com.welape.markio.library.git.unhex
import java.io.ByteArrayOutputStream
import java.util.zip.Deflater
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 解包、拼包这一层。对照真 git 造的样本在 [SyncCaseTest]。 */
class PackTest : Bench() {
    private val sha1 = GitFormat.Sha1

    /** 装成一包。 */
    private fun packed(items: List<GitItem>, format: GitFormat = sha1): ByteArray = ByteArrayOutputStream().also { out -> Packing(format).also { items.forEach(it::add) }.pour(out) }.toByteArray()

    private fun read(pack: ByteArray, format: GitFormat = sha1, small: Int = 1 shl 20, most: Long = 2L shl 30, largest: Long = 64L shl 20): GitPack =
        GitPack.open(Spool(small = small, folder = scratch().root).also { it.write(pack) }, format, most = most, largest = largest)

    /** 压得好的、压不动的、空的、很大的，落在磁盘上、留在内存里，都要一个字节不差。 */
    @Test
    fun 装起来再读回来一样() {
        val random = Random(5)
        for (format in GitFormat.entries) for (small in listOf(100, 64 shl 20)) {
            val all = ArrayList<GitItem>()
            all += GitItem("commit", "tree x\n".toByteArray())
            for (size in listOf(0, 1, 15, 16, 17, 2_047, 2_048, 70_000, 3_000_000)) {
                all += GitItem("blob", random.nextBytes(size))
                all += GitItem("blob", ByteArray(size + 1) { (it % 7).toByte() })
            }
            val pack = packed(all, format)
            val back = read(pack, format, small)
            assertEquals(all.map { format.id(it.kind, it.data) }.toSet().size, back.size)
            for (item in all) assertContentEquals(item.data, back.read(format.id(item.kind, item.data))!!.data)
            assertNull(back.read(format.zero))
            back.close()
            assertEquals(0, read(packed(emptyList(), format), format, small).size)
        }
    }

    /** 坏一个字节、断在哪里，都要报错，不能给出错的内容。 */
    @Test
    fun 坏了的都看得出来() {
        val random = Random(3)
        val text = (0 until 400).joinToString("") { "第 $it 行，水温八十五度。\n" }.toByteArray()
        val pack = packed(listOf(GitItem("blob", text), GitItem("tree", ByteArray(0))))
        for (turn in 0 until 600) {
            val broken = if (turn % 2 == 0) pack.copyOf(random.nextInt(pack.size)) else pack.copyOf().also { val at = random.nextInt(it.size); it[at] = (it[at].toInt() xor (1 shl random.nextInt(8))).toByte() }
            assertEquals(Trouble.Code.BadServer, throws<Trouble> { read(broken) }.code)
        }
        // 后面多出来的也不行。
        throws<Trouble> { read(pack + 0) }
    }

    private fun zipped(data: ByteArray): ByteArray {
        val out = ByteArrayOutputStream()
        val deflater = Deflater().apply { setInput(data); finish() }
        val bytes = ByteArray(1_024)
        while (!deflater.finished()) out.write(bytes, 0, deflater.deflate(bytes))
        deflater.end()
        return out.toByteArray()
    }

    /** 手写一包：先放一样原文，后面几样都说是照着它改的。`isNear` 是照“前面多少个字节”找它，不然照编号。 */
    private fun patched(first: ByteArray, vararg patches: ByteArray, isNear: Boolean = false): ByteArray {
        val out = ByteArrayOutputStream()
        out.write("PACK".toByteArray() + byteArrayOf(0, 0, 0, 2, 0, 0, 0, (patches.size + 1).toByte()))
        fun put(kind: Int, data: ByteArray, about: ByteArray) {
            var head = kind shl 4 or (data.size and 15)
            var left = data.size shr 4
            while (left > 0) {
                out.write(head or 128)
                head = left and 127
                left = left shr 7
            }
            out.write(head)
            out.write(about)
            out.write(zipped(data))
        }
        val start = out.size()
        put(3, first, ByteArray(0))
        for (patch in patches) {
            var back = out.size() - start
            val bytes = arrayListOf((back and 127).toByte())
            while (back shr 7 > 0) {
                back = (back shr 7) - 1
                bytes.add(0, (back and 127 or 128).toByte())
            }
            if (isNear) put(6, patch, bytes.toByteArray()) else put(7, patch, unhex(sha1.id("blob", first)))
        }
        out.write(sha1.digest().digest(out.toByteArray()))
        return out.toByteArray()
    }

    private fun bytes(vararg all: Int) = ByteArray(all.size) { all[it].toByte() }

    @Test
    fun 照着改的写得不对也说得清楚() {
        for ((what, patch) in mapOf(
            "插进去的比说好的长" to bytes(4, 2, 5, 1, 2, 3, 4, 5), "抄过来的比说好的长" to bytes(4, 3, 0x90, 4), "抄到外面去了" to bytes(4, 5, 0x91, 2, 3), "没有这种写法" to bytes(4, 1, 0),
            "照着改的不是这一份" to bytes(9, 4, 0x90, 4), "拼出来的比说好的短" to bytes(4, 9, 0x90, 4), "写到一半没了" to bytes(4, 9, 9, 1), "大小写到一半没了" to bytes(0x80, 0x80),
        )) for (isNear in listOf(true, false)) assertEquals(Trouble.Code.BadServer, throws<Trouble> { read(patched("茶a".toByteArray(), patch, isNear = isNear)) }.code, what)
        for (isNear in listOf(true, false)) {
            assertEquals(1, read(patched("茶a".toByteArray(), bytes(4, 4, 0x90, 4), isNear = isNear)).size)
            val back = read(patched("茶a".toByteArray(), bytes(4, 5, 0x90, 4, 1, 'b'.code), isNear = isNear))
            assertEquals("茶ab", String(assertNotNull(back.read(sha1.id("blob", "茶ab".toByteArray()))).data))
        }
        // 照着谁改的找不到。
        val pack = patched("茶a".toByteArray(), bytes(4, 4, 0x90, 4))
        val lost = String(pack, Charsets.ISO_8859_1).replace(String(unhex(sha1.id("blob", "茶a".toByteArray())), Charsets.ISO_8859_1), "x".repeat(20)).toByteArray(Charsets.ISO_8859_1).let { it.copyOf(it.size - 20) }
        assertEquals(Trouble.Code.BadServer, throws<Trouble> { read(lost + sha1.digest().digest(lost)) }.code)
    }

    /** 一样一样都不大，加起来也能把磁盘占满：解开的、拼出来的都算进总数。 */
    @Test
    fun 加起来太大的不往下解() {
        val pack = packed(List(5) { ByteArray(1 shl 20) + it.toByte() }.map { GitItem("blob", it) })
        assertEquals(5, read(pack).size)
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { read(pack, most = 3L shl 20) }.code)
        // 十几个字节的改动，每一处都拼出一兆来。
        fun patch(mark: Int) = bytes(0x80, 0x80, 0x40, 0x81, 0x80, 0x40) + (0 until 16).map { bytes(0xb0, 0xff, 0xff) }.reduce(ByteArray::plus) + bytes(0x90, 16, 1, mark)
        val small = patched(ByteArray(1 shl 20), *Array(5) { patch(it) })
        assertTrue(small.size < 4_000)
        assertEquals(6, read(small).size)
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { read(small, most = 3L shl 20) }.code)
    }

    /** 这台设备拿不住的那一个说出来，别的照常。 */
    @Test
    fun 有一个太大不连累别的() {
        val (big, little) = ByteArray(300_000) { (it % 251).toByte() } to "茶".toByteArray()
        val pack = read(packed(listOf(GitItem("blob", big), GitItem("blob", little))), largest = 100_000)
        assertEquals("茶", String(pack.read(sha1.id("blob", little))!!.data))
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { pack.read(sha1.id("blob", big)) }.code)
        // 照着太大的改出来的，说不出编号，也不当成服务器给错了。
        val mended = read(patched(big, bytes(0xe0, 0xa7, 0x12, 4, 0x90, 4)), largest = 100_000)
        assertTrue(mended.hasHuge)
        assertEquals(1, mended.size)
    }

    @Test
    fun 树照git的先后排() {
        fun one(name: String, mode: String = GitEntry.PLAIN) = GitEntry(mode, name.toByteArray(), sha1.zero)
        // 文件夹当它末尾有一道斜杠：茶-1.md 在前，茶/ 在后，茶.md 在中间。
        val data = GitTree.write(listOf(one("茶", GitEntry.FOLDER), one("茶.md"), one("茶-1.md"), one("a0"), one("a", GitEntry.FOLDER), one("a.b")))
        assertEquals(listOf<String?>("a.b", "a", "a0", "茶-1.md", "茶.md", "茶"), GitTree.read(data, sha1).map { it.text })
        throws<Trouble> { GitTree.read(data.copyOf(data.size - 1), sha1) }
    }

    @Test
    fun 改几处不动别的() {
        fun id(mark: Int) = sha1.id("blob", bytes(mark))
        // 名字不是 UTF-8 的，也要一个字节不差地带回去。
        val strange = GitEntry(GitEntry.PLAIN, bytes(0xff, 0xfe, 'a'.code), id(1))
        fun one(name: String, mode: String, mark: Int) = GitEntry(mode, name.toByteArray(), id(mark))
        val inside = GitTree.write(listOf(one("跑.sh", "100755", 2), one("一.md", GitEntry.PLAIN, 3)))
        val top = GitTree.write(listOf(strange, one("别名.md", GitEntry.LINK, 4), one("子仓库", GitEntry.MODULE, 5), GitEntry(GitEntry.FOLDER, "茶".toByteArray(), sha1.id("tree", inside))))
        val sight = GitSight(sha1, sha1.zero, sha1.id("tree", top), listOf(inside, top).associateBy { sha1.id("tree", it) })
        val made = HashMap<String, ByteArray>()
        // 一篇不剩的文件夹不留。
        val root = sight.with(mapOf("茶/跑.sh" to GitSight.Change(null), "茶/一.md" to GitSight.Change(null), "新/深/二.md" to GitSight.Change(id(9))), made)
        val now = GitTree.read(made.getValue(root), sha1)
        assertEquals(setOf("别名.md", "子仓库", "新", null), now.map { it.text }.toSet())
        assertTrue(now.any { it.text == null && it.name.contentEquals(strange.name) && it.id == strange.id })
        assertEquals(GitEntry.MODULE, now.single { it.text == "子仓库" }.mode)
        // 链接、子模块、文件夹的位置上放不了文件，文件的位置上放不了文件夹。
        for (path in listOf("别名.md", "子仓库", "茶", "别名.md/一.md", "茶/一.md/二.md")) throws<Refused.No> { sight.with(mapOf(path to GitSight.Change(id(9))), HashMap()) }
        // 什么都不剩就是一棵空的树。
        assertEquals("4b825dc642cb6eb9a060e54bf8d69288fbee4904", GitSight(sha1, null, null, emptyMap()).with(emptyMap(), made))
    }

    @Test
    fun 哪些要放进大文件() {
        for ((text, path, isLfs) in listOf(
            Triple("*.psd filter=lfs diff=lfs merge=lfs -text", "图/大.psd", true), Triple("*.psd filter=lfs", "图/大.png", false), Triple("*.png filter=lfs\n图标/*.png !filter", "图标/a.png", false),
            Triple("*.png filter=lfs\n图标/*.png -filter", "别的/a.png", true), Triple("\"大 图/**\" filter=lfs", "大 图/一.png", true), Triple("# *.psd filter=lfs", "a.psd", false), Triple("*.psd text", "a.psd", false),
        )) assertEquals(isLfs, GitMarks(text).isLfs(path), text)
    }

    /** 小的留在内存，大了落到磁盘上；用完一个文件都不留。 */
    @Test
    fun 落到磁盘上的不留痕迹() {
        val folder = scratch()
        val spool = Spool(small = 1_000, most = 100_000, folder = folder.root)
        val data = Random(1).nextBytes(50_000)
        for (at in data.indices step 700) spool.write(data, at, minOf(700, data.size - at))
        assertTrue(spool.isOnDisk)
        assertEquals(0, folder.root.list()!!.size)
        val back = ByteArray(300)
        for (at in listOf(0, 999, 1_000, 1_001, 49_800)) {
            val count = spool.read(at.toLong(), back)
            assertContentEquals(data.copyOfRange(at, at + count), back.copyOf(count))
        }
        assertEquals(0, spool.read(50_000, back))
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { spool.write(ByteArray(60_000)) }.code)
        spool.close()
        assertFalse(spool.isOnDisk)
    }

    /** 关上以后晚到的几个字节，不能把整个应用带倒，也不能又开出一个没人关的文件。 */
    @Test
    fun 关上以后又写的说一声() {
        for (size in listOf(10, 5_000)) for (before in listOf(0, 500, 3_000)) {
            val folder = scratch()
            val spool = Spool(small = 1_000, folder = folder.root)
            spool.write(ByteArray(before))
            spool.close()
            throws<Trouble> { spool.write(ByteArray(size)) }
            assertFalse(spool.isOnDisk)
            assertEquals(0, spool.read(0, ByteArray(10)))
        }
    }

    // 说得太多的

    /** 光是数目就大得离谱的：先看数目，不等一样一样记下来把内存占满。 */
    @Test
    fun 一包里东西太多的不往下记() {
        fun empty(count: Int) = Handmade.Pack(count).also { pack -> repeat(count) { pack.add(3, 0) {} } }.done()
        assertEquals(1, read(empty(1_000)).size)
        val trouble = throws<Trouble> { read(empty(400_001)) }
        assertEquals(Trouble.Code.TooLarge to "这个仓库里的文件太多", trouble.code to trouble.message)
        // 说得多、其实装不下那么多的，是坏了，不是太大：太大的不再自己重来。
        val head = "PACK".toByteArray() + byteArrayOf(0, 0, 0, 2) + byteArrayOf(0, 0x4c, 0x4b, 0x40)
        assertEquals(Trouble.Code.BadServer, throws<Trouble> { read(head + sha1.digest().digest(head)) }.code)
    }

    /** 一个文件夹里二十万个名字以内才读。 */
    @Test
    fun 一个文件夹里太多的不往下读() {
        val entry = "100644 a\u0000".toByteArray() + ByteArray(20)
        fun tree(count: Int) = ByteArrayOutputStream().also { out -> repeat(count) { out.write(entry) } }.toByteArray()
        assertEquals(200_000, GitTree.read(tree(200_000), sha1).size)
        val trouble = throws<Trouble> { GitTree.read(tree(200_001), sha1) }
        assertEquals(Trouble.Code.TooLarge to "这个仓库里的文件太多", trouble.code to trouble.message)
    }
}
