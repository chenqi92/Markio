package com.welape.markio.library

import com.welape.markio.text.TextCodec.Encoding
import com.welape.markio.text.TextCodec.Newline
import java.io.RandomAccessFile
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 文档以外的文字文件，和任何一种文件的改名、扔掉、再来一份。 */
class PaperTest : Bench() {
    @Test
    fun 打开改存有以前的版本不进书架() = test {
        val desk = desk("配置/config.yaml" to "port: 80\n", "茶.md" to "春茶\n")
        val opened = desk.library.open("配置/config.yaml", desk.place)
        assertEquals("port: 80\n", opened.text)
        assertTrue(opened.card.name == "config.yaml" && opened.card.path == "配置/config.yaml" && !opened.card.isDoc && !opened.card.isLoose)
        assertEquals(opened.card.id, desk.library.id("配置/config.yaml", desk.place))
        val saved = assertIs<SaveResult.Written>(desk.library.save(opened.card.id, "port: 81\n", opened.version))
        assertEquals("port: 81\n", desk.folder.text("配置/config.yaml"))
        assertEquals(listOf("port: 80\n"), desk.library.history(opened.card.id).map { it.text })
        desk.library.refresh(desk.place)
        val again = desk.library.open("配置/config.yaml", desk.place)
        assertTrue(again.card.id == opened.card.id && again.version == saved.version)
        assertEquals(listOf("茶.md"), desk.paths())
        assertEquals(emptyList(), desk.library.search("port"))
        // 关掉应用、目录丢了，都还是同一个。
        desk.library.close()
        desk.home.file("catalog.sqlite").delete()
        assertEquals(opened.card.id, library(desk.home.root).open("配置/config.yaml", desk.place).card.id)
    }

