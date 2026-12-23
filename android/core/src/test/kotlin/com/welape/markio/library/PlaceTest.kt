package com.welape.markio.library

import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first

/** 来源：连上、断开、找回来、跟上外面的变化。 */
class PlaceTest : Bench() {
    @Test
    fun 断开以后文件都在再连上接着用() = test {
        val home = scratch()
        val library = library(home.root)
        val place = library.addOwn("随手记")
        val card = library.create(place.id, "", "茶", "春茶")
        library.remove(place.id)
        assertEquals(emptyList(), library.places())
        assertEquals(emptyList(), library.docs())
        assertEquals(emptyList(), library.search("春茶"))
        assertEquals("春茶", home.text("随手记们/随手记/茶.md"))
        assertEquals(Trouble.Code.NotFound, throws<Trouble> { library.create(place.id, "", "酒", "") }.code)
        val again = library.addOwn("随手记")
        library.refresh(again.id)
        assertEquals(listOf(card.id), library.docs().map { it.id })
    }

    @Test
    fun 来源名单坏了从文件夹找回来() = test {
        val (home, files) = scratch() to scratch()
        val first = library(home.root, files.root)
        val place = first.addOwn("随手记")
        first.create(place.id, "", "茶", "春茶")
        first.close()
        files.put("不是应用建的", "用户自己的/甲.md")
        home.put(ByteArray(50_000) { 0x5a }, "places.sqlite")
        val second = library(home.root, files.root)
        assertEquals(listOf(place), second.places())
        assertEquals(listOf("茶.md"), second.docs().map { it.path })
        second.close()
        // 找回来的已经记下了。
        assertEquals(listOf(place), library(home.root, files.root).places())
    }

    @Test
    fun 自己建的来源就在看得见的地方() = test {
        val (home, files) = scratch() to scratch()
        files.put("用户自己放的", "随手记/别动.md")
        val library = library(home.root, files.root)
        val names = listOf("随手记", "随手记", "工作/2026: v1.2?", "工作/2026: v1.2?", "..")
        for (name in names) library.create(library.addOwn(name).id, "", "甲", name)
        assertEquals(names, library.places().map { it.name })
        assertEquals(
            setOf("随手记", "随手记 2", "随手记 3", "工作 2026 v1.2", "工作 2026 v1.2 2", "资料"), files.root.list()!!.toSet(),
        )
        assertEquals("用户自己放的", files.text("随手记/别动.md"))
        assertEquals("..", files.text("资料/甲.md"))
    }

    @Test
    fun 整个挪到别处再打开什么都在() = test {
        val (old, new) = scratch() to scratch()
        val (server, secrets) = FakeDAV() to Secrets()
        server.put("黄酒", "酒.md")
        fun library(base: Scratch) = library(base.file("库"), base.file("文稿"), secrets, transport = server)
        val first = library(old)
        val own = first.addOwn("随手记").id
        val far = first.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        val tea = first.create(own, "喝的", "茶", "春茶")
        first.save(tea.id, "秋茶", first.open(tea.id).version)
        first.trash(first.create(own, "", "扔", "不要了").id)
        for (place in listOf(own, far)) first.refresh(place)
        val (places, docs) = first.places() to first.docs()
        first.close()

        // 名单里没有记下挪之前的位置。
        for (file in old.root.walk().filter { it.isFile }) {
            assertFalse(old.root.name in String(file.readBytes(), Charsets.ISO_8859_1), file.path)
        }
        for (name in listOf("库", "文稿")) old.move(name, new.file(name))
        val second = library(new)
        assertEquals(places, second.places())
        assertEquals(docs, second.docs())
        assertEquals(listOf(tea.id), second.search("秋茶").map { it.card.id })
        assertEquals("秋茶", second.open(tea.id).text)
        assertEquals(listOf("春茶"), second.history(tea.id).map { it.text })
        assertEquals(listOf("扔.md"), second.trashed(own).map { it.path })
        // 同步也接得上：没有把谁当成新的，也没有谁被当成删了。
        for (place in listOf(own, far)) second.refresh(place)
        assertEquals(docs.map { it.id }, second.docs().map { it.id })
        assertEquals(mapOf("酒.md" to "黄酒"), server.all)
        assertEquals("秋茶", new.text("文稿/随手记/喝的/茶.md"))
        assertFalse(old.file("文稿").exists())
    }

