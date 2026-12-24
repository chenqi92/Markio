package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first

/** 从资料库这一层看同步：加来源、存密码、状态、等人确认。 */
class PlaceSyncTest : Bench() {
    private val origin = Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈")

    private class Kit(val home: Scratch, val server: FakeDAV, val secrets: Secrets, val library: FileLibrary, val place: PlaceID) {
        suspend fun id(path: String): DocID = assertNotNull(library.docs().firstOrNull { it.path == path }, "没有 $path").id
        suspend fun sync() = library.refresh(place)
    }

    private suspend fun kit(files: Map<String, String> = emptyMap(), manner: FakeDAV.Manner = FakeDAV.Manner(), pace: Pace = Pace()): Kit {
        val home = scratch()
        val server = FakeDAV(manner)
        val secrets = Secrets()
        for ((path, text) in files) server.put(text, path)
        val library = library(home.root, secrets = secrets, transport = server, pace = pace)
        val place = library.addRemote("家里", origin, "密码").id
        library.refresh(place)
        return Kit(home, server, secrets, library, place)
    }

    private val eight = (0..7).associate { "$it.md" to "第 $it 篇" }

    @Test
    fun 连上取下来改了传回去() = test {
        val kit = kit(mapOf("日记/一.md" to "春茶"))
        val id = kit.id("日记/一.md")
        val opened = kit.library.open(id)
        assertEquals("春茶", opened.text)
        kit.library.save(id, "春茶一两", opened.version)
        kit.library.create(kit.place, "日记", "二", "黄酒")
        kit.library.attach(byteArrayOf(1, 2), "图.png", "日记/附件", kit.place)
        kit.sync()
        assertEquals(mapOf("日记/一.md" to "春茶一两", "日记/二.md" to "黄酒", "日记/附件/图.png" to "\u0001\u0002"), kit.server.all)
        assertEquals(emptyList(), kit.server.leftovers)
        val status = kit.library.status(kit.place)
        assertTrue(status.trouble == null && status.lastSynced != null && !status.isSyncing)
    }

    @Test
    fun 对面改了开着的那篇会知道() = test {
        val kit = kit(mapOf("一.md" to "春茶\n"))
        val id = kit.id("一.md")
        val old = kit.library.open(id)
        val told = async(start = CoroutineStart.UNDISPATCHED) { kit.library.events.first { it == LibraryEvent.Incoming(id) } }
        kit.server.put("春茶\n黄酒\n", "一.md")
        kit.sync()
        told.await()
        assertEquals("春茶\n黄酒\n", assertIs<SaveResult.ChangedOnDisk>(kit.library.save(id, "春茶\n绿茶\n", old.version)).text)
        assertEquals(1, kit.library.search("黄酒").size)
        // 被换下来的那一份在历史里。
        assertEquals(listOf("春茶\n"), kit.library.history(id).map { it.text })
    }

    @Test
    fun 应用里删的改名的不用再问() = test {
        val kit = kit(eight)
        for (at in 0..5) kit.library.trash(kit.id("$at.md"))
        kit.library.move(kit.id("6.md"), "新的/六.md")
        kit.sync()
        assertEquals(emptyList(), kit.library.status(kit.place).held)
        assertEquals(mapOf("新的/六.md" to "第 6 篇", "7.md" to "第 7 篇"), kit.server.all)
    }

    @Test
    fun 对面少了一大批先问人() = test {
        for (reallyGone in listOf(true, false)) {
            val kit = kit(eight)
            for (at in 0..5) kit.server.delete("$at.md")
            kit.sync()
            assertEquals(6, kit.library.status(kit.place).held.size)
            assertEquals(8, kit.library.docs().size)
            kit.library.answerHeld(kit.place, reallyGone)
            assertEquals(emptyList(), kit.library.status(kit.place).held)
            assertEquals(if (reallyGone) 2 else 8, kit.library.docs().size)
            assertEquals(if (reallyGone) 2 else 8, kit.server.all.size)
            assertEquals(if (reallyGone) 6 else 0, kit.library.trashed(kit.place).size)
        }
    }

    @Test
    fun 登录失效说得清楚也不动文件() = test {
        val kit = kit(mapOf("一.md" to "春茶"))
        kit.server.password = "换了"
        assertEquals(Trouble.Code.BadCredentials, throws<Trouble> { kit.sync() }.code)
        assertEquals("账号或密码不对", kit.library.status(kit.place).trouble)
        assertEquals(1, kit.library.docs().size)
        kit.server.password = "密码"
        kit.sync()
        assertNull(kit.library.status(kit.place).trouble)
    }

    @Test
    fun 连不上的不加进来() = test {
        val secrets = Secrets()
        val library = library(scratch().root, secrets = secrets, transport = FakeDAV())
        assertEquals("账号或密码不对", throws<Trouble> { library.addRemote("家里", origin, "错的") }.message)
        assertTrue(library.places().isEmpty() && secrets.all.isEmpty())
        library.addRemote("家里", origin, "密码")
        assertEquals(Trouble.Code.Exists, throws<Trouble> { library.addRemote("又一个", origin, "密码") }.code)
        for (address in listOf("", "nas", "ftp://nas.example/", "http://", "https://小陈:密码@nas.example/dav/笔记")) {
            throws<Trouble> { library.addRemote("写错了", Place.Origin.WebDAV(address, "小陈"), "密码") }
        }
        assertEquals(1, library.places().size)
    }