    @Test
    fun 文档从路径打开还是那一篇() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n")
        assertEquals(desk.card("茶/绿茶.md").id, desk.library.open("茶/绿茶.md", desk.place).card.id)
        // 刚冒出来还没看到的也行。
        desk.folder.put("白\n", "茶/白茶.md")
        val new = desk.library.open("茶/白茶.md", desk.place)
        assertTrue(new.text == "白\n" && new.card.isDoc)
        desk.library.refresh(desk.place)
        assertEquals(new.card.id, desk.card("茶/白茶.md").id)
        assertEquals("“红茶.md”不在了", throws<Trouble> { desk.library.open("茶/红茶.md", desk.place) }.message)
    }

    @Test
    fun 不是文字的和太大的不硬开() = test {
        val desk = desk()
        desk.folder.put(byteArrayOf(0, 1, 2, 3), "一.bin")
        desk.folder.put(byteArrayOf(0x61, 0xFF.toByte(), 0x62), "二.txt")
        RandomAccessFile(desk.folder.file("三.log"), "rw").use { it.setLength(History.MOST + 1L) }
        assertEquals("“一.bin”不是文字文件", throws<Trouble> { desk.library.open("一.bin", desk.place) }.message)
        assertEquals("“二.txt”认不出是什么编码，硬打开会写坏", throws<Trouble> { desk.library.open("二.txt", desk.place) }.message)
        for (work in listOf<suspend () -> Unit>({ desk.library.open("三.log", desk.place) }, { desk.library.openFile(scratch().also { it.put("", "a.log") }.file("a.log").also { RandomAccessFile(it, "rw").use { out -> out.setLength(History.MOST + 1L) } }.path) })) {
            assertEquals(Trouble.Code.TooLarge to "这个文件太大，用别的软件打开", reason(work).let { it.code to it.message })
        }
    }

    @Test
    fun 别处改过不盖掉还会说一声() = test {
        val desk = desk("a.txt" to "一\n")
        val opened = desk.library.open("a.txt", desk.place)
        val told = hearing(desk.library, LibraryEvent.Incoming(opened.card.id))
        desk.folder.put("别处写的\n", "a.txt")
        desk.library.refresh(desk.place)
        told.await()
        assertEquals(SaveResult.ChangedOnDisk("别处写的\n", version("别处写的\n")), desk.library.save(opened.card.id, "我写的\n", opened.version))
        assertEquals("别处写的\n", desk.folder.text("a.txt"))
    }

    @Test
    fun 底稿留得住() = test {
        val desk = desk("a.txt" to "一\n")
        val opened = desk.library.open("a.txt", desk.place)
        val one = Rescue(opened.card, "没存进去的\n", opened.text, opened.version)
        desk.library.rescue(one)
        desk.library.close()
        val again = library(desk.home.root)
        assertEquals("没存进去的\n", again.open("a.txt", desk.place).rescue?.text)
        // 原来那个没了，另写一份还是文字文件。
        assertEquals("a 2.txt", again.rebuild(one, desk.place).path)
        assertEquals("没存进去的\n", desk.folder.text("a 2.txt"))
        assertEquals(emptyList(), again.rescues())
    }

    @Test
    fun 合不到一起的另一份还是文字文件() = test {
        val desk = desk("配置/a.yaml" to "一\n")
        val opened = desk.library.open("配置/a.yaml", desk.place)
        val copy = desk.library.setAside(opened.card.id, "别处的\n")
        assertTrue(copy.path.startsWith("配置/a（冲突 书房 ") && copy.path.endsWith("）.yaml"), copy.path)
        assertEquals(opened.card.id, copy.original)
        assertEquals("别处的\n", desk.folder.text(copy.path))
    }

    @Test
    fun 正写着的被删了再写回来扔掉的不写回来() = test {
        val desk = desk("a.txt" to "一\n", "b.txt" to "二\n")
        val a = desk.library.open("a.txt", desk.place)
        val b = desk.library.open("b.txt", desk.place)
        desk.folder.file("a.txt").delete()
        assertIs<SaveResult.Written>(desk.library.save(a.card.id, "一改\n", a.version))
        assertEquals("一改\n", desk.folder.text("a.txt"))
        assertEquals(a.card.id, desk.library.open("a.txt", desk.place).card.id)
        desk.library.trash(b.card.id)
        assertIs<SaveResult.Written>(desk.library.save(b.card.id, "二改\n", b.version))
        assertNull(desk.folder.text("b.txt"))
        assertEquals(2, desk.library.binned().count { it.path == "b.txt" })
    }

    @Test
    fun 改名挪走引用跟着变历史还在() = test {
        val desk = desk("茶/数据.csv" to "a,b\n", "茶/绿茶.md" to "[表](数据.csv)、![](图/叶.png)\n", "水.md" to "[表](茶/数据.csv)\n")
        desk.folder.put(byteArrayOf(1), "茶/图/叶.png")
        desk.library.refresh(desk.place)
        val opened = desk.library.open("茶/数据.csv", desk.place)
        desk.library.save(opened.card.id, "a,c\n", opened.version)
        assertEquals(Moved("表/价格.csv", 2), desk.library.move("茶/数据.csv", "表/价格.csv", desk.place))
        assertEquals("[表](../表/价格.csv)、![](图/叶.png)\n", desk.folder.text("茶/绿茶.md"))
        assertEquals("[表](表/价格.csv)\n", desk.folder.text("水.md"))
        val again = desk.library.open("表/价格.csv", desk.place)
        assertTrue(again.card.id == opened.card.id && again.text == "a,c\n")
        assertEquals(listOf("a,b\n"), desk.library.history(opened.card.id).map { it.text })
        // 没有编号的图片也一样。名字里不能用的字照样换掉，扩展名写什么是什么。
        val picture = desk.library.move("茶/图/叶.png", "茶/图/嫩?叶.png", desk.place)
        assertTrue(picture.links == 1 && '?' !in picture.path && desk.folder.text(picture.path) != null && desk.folder.text("茶/图/叶.png") == null)
        throws<Trouble> { desk.library.move(picture.path, "表/价格.csv", desk.place) }
        throws<Trouble> { desk.library.move("没有.png", "有.png", desk.place) }
    }

    @Test
    fun 改成文档就进书架编号不变() = test {
        val desk = desk("记.txt" to "# 茶\n\n春茶\n")
        val opened = desk.library.open("记.txt", desk.place)
        desk.library.save(opened.card.id, "# 茶\n\n绿茶\n", opened.version)
        desk.library.move("记.txt", "记.md", desk.place)
        assertEquals(opened.card.id, desk.card("记.md").id)
        assertEquals(1, desk.library.search("绿茶").size)
        assertEquals(1, desk.library.history(opened.card.id).size)
        desk.library.refresh(desk.place)
        assertEquals(opened.card.id, desk.card("记.md").id)
    }

    @Test
    fun 在别处改了名也还是它() = test {
        val desk = desk("a.txt" to "一\n")
        val opened = desk.library.open("a.txt", desk.place)
        desk.folder.move("a.txt", "b.txt")
        desk.library.refresh(desk.place)
        assertEquals(opened.card.id, desk.library.open("b.txt", desk.place).card.id)
        assertEquals("b.txt", desk.library.open(opened.card.id).card.path)
        // 改成了文档，进书架的也还是它。
        desk.folder.move("b.txt", "b.md")
        desk.library.refresh(desk.place)
        assertEquals(opened.card.id, desk.card("b.md").id)
    }

    @Test
    fun 再来一份() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n", "a.tar.gz" to "z")
        assertEquals(listOf("茶/绿茶 2.md", "茶/绿茶 3.md"), List(2) { desk.library.duplicate("茶/绿茶.md", desk.place) })
        val copy = desk.library.duplicate("a.tar.gz", desk.place)
        assertTrue(desk.folder.text(copy) == "z" && desk.folder.text("茶/绿茶 3.md") == "嫩\n")
        assertEquals(3, desk.library.docs().map { it.id }.toSet().size)
        assertEquals(FileNode.Kind.OTHER, desk.library.tree(desk.place).node(copy)?.kind)
    }

    @Test
    fun 扔掉的附件还原得回来() = test {
        val desk = desk("a.csv" to "1\n")
        val opened = desk.library.open("a.csv", desk.place)
        desk.library.trash("a.csv", desk.place)
        assertNull(desk.folder.text("a.csv"))
        desk.library.restore(desk.library.binned().first())
        assertEquals(opened.card.id, desk.library.open("a.csv", desk.place).card.id)
        throws<Trouble> { desk.library.trash("没有.csv", desk.place) }
    }

    @Test
    fun 只在一处搜() = test {
        val desk = desk("a.md" to "春茶\n")
        val other = scratch().also { it.put("春茶\n", "b.md") }
        val place = desk.library.addFolder(other.root.path, "别处").id
        desk.library.refresh(place)
        assertEquals(listOf("b.md"), desk.library.search("春茶", place = place).map { it.card.path })
        assertEquals(2, desk.library.search("春茶").size)
    }
}

