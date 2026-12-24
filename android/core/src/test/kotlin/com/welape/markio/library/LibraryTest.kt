package com.welape.markio.library

import java.io.File
import java.time.Instant
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 文档：新建、打开、改、存、改名、扔掉。 */
class LibraryTest : Bench() {
    @Test
    fun 新建打开改存() = test {
        val desk = desk()
        val card = desk.library.create(desk.place, "日记", "十二月", "# 冬至\n\n吃饺子。\n")
        assertEquals(listOf("日记/十二月.md", "冬至", "吃饺子。"), listOf(card.path, card.name, card.excerpt))
        val opened = desk.library.open(card.id)
        assertEquals("# 冬至\n\n吃饺子。\n", opened.text)
        val saved = assertIs<SaveResult.Written>(desk.library.save(card.id, "# 冬至\n\n吃汤圆。\n", opened.version))
        assertEquals("# 冬至\n\n吃汤圆。\n", desk.folder.text("日记/十二月.md"))
        assertEquals(saved.version, desk.library.open(card.id).version)
        val now = desk.card("日记/十二月.md")
        assertEquals("吃汤圆。", now.excerpt)
        assertNotNull(now.opened)
        assertEquals(listOf("# 冬至\n\n吃饺子。\n"), desk.library.history(card.id).map { it.text })
    }

    @Test
    fun 撞名自动编号() = test {
        val desk = desk()
        repeat(3) { desk.library.create(desk.place, "", "未命名", "") }
        assertEquals(setOf("未命名 2.md", "未命名 3.md", "未命名.md"), desk.paths().toSet())
        assertEquals(3, desk.library.docs().map { it.id }.toSet().size)
    }

    @Test
    fun 没起名字的离开时收拾好() = test {
        val desk = desk("买菜.md" to "旧的")
        suspend fun write(text: String): DocID {
            val card = desk.library.create(desk.place, "", "未命名", "")
            if (text.isNotEmpty()) desk.library.save(card.id, text, desk.library.open(card.id).version)
            desk.library.tidy(card.id)
            return card.id
        }
        write("")
        assertEquals(listOf("买菜.md"), desk.paths())
        assertTrue(desk.library.trashed(desk.place).isEmpty())
        val id = write("\n买菜\n记得带袋子。")
        assertEquals("买菜 2.md", desk.library.docs().first { it.id == id }.path)
        write("# 冬至：吃/什么\n\n饺子")
        write("- 先温杯。再投茶")
        write("```\nlet a = 1\n```")
        assertEquals(setOf("买菜.md", "买菜 2.md", "冬至：吃 什么.md", "先温杯.md", "未命名.md"), desk.paths().toSet())

        // 起过名字的不动；写过又清空的也留着。
        for ((path, text) in listOf("先温杯.md" to "", "未命名.md" to " \n")) {
            val one = desk.card(path).id
            desk.library.save(one, text, desk.library.open(one).version)
            desk.library.tidy(one)
        }
        assertEquals(5, desk.paths().size)
    }

    @Test
    fun 磁盘上已经变了就不盖() = test {
        val desk = desk("茶.md" to "春茶")
        val id = desk.card("茶.md").id
        val old = desk.library.open(id).version
        desk.folder.put("别处写的", "茶.md")
        assertEquals(SaveResult.ChangedOnDisk("别处写的", version("别处写的")), desk.library.save(id, "我写的", old))
        assertEquals("别处写的", desk.folder.text("茶.md"))
    }

    @Test
    fun 合不上的放在旁边() = test {
        val desk = desk("喝的/茶.md" to "我写的")
        val id = desk.card("喝的/茶.md").id
        val copy = desk.library.setAside(id, "别处写的")
        assertEquals(id, copy.original)
        assertEquals("喝的/茶.md", Paths.clashOriginal(copy.path))
        assertTrue("（冲突 书房 " in copy.path)
        assertEquals("别处写的", desk.folder.text(copy.path))
        assertEquals("我写的", desk.folder.text("喝的/茶.md"))
    }

    @Test
    fun 原来是什么编码还是什么编码() = test {
        val desk = desk()
        fun bytes(text: String) = byteArrayOf(-1, -2) + text.toByteArray(Charsets.UTF_16LE)
        desk.folder.put(bytes("春茶\r\n"), "茶.md")
        desk.library.refresh(desk.place)
        desk.edit("茶.md", "秋茶\r\n")
        assertContentEquals(bytes("秋茶\r\n"), desk.folder.file("茶.md").readBytes())
        assertEquals(1, desk.library.search("秋茶").size)
    }