    @Test
    fun 密码只在密码库里() = test {
        val (home, server, secrets) = Triple(scratch(), FakeDAV(), Secrets())
        server.password = "qiaokeli2026"
        val library = library(home.root, secrets = secrets, transport = server)
        val place = library.addRemote("家里", origin, "qiaokeli2026")
        library.create(place.id, "", "一", "春茶")
        library.refresh(place.id)
        server.password = "换了"
        assertFalse("qiaokeli" in throws<Trouble> { library.refresh(place.id) }.stackTraceToString())
        assertTrue("qiaokeli2026" in secrets.all.values)
        val files = home.root.walk().filter { it.isFile }.toList()
        assertTrue(files.size > 5)
        for (file in files) assertFalse("qiaokeli" in String(file.readBytes(), Charsets.ISO_8859_1), file.path)
        library.remove(place.id)
        assertTrue(secrets.all.isEmpty())
    }

    @Test
    fun 断开再连上没传出去的字还在() = test {
        val kit = kit(mapOf("一.md" to "春茶"))
        val id = kit.id("一.md")
        kit.library.save(id, "春茶一两", kit.library.open(id).version)
        kit.library.remove(kit.place)
        assertEquals(mapOf("一.md" to "春茶"), kit.server.all)
        kit.library.refresh(kit.library.addRemote("家里", origin, "密码").id)
        assertEquals(mapOf("一.md" to "春茶一两"), kit.server.all)
        assertEquals(id, kit.id("一.md"))
    }

    @Test
    fun 只看不改的只取不传() = test {
        val kit = kit(mapOf("一.md" to "春茶"))
        val id = kit.id("一.md")
        assertTrue(kit.library.isWritable(id))
        kit.library.setReadOnly(kit.place, true)
        assertFalse(kit.library.isWritable(id))
        kit.server.forgetRequests()
        kit.server.put("秋茶", "一.md")
        kit.sync()
        assertEquals("秋茶", kit.library.open(kit.id("一.md")).text)
        assertTrue(kit.server.requests.all { it.method in setOf("GET", "PROPFIND", "HEAD") })
        kit.library.setReadOnly(kit.place, false)
        assertTrue(kit.library.isWritable(id))
        kit.library.addOwn("随手记")
        kit.library.remove(kit.place)
        assertFalse(kit.library.isWritable(id), "断开了的也写不了")
    }

    @Test
    fun 重开以后记得上次什么时候同步的() = test {
        val kit = kit(mapOf("一.md" to "春茶"))
        val last = assertNotNull(kit.library.status(kit.place).lastSynced)
        kit.library.close()
        val again = library(kit.home.root, secrets = kit.secrets, transport = kit.server)
        // 打开时没有网，也说得出上次。
        kit.server.fail { Fault.Lost }
        throws<Trouble> { again.refresh(kit.place) }
        assertEquals(last.epochSecond, again.status(kit.place).lastSynced?.epochSecond)
        kit.server.fail(null)
        kit.server.put("黄酒", "二.md")
        again.refresh(kit.place)
        assertEquals(2, again.docs().size)
    }

    @Test
    fun 开着的时候写完自己会传() = test {
        val kit = kit(pace = Pace(look = 100, sync = 200, settle = 20))
        kit.library.start()
        kit.library.create(kit.place, "", "一", "春茶")
        until { kit.server.all["一.md"] == "春茶" }
        kit.server.put("黄酒", "二.md")
        until { kit.library.docs().size == 2 }
        kit.library.stop()
    }

    @Test
    fun 挡不住同时写的服务器写完会自己回头看() = test {
        val kit = kit(manner = FakeDAV.careless, pace = Pace(look = 3_600_000, sync = 3_600_000, settle = 20, recheck = 200))
        // 停了再开也一样。
        for (name in listOf("一", "二")) {
            kit.library.start()
            kit.library.create(kit.place, "", name, name)
            until { kit.server.all["$name.md"] == name }
            // 正好被没看见的人盖掉了，谁也没再动过。
            kit.server.put("别人的$name", "$name.md")
            until { "\n" in kit.server.all["$name.md"].orEmpty() }
            assertEquals(setOf("别人的$name", name), kit.server.all.getValue("$name.md").split('\n').filter { it.isNotEmpty() }.toSet())
            kit.library.stop()
        }
    }

    @Test
    fun 正传着的时候接着写不会把它叫停() = test {
        val kit = kit(pace = Pace(look = 3_600_000, sync = 3_600_000, settle = 10))
        kit.library.start()
        val id = kit.library.create(kit.place, "", "一", "0").id
        for (at in 1..60) {
            kit.library.save(id, "$at", kit.library.open(id).version)
            delay(7)
        }
        until { kit.server.all["一.md"] == "60" }
        assertEquals(1, kit.library.docs().size)
        assertNull(kit.library.status(kit.place).trouble)
    }
}