/** 单独打开的一个文件，不在哪个来源里。 */
class LoneTest : Bench() {
    @Test
    fun 打开改存不碰旁边的() = test {
        val home = scratch()
        val away = scratch().also { it.put("# 标题\n\n正文\n", "外/记.md"); it.put("别看我", "外/旁边.md") }
        val address = away.file("外/记.md").path
        val library = library(home.root)
        val opened = library.openFile(address)
        assertTrue(opened.card.isLoose && opened.card.name == "标题" && opened.card.words == 5)
        assertTrue(library.isWritable(opened.card.id))
        assertEquals(emptyList(), library.docs())
        val saved = assertIs<SaveResult.Written>(library.save(opened.card.id, "# 标题\n\n改过\n", opened.version))
        assertEquals(setOf("外/记.md", "外/旁边.md"), away.all().keys)
        assertEquals(setOf("记.md", "旁边.md"), away.file("外").list()!!.toSet(), "旁边不留东西")
        assertEquals(listOf("# 标题\n\n正文\n"), library.history(opened.card.id).map { it.text })
        // 别处又改过的不盖。
        away.put("别处写的\n", "外/记.md")
        assertEquals("别处写的\n", assertIs<SaveResult.ChangedOnDisk>(library.save(opened.card.id, "我写的\n", saved.version)).text)
        val told = hearing(library, LibraryEvent.Incoming(opened.card.id))
        library.lookAgain()
        told.await()
        // 合不上的另一份，旁边放不下，留在以前的版本里。
        assertEquals(opened.card.id, library.setAside(opened.card.id, "别处写的\n").id)
        assertEquals("别处写的\n", library.history(opened.card.id).first().text)
        // 没存进去的，下次打开接着写。
        library.rescue(Rescue(opened.card, "没存进去\n", opened.text, opened.version))
        assertEquals("没存进去\n", library.openFile(address).rescue?.text)
        library.forgetRescue(opened.card.id)
        library.close()
        // 重新打开应用，编号还认得。
        val again = library(home.root)
        assertEquals("别处写的\n", again.open(opened.card.id).text)
        assertEquals(opened.card.id, again.openFile(address).card.id)
        assertEquals(listOf(opened.card.id), again.recents().map { it.id })
    }

