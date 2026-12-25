package com.welape.markio.library

import java.util.Collections
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 什么时候推、什么时候不推：停笔才推，离开就推，推不动的不一直敲门。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitTimingTest : GitPlaceBench() {
    private fun now() = System.nanoTime() / 1_000_000

    /** 打开着的，自己会看、会推。推的时刻都记下来。 */
    private suspend fun awake(pace: Pace, server: FakeGit = git()): Pair<Kit, MutableList<Long>> {
        server.commit("一.md" to "春茶", "二.md" to "黄酒")
        val kit = connect(server, pace = pace)
        val pushed = Collections.synchronizedList(ArrayList<Long>())
        server.fail {
            if (it.isPush) pushed += now()
            null
        }
        kit.library.start()
        until { kit.status().let { it.lastSynced != null && !it.isSyncing } }
        kit.refresh()
        server.forgetRequests()
        return kit to pushed
    }

    private fun pace(look: Long = EVER, sync: Long = EVER, pause: Long = EVER, gap: Long = 0) = Pace(look = look, sync = sync, settle = 0, pause = pause, gap = gap)

    @Test
    fun 停笔才推一直写就一直等一次推完() = test {
        val (kit, pushed) = awake(pace(pause = 1_500))
        val began = now()
        var last = 0L
        for (turn in 0 until 10) {
            kit.edit(if (turn % 2 == 0) "一.md" else "二.md", "写到第 $turn 遍")
            last = now()
            delay(200)
        }
        assertTrue(now() - began > 1_500)
        assertEquals(emptyList(), pushed.toList())
        until { kit.server.all["二.md"] == "写到第 9 遍" }
        assertEquals("写到第 8 遍", kit.server.all["一.md"])
        // 数到最后一笔之后才推，而且只推了一次。
        assertTrue(pushed.single() - last >= 1_470, "${pushed.single() - last}")
        until { !kit.status().isSyncing }
        assertEquals(2, kit.server.count())
    }

    /** 正写着的时候，别人的照样进来，自己的不出去。 */
    @Test
    fun 还没停笔的时候只收() = test {
        val (kit, pushed) = awake(pace(sync = 100))
        kit.edit("一.md", "春茶一两")
        kit.server.commit("二.md" to "黄酒二两")
        until { kit.library.open(kit.card("二.md").id).text == "黄酒二两" }
        kit.server.forgetRequests()
        until { kit.server.requests.size > 3 }
        assertEquals(emptyList(), pushed.toList())
        assertEquals(1, kit.library.unsent(kit.place))
        // 关掉再打开，没推的接着推，不用再写一笔。
        val again = reopen(kit, pace = pace(sync = 100, pause = 300))
        again.library.start()
        until { kit.server.all["一.md"] == "春茶一两" }
    }

    @Test
    fun 离开这一篇切到后台点了同步都马上推() = test {
        val (kit, pushed) = awake(pace())
        val id = kit.card("一.md").id
        // 没写过的，离开也不去敲门。
        kit.library.depart(id)
        kit.library.flush()
        assertEquals(0, kit.server.requests.size)

        kit.edit("一.md", "离开这一篇")
        kit.library.depart(id)
        until { kit.server.all["一.md"] == "离开这一篇" }
        until { !kit.status().isSyncing }
        kit.edit("一.md", "切到后台")
        kit.library.pause()
        kit.library.flush()
        assertEquals("切到后台", kit.server.all["一.md"])
        kit.edit("一.md", "点了同步")
        kit.refresh()
        assertEquals("点了同步", kit.server.all["一.md"])
        assertEquals(3, pushed.size)
    }

    /** 切到后台以后系统没给够时间：等不及的走开，什么都不丢，下次打开接着推。 */
    @Test
    fun 后台没推完的下次打开接着推() = test {
        val (kit, _) = awake(pace())
        kit.edit("一.md", "切到后台")
        kit.library.create(kit.place, "", "三", "新的")
        var isWritten = false
        // 推上去了，回音还没回来，网就断了。
        kit.server.fail {
            if (it.isPush) isWritten = true
            if (isWritten && !it.isPush) Fault.Lost else if (it.isPush) Fault.ReplyLost else null
        }
        kit.library.flush()
        assertEquals(Trouble.Code.Offline, kit.status().kind)
        kit.server.fail(null)
        val again = reopen(kit, pace = pace(sync = 100))
        again.library.start()
        until { again.status().let { it.lastSynced != null && it.trouble == null && !it.isSyncing } }
        assertEquals(mapOf("一.md" to "切到后台", "二.md" to "黄酒", "三.md" to "新的"), kit.server.all)
        assertEquals(2, kit.server.count())
        assertEquals(3, again.library.docs().size)
        assertEquals(0, again.library.unsent(kit.place))
    }

    /** 离上次推还没隔够，应用就被收走了：没推的那几笔都还在，下次打开就推。 */
    @Test
    fun 等着隔够时间的时候被收走() = test {
        val (kit, _) = awake(pace(gap = EVER))
        kit.edit("一.md", "第一遍")
        kit.refresh()
        kit.edit("一.md", "第二遍")
        val going = async(Dispatchers.Default) { kit.library.flush() }
        delay(500)
        assertEquals("第一遍", kit.server.all["一.md"])
        val again = reopen(kit, pace = pace(sync = 100, pause = 300))
        going.await()
        again.library.start()
        until { kit.server.all["一.md"] == "第二遍" }
        assertEquals(3, kit.server.count())
    }

    /** 别的程序写的也一样：正写着的不推半句话，停下来才推一次。 */
    @Test
    fun 别的程序正写着的也等停笔() = test {
        val (kit, pushed) = awake(pace(sync = 50, pause = 1_500))
        val file = kit.file("一.md")
        var last = 0L
        for (turn in 0 until 10) {
            file.writeText("写到第 $turn 遍")
            last = now()
            delay(200)
        }
        assertEquals(emptyList(), pushed.toList())
        until { kit.server.all["一.md"] == "写到第 9 遍" }
        assertTrue(pushed.single() - last >= 1_470, "${pushed.single() - last}")
        // 新的也一样。
        kit.file("新.md").writeText("新的")
        delay(300)
        assertEquals(1, pushed.size)
        until { "新.md" in kit.server.all }
        // 时间写在以后的，等不到停笔，不能一直不推。
        file.writeText("时间不对的")
        file.setLastModified(System.currentTimeMillis() + 3_600_000)
        until { kit.server.all["一.md"] == "时间不对的" }
    }

    @Test
    fun 点了同步别的程序刚写的也马上推() = test {
        val (kit, pushed) = awake(pace())
        kit.file("一.md").writeText("刚写的")
        kit.refresh()
        assertEquals("刚写的", kit.server.all["一.md"])
        assertEquals(1, pushed.size)
    }

    /** 太大的记住不再传；人点了现在同步，再试一次。 */
    @Test
    fun 太大的点了同步再试一次() = test {
        val (kit, pushed) = awake(pace(sync = 50))
        var isSmall = true
        kit.server.fail {
            if (!it.isPush) return@fail null
            pushed += now()
            if (isSmall) Fault.Status(413) else null
        }
        kit.file("大.bin").writeText("大")
        kit.refresh()
        assertContains(kit.status().trouble.orEmpty(), "太大")
        delay(500)
        assertEquals(1, pushed.size)
        isSmall = false
        kit.refresh()
        assertEquals(2 to "大", pushed.size to kit.server.all["大.bin"])
        assertNull(kit.status().trouble)
    }

    /** 目录大得放不下的，等多久都一样：不一趟一趟地重新拉，人点了才再试。 */
    @Test
    fun 放不下的不一直重来() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val fetched = AtomicInteger()
        var isHuge = false
        val over = Meddler(server, {
            if (isHuge && it.isTrees) {
                fetched.incrementAndGet()
                throw Trouble(Trouble.Code.TooLarge, "这个仓库里的文件太多")
            }
        })
        val kit = connect(server, over, pace(sync = 50))
        isHuge = true
        server.commit("二.md" to "黄酒")
        kit.library.start()
        until { kit.status().let { it.kind == Trouble.Code.TooLarge && !it.isSyncing } }
        val before = fetched.get()
        kit.edit("一.md", "又写了")
        kit.library.flush()
        delay(1_000)
        assertEquals(before, fetched.get())
        assertEquals("这个仓库里的文件太多", reason { kit.refresh() }.message)
        assertEquals(before + 1, fetched.get())
        isHuge = false
        kit.refresh()
        assertEquals("又写了" to 2, server.all["一.md"] to kit.library.docs().size)
    }

    @Test
    fun 两次推送隔够时间() = test {
        val (kit, pushed) = awake(pace(gap = 900))
        for (turn in 0 until 3) {
            kit.edit("一.md", "第 $turn 遍")
            kit.refresh()
        }
        assertEquals(3 to "第 2 遍", pushed.size to kit.server.all["一.md"])
        for ((one, two) in pushed.zip(pushed.drop(1))) assertTrue(two - one >= 870, "只隔了 ${two - one}")
    }

    /** 正推着、正等着隔够时间，人又写了：不能当成已经传过。 */
    @Test
    fun 推的那会儿又写了一笔() = test {
        for (gap in listOf(0L, 3_000L)) {
            val (kit, _) = awake(pace(pause = 300, gap = gap))
            if (gap > 0) {
                kit.edit("二.md", "先推一次")
                kit.refresh()
            }
            val id = kit.card("一.md").id
            val version = assertIs<SaveResult.Written>(kit.library.save(id, "第一笔", kit.library.open(id).version)).version
            val first = once()
            var writing: Job? = null
            kit.server.fail {
                if (gap == 0L && it.isPush && first()) {
                    writing = launch(Dispatchers.Default) { kit.library.save(id, "第一笔，又一笔", version) }
                    Thread.sleep(100)
                }
                null
            }
            val turn = async(Dispatchers.Default) { kit.refresh() }
            if (gap > 0) {
                delay(250)
                assertFalse(turn.isCompleted)
                writing = launch(Dispatchers.Default) { kit.library.save(id, "第一笔，又一笔", version) }
            }
            turn.await()
            writing!!.join()
            until { kit.server.all["一.md"] == "第一笔，又一笔" }
            assertEquals("第一笔，又一笔", kit.library.open(id).text)
            assertEquals(2, kit.library.docs().size)
        }
    }
}
