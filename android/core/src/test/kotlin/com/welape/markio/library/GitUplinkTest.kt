package com.welape.markio.library

import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 慢的、老是断的上行：字先到，大的分小了慢慢来，传不过去的不一遍一遍地重传，也不在后台一直敲门。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitUplinkTest : GitPlaceBench() {
    private fun pace(sync: Long = EVER, pause: Long = EVER, recheck: Long = EVER) = Pace(look = EVER, sync = sync, settle = 0, pause = pause, gap = 0, recheck = recheck)

    /** 不管成不成。 */
    private suspend fun Kit.quietly() = try {
        refresh()
    } catch (_: Trouble) {
    }

    private suspend fun Kit.start() {
        library.start()
        until { status().let { it.lastSynced != null && !it.isSyncing } }
    }

    private fun Kit.put(path: String, data: ByteArray) = file(path).also { it.parentFile.mkdirs() }.writeBytes(data)

    /** 传出去多少、几次，照 `fault` 出岔子。 */
    private class Meter(server: FakeGit, fault: (HttpRequest) -> Fault?) {
        val sent = AtomicLong()
        val pushes = AtomicInteger()

        init {
            server.fail { ask -> if (!ask.isPush) null else fault(ask)?.also { sent.addAndGet(ask.size); pushes.incrementAndGet() } }
        }
    }

    // 传一半就断

    /** 十张照片加一句话，超过 10 MB 就断的网：字头一趟就到，照片分小了一趟一趟都到，白传的有限。应用每次都被收走的也一样。 */
    @Test
    fun 传到一半就断的分小了慢慢到() = test {
        for (isRestarting in listOf(false, true)) {
            val server = git()
            server.commit("一.md" to "春茶")
            var kit = connect(server, pace = pace())
            for (at in 0 until 10) kit.put("图/$at.png", noise(3 shl 20, at))
            kit.edit("一.md", "春茶，手机上写的")
            val meter = Meter(server) { if (it.size > (10 shl 20)) Fault.Lost else null }
            var turns = 0
            while (turns < 8 && server.tree().size < 11) {
                turns += 1
                kit.quietly()
                if (turns == 1) assertEquals("春茶，手机上写的", server.all["一.md"])
                if (isRestarting) kit = reopen(kit, pace = pace())
            }
            assertEquals(11, server.tree().size, "$turns 趟")
            assertTrue(meter.sent.get() < 70L shl 20, "白传了 ${meter.sent.get() shr 20} MB")
            assertNull(kit.also { it.refresh() }.status().trouble)
        }
    }

    /** 有一个怎么也传不完的大文件：字、别的小图都不等它。它自己传不过去要说出来。 */
    @Test
    fun 一个传不完的大文件不挡着别的() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val kit = connect(server, pace = pace())
        for (at in 0 until 3) kit.put("小 $at.png", noise(100_000, at))
        delay(20)
        kit.put("大.png", noise(20 shl 20))
        kit.edit("一.md", "手机上写的")
        Meter(server) { if (it.size > (10 shl 20)) Fault.Lost else null }
        repeat(3) { kit.quietly() }
        assertEquals("手机上写的", server.all["一.md"])
        assertEquals(setOf("一.md", "小 0.png", "小 1.png", "小 2.png"), server.tree().keys)
        assertNotNull(kit.status().trouble)
        // 网好了，点一下就都到。
        server.fail(null)
        kit.refresh()
        assertEquals(5, server.tree().size)
        assertNull(kit.status().trouble)
    }

    /** 断过一次就一直一点一点地传也不行：传得过去了，慢慢再多起来。 */
    @Test
    fun 网好了以后慢慢又多起来() = test {
        val server = git()
        val device = rig(server)
        device.put("一.md" to "一")
        fine(device)
        for (at in 0 until 8) device.disk.put(noise(1 shl 20, at), "图/$at.png")
        val first = once()
        server.fail { if (it.isPush && first()) Fault.Lost else null }
        repeat(3) { device.sync() }
        assertEquals(9, server.tree().size)
        for (at in 8 until 60) device.disk.put(noise(1 shl 20, at), "图/$at.png")
        fine(device)
        val before = server.count()
        for (at in 60 until 84) device.disk.put(noise(1 shl 20, at), "图/$at.png")
        fine(device)
        // 还是断过以后那么一点一点的话，要六次。
        assertTrue(server.count() - before <= 4, "又推了 ${server.count() - before} 次")
    }

    // 传不过去的隔久一点

    /** 一张传不过去的图：停笔六次、切走六次，不能每次都把它重传两遍。字照样每次都试。 */
    @Test
    fun 传不过去的图不是每次停笔都重传() = test {
        for (size in listOf(300 shl 10, 1 shl 20, 2 shl 20)) for (how in listOf("断了", "服务器出错", "不收")) {
            val server = git()
            server.commit("一.md" to "春茶")
            val kit = connect(server, pace = pace(pause = 100))
            kit.start()
            kit.put("图.png", noise(size))
            val hook = if (how == "不收") server.forbid("internal server error", "pre-receive") else null
            val meter = Meter(server) { if (how == "断了") Fault.Lost else if (how == "服务器出错") Fault.Status(502) else null }
            val all = AtomicLong()
            if (hook != null) server.fail { if (it.isPush) all.addAndGet(it.size); null }
            for (turn in 0 until 6) {
                kit.edit("一.md", "第 $turn 句")
                delay(350)
                kit.library.flush()
            }
            val sent = maxOf(meter.sent.get(), all.get())
            assertTrue(sent > size, "$how：没试过")
            assertTrue(sent < size * 2.5, "$how：${size shr 10} KB 的图，一共发了 ${sent shr 10} KB")
            hook?.delete()
            server.fail(null)
            kit.refresh()
            assertEquals(setOf("一.md", "图.png") to "第 5 句", server.tree().keys to server.all["一.md"])
            assertNull(kit.status().trouble)
        }
    }

    /** 歇着的时候别的照常：字照推，别处的照收，还没到的那张说得出来。 */
    @Test
    fun 歇着的时候字照样来回() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val kit = connect(server, pace = pace(pause = 100))
        kit.start()
        kit.put("图.png", noise(2 shl 20))
        Meter(server) { if (it.size > (1 shl 20)) Fault.Lost else null }
        kit.quietly()
        server.commit("二.md" to "别处写的")
        kit.edit("一.md", "接着写")
        until { server.all["一.md"] == "接着写" }
        until { kit.library.docs().size == 2 }
        until { !kit.status().isSyncing }
        assertContains(kit.status().trouble.orEmpty(), "图.png")
        assertEquals(setOf("一.md", "二.md"), server.tree().keys)
    }

    /** 就一张图写不进这台设备（盘满了）：不能一分钟把它取一遍。字照样来，腾出地方点一下就到。 */
    @Test
    fun 写不进来的图不一遍一遍地取() = test {
        val server = git()
        server.commit("一.md" to "春茶", "图/底.md" to "底")
        val kit = connect(server, pace = pace())
        val folder = kit.file("图").toPath()
        val mode = Files.getPosixFilePermissions(folder)
        Files.setPosixFilePermissions(folder, PosixFilePermissions.fromString("r-x------"))
        try {
            server.commit("图/图.png" to "一张图\u0000")
            server.forgetRequests()
            for (turn in 0 until 5) {
                server.commit("一.md" to "第 $turn 句")
                withContext(kit.library.sites.lane) { kit.library.sites.keeper.sync(kit.place) }
                assertContains(kit.status().trouble.orEmpty(), "图.png")
                assertEquals("第 $turn 句", kit.library.open(kit.card("一.md").id).text)
            }
            // 五句话各取一次，图只取过一次。
            assertEquals(6, server.requests.count { it.isFetch && !it.isTrees }, "${server.requests.count { it.isFetch && !it.isTrees }}")
        } finally {
            Files.setPosixFilePermissions(folder, mode)
        }
        kit.refresh()
        assertEquals("一张图\u0000", kit.file("图/图.png").readText())
        assertNull(kit.status().trouble)
    }

    /** 没有回音、后来又说不收的：对面收没收一问就知道，不用隔一会儿就回头看，切到后台了更不用。 */
    @Test
    fun 没有回音又不收的不一直回头看() = test {
        for (how in listOf("太大", "不让写")) {
            val server = git()
            server.commit("一.md" to "春茶")
            val kit = connect(server, pace = pace(recheck = 100))
            kit.start()
            if (how == "不让写") server.forbid("GH006: Protected branch update failed.")
            val first = once()
            server.fail { if (!it.isPush) null else if (first()) Fault.Lost else if (how == "太大") Fault.Status(413) else null }
            kit.put("图.png", noise(20_000))
            repeat(2) { kit.quietly() }
            kit.library.pause()
            kit.library.flush()
            delay(300)
            server.forgetRequests()
            delay(1_000)
            assertEquals(0, server.requests.size, how)
        }
    }

    // 再来几趟也一样的

    /** 有一个推不上去的（要放进大文件的），说过了；只看不写，离开、切走都不为它再跑一趟。 */
    @Test
    fun 有一个推不上去的看一眼不用问() = test {
        val server = git()
        server.commit("一.md" to "春茶", "二.md" to "黄酒", ".gitattributes" to "*.psd filter=lfs\n")
        val kit = connect(server, pace = pace())
        kit.start()
        kit.put("图.psd", noise(1_000))
        kit.edit("一.md", "改过了")
        kit.refresh()
        assertContains(kit.status().trouble.orEmpty(), "LFS")
        server.forgetRequests()
        val id = kit.card("二.md").id
        repeat(5) {
            kit.library.depart(id)
            delay(50)
            kit.library.flush()
        }
        assertEquals(0, server.requests.size)
        // 真写了的照推。
        kit.edit("一.md", "又改了")
        kit.library.flush()
        assertEquals("又改了", server.all["一.md"])
    }

    /** 放不下的仓库，应用重开过也记得：不是每打开一次就再拉一遍。点了才再试。 */
    @Test
    fun 放不下的重开过也不再拉() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val fetched = AtomicInteger()
        var isHuge = false
        val over = Meddler(server, {
            if (isHuge && it.isTrees) {
                fetched.incrementAndGet()
                throw Trouble(Trouble.Code.TooLarge, "对面的内容太大，这台设备放不下")
            }
        })
        var kit = connect(server, over, pace(sync = 50))
        isHuge = true
        server.commit("二.md" to "黄酒")
        for (turn in 0 until 3) {
            kit.library.start()
            until { kit.status().let { it.kind == Trouble.Code.TooLarge && !it.isSyncing } }
            assertContains(kit.status().trouble.orEmpty(), "太大")
            delay(200)
            kit = reopen(kit, over, pace(sync = 50))
        }
        assertEquals(1, fetched.get())
        isHuge = false
        kit.refresh()
        assertEquals(2, kit.library.docs().size)
        // 换了地方重新连，也从头试。
        kit.library.start()
        until { kit.status().let { it.trouble == null && !it.isSyncing } }
    }
}