    @Test
    fun 在哪个来源里的就是那里的那一篇() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n", "茶/a.txt" to "1\n")
        assertEquals(desk.card("茶/绿茶.md").id, desk.library.openFile(desk.folder.file("茶/绿茶.md").path).card.id)
        val text = desk.library.openFile(desk.folder.file("茶/a.txt").path).card
        assertTrue(!text.isLoose && text.id == desk.library.id("茶/a.txt", desk.place))
    }

    @Test
    fun 从系统给的地址里看出在哪里() {
        val tree = "content://com.android.externalstorage.documents/tree/primary%3A%E7%AC%94%E8%AE%B0"
        val source = "content://com.android.externalstorage.documents"
        assertEquals("茶/a+b.md", Lones.inside("$source/document/primary%3A%E7%AC%94%E8%AE%B0%2F%E8%8C%B6%2Fa+b.md", tree))
        assertEquals("a.md", Lones.inside("$source/tree/primary%3A/document/primary%3A%E7%AC%94%E8%AE%B0%2Fa.md", tree))
        assertEquals("笔记/a.md", Lones.inside("$source/document/primary%3A%E7%AC%94%E8%AE%B0%2Fa.md", "$source/tree/primary%3A"))
        assertNull(Lones.inside("$source/document/primary%3A%E7%AC%94%E8%AE%B0%E6%9C%AC%2Fa.md", tree), "名字开头一样的不是里面")
        assertNull(Lones.inside("content://别家的网盘/document/primary%3A%E7%AC%94%E8%AE%B0%2Fa.md", tree))
        assertNull(Lones.inside("content://media/external/file/12", tree))
        assertNull(Lones.inside(tree, tree))
    }

    @Test
    fun 换到一半断了下次接着写完() = test {
        val home = scratch()
        val away = scratch().also { it.put("春茶一两\n", "a.txt") }
        var tear: Int? = null
        val trees = object : Trees {
            override fun open(tree: String) = disks.open(tree)
            override fun file(address: String) = object : LoneFile by disks.file(address) {
                override fun replace(data: ByteArray) {
                    val most = tear ?: return disks.file(address).replace(data)
                    away.file("a.txt").writeBytes(data.copyOf(most))
                    throw Closed()
                }
            }
        }
        val address = away.file("a.txt").path
        val library = library(home.root, trees = trees)
        val opened = library.openFile(address)
        tear = 5
        throws<Closed> { library.save(opened.card.id, "春茶二两，刚写的\n", opened.version) }
        library.close()
        tear = null
        assertEquals("春茶二两，刚写的\n", library(home.root, trees = trees).open(opened.card.id).text)
    }

    @Test
    fun 找不到的说得清楚() = test {
        val library = library(scratch().root)
        assertEquals(Trouble.Code.NotFound, reason { library.openFile("/没有/这个.md") }.code)
        assertEquals(Trouble.Code.NotFound, reason { library.open(UUID.randomUUID()) }.code)
    }
}

