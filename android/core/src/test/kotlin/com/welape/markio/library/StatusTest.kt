package com.welape.markio.library

import java.time.Duration
import java.time.Instant
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.launch

/** 来源这会儿怎么样：做到哪里、为什么没成、要不要人来管。 */
class StatusTest : Bench() {
    private val origin = Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈")

    /** 走到第几个文件就停一停，等人放行。 */
    private class Gate(private val server: FakeServer, private val at: Int) : Transport {
        val reached = CompletableDeferred<Unit>()
        val open = CompletableDeferred<Unit>()
        private var count = 0

        override suspend fun send(request: HttpRequest): HttpReply {
            if (request.method == "GET" && request.place.endsWith(".md") && synchronized(this) { ++count } == at) {
                reached.complete(Unit)
                open.await()
            }
            return server.send(request)
        }
    }

    @Test
    fun 要做的多就说做到第几件() = test {
        for ((count, isTold) in listOf(30 to true, 9 to false)) {
            val server = FakeDAV()
            for (at in 1..count) server.put("第 $at 篇", "$at.md")
            // 四个一起取，停住第一个时后面几个还在走。
            val gate = Gate(server, 1)
            val library = library(scratch().root, transport = gate)
            val place = library.addRemote("家里", origin, "密码").id
            val syncing = launch { library.refresh(place) }
            gate.reached.await()
            if (isTold) until { library.status(place).progress == Progress(count - 1, count) }
            else until { server.requests.count { it.method == "GET" && it.place.endsWith(".md") } == count - 1 }
            if (!isTold) assertNull(library.status(place).progress)
            gate.open.complete(Unit)
            syncing.join()
            assertNull(library.status(place).progress, "做完了就不说了")
            assertEquals(count, library.docs().size)
        }
    }

    @Test
    fun 说得出是哪一种没成() = test {
        val server = FakeDAV()
        val library = library(scratch().root, transport = server)
        server.put("春茶", "茶.md")
        val place = library.addRemote("家里", origin, "密码").id
        library.refresh(place)
        assertNull(library.status(place).kind)
        for ((fault, kind) in listOf(
            Fault.Lost to Trouble.Code.Offline, Fault.Silent to Trouble.Code.Slow, Fault.Status(503) to Trouble.Code.BadServer,
            Fault.Status(403) to Trouble.Code.NoPermission, Fault.Status(404) to Trouble.Code.NotFound, Fault.Status(401) to Trouble.Code.BadCredentials,
        )) {
            server.fail { fault }
            assertEquals(kind, throws<Trouble> { library.refresh(place) }.code)
            assertEquals(kind, library.status(place).kind)
        }
        // 只是一个文件不行，说得出原因，但不是来源的事。
        server.put("黄酒", "酒.md")
        server.fail { if (it.method == "GET") Fault.Status(403) else null }
        library.refresh(place)
        val status = library.status(place)
        assertTrue("酒.md" in assertNotNull(status.trouble))
        assertNull(status.kind)
        assertFalse(status.needsYou())
        server.fail(null)
        library.refresh(place)
        assertNull(library.status(place).trouble)
    }

    @Test
    fun 什么时候才要人来管() {
        val now = Instant.parse("2026-12-23T08:00:00Z")
        fun needs(kind: Trouble.Code?, last: Instant? = now.minusSeconds(60)) = PlaceStatus(lastSynced = last, trouble = "没成", kind = kind).needsYou(now)
        for (kind in listOf(Trouble.Code.BadCredentials, Trouble.Code.NotFound, Trouble.Code.NoPermission)) assertTrue(needs(kind), "$kind")
        for (kind in listOf(Trouble.Code.Offline, Trouble.Code.Slow, Trouble.Code.BadServer)) {
            assertFalse(needs(kind), "$kind 刚刚还好好的")
            assertFalse(needs(kind, now - Duration.ofHours(24)))
            assertTrue(needs(kind, now - Duration.ofHours(24) - Duration.ofMillis(1)))
            assertTrue(needs(kind, null), "$kind 从来没成过")
        }
        for (kind in listOf(null, Trouble.Code.Other, Trouble.Code.TooLarge, Trouble.Code.Unreadable)) assertFalse(needs(kind, null), "$kind")
    }

    @Test
    fun 选的文件夹不见了要人来管() = test {
        val desk = desk("茶.md" to "春茶")
        desk.folder.root.deleteRecursively()
        throws<Trouble> { desk.library.refresh(desk.place) }
        assertTrue(desk.library.status(desk.place).needsYou())
        assertEquals(listOf("茶.md"), desk.paths(), "书架上先留着")
        desk.folder.put("春茶", "茶.md")
        desk.library.refresh(desk.place)
        assertEquals(PlaceStatus(), desk.library.status(desk.place))
    }

    @Test
    fun 网盘的文件夹一时没取完不用人管() = test {
        var isBusy = false
        val trees = Trees { root -> object : Tree by disks.open(root) {
            override fun list(folder: String) = if (isBusy) throw Trouble(Trouble.Code.Offline, "还没取完") else disks.open(root).list(folder)
        } }
        val desk = desk("茶.md" to "春茶", trees = trees)
        isBusy = true
        throws<Trouble> { desk.library.refresh(desk.place) }
        val status = desk.library.status(desk.place)
        assertEquals("还没取完", status.trouble)
        assertFalse(status.needsYou(), "它不同步，说不上多久没同步")
    }

    @Test
    fun 还有几个没传() = test {
        val server = FakeDAV()
        for (at in 1..3) server.put("第 $at 篇", "$at.md")
        val library = library(scratch().root, transport = server)
        val place = library.addRemote("家里", origin, "密码").id
        library.refresh(place)
        assertEquals(0, library.unsent(place))
        server.fail { Fault.Lost }
        val card = library.docs().first { it.path == "1.md" }
        library.save(card.id, "改过", library.open(card.id).version)
        library.create(place, "", "新的", "刚写的")
        library.attach(byteArrayOf(1), "图.png", "附件", place)
        // 删掉的、别处删的，都不算没传的字。
        library.trash(library.docs().first { it.path == "2.md" }.id)
        throws<Trouble> { library.refresh(place) }
        assertEquals(3, library.unsent(place))
        library.setReadOnly(place, true)
        assertEquals(0, library.unsent(place), "只看不改的本来就不传")
        library.setReadOnly(place, false)
        server.fail(null)
        library.refresh(place)
        assertEquals(0, library.unsent(place))
        assertEquals(0, library.unsent(library.addOwn("随手记").id), "不同步的没有这回事")
    }
}
