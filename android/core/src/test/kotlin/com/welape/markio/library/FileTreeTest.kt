package com.welape.markio.library

import com.welape.markio.text.Natural
import com.welape.markio.text.cases
import com.welape.markio.text.fieldsOf
import com.welape.markio.text.texts
import java.time.Instant
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.measureTime
import kotlinx.coroutines.flow.first

private fun shown(nodes: List<FileNode>): List<String> = nodes.map { if (it.isFolder) it.name + "/" else it.name }

class FileTreeTest : Bench() {
    private fun listing(files: List<String>, folders: List<String> = emptyList(), modified: Map<String, Any?> = emptyMap()) = Folder.Listing().also { out ->
        val known = LinkedHashSet(folders)
        for (path in files) {
            out.items.add(Folder.Item(path, 1, "1", Instant.ofEpochSecond((modified[path] as Double? ?: 0.0).toLong())))
            var above = Paths.folder(path)
            while (above.isNotEmpty() && known.add(above)) above = Paths.folder(above)
        }
        out.folders.addAll(known)
    }

    private fun catalog() = Catalog(scratch().file("目录.sqlite")).also { closeLater { it.close() } }

    /** `dialect/tree.json`：不经过磁盘，直接把名单交给目录。 */
    @Test
    fun 几端一样的用例() {
        for (item in cases("tree.json", setOf("files", "folders", "modified", "order", "extras", "tree", "kinds"))) {
            for ((name, kind) in fieldsOf(item["kinds"])) assertEquals(kind, FileNode.Kind.of(name).code, "${item.name}：$name")
            if ("tree" !in item) continue
            val place = UUID.randomUUID()
            val catalog = catalog()
            catalog.settle(listing(item.strings("files"), texts(item["folders"]).orEmpty(), fieldsOf(item["modified"])), place)
            val order = FileTree.Order.entries.first { it.code == item["order"] ?: "name" }
            for ((folder, names) in fieldsOf(item["tree"])) {
                assertEquals(names, shown(catalog.tree(place).children(folder, order, item["extras"] == true)), "${item.name}：$folder")
            }
        }
    }

    /** 只变了几个的，接着用原来排好的，和从头排的一样。 */
    @Test
    fun 改几个以后的先后和从头排的一样() {
        val place = UUID.randomUUID()
        val random = kotlin.random.Random(5)
        val pieces = listOf("第", "章", "a", "B", "2", "10", " ", "茶", ".md", ".txt", "-", "é", "1")
        fun name() = List(random.nextInt(1, 5)) { pieces.random(random) }.joinToString("") + if (random.nextBoolean()) ".md" else ".txt"
        fun item(name: String) = Folder.Item(name, 1, "1", Instant.ofEpochSecond(random.nextLong(3)))
        repeat(30) {
            val files = Files()
            repeat(90) { files.put(FileNode(item(name()))) }
            repeat(6) { files.put(FileNode("夹${random.nextInt(20)}", FileNode.Kind.FOLDER)) }
            repeat(8) {
                for (order in FileTree.Order.entries) files.tree(place).children("", order, showsExtras = true)
                repeat(4) { if (random.nextBoolean()) files.put(FileNode(item(name()))) else files.drop(files.all().random(random).path) }
                val fresh = Files().also { new -> files.all().forEach(new::put) }
                for (order in FileTree.Order.entries) {
                    assertEquals(fresh.tree(place).children("", order, showsExtras = true).map { it.path }, files.tree(place).children("", order, showsExtras = true).map { it.path }, "$order")
                }
            }
        }
    }