    @Test
    fun 开着的时候被别处改了名还存得回去() = test {
        val desk = desk("茶.md" to "春茶")
        val id = desk.card("茶.md").id
        val old = desk.library.open(id).version
        desk.folder.move("茶.md", "春天的茶.md")
        assertIs<SaveResult.Written>(desk.library.save(id, "春茶一两", old))
        assertEquals(mapOf("春天的茶.md" to "春茶一两"), desk.folder.all())
        assertEquals(id, desk.card("春天的茶.md").id)
    }

    @Test
    fun 开着的时候被别处删了就重新写一份() = test {
        val desk = desk("茶.md" to "春茶")
        val id = desk.card("茶.md").id
        val old = desk.library.open(id).version
        desk.folder.file("茶.md").delete()
        desk.library.refresh(desk.place)
        assertEquals(emptyList(), desk.paths())
        assertIs<SaveResult.Written>(desk.library.save(id, "春茶一两", old))
        assertEquals("春茶一两", desk.folder.text("茶.md"))
        assertEquals(id, desk.card("茶.md").id)
    }

    @Test
    fun 正要存的时候被别处拿走了也写得回来() = test {
        var isTaken = false
        val desk = desk("茶.md" to "春茶", trees = { root ->
            val real = disks.open(root)
            object : Tree by real {
                // 刚看过还在，转眼就没了。
                override fun look(path: String) = real.look(path).also {
                    if (isTaken && path == "茶.md") {
                        isTaken = false
                        real.remove(path)
                    }
                }
            }
        })
        val opened = desk.library.open(desk.card("茶.md").id)
        isTaken = true
        assertIs<SaveResult.Written>(desk.library.save(opened.card.id, "夏茶", opened.version))
        assertEquals("夏茶", desk.folder.text("茶.md"))
        assertEquals(listOf(opened.card.id), desk.library.docs().map { it.id })
    }

    /** 搬家收尾时清掉旧的那一份，正好赶在记账前面，也是这样。 */
    @Test
    fun 刚写好就被拿走了也算写成() = test {
        var isTaken = false
        val desk = desk("茶.md" to "春茶", trees = { root ->
            val real = disks.open(root)
            object : Tree by real {
                override fun replace(path: String, data: ByteArray) {
                    real.replace(path, data)
                    if (isTaken) java.io.File(root, path).renameTo(java.io.File(root, "好茶.md"))
                    isTaken = false
                }
            }
        })
        val opened = desk.library.open(desk.card("茶.md").id)
        isTaken = true
        val done = assertIs<SaveResult.Written>(desk.library.save(opened.card.id, "夏茶", opened.version))
        assertEquals(mapOf("好茶.md" to "夏茶"), desk.folder.all())
        desk.library.refresh(desk.place)
        assertEquals("夏茶", desk.library.open(desk.card("好茶.md").id).text)
        assertEquals(done.version, desk.library.open(desk.card("好茶.md").id).version)
    }

    @Test
    fun 刚扔掉的还有几个字没存就跟进回收站() = test {
        val desk = desk("茶.md" to "春茶")
        val id = desk.card("茶.md").id
        val old = desk.library.open(id).version
        desk.library.trash(id)
        assertIs<SaveResult.Written>(desk.library.save(id, "春茶一两", old))
        assertEquals(emptyMap(), desk.folder.all())
        assertEquals(2, desk.library.trashed(desk.place).size)
    }

    @Test
    fun 外面改名挪地方还是同一篇() = test {
        val desk = desk("茶.md" to "春茶", "酒.md" to "黄酒")
        val tea = desk.card("茶.md").id
        val wine = desk.card("酒.md").id
        desk.folder.move("茶.md", "喝的/绿茶.md")
        desk.library.refresh(desk.place)
        assertEquals(tea, desk.card("喝的/绿茶.md").id)
        assertEquals(wine, desk.card("酒.md").id)
        // 先不见了，过一会儿才在别处出现。
        desk.folder.move("酒.md", desk.home.file("酒.md"))
        desk.library.refresh(desk.place)
        assertEquals(listOf("喝的/绿茶.md"), desk.paths())
        desk.home.move("酒.md", desk.folder.file("喝的/黄酒.md"))
        desk.library.refresh(desk.place)
        assertEquals(wine, desk.card("喝的/黄酒.md").id)
    }

    @Test
    fun 重新打开应用还是那些编号() = test {
        val desk = desk("茶.md" to "春茶", "喝的/酒.md" to "黄酒")
        val before = desk.library.docs()
        desk.library.close()
        val again = library(desk.home.root)
        assertEquals(before, again.docs())
        assertEquals(listOf("资料"), again.places().map { it.name })
        again.close()
        // 目录整个丢了，从位置算出来的还是一样。
        for (name in listOf("catalog.sqlite", "catalog.sqlite-wal", "catalog.sqlite-shm", "index.sqlite")) desk.home.file(name).delete()
        val fresh = library(desk.home.root)
        fresh.refresh(desk.place)
        assertEquals(before.map { it.id }.toSet(), fresh.docs().map { it.id }.toSet())
    }