/** 文字文件怎么同步：平常当附件，判断改没改过看的是内容。 */
class PaperSyncTest : Bench() {
    private class Kit(val server: FakeDAV, val library: FileLibrary, val place: PlaceID)

    private suspend fun kit(files: Map<String, String>): Kit {
        val server = FakeDAV()
        for ((path, text) in files) server.put(text, path)
        val library = library(scratch().root, transport = server)
        val place = library.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        library.refresh(place)
        return Kit(server, library, place)
    }

    @Test
    fun 改过的传出去改名也跟着() = test {
        val kit = kit(mapOf("config.yaml" to "port: 80\n", "茶.md" to "[配置](config.yaml)\n"))
        val opened = kit.library.open("config.yaml", kit.place)
        val saved = assertIs<SaveResult.Written>(kit.library.save(opened.card.id, "port: 81\n", opened.version))
        assertEquals(1, kit.library.unsent(kit.place))
        kit.library.refresh(kit.place)
        assertEquals("port: 81\n", kit.server.all["config.yaml"])
        // 传完接着存，一样长的也传得出去。
        kit.library.save(opened.card.id, "port: 82\n", saved.version)
        kit.library.move("config.yaml", "配置/主.yaml", kit.place)
        kit.library.refresh(kit.place)
        assertEquals(mapOf("配置/主.yaml" to "port: 82\n", "茶.md" to "[配置](配置/主.yaml)\n"), kit.server.all)
        assertNull(kit.library.status(kit.place).trouble)
        assertEquals(0, kit.library.unsent(kit.place))
    }

    @Test
    fun 没改过的不来回传() = test {
        val kit = kit(mapOf("config.yaml" to "port: 80\n"))
        val opened = kit.library.open("config.yaml", kit.place)
        assertEquals(SaveResult.Written(opened.version), kit.library.save(opened.card.id, "port: 80\n", opened.version))
        kit.server.forgetRequests()
        kit.library.refresh(kit.place)
        assertTrue(kit.server.requests.none { it.method in setOf("PUT", "GET", "DELETE", "MOVE") })
    }

    @Test
    fun 对面改了会知道旧的留着() = test {
        val kit = kit(mapOf("config.yaml" to "port: 80\n"))
        val opened = kit.library.open("config.yaml", kit.place)
        val told = hearing(kit.library, LibraryEvent.Incoming(opened.card.id))
        kit.server.put("port: 90\n", "config.yaml")
        kit.library.refresh(kit.place)
        told.await()
        assertEquals("port: 90\n", kit.library.open(opened.card.id).text)
        assertEquals(listOf("port: 80\n"), kit.library.history(opened.card.id).map { it.text })
    }

    @Test
    fun 两边都改了留两份() = test {
        val kit = kit(mapOf("config.yaml" to "port: 80\n"))
        val opened = kit.library.open("config.yaml", kit.place)
        kit.library.save(opened.card.id, "port: 81\n", opened.version)
        kit.server.put("port: 90\n", "config.yaml")
        repeat(2) { kit.library.refresh(kit.place) }
        assertEquals(listOf("port: 81\n", "port: 90\n"), kit.server.all.values.sorted())
        val files = kit.library.tree(kit.place).files()
        assertTrue(files.size == 2 && files.all { it.kind == FileNode.Kind.TEXT })
        val copy = assertNotNull(files.firstOrNull { it.path != "config.yaml" })
        assertEquals(opened.card.id, kit.library.open(copy.path, kit.place).card.original)
    }

