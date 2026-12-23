package com.welape.markio.library

import java.time.Instant
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

/** 系统文件选择器挑来的文件夹：没法一下子换掉整个文件，有的还说不清变没变。 */
class PickedTest : Bench() {
    private val disk = scratch()

    /** 脾气和安卓那边一样的一棵树。 */
    private inner class Picked(val stamps: Boolean = true) : Tree by DiskTree(disk.root.toPath()) {
        private val real = DiskTree(disk.root.toPath())
        var reads = 0

        /** 还没下载到这台设备上的。 */
        val away = HashSet<String>()

        /** 换到第几个字节时断掉。 */
        var tear: Int? = null

        /** 断了以后是整个应用没了，还是只报个错。 */
        var isKilled = true
        override val isSteady = false

        override fun list(folder: String) = real.list(folder).map(::plain)
        override fun look(path: String) = real.look(path)?.let(::plain)
        private fun plain(entry: Tree.Entry) = (if (stamps) entry else entry.copy(stamp = "", modified = Instant.EPOCH)).copy(isAway = entry.name in away)

        override fun read(path: String): ByteArray {
            reads += 1
            return real.read(path)
        }

        override fun create(path: String, data: ByteArray) = cut(path, data, real::create)
        override fun replace(path: String, data: ByteArray) = cut(path, data, real::replace)

        private fun cut(path: String, data: ByteArray, put: (String, ByteArray) -> Unit) {
            val most = tear ?: return put(path, data)
            put(path, data.copyOf(minOf(most, data.size)))
            if (isKilled) throw Closed()
            tear = null
            throw Trouble(Trouble.Code.Other, "没有空间了")
        }
    }

    private val tree = Picked()
    private val spares = scratch()
    private fun folder(tree: Tree = this.tree) = Folder(tree, Spare(DiskTree(spares.root.toPath())))

    /** 写到一半应用没了。`edit` 是没了以后别的程序又做的事。 */
    private fun torn(old: String?, new: String, most: Int, edit: () -> Unit = {}): Folder {
        old?.let { disk.put(it, "茶.md") }
        tree.tear = most
        throws<Closed> { folder().write(new.toByteArray(), "茶.md", old?.let(::version)) }
        tree.tear = null
        edit()
        return folder()
    }

    @Test
    fun 换到一半断了下次接着写完() {
        for (most in listOf(0, 4, 100)) {
            torn("春茶一两", "春茶二两，刚写的", most).list()
            assertEquals("春茶二两，刚写的", disk.text("茶.md"), "断在 $most")
            assertTrue(spares.root.list()!!.isEmpty())
        }
    }

    @Test
    fun 没来得及看一遍就打开或者又写也先补完() {
        assertEquals("春茶二两，刚写的", String(torn("春茶一两", "春茶二两，刚写的", 4).read("茶.md")))
        torn("春茶一两", "春茶二两，刚写的", 4).write("春茶三两".toByteArray(), "茶.md", version("春茶二两，刚写的"))
        assertEquals("春茶三两", disk.text("茶.md"))
    }

    @Test
    fun 新放的断了也接着放完() {
        torn(null, "刚写的一篇", 5).list()
        assertEquals("刚写的一篇", disk.text("茶.md"))
        disk.file("茶.md").delete()
        torn(null, "刚写的一篇", 5) { disk.file("茶.md").delete() }.list()
        assertEquals("刚写的一篇", disk.text("茶.md"))
    }

    @Test
    fun 断了以后别处又改过的不盖写的那份在回收站() {
        val folder = torn("春茶一两", "春茶二两，刚写的", 4) { disk.put("别处写的", "茶.md") }
        folder.list()
        assertEquals("别处写的", disk.text("茶.md"))
        assertEquals("茶 2.md", folder.restore("茶.md"))
        assertEquals("春茶二两，刚写的", disk.text("茶 2.md"))
    }

    @Test
    fun 没写成的把原来的放回去() {
        disk.put("春茶一两", "茶.md")
        tree.tear = 4
        tree.isKilled = false
        val folder = folder()
        throws<Trouble> { folder.write("春茶二两，刚写的".toByteArray(), "茶.md", version("春茶一两")) }
        assertEquals("春茶一两", disk.text("茶.md"))
        assertTrue(spares.root.list()!!.isEmpty())
        folder.write("春茶二两，刚写的".toByteArray(), "茶.md", version("春茶一两"))
        assertEquals("春茶二两，刚写的", disk.text("茶.md"))
    }

    @Test
    fun 没下载的看得见也不去读点开才读() = test {
        disk.put("春茶", "茶.md")
        tree.away.add("茶.md")
        val library = library(scratch().root, trees = { tree })
        val place = library.addFolder("content://别家的网盘/tree/1", "网盘").id
        library.refresh(place)
        val card = library.docs().single()
        assertEquals(listOf("茶.md", "茶"), listOf(card.path, card.name))
        assertEquals(0, tree.reads)
        assertEquals("春茶", library.open(card.id).text)
        // 下载好了就能搜到，还是同一篇。
        tree.away.clear()
        library.refresh(place)
        assertEquals(listOf(card.id), library.search("春茶").map { it.card.id })
    }

    @Test
    fun 说不清变没变的每次重读没变就当没看见() = test {
        val tree = Picked(stamps = false)
        disk.put("春茶", "茶.md")
        disk.put("黄酒", "酒.md")
        val library = library(scratch().root, trees = { tree })
        val place = library.addFolder("content://别家的网盘/tree/1", "网盘").id
        library.refresh(place)
        val before = library.docs()
        assertEquals(setOf("茶.md", "酒.md"), before.map { it.path }.toSet())
        tree.reads = 0
        library.refresh(place)
        assertEquals(2, tree.reads)
        assertEquals(before, library.docs())
        disk.put("春酒", "酒.md")
        library.refresh(place)
        assertEquals(listOf("酒.md"), library.search("春酒").map { it.card.path })
        // 打开、写、改名都照常。
        val card = assertNotNull(library.docs().firstOrNull { it.path == "茶.md" })
        assertIs<SaveResult.Written>(library.save(card.id, "秋茶", library.open(card.id).version))
        library.move(card.id, "喝的/茶.md")
        assertEquals(mapOf("喝的/茶.md" to "秋茶", "酒.md" to "春酒"), disk.all())
        assertEquals(card.id, library.docs().first { it.path == "喝的/茶.md" }.id)
    }
}
