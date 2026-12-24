package com.welape.markio.library

import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeoutOrNull

/** 切走之前传完，回来马上收。 */
class AwakeTest : Bench() {
    private val origin = Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈")

    /** 自己不会动的，动了就是被叫的。 */
    private val still = Pace(look = 3_600_000, sync = 3_600_000, settle = 3_600_000)

    private class Kit(val server: FakeDAV, val library: FileLibrary, val place: PlaceID) {
        /** 敲过几次门。 */
        val knocks get() = server.requests.count { it.method == "PROPFIND" && it.header("Depth") == "1" }
        suspend fun paths() = library.docs().map { it.path }.sorted()
    }

    private suspend fun kit(pace: Pace = still, over: (FakeDAV) -> Transport = { it }): Kit {
        val server = FakeDAV()
        val library = library(scratch().root, transport = over(server), pace = pace)
        val place = library.addRemote("家里", origin, "密码").id
        library.refresh(place)
        library.start()
        // 刚打开时自己会同步一趟，等它做完再数。
        delay(100)
        library.refresh(place)
        server.forgetRequests()
        return Kit(server, library, place)
    }

    @Test
    fun 切走之前把没传的传完() = test {
        val kit = kit()
        kit.library.flush()
        assertEquals(0, kit.knocks, "没有要传的就不去敲门")
        kit.library.create(kit.place, "", "一", "春茶")
        kit.library.flush()
        assertEquals("春茶", kit.server.all["一.md"])
        val before = kit.knocks
        kit.library.flush()
        assertEquals(before, kit.knocks)
    }

    @Test
    fun 没传成的下次接着传() = test {
        val kit = kit()
        kit.library.create(kit.place, "", "一", "春茶")
        kit.server.fail { Fault.Lost }
        kit.library.flush()
        assertEquals(Trouble.Code.Offline, kit.library.status(kit.place).kind, "没传成不抛，原因在状态里")
        kit.server.fail { if (it.method == "PUT") Fault.Status(507) else null }
        kit.library.flush()
        assertNull(kit.server.all["一.md"])
        kit.server.fail(null)
        kit.library.flush()
        assertEquals("春茶", kit.server.all["一.md"])
    }

    @Test
    fun 等不及了走开也不会丢() = test {
        var door = CompletableDeferred(Unit)
        val kit = kit(over = { server -> Transport { if (it.method == "PUT") door.await(); server.send(it) } })
        door = CompletableDeferred()
        kit.library.create(kit.place, "", "一", "春茶")
        assertNull(withTimeoutOrNull(100) { kit.library.flush() })
        door.complete(Unit)
        until { kit.server.all["一.md"] == "春茶" }
        kit.library.refresh(kit.place)
        assertEquals(mapOf("一.md" to "春茶"), kit.server.all)
        assertEquals(listOf("一.md"), kit.paths())
    }

    @Test
    fun 正传到一半的也要等它传完() = test {
        var door = CompletableDeferred(Unit)
        val reached = CompletableDeferred<Unit>()
        val kit = kit(Pace(look = 3_600_000, sync = 3_600_000, settle = 10)) { server ->
            Transport {
                if (it.method == "PUT" && !door.isCompleted) reached.complete(Unit)
                if (it.method == "PUT") door.await()
                server.send(it)
            }
        }
        door = CompletableDeferred()
        kit.library.create(kit.place, "", "一", "春茶")
        reached.await()
        assertNull(withTimeoutOrNull(100) { kit.library.flush() }, "还没传完，不能说传完了")
        door.complete(Unit)
        kit.library.flush()
        assertEquals("春茶", kit.server.all["一.md"])
    }

    @Test
    fun 叫醒了马上看一遍收一趟() = test {
        val kit = kit()
        kit.server.put("黄酒", "酒.md")
        kit.library.wake()
        until { kit.paths() == listOf("酒.md") }
        // 十秒内只算一次。
        delay(100)
        val before = kit.knocks
        repeat(3) { kit.library.wake() }
        delay(200)
        assertEquals(before, kit.knocks)
    }

    @Test
    fun 叫醒以后不再越等越久() = test {
        val kit = kit(Pace(look = 3_600_000, sync = 100, settle = 3_600_000, doze = 0))
        kit.server.fail { Fault.Lost }
        delay(1_500)
        val slow = kit.knocks
        assertTrue(slow in 2..6, "连不上就越等越久，敲了 $slow 次")
        kit.server.fail(null)
        kit.library.wake()
        until { kit.library.status(kit.place).kind == null }
        kit.server.forgetRequests()
        until { kit.knocks >= 3 }
        assertEquals(2, kit.library.sites.site(kit.place).minding.count { it.isActive }, "还是一个看文件夹、一个去同步，没有越叫越多")
    }

    @Test
    fun 在后台不看文件夹回来接着看() = test {
        val looks = AtomicInteger()
        val trees = Trees { root -> object : Tree by disks.open(root) {
            override fun list(folder: String) = disks.open(root).list(folder).also { looks.incrementAndGet() }
        } }
        val folder = scratch()
        val library = library(scratch().root, trees = trees, pace = Pace(look = 20))
        library.addFolder(folder.root.path, "资料")
        library.start()
        until { looks.get() > 5 }
        library.pause()
        delay(200)
        val before = looks.get()
        folder.put("春茶", "茶.md")
        delay(300)
        assertEquals(before, looks.get())
        assertTrue(library.docs().isEmpty())
        // 刚叫过又切走再回来，也要接着看。
        for (round in 1..2) {
            library.wake()
            folder.put("春茶", "茶$round.md")
            until { library.docs().any { it.path == "茶$round.md" } }
            library.pause()
            delay(100)
        }
    }

    @Test
    fun 密码不对就等人来填不一直敲门() = test {
        val kit = kit(Pace(look = 3_600_000, sync = 50, settle = 10, doze = 0))
        kit.server.password = "换了"
        until { kit.library.status(kit.place).kind == Trouble.Code.BadCredentials }
        kit.server.forgetRequests()
        val id = kit.library.create(kit.place, "", "一", "春茶").id
        for (text in listOf("二", "三")) kit.library.save(id, text, kit.library.open(id).version)
        kit.library.flush()
        delay(400)
        assertEquals(0, kit.server.requests.size)
        // 对面改了回来，回到应用时试得出来。
        kit.server.password = "密码"
        kit.library.wake()
        until { kit.server.all["一.md"] == "三" }
        assertNotNull(kit.library.status(kit.place).lastSynced)
    }

    @Test
    fun 没开始看的叫了也不动() = test {
        val library = library(scratch().root, transport = FakeDAV().also { server -> server.fail { error("不该去问") } })
        library.wake()
        library.pause()
        library.flush()
        delay(50)
    }

    @Test
    fun 资料库打不开的时候切走也不抛() = test {
        val scratch = scratch()
        scratch.put("不是文件夹", "home")
        val library = FileLibrary(scratch.file("home"), scratch.file("files"), "书房", Secrets(), disks, nowhere, still)
        assertIs<Trouble>(throws<Trouble> { library.places() })
        library.pause()
        library.flush()
        library.wake()
        delay(50)
    }
}