    @Test
    fun 里面一层整个改名扔掉不用问() = test {
        val files = (0 until 12).associate { "茶/云南/$it.md" to "第 $it 篇\n" } + ("茶/云南/表.csv" to "a\n")
        val kit = kit(files)
        kit.library.moveFolder("茶/云南", "茶/滇", kit.place)
        kit.library.refresh(kit.place)
        assertEquals(files.keys.map { it.replace("云南", "滇") }.toSet(), kit.server.all.keys)
        assertEquals(emptyList(), kit.library.status(kit.place).held)
        kit.library.trashFolder("茶/滇", kit.place)
        kit.library.refresh(kit.place)
        assertEquals(emptyMap(), kit.server.all)
        assertEquals(emptyList(), kit.library.status(kit.place).held)
    }
}

/** 编码和换行。 */
class CodingTest : Bench() {
    private val gb = "你好\r\n茶叶\r\n".toByteArray(charset("GB18030"))
    private fun Scratch.bytes(path: String) = file(path).readBytes().toList()

    @Test
    fun 原来是什么存回去还是什么() = test {
        val desk = desk()
        desk.folder.put(gb, "旧.txt")
        desk.folder.put("一\r\n二\n三\r四", "混.txt")
        val old = desk.library.open("旧.txt", desk.place)
        assertTrue(old.text == "你好\r\n茶叶\r\n" && old.coding == Coding(Encoding.GB18030, Newline.CRLF))
        desk.library.save(old.card.id, "好\r\n茶叶\r\n", old.version)
        assertEquals(gb.drop(2), desk.folder.bytes("旧.txt"))
        val mixed = desk.library.open("混.txt", desk.place)
        assertEquals(Coding(Encoding.UTF8, Newline.MIXED), mixed.coding)
        desk.library.save(mixed.card.id, mixed.text + "五\r\n", mixed.version, mixed.coding)
        assertEquals("一\r\n二\n三\r四五\r\n", desk.folder.text("混.txt"))
    }

    @Test
    fun 改存成别的编码和换行() = test {
        val desk = desk("a.txt" to "你好\n茶\n")
        var opened = desk.library.open("a.txt", desk.place)
        fun bytes(vararg all: Int) = all.map { it.toByte() }
        val steps = listOf(
            Coding(Encoding.UTF8_BOM, Newline.CRLF) to bytes(0xEF, 0xBB, 0xBF) + "你好\r\n茶\r\n".toByteArray().toList(),
            Coding(Encoding.UTF16_LE, Newline.LF) to bytes(0xFF, 0xFE, 0x60, 0x4F, 0x7D, 0x59, 0x0A, 0, 0x36, 0x83, 0x0A, 0),
            Coding(Encoding.UTF16_BE, Newline.LF) to bytes(0xFE, 0xFF, 0x4F, 0x60, 0x59, 0x7D, 0, 0x0A, 0x83, 0x36, 0, 0x0A),
            Coding(Encoding.GB18030, Newline.CRLF) to bytes(0xC4, 0xE3, 0xBA, 0xC3, 0x0D, 0x0A, 0xB2, 0xE8, 0x0D, 0x0A),
            Coding(Encoding.UTF8, Newline.LF) to "你好\n茶\n".toByteArray().toList(),
        )
        for ((coding, want) in steps) {
            assertIs<SaveResult.Written>(desk.library.save(opened.card.id, opened.text, opened.version, coding))
            assertEquals(want, desk.folder.bytes("a.txt"), "$coding")
            opened = desk.library.open(opened.card.id)
            assertTrue(opened.coding == coding && Coding().unify(opened.text) == "你好\n茶\n")
        }
    }

    @Test
    fun 只凭编号问得到叫什么() = test {
        val desk = desk()
        desk.folder.put("a: 1\n".toByteArray(), "配置.yaml")
        val id = desk.library.open("配置.yaml", desk.place).card.id
        assertEquals("配置.yaml", desk.library.card(id)?.path)
        desk.library.move("配置.yaml", "改过.yaml", desk.place)
        assertEquals("改过.yaml", desk.library.card(id)?.path, "改了名跟着变")
        desk.library.trash("改过.yaml", desk.place)
        assertEquals(null, desk.library.card(id), "没了就是空的")
        assertEquals(null, desk.library.card(java.util.UUID(1, 2)))
    }