    @Test
    fun 打开就有磁盘上的全部() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n", "茶/配置.yaml" to "a: 1\n", "水.md" to "清\n", ".藏着/一.md" to "x")
        desk.folder.put(byteArrayOf(9), "茶/附件/叶.png")
        desk.folder.put(byteArrayOf(9), "图/叶.png")
        desk.folder.file("空的").mkdirs()
        desk.library.refresh(desk.place)
        val tree = desk.library.tree(desk.place)
        assertFalse(tree.isPartial)
        assertEquals(setOf("茶/", "空的/", "水"), shown(tree.children()).toSet())
        assertEquals(setOf("茶/", "空的/", "图/", "水"), shown(tree.children(showsExtras = true)).toSet())
        assertEquals(setOf("绿茶", "配置.yaml"), shown(tree.children("茶")).toSet())
        assertEquals(desk.card("茶/绿茶.md").id, tree.node("茶/绿茶.md")?.doc)
        assertEquals(FileNode.Kind.TEXT, tree.node("茶/配置.yaml")?.kind)
        assertEquals(5, tree.node("茶/配置.yaml")?.size)
        assertNull(tree.node(".藏着"))
        assertEquals(setOf("茶/绿茶.md", "茶/配置.yaml", "茶/附件/叶.png"), tree.files("茶").map { it.path }.toSet())
        throws<Trouble> { desk.library.tree(UUID.randomUUID()) }
    }

    @Test
    fun 刚打开应用先给记得的再补全() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n", "茶/配置.yaml" to "a: 1\n")
        desk.library.close()
        val again = library(desk.home.root)
        val first = again.tree(desk.place)
        assertTrue(first.isPartial)
        assertEquals(listOf("绿茶"), shown(first.children("茶")))
        // 没人叫它看，它自己去看一遍，看完说一声。
        again.events.first { it == LibraryEvent.Docs(desk.place) }
        until { !again.tree(desk.place).isPartial }
        assertEquals(setOf("绿茶", "配置.yaml"), shown(again.tree(desk.place).children("茶")).toSet())
    }

    @Test
    fun 应用里动过的马上在树里() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n")
        val library = desk.library
        suspend fun names(folder: String) = shown(library.tree(desk.place).children(folder, showsExtras = true)).toSet()
        val new = library.create(desk.place, "茶/新", "白茶", "白\n")
        library.attach(byteArrayOf(1), "叶.png", "茶/附件", desk.place)
        assertEquals(setOf("新/", "绿茶", "附件/"), names("茶"))
        assertEquals(new.id, library.tree(desk.place).node("茶/新/白茶.md")?.doc)
        library.move(new.id, "茶/白茶.md")
        assertEquals(setOf("新/", "白茶", "绿茶", "附件/"), names("茶"))
        library.trash(new.id)
        library.trash("茶/附件/叶.png", desk.place)
        assertEquals(setOf("新/", "绿茶", "附件/"), names("茶"))
        // 再看一遍磁盘，还是这个样子。
        library.refresh(desk.place)
        assertEquals(setOf("新/", "绿茶", "附件/"), names("茶"))
    }

    @Test
    fun 依赖和产物在树里不在书架() = test {
        val desk = desk("站点/package.json" to "{}", "站点/说明.md" to "一", "站点/node_modules/b/README.md" to "依赖")
        val node = assertNotNull(desk.library.tree(desk.place).node("站点/node_modules/b/README.md"))
        assertTrue(node.kind == FileNode.Kind.DOC && node.doc == null)
        assertEquals(listOf("站点/说明.md"), desk.paths())
        // 照样打得开，打开了也不进书架。
        val opened = desk.library.open("站点/node_modules/b/README.md", desk.place)
        assertTrue(opened.text == "依赖" && opened.card.isDoc)
        desk.library.refresh(desk.place)
        assertEquals(listOf("站点/说明.md"), desk.paths())
        assertEquals(emptyList(), desk.library.search("依赖"))
    }

    /** 五万个文件摆出来要多快。平常跑五千个，看对不对。 */
    @Test
    fun 很多文件也摆得快() {
        val isReal = System.getenv("MEASURE") != null
        val count = if (isReal) 50_000 else 5_000
        val place = UUID.randomUUID()
        val files = (0 until count).map { "第${it * 100 / count}组/第${it * 500 / count}册/第${it}篇.${if (it % 7 == 0) "png" else "md"}" }
        repeat(if (isReal) 3 else 1) {
            val listing = listing(files)
            val catalog = catalog()
            val used = measureTime {
                catalog.settle(listing, place)
                assertEquals(100, catalog.tree(place).children().size)
                assertEquals(5, catalog.tree(place).children("第7组").size)
            }
            catalog.look(place)
            val again = measureTime { assertFalse(catalog.settle(listing(files), place).isNew) }
            assertEquals("第0组", catalog.tree(place).children().first().name)
            catalog.look(place)
            val changed = listing(files).also { it.items[1] = it.items[1].copy(size = 2) }
            val one = measureTime {
                assertTrue(catalog.settle(changed, place).isNew)
                assertEquals(100, catalog.tree(place).children().size)
            }
            if (isReal) println("用时 $count 个文件：摆好 $used，没变再来一遍 $again，变了一个 $one")
        }
        val flat = (0 until count).map { "第${it * 7919 % count}节 茶叶.md" }
        val sorting = measureTime { assertEquals("第0节 茶叶.md", Natural.sorted(flat) { it }.first()) }
        if (isReal) println("用时 $count 个名字排先后：$sorting")
    }
}