    @Test
    fun 改名时别处的链接跟着改() = test {
        val desk = desk(
            "笔记/茶.md" to "看[目录](../目录.md)", "目录.md" to "[[茶]]和[茶](笔记/茶.md)，还有[[茶叶]]", "茶叶.md" to "不相干", "酒.md" to "[[茶|喝这个]]",
        )
        val id = desk.card("笔记/茶.md").id
        assertEquals(2, desk.library.move(id, "喝的/春天/绿茶.md"))
        assertEquals(id, desk.card("喝的/春天/绿茶.md").id)
        val text = desk.folder.text("目录.md").orEmpty()
        assertTrue("[茶](喝的/春天/绿茶.md)，还有[[茶叶]]" in text && "[[茶]]" !in text, text)
        assertEquals("看[目录](../../目录.md)", desk.folder.text("喝的/春天/绿茶.md"))
        assertTrue("绿茶|喝这个]]" in desk.folder.text("酒.md").orEmpty())
        assertEquals(setOf("目录.md", "酒.md"), desk.library.backlinks(id).map { it.card.path }.toSet())
        assertEquals(listOf(id), desk.library.follow("绿茶", desk.card("酒.md").id).map { it.id })
    }

    @Test
    fun 改名撞上别的就不动() = test {
        val desk = desk("茶.md" to "春茶", "酒.md" to "黄酒")
        val id = desk.card("茶.md").id
        assertEquals(Trouble.Code.Exists, throws<Trouble> { desk.library.move(id, "酒.md") }.code)
        assertEquals(mapOf("茶.md" to "春茶", "酒.md" to "黄酒"), desk.folder.all())
        assertEquals(0, desk.library.move(id, "茶.md"))
        desk.library.move(id, "喝的/x*y?.md")
        assertEquals(id, desk.card("喝的/x y.md").id)
    }

    @Test
    fun 回收站还原回来还是原来那一篇() = test {
        val desk = desk("喝的/茶.md" to "春茶")
        val id = desk.card("喝的/茶.md").id
        desk.library.trash(id)
        assertEquals(emptyList(), desk.paths())
        assertEquals(Trouble.Code.NotFound, throws<Trouble> { desk.library.backlinks(id) }.code)
        assertEquals(listOf("喝的/茶.md"), desk.library.trashed(desk.place).map { it.path })
        desk.library.restore("喝的/茶.md", desk.place)
        assertEquals(id, desk.card("喝的/茶.md").id)
        desk.edit("喝的/茶.md", "春茶一两")
        assertEquals("春茶一两", desk.folder.text("喝的/茶.md"))
    }

    /** 同一个位置扔过两次，挑哪一次就还哪一次。 */
    @Test
    fun 回收站里挑一个放回去剩下的清空() = test {
        val desk = desk("茶.md" to "春茶", "图/杯.png" to "杯")
        desk.library.trash(desk.card("茶.md").id)
        desk.library.create(desk.place, "", "茶", "# 秋茶二两")
        desk.library.trash(desk.card("茶.md").id)
        Folder(DiskTree(desk.folder.root.toPath())).trash("图/杯.png", date = Instant.now().minusSeconds(60))
        val all = desk.library.binned()
        assertEquals(listOf("秋茶二两", "茶", "杯.png"), all.map { it.name })
        assertEquals(listOf("", "", "图"), all.map { it.folder })
        desk.library.restore(all[1])
        assertEquals("春茶", desk.folder.text("茶.md"))
        assertEquals(listOf(all[0], all[2]), desk.library.binned())
        throws<Trouble> { desk.library.restore(all[1]) }

        desk.library.setReadOnly(desk.place, true)
        assertEquals(emptyList(), desk.library.binned())
        desk.library.emptyBin()
        desk.library.setReadOnly(desk.place, false)
        assertEquals(2, desk.library.binned().size)
        desk.library.emptyBin()
        assertEquals(emptyList(), desk.library.binned())
        assertEquals(mapOf("茶.md" to "春茶"), desk.folder.all())
        desk.library.emptyBin()
    }

    @Test
    fun 合不上的两份选一份() = test {
        for (keepsCopy in listOf(true, false)) {
            val name = Paths.clashName("喝的/茶.md", "书房")
            val desk = desk("喝的/茶.md" to "对面的", "喝的/$name.md" to "这边的")
            val copy = desk.card("喝的/$name.md")
            val original = desk.card("喝的/茶.md")
            assertEquals(original.id, copy.original)
            assertNull(original.original)
            desk.library.settle(copy.id, keepsCopy)
            assertEquals(mapOf("喝的/茶.md" to if (keepsCopy) "这边的" else "对面的"), desk.folder.all())
            assertEquals(listOf(original.id), desk.library.docs().map { it.id })
            assertEquals(1, desk.library.trashed(desk.place).size)
        }
    }

