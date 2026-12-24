package com.welape.markio.library

import com.welape.markio.text.Span
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 收藏、最近打开、上次开着什么。 */
class MarksTest : Bench() {
    private suspend fun Desk.again(): FileLibrary {
        library.close()
        return library(home.root)
    }

    @Test
    fun 收藏跟着改名走() = test {
        val desk = desk("茶/绿茶.md" to "嫩\n", "茶/云南/普洱.md" to "熟\n", "a.csv" to "1\n")
        val told = hearing(desk.library, LibraryEvent.Docs(desk.place))
        for (path in listOf("茶/绿茶.md", "茶/云南", "a.csv")) desk.library.setStar(path, desk.place, true)
        told.await()
        assertEquals(listOf("绿茶" to false, "云南" to true, "a.csv" to false), desk.library.stars().map { it.name to it.isFolder })
        desk.library.setStar("a.csv", desk.place, true)
        assertEquals(3, desk.library.stars().size)
        desk.library.move("茶/绿茶.md", "绿茶.md", desk.place)
        desk.library.moveFolder("茶", "好茶", desk.place)
        assertEquals(listOf("绿茶.md", "好茶/云南", "a.csv"), desk.library.stars().map { it.path })
        // 在别处改了名的文件也跟得上。
        desk.folder.move("绿茶.md", "新茶.md")
        desk.library.refresh(desk.place)
        assertEquals(listOf("新茶.md", "好茶/云南", "a.csv"), desk.library.stars().map { it.path })
        desk.library.setStar("新茶.md", desk.place, false)
        // 扔掉的不列，还原了又在。
        desk.library.trash("a.csv", desk.place)
        assertEquals(listOf("好茶/云南"), desk.library.stars().map { it.path })
        desk.library.restore(desk.library.binned().first())
        assertEquals(listOf("好茶/云南", "a.csv"), desk.library.stars().map { it.path })
        throws<Trouble> { desk.library.setStar("没有.md", desk.place, true) }
        assertEquals(listOf("好茶/云南", "a.csv"), desk.again().stars().map { it.path })
    }

    @Test
    fun 最近打开的里外都算() = test {
        val desk = desk("一.md" to "# 标题\n", "二.txt" to "2\n", "三.md" to "3\n")
        val away = scratch().also { it.put("外\n", "外.md") }
        val address = away.file("外.md").path
        val one = desk.card("一.md").id
        desk.library.open(one)
        desk.library.open("二.txt", desk.place)
        val lone = desk.library.openFile(address).card
        // 换掉正开着的那份不算打开。
        desk.library.open(one, isQuiet = true)
        val first = desk.library.recents()
        assertEquals(listOf("外" to null, "二.txt" to desk.place, "一" to desk.place), first.map { it.name to it.place })
        assertEquals(address, first[0].path)
        desk.library.open(one)
        desk.library.move(one, "茶/甲.md")
        val recents = desk.library.recents()
        assertEquals(listOf("茶/甲.md", address), recents.map { it.path }.take(2))
        assertEquals(one, recents[0].id)
        // 不在了的不列。
        desk.library.trash(one)
        assertEquals(listOf("外", "二.txt"), desk.library.recents().map { it.name })
        val again = desk.again()
        assertEquals(listOf("外", "二.txt"), again.recents().map { it.name })
        again.forgetRecent(lone.id)
        assertEquals(listOf("二.txt"), again.recents().map { it.name })
        again.forgetRecent()
        assertEquals(emptyList(), again.recents())
    }

    @Test
    fun 最多五十个外面的不把里面的挤掉() = test {
        val desk = desk(*Array(55) { "$it.md" to "$it\n" })
        val away = scratch().also { it.put("外\n", "外.md") }
        val lone = desk.library.openFile(away.file("外.md").path).card.id
        for (card in desk.library.docs()) desk.library.open(card.id)
        assertEquals(50, desk.library.recents().size)
        // 被挤出去的外面的文件，记着的编号还打得开。
        assertEquals("外\n", desk.again().open(lone).text)
    }

    @Test
    fun 坏了的当没有() = test {
        val home = scratch()
        for (name in listOf("recents.json", "stars.json", "session.json")) home.put("{不是", name)
        val library = library(home.root)
        assertTrue(library.recents().isEmpty() && library.stars().isEmpty() && library.lastSession() == null)
    }

    private suspend fun session(desk: Desk, vararg paths: String): Session {
        val tabs = paths.map { path ->
            Session.Tab(desk.library.open(path, desk.place).card.id, desk.place, path, Session.View.SOURCE, listOf(Span(3, 5)), 2, listOf(0), isPinned = path == paths[0])
        }
        return Session(tabs, tabs.last().doc, side = Session.Side(Session.Side.View.SEARCH, 312.0, open = setOf(Session.Side.Folder(desk.place, "茶"))))
    }

    @Test
    fun 开着什么关了再开还是那样() = test {
        val desk = desk("一.md" to "1\n", "茶/二.txt" to "2\n", "三.md" to "3\n")
        var now = session(desk, "一.md", "茶/二.txt", "三.md").let { it.copy(closed = it.tabs.take(1)) }
        desk.library.remember(now)
        assertEquals(now, desk.library.lastSession())
        // 一秒里写下去，应用被杀掉也不丢。
        until { desk.home.text("session.json") != null }
        assertEquals(now, Session.read(desk.home.text("session.json")!!))
        // 到后台去、停下来的时候不等那一秒。
        now = now.copy(side = now.side.copy(width = 300.0))
        desk.library.remember(now)
        desk.library.pause()
        until { Session.read(desk.home.text("session.json")!!)?.side?.width == 300.0 }
        now = now.copy(side = now.side.copy(width = 280.0))
        desk.library.remember(now)
        assertEquals(now, desk.again().lastSession())
    }

    @Test
    fun 改过名的跟着不在了的去掉() = test {
        val desk = desk("一.md" to "1\n", "二.txt" to "2\n", "三.md" to "3\n")
        val now = session(desk, "一.md", "二.txt", "三.md")
        desk.library.remember(now)
        desk.library.move("二.txt", "茶/乙.txt", desk.place)
        desk.library.trash("三.md", desk.place)
        val last = assertNotNull(desk.library.lastSession())
        assertEquals(listOf("一.md", "茶/乙.txt"), last.tabs.map { it.path })
        assertEquals(now.tabs.take(2).map { it.doc }, last.tabs.map { it.doc })
        // 当前那个没了，停在最后一个上。本来就停在书架的还停在书架。
        assertEquals(now.tabs[1].doc, last.current)
        desk.library.remember(now.copy(current = null))
        assertNull(desk.library.lastSession()?.current)
    }

    @Test
    fun 多写了不认识的也读得出来少了的当没有() {
        val now = Session(listOf(Session.Tab(UUID.randomUUID(), null, "a \"引号\" \\ 换\n行 🍵.md")))
        assertEquals(now, Session.read(now.written()))
        assertEquals(now, Session.read(now.written().replaceFirst("{", "{\"以后加的\": [1, {\"a\": null}], ")))
        assertNull(Session.read(now.written().replaceFirst("\"tabs\"", "\"别的\"")))
        assertNull(Session.read(now.written().dropLast(1)))
        assertNull(Session.read(now.written() + "多"))
    }
}