/** 哪一层的文件夹都一样管。 */
class FolderMoveTest : Bench() {
    private fun Desk.hasFolder(path: String) = folder.file(path).isDirectory

    @Test
    fun 哪一层都能新建() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n")
        assertEquals("茶/云南/古树", desk.library.makeFolder("茶/云南/古树", desk.place))
        assertTrue(desk.hasFolder("茶/云南/古树"))
        assertEquals(listOf("古树"), desk.library.tree(desk.place).children("茶/云南").map { it.name })
        // 已经有的、只差大小写的，都算撞名。
        throws<Trouble> { desk.library.makeFolder("茶/云南", desk.place) }
        desk.library.makeFolder("茶/Tea", desk.place)
        assertEquals("已经有一个叫“tea”的了", throws<Trouble> { desk.library.makeFolder("茶/tea", desk.place) }.message)
        throws<Trouble> { desk.library.makeFolder("茶/绿茶.md", desk.place) }
        throws<Trouble> { desk.library.makeFolder("../外面", desk.place) }
    }

    @Test
    fun 里面一层改名编号历史链接都还在() = test {
        val desk = desk(
            "茶/云南/普洱.md" to "见 [滇红](滇红.md)、[水](../../水.md)\n", "茶/云南/滇红.md" to "红\n", "茶/云南/表.csv" to "a,b\n",
            "水.md" to "[普](茶/云南/普洱.md)、[表](茶/云南/表.csv)、[[普洱]]\n",
        )
        val id = desk.card("茶/云南/普洱.md").id
        val table = desk.library.open("茶/云南/表.csv", desk.place)
        desk.edit("茶/云南/普洱.md", "见 [滇红](滇红.md)、[水](../../水.md)。\n")
        desk.library.save(table.card.id, "a,c\n", table.version)
        assertEquals("茶/滇", desk.library.moveFolder("茶/云南", "茶/滇", desk.place))
        assertEquals("[普](茶/滇/普洱.md)、[表](茶/滇/表.csv)、[[普洱]]\n", desk.folder.text("水.md"))
        assertEquals("见 [滇红](滇红.md)、[水](../../水.md)。\n", desk.folder.text("茶/滇/普洱.md"))
        repeat(2) {
            assertEquals(id, desk.card("茶/滇/普洱.md").id)
            assertEquals(1, desk.library.history(id).size)
            val again = desk.library.open("茶/滇/表.csv", desk.place)
            assertTrue(again.card.id == table.card.id && again.text == "a,c\n")
            assertEquals(listOf("a,b\n"), desk.library.history(table.card.id).map { it.text })
            assertNull(desk.library.tree(desk.place).node("茶/云南"))
            desk.library.refresh(desk.place)
        }
    }

    @Test
    fun 挪到别的文件夹里面相对的链接也对() = test {
        val desk = desk(
            "茶/云南/普洱.md" to "见 [滇红](滇红.md)、[水](../../水.md)、[绿](../绿茶.md)\n", "茶/云南/滇红.md" to "红\n", "茶/绿茶.md" to "[普](云南/普洱.md)\n", "水.md" to "清\n",
            "酒/黄酒.md" to "甜\n",
        )
        desk.library.moveFolder("茶/云南", "酒/各地/云南", desk.place)
        assertEquals("见 [滇红](滇红.md)、[水](../../../水.md)、[绿](../../../茶/绿茶.md)\n", desk.folder.text("酒/各地/云南/普洱.md"))
        assertEquals("[普](../酒/各地/云南/普洱.md)\n", desk.folder.text("茶/绿茶.md"))
        // 挪到最外层。
        desk.library.moveFolder("酒/各地/云南", "云南", desk.place)
        assertEquals("见 [滇红](滇红.md)、[水](../水.md)、[绿](../茶/绿茶.md)\n", desk.folder.text("云南/普洱.md"))
        assertEquals("[普](../云南/普洱.md)\n", desk.folder.text("茶/绿茶.md"))
    }

    @Test
    fun 不能挪进自己里面也不能盖掉别人() = test {
        val desk = desk("茶/云南/普洱.md" to "熟\n", "茶/安徽/祁红.md" to "香\n")
        for (goal in listOf("茶/云南/里面", "茶/云南/云南/深")) assertEquals("不能把“云南”放进它自己里面", throws<Trouble> { desk.library.moveFolder("茶/云南", goal, desk.place) }.message)
        assertEquals("已经有一个叫“安徽”的了", throws<Trouble> { desk.library.moveFolder("茶/云南", "茶/安徽", desk.place) }.message)
        throws<Trouble> { desk.library.moveFolder("茶/没有", "茶/有", desk.place) }
        // 那里只有个空文件夹的，正好用它。
        desk.library.makeFolder("茶/空", desk.place)
        desk.library.moveFolder("茶/安徽", "茶/空", desk.place)
        desk.library.moveFolder("茶/空", "茶/安徽", desk.place)
        // 名字开头一样的不是里面。
        desk.library.moveFolder("茶/云南", "茶/云南茶", desk.place)
        assertEquals(mapOf("茶/云南茶/普洱.md" to "熟\n", "茶/安徽/祁红.md" to "香\n"), desk.folder.all())
    }

    @Test
    fun 只改大小写也行() = test {
        val desk = desk("茶/tea/a.md" to "一\n", "b.md" to "[a](茶/tea/a.md)\n")
        val id = desk.card("茶/tea/a.md").id
        desk.library.moveFolder("茶/tea", "茶/Tea", desk.place)
        assertEquals(mapOf("茶/Tea/a.md" to "一\n", "b.md" to "[a](茶/Tea/a.md)\n"), desk.folder.all())
        desk.library.refresh(desk.place)
        assertEquals(id, desk.card("茶/Tea/a.md").id)
    }

    @Test
    fun 只看不改的动不了() = test {
        val desk = desk("茶/云南/普洱.md" to "熟\n")
        desk.library.setReadOnly(desk.place, true)
        val works = listOf<suspend () -> Unit>(
            { desk.library.makeFolder("茶/新", desk.place) }, { desk.library.moveFolder("茶/云南", "云南", desk.place) }, { desk.library.trashFolder("茶/云南", desk.place) },
            { desk.library.duplicate("茶/云南/普洱.md", desk.place) }, { desk.library.trash("茶/云南/普洱.md", desk.place) }, { desk.library.move("茶/云南/普洱.md", "b.md", desk.place) },
        )
        for (work in works) assertEquals(Trouble.Code.ReadOnly, reason(work).code)
        assertEquals(mapOf("茶/云南/普洱.md" to "熟\n"), desk.folder.all())
    }

    @Test
    fun 里面一层扔掉都能还原() = test {
        val desk = desk("茶/云南/普洱.md" to "熟\n", "茶/云南/表.csv" to "a\n", "茶/绿茶.md" to "嫩\n")
        desk.folder.put(byteArrayOf(9), "茶/云南/附件/叶.png")
        desk.library.makeFolder("茶/云南/空", desk.place)
        desk.library.refresh(desk.place)
        val id = desk.card("茶/云南/普洱.md").id
        desk.library.trashFolder("茶/云南", desk.place)
        assertEquals(listOf("茶/绿茶.md"), desk.paths())
        assertTrue(!desk.hasFolder("茶/云南") && desk.hasFolder("茶"))
        assertEquals(listOf("绿茶"), desk.library.tree(desk.place).children("茶", showsExtras = true).map { it.name })
        for (one in desk.library.binned()) desk.library.restore(one)
        assertEquals(setOf("茶/云南/普洱.md", "茶/云南/表.csv", "茶/云南/附件/叶.png", "茶/绿茶.md"), desk.folder.all().keys)
        assertEquals(id, desk.card("茶/云南/普洱.md").id)
    }

    @Test
    fun 藏着东西的文件夹不替人删() = test {
        val desk = desk("茶/云南/普洱.md" to "熟\n", "茶/云南/.git/config" to "别动\n")
        throws<Trouble> { desk.library.trashFolder("茶/云南", desk.place) }
        assertEquals("别动\n", desk.folder.text("茶/云南/.git/config"))
        assertEquals(emptyList(), desk.paths())
        assertEquals(FileNode.Kind.FOLDER, desk.library.tree(desk.place).node("茶/云南")?.kind)
    }
}