    @Test
    fun 存不下的字说得出是哪个() = test {
        val desk = desk()
        desk.folder.put(gb, "旧.txt")
        val old = desk.library.open("旧.txt", desk.place)
        // 这里的 GB18030 什么字都有，只有半个字放不下。
        val trouble = reason { desk.library.save(old.card.id, "茶\n第二行\uD83C\n", old.version, Coding(Encoding.GB18030, Newline.CRLF)) }
        assertEquals(Trouble.Code.Unencodable, trouble.code)
        assertTrue("第 2 行的“\uD83C”" in trouble.message && "GB18030" in trouble.message, trouble.message)
        assertEquals(gb.toList(), desk.folder.bytes("旧.txt"), "一个字也没写")
    }

    @Test
    fun 认错了的换一种重新读() = test {
        val desk = desk()
        // 没有标记的 UTF-16，自己认不出来。
        val bare = byteArrayOf(0x36, 0x83.toByte())
        desk.folder.put(bare, "短.txt")
        throws<Trouble> { desk.library.open("短.txt", desk.place) }
        val opened = desk.library.open("短.txt", desk.place, Encoding.UTF16_LE)
        assertTrue(opened.text == "茶" && opened.coding == Coding(Encoding.UTF16_LE, Newline.LF))
        // 照它读的，存回去也照它，补上标记以后自己就认得了。
        assertEquals("茶", desk.library.open(opened.card.id).text)
        desk.library.save(opened.card.id, "茶茶", opened.version)
        assertEquals((byteArrayOf(0xFF.toByte(), 0xFE.toByte()) + bare + bare).toList(), desk.folder.bytes("短.txt"))
        assertEquals("茶茶", desk.library.open(opened.card.id).text)
        // 生僻字太少，自己认不出是 GB18030 的，存过以后也还照它读。
        val rare = byteArrayOf(0x81.toByte(), 0x40)
        desk.folder.put(rare, "僻.txt")
        throws<Trouble> { desk.library.open("僻.txt", desk.place) }
        val odd = desk.library.open("僻.txt", desk.place, Encoding.GB18030)
        assertEquals("丂", odd.text)
        desk.library.save(odd.card.id, "丂丂", odd.version)
        assertEquals("丂丂", desk.library.open(odd.card.id).text)
        assertEquals((rare + rare).toList(), desk.folder.bytes("僻.txt"))
        // 照这种编码读不通的不硬来。
        throws<Trouble> { desk.library.reopen(opened.card.id, Encoding.UTF8) }
        desk.folder.put("ab", "c.txt")
        val ascii = desk.library.open("c.txt", desk.place)
        assertEquals("扡", desk.library.reopen(ascii.card.id, Encoding.UTF16_LE).text)
        assertEquals("ab", desk.library.reopen(ascii.card.id, Encoding.UTF8).text)
    }

    @Test
    fun 换行只在人选了才统一() {
        assertEquals("一\n二\n三\n四", Coding(newline = Newline.LF).unify("一\r\n二\r三\n四"))
        assertEquals("一\r\n二\r\n三\r\n\r\n四\r\n", Coding(newline = Newline.CRLF).unify("一\r\n二\r三\n\n四\r"))
        assertEquals("一\r\n二\r三\n四", Coding(newline = Newline.MIXED).unify("一\r\n二\r三\n四"))
        assertEquals("一\n", Coding(newline = Newline.LF).unify("一\n"))
    }

    @Test
    fun 直接打开的也一样() = test {
        val away = scratch().also { it.put(gb, "旧.txt") }
        val library = library(scratch().root)
        val opened = library.openFile(away.file("旧.txt").path)
        assertEquals(Coding(Encoding.GB18030, Newline.CRLF), opened.coding)
        library.save(opened.card.id, opened.text, opened.version, Coding())
        assertEquals("你好\n茶叶\n", away.text("旧.txt"))
    }
}
