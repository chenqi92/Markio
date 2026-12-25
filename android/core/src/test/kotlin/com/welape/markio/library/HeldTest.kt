package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlinx.coroutines.delay
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 一大批不见了，先问人。问着的时候那几篇一直不动，直到答了；中间谁改过一篇、补回一篇，都不算答过。哪种来源都一样。 */
internal class HeldTest : GitBench() {
    private val six = (0..5).associate { "$it.md" to "第 $it 篇\n" }

    private suspend fun ask(server: FakeServer) {
        val rig = rig(server)
        rig.put(six)
        rig.sync()
        // 挡不住同时写的服务器，过一会儿核实过了才算写好。
        rig.clock.skip(31)
        rig.sync()
        for (path in six.keys) server.delete(path)
        // 对面全没了，这时候本地正好改过一篇。
        rig.put("0.md" to "第 0 篇\n改过了\n")
        val here = rig.disk.all()
        assertEquals(six.keys.toList(), rig.sync().held)
        assertEquals(emptyMap(), server.all, "没答之前，改过的也不往空的地方传")
        // 别人补回来两篇，剩下的不到五篇了，也还是没答过。应用重开过（每一趟都是新的引擎）也记得。
        server.put(six.getValue("1.md"), "1.md")
        server.put(six.getValue("2.md"), "2.md")
        repeat(3) { assertEquals(listOf("0.md", "3.md", "4.md", "5.md"), rig.sync().held) }
        assertEquals(here, rig.disk.all())
        assertEquals(emptyList(), rig.folder.trashed())
        // 答了是真删的：没改过的进回收站，改过的留下来传上去。
        rig.sync(isApproving = true)
        repeat(2) { rig.sync() }
        assertEquals(mapOf("0.md" to "第 0 篇\n改过了\n", "1.md" to six["1.md"], "2.md" to six["2.md"]), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
        assertEquals(listOf("3.md", "4.md", "5.md"), rig.folder.trashed().map { it.path }.sorted())
        assertEquals(emptyList(), rig.sync().held)
    }

    /** 反过来，这边的文件夹被清空了：对面的也一直留着，直到答了。 */
    private suspend fun askBack(server: FakeServer) {
        val rig = rig(server)
        rig.put(six)
        rig.sync()
        // 挡不住同时写的服务器，过一会儿核实过了才算写好。
        rig.clock.skip(31)
        rig.sync()
        for (path in six.keys) rig.disk.file(path).delete()
        assertEquals(6, rig.sync().held.size)
        // 又写了一篇、对面有人改了一篇，都不算答过。
        rig.put("新的.md" to "新写的")
        server.put("第 5 篇\n别人改过\n", "5.md")
        repeat(3) { rig.sync() }
        assertEquals(six + mapOf("5.md" to "第 5 篇\n别人改过\n", "新的.md" to "新写的"), server.all)
        // 说不是删的：从对面补回来。
        rig.books { ledger -> Engine(rig.folder, server.remote(), ledger, "书房").putBack(six.keys.toList()) }
        repeat(2) { rig.sync() }
        assertEquals(server.all, rig.disk.all())
        assertEquals(7, rig.disk.all().size)
        assertEquals(emptyList(), rig.sync().held)
    }

    @Test
    fun 网盘和S3() = test {
        for (server in listOf(FakeDAV(), FakeDAV(FakeDAV.careless), FakeS3())) ask(server)
        for (server in listOf(FakeDAV(), FakeDAV(FakeDAV.careless), FakeS3())) askBack(server)
    }

    /** 刚写过去、还没核实就被清空了：答了是真删的，就照办，不能因为“刚写过”又全传回去。改过的那篇才留。 */
    @Test
    fun 刚写过去就清空了答了也照办() = test {
        for (server in listOf(FakeDAV(FakeDAV.careless), FakeS3(FakeS3.careless), FakeDAV())) {
            val rig = rig(server)
            rig.put(six)
            rig.sync()
            for (path in six.keys) server.delete(path)
            rig.put("0.md" to "第 0 篇\n改过了\n")
            assertEquals(6, rig.sync(isApproving = true).held.size)
            repeat(3) { rig.sync() }
            assertEquals(mapOf("0.md" to "第 0 篇\n改过了\n"), server.all)
            assertEquals(server.all, rig.disk.all())
        }
    }

    /** 问着人的那几篇，答了自然会再来一趟：不用一直回头去看，尤其是应用已经切到后台的时候。 */
    @Test
    fun 问着的时候不一直回头看() = test {
        val server = FakeDAV(FakeDAV.careless)
        val library = library(scratch().root, transport = server, pace = Pace(look = 3_600_000, sync = 3_600_000, settle = 3_600_000, recheck = 100))
        val place = library.addRemote("网盘", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        library.start()
        until { library.status(place).let { it.lastSynced != null && !it.isSyncing } }
        for (at in 0..5) library.create(place, "", "$at", "第 $at 篇")
        library.refresh(place)
        for (path in server.all.keys.toList()) server.delete(path)
        library.refresh(place)
        assertEquals(6, library.status(place).held.size)
        library.pause()
        delay(300)
        server.forgetRequests()
        delay(1_000)
        assertEquals(0, server.requests.size)
        // 答了就动。
        library.answerHeld(place, isGone = false)
        assertEquals(6, server.all.size)
    }

    @Test
    @EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
    fun Git() = test {
        for (format in formats) {
            ask(git(format))
            askBack(git(format))
        }
    }
}