    @Test
    fun 只看不改的不让写() = test {
        val desk = desk("茶.md" to "春茶")
        val id = desk.card("茶.md").id
        desk.library.setReadOnly(desk.place, true)
        val old = desk.library.open(id).version
        val tries = listOf<suspend () -> Unit>(
            { desk.library.save(id, "改", old) }, { desk.library.trash(id) }, { desk.library.move(id, "酒.md") },
            { desk.library.create(desk.place, "", "新", "") }, { desk.library.attach(ByteArray(1), "图.png", "", desk.place) },
        )
        for (one in tries) assertEquals(Trouble.Code.ReadOnly, throws<Trouble> { one() }.code)
        assertEquals(mapOf("茶.md" to "春茶"), desk.folder.all())
        desk.library.setReadOnly(desk.place, false)
        desk.edit("茶.md", "秋茶")
    }

    @Test
    fun 附件放进去读出来() = test {
        val desk = desk("笔记/茶.md" to "![](附件/图.png)")
        val id = desk.card("笔记/茶.md").id
        val bytes = byteArrayOf(0, 1, 2, -1)
        assertEquals("笔记/附件/图.png", desk.library.attach(bytes, "图.png", "笔记/附件", desk.place))
        assertEquals("笔记/附件/图 2.png", desk.library.attach(bytes, "图.png", "笔记/附件", desk.place))
        assertEquals("笔记/附件/图.png", desk.library.locate("附件/图.png", id))
        assertEquals("笔记/附件/图 2.png", desk.library.locate("图 2.png", id))
        assertNull(desk.library.locate("没有.png", id))
        desk.library.write(byteArrayOf(9), "笔记/附件/图.png", desk.place)
        assertContentEquals(byteArrayOf(9), desk.library.read("笔记/附件/图.png", desk.place))
        assertEquals(listOf("笔记/茶.md"), desk.paths())
        assertEquals(Trouble.Code.InvalidName, throws<Trouble> { desk.library.read("../外面.txt", desk.place) }.code)
        assertEquals(Trouble.Code.InvalidName, throws<Trouble> { desk.library.write(bytes, ".markio/x", desk.place) }.code)
    }

    @Test
    fun 记账的坏了照样能写而且会换新的() = test {
        for (name in listOf("catalog.sqlite", "history.sqlite")) {
            val desk = desk("茶.md" to "春茶")
            desk.edit("茶.md", "夏茶")
            val id = desk.card("茶.md").id
            desk.library.close()
            for (end in listOf("-wal", "-shm")) desk.home.file(name + end).delete()
            desk.home.put(ByteArray(100_000) { 0x5a }, name)
            val library = library(desk.home.root)
            library.refresh(desk.place)
            assertEquals(listOf(id), library.docs().map { it.id })
            for (text in listOf("秋茶", "冬茶")) library.save(id, text, library.open(id).version)
            assertEquals("冬茶", desk.folder.text("茶.md"))
            assertEquals("秋茶", library.history(id).first().text)
            // 坏的那份挪到一边，没有扔。
            assertTrue(desk.home.root.list()!!.any { it.startsWith("$name.坏的") })
        }
    }

    @Test
    fun 内容没变的日子不变() = test {
        val desk = desk("茶.md" to "春茶", "酒.md" to "黄酒")
        val old = desk.card("茶.md").modified
        // 同步盘、备份工具原样又写了一遍。
        desk.folder.put("春茶", "茶.md")
        desk.folder.file("茶.md").setLastModified(old.toEpochMilli() + 5_000)
        desk.library.refresh(desk.place)
        assertEquals(old, desk.card("茶.md").modified)
        // 删了重新写一篇一样的，日子是新的。
        desk.folder.put("老样子", "模板.md")
        desk.folder.file("模板.md").setLastModified(1_700_000_000_000)
        desk.library.refresh(desk.place)
        desk.library.trash(desk.card("模板.md").id)
        assertTrue(desk.library.create(desk.place, "", "模板", "老样子").modified > old)
    }

    @Test
    fun 两种大小写的盘上都能只改大小写() = test {
        val desk = desk("Tea.md" to "春茶", "目录.md" to "[[Tea]]")
        val id = desk.card("Tea.md").id
        desk.library.move(id, "tea.md")
        assertEquals("春茶", desk.folder.text("tea.md"))
        assertEquals(id, desk.card("tea.md").id)
        assertTrue(File(desk.folder.root, "tea.md").name in desk.folder.root.list()!!)
    }
}