    @Test
    fun 自己建的文件夹在外面改了名还认得() = test {
        val (home, files) = scratch() to scratch()
        val library = library(home.root, files.root)
        val place = library.addOwn("随手记").id
        val card = library.create(place, "", "茶", "春茶")
        val old = library.open(card.id).version
        // 开着的时候改。
        files.move("随手记", "喝的")
        assertIs<SaveResult.Written>(library.save(card.id, "春茶一两", old))
        assertEquals("春茶一两", files.text("喝的/茶.md"))
        assertFalse(files.file("随手记").exists())
        files.move("喝的", "茶酒")
        assertEquals("春茶一两", library.open(card.id).text)
        library.close()
        // 关着的时候改。
        files.move("茶酒", "别的")
        val again = library(home.root, files.root)
        again.refresh(place)
        assertEquals(listOf(card.id), again.docs().map { it.id })
    }

    @Test
    fun 同一个文件夹不加两次() = test {
        val desk = desk("里面/茶.md" to "春茶")
        val root = desk.folder.root.path
        assertEquals(Trouble.Code.Exists, throws<Trouble> { desk.library.addFolder(root, "又来") }.code)
        assertEquals(Trouble.Code.Exists, throws<Trouble> { desk.library.addFolder("$root/里面", "里面") }.code)
        assertEquals(Trouble.Code.NotFound, throws<Trouble> { desk.library.addFolder(desk.home.file("没有").path, "没有") }.code)
        assertEquals(1, desk.library.places().size)
    }

    @Test
    fun 手机上套在一起的文件夹也认得() = test {
        val library = library(scratch().root, trees = { DiskTree(scratch().root.toPath()) })
        val head = "content://com.android.externalstorage.documents/tree/"
        library.addFolder("${head}primary%3ADocuments%2F笔记", "笔记")
        for (tree in listOf("primary%3A", "primary%3ADocuments", "primary%3ADocuments%2F笔记%2F日记")) {
            assertEquals(Trouble.Code.Exists, throws<Trouble> { library.addFolder(head + tree, "又来") }.code, tree)
        }
        for (tree in listOf("primary%3ADocuments%2F笔记本", "1234-5678%3A")) library.addFolder(head + tree, tree)
        assertEquals(3, library.places().size)
    }

    @Test
    fun 看着文件夹外面一变就知道() = test {
        val (home, folder) = scratch() to scratch()
        folder.put("春茶", "茶.md")
        val library = library(home.root, pace = Pace(look = 50))
        val place = library.addFolder(folder.root.path, "资料").id
        val listed = async(start = CoroutineStart.UNDISPATCHED) { library.events.first { it == LibraryEvent.Docs(place) } }
        library.start()
        listed.await()
        val id = library.docs().single().id
        val told = async(start = CoroutineStart.UNDISPATCHED) { library.events.first { it == LibraryEvent.Incoming(id) } }
        folder.put("春茶一两", "茶.md")
        told.await()
        assertEquals("春茶一两", library.open(id).text)
        library.stop()
        // 停了以后还能再开始。
        library.start()
        val more = async(start = CoroutineStart.UNDISPATCHED) { library.events.first { it == LibraryEvent.Incoming(id) } }
        folder.put("春茶二两", "茶.md")
        more.await()
    }

    @Test
    fun 够不着文件夹时说出来又不当成删了() = test {
        val desk = desk("茶.md" to "春茶")
        val away = desk.home.file("挪走").toPath()
        Files.move(desk.folder.root.toPath(), away)
        throws<Trouble> { desk.library.refresh(desk.place) }
        assertTrue(desk.library.status(desk.place).trouble != null)
        assertEquals(listOf("茶.md"), desk.paths())
        Files.move(away, desk.folder.root.toPath())
        desk.library.refresh(desk.place)
        assertEquals(null, desk.library.status(desk.place).trouble)
    }
}
