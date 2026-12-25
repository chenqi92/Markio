package com.welape.markio.library

import com.welape.markio.library.git.GitEntry
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 挪地方、抄一份：挪到仓库不收的地方不是删除，对面已经有的内容不用再传。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal open class GitMoveTest : GitBench() {
    /** 草稿不要、大图要放进大文件、有一处是别的仓库。两台都有。 */
    private suspend fun picky(): Triple<FakeGit, Rig, Rig> {
        val server = git()
        server.commit(
            listOf(
                FakeGit.Item(".gitignore", "草稿/\n"), FakeGit.Item(".gitattributes", "大/*.psd filter=lfs\n"), FakeGit.Item("子仓库", spare, GitEntry.MODULE), FakeGit.Item("日记.md", lines(1, 9)),
                FakeGit.Item("画.psd", "原图"), FakeGit.Item("别的.md", "别的"), FakeGit.Item("三.md", "三"),
            ),
        )
        val (one, two) = rig(server) to rig(server, "手机")
        fine(one)
        fine(two)
        return Triple(server, one, two)
    }

    /** 挪走又接着写，新的还在等停笔：旧的也先留着，两样一起过去，别处不会看见它没了一阵子。 */
    @Test
    fun 挪走还在写的旧的也先不删() = test {
        for (now in listOf("读书/日记.md", "读书/换了名字.md")) {
            val (server, one, _) = picky()
            one.disk.move("日记.md", now)
            one.put(now to "写在前面\n\n" + lines(1, 9))
            // 磁盘上刚写的，和钟对上才算“刚写过”。
            one.clock.now = java.time.Instant.now().plusSeconds(1)
            server.forgetRequests()
            assertTrue(one.sync(pause = 600_000).isWaiting)
            assertEquals(0 to lines(1, 9), server.pushes to server.all["日记.md"])
            fine(one)
            assertEquals(1 to false, server.pushes to ("日记.md" in server.all))
            same(server, one)
        }
    }

    /** 早就在仓库里的，挪到了写明不要的文件夹里：还是那一篇，跟着改名，以后照常同步。 */
    @Test
    fun 挪进不要的文件夹不能从仓库里删掉() = test {
        for (isHeldFirst in listOf(true, false)) {
            val (server, one, two) = picky()
            one.put("草稿/一直在的.md" to "从来不推")
            fine(one)
            one.disk.move("日记.md", "草稿/日记.md")
            // 正写着别的，先只收一趟，也不能把它忘了。
            if (isHeldFirst) assertTrue(one.sync(isHolding = true).isWaiting)
            fine(one)
            fine(two)
            assertEquals(null to lines(1, 9), server.all["日记.md"] to server.all["草稿/日记.md"])
            assertEquals(server.all, two.disk.all())
            assertEquals(emptyList(), two.folder.trashed())
            two.put("草稿/日记.md" to "手机改的\n\n" + lines(1, 9))
            fine(two)
            fine(one)
            assertEquals("手机改的\n\n" + lines(1, 9), one.disk.text("草稿/日记.md"))
            assertFalse("草稿/一直在的.md" in server.tree())
            server.check()
        }
    }

    /** 挪过去又改过：说不准是不是要推，新的不推，对面原来的也不删，说出来。人把它删了，才是真的删。 */
    @Test
    fun 挪进去又改过的先不删对面的() = test {
        val (server, one, two) = picky()
        one.disk.move("日记.md", "草稿/日记.md")
        one.put("草稿/日记.md" to lines(1, 9) + "又写了一句\n")
        repeat(2) {
            assertContains(one.sync().troubles.getValue("日记.md"), "草稿/日记.md")
            assertEquals(lines(1, 9) to null, server.all["日记.md"] to server.all["草稿/日记.md"])
        }
        fine(two)
        assertEquals(lines(1, 9), two.disk.text("日记.md"))
        one.disk.file("草稿/日记.md").delete()
        fine(one)
        fine(two)
        assertFalse("日记.md" in server.all)
        same(server, one, two)
    }

    /** 不要的文件夹里一直有一份一样的，那不是挪过去的：删就是删，不要的也不能因此推上去。 */
    @Test
    fun 早就在那里的不算挪过去的() = test {
        val (server, one, two) = picky()
        one.put("草稿/日记.md" to lines(1, 9))
        fine(one)
        one.disk.file("日记.md").delete()
        fine(one)
        fine(two)
        assertTrue(server.tree().keys.none { it.endsWith("日记.md") })
        assertEquals(listOf("日记.md"), two.folder.trashed().map { it.path })
        assertEquals(lines(1, 9), one.disk.text("草稿/日记.md"))
    }

    /** 新的地方根本推不上去（别的仓库里、要放进大文件的）：对面原来那份留着，说出来。 */
    @Test
    fun 挪到推不上去的地方对面原来的留着() = test {
        for ((old, now, isEdited) in listOf(Triple("日记.md", "子仓库/日记.md", false), Triple("日记.md", "子仓库/换了名字.md", false), Triple("画.psd", "大/画.psd", true))) {
            val (server, one, two) = picky()
            val text = server.all.getValue(old)
            one.disk.move(old, now)
            if (isEdited) one.put(now to "改过的图")
            repeat(2) {
                val report = one.sync()
                assertTrue(now in report.troubles, "${report.troubles}")
                assertContains(report.troubles[old].orEmpty(), now)
                assertEquals(text, server.all[old])
            }
            fine(two)
            assertEquals(text, two.disk.text(old))
            // 挪回来就没事了。
            one.disk.move(now, old)
            fine(one)
            fine(two)
            same(server, one, two)
        }
    }

    /** 留着的那份，不能因为别处新写了一篇同名的就删了：光名字一样，不等于挪到了那里。 */
    @Test
    fun 别处新写一篇同名的留着的还留着() = test {
        val (server, one, two) = picky()
        one.disk.move("日记.md", "草稿/日记.md")
        one.put("草稿/日记.md" to "写在前面\n\n" + lines(1, 9))
        assertTrue("日记.md" in one.sync().troubles)
        one.put("读书/日记.md" to "完全是另一篇")
        one.sync()
        assertEquals(lines(1, 9) to "完全是另一篇", server.all["日记.md"] to server.all["读书/日记.md"])
        fine(two)
        assertEquals(lines(1, 9), two.disk.text("日记.md"))
    }

    /** 不要的文件夹里原来就有一篇草稿，挪过去把它盖掉了：位置不新，内容是新的，也认得出。 */
    @Test
    fun 挪过去盖掉原来的草稿也认得出() = test {
        val (server, one, two) = picky()
        one.put("草稿/旧的.md" to "从来没有推过")
        fine(one)
        one.disk.file("草稿/旧的.md").delete()
        one.disk.move("日记.md", "草稿/旧的.md")
        fine(one)
        assertEquals(null to lines(1, 9), server.all["日记.md"] to server.all["草稿/旧的.md"])
        fine(two)
        same(server, one, two)
    }

    /** 对面已经有一样的，抄多少份都不用再传；这台上有一样的，也不用再取。 */
    @Test
    fun 抄一份挪一夹都不再传一遍内容() = test {
        val server = git()
        val (one, two) = rig(server) to rig(server, "手机")
        // 两个一模一样的，挪的时候认不出谁是谁。
        for (name in listOf("图/a.png", "图/b.png")) one.disk.put(noise(1 shl 20), name)
        one.put("一.md" to "![](图/a.png)")
        fine(one)
        fine(two)
        suspend fun turn(what: String) {
            server.forgetRequests()
            fine(one)
            val sent = server.requests.filter { it.isPush }.sumOf { it.size }
            assertTrue(sent < 100_000, "$what：发了 $sent 个字节")
            server.forgetRequests()
            fine(two)
            assertEquals(0, server.blobs, "$what：又取了")
            for (device in listOf(one, two)) for (path in server.tree().keys) assertTrue(device.disk.file(path).exists(), path)
            assertContentEquals(one.disk.file("归档/a.png").readBytes(), two.disk.file("归档/a.png").readBytes())
            server.check()
        }
        one.disk.put(noise(1 shl 20), "归档/a.png")
        turn("抄一份")
        Files.move(one.disk.file("图").toPath(), one.disk.file("挪过的图").toPath())
        turn("挪一夹")
        assertEquals(setOf("一.md", "归档/a.png", "挪过的图/a.png", "挪过的图/b.png"), server.tree().keys)
    }
}

/** 编号是 SHA-256 的仓库，挪地方的那几种再来一遍。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitMoveSha256Test : GitMoveTest() {
    override val format = "sha256"
}
