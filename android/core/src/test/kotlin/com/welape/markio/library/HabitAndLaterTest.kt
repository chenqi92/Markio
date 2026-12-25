package com.welape.markio.library

import java.io.File
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.async
import kotlinx.coroutines.delay

/** 每处来源各自的同步设置、整夹改名跟随、边界挪移与按需附件。 */
class HabitAndLaterTest : Bench() {
    private fun makeServer(kind: Int): FakeServer = when (kind) {
        0 -> FakeDAV()
        1 -> FakeS3()
        else -> cloud(isOne = true)
    }

    private fun only(vararg folders: String): Habits {
        var ticks = FolderTicks.all.with("", isOn = false)
        for (f in folders) ticks = ticks.with(f, isOn = true)
        return Habits(folders = ticks)
    }

    @Test
    fun 文件夹勾选层级简化与设置序列化向前兼容() {
        val ticks = FolderTicks.all
            .with("", isOn = false)
            .with("茶", isOn = true)
            .with("茶/绿茶", isOn = true) // 多余的自动化简
            .with("工作", isOn = true)
            .with("工作/旧", isOn = false)
        assertTrue(ticks.holds("茶"))
        assertTrue(ticks.holds("茶/绿茶"))
        assertTrue(ticks.holds("工作"))
        assertFalse(ticks.holds("工作/旧"))
        assertFalse(ticks.holds("随笔"))
        assertEquals(FolderTicks.Tick.On, ticks.state("茶"))
        assertEquals(FolderTicks.Tick.Some, ticks.state("工作"))
        assertEquals(FolderTicks.Tick.Off, ticks.state("工作/旧"))

        val habits = Habits(
            direction = Direction.Send,
            folders = ticks,
            ignored = "*.tmp\n草稿/\n",
            attachments = Attaching.Asked,
            rhythm = SyncRhythm.Asked,
        )
        val json = habits.toJson()
        assertEquals(habits, Habits.fromJson(json))
        assertEquals(Habits(), Habits.fromJson(null))
        assertEquals(Habits(), Habits.fromJson("{}"))
    }

    @Test
    fun 改了设置两边的文件都不动() = test {
        for (kind in listOf(0, 1, 2)) {
            if (kind == 2 && System.getenv(FAKE).isNullOrEmpty()) continue
            val server = makeServer(kind)
            val one = Rig(this@HabitAndLaterTest, server)
            val two = Rig(this@HabitAndLaterTest, server, name = "手机")
            val start = mapOf(
                "茶/龙井.md" to words(0 until 5),
                "茶/普洱.md" to words(5 until 10),
                "工作/周报.md" to words(10 until 15),
                "工作/旧/归档.md" to words(15 until 20),
                "随笔.md" to words(20 until 25),
            )
            two.put(start)
            two.sync()
            one.sync()
            assertEquals(start, one.disk.all())

            // 只管 "茶"，排除 "普洱.md"：不管的那些两边都不删，旧版曾误删 5 篇
            one.habits = only("茶").copy(ignored = "普洱.md\n")
            one.put("工作/周报.md" to words(10 until 15) + "\n本地不管时改的\n", "茶/龙井.md" to words(0 until 5) + "\n新加一句\n")
            two.put("随笔.md" to "手机改的随笔\n", "茶/普洱.md" to "手机改的普洱\n")
            two.sync()
            one.sync()
            one.sync()

            // 两边文件总数都不减少，"茶/龙井.md" 同步过去了，不管的互不干扰
            assertEquals(5, one.disk.all().size)
            assertEquals(5, two.disk.all().size)
            assertEquals(words(0 until 5) + "\n新加一句\n", server.all["茶/龙井.md"])
            assertEquals("手机改的随笔\n", server.all["随笔.md"])
            assertEquals(words(20 until 25), one.disk.text("随笔.md"))

            // 重新管回来时按“两边各有一个”合并，绝不误删
            one.habits = Habits()
            one.sync()
            one.sync()
            two.sync()
            assertEquals(two.disk.all(), one.disk.all())
            assertTrue(one.disk.text("工作/周报.md")!!.contains("本地不管时改的"))
            assertEquals("手机改的普洱\n", one.disk.text("茶/普洱.md"))
        }
    }

    @Test
    fun 勾上与去掉的文件夹改名自动跟着走() = test {
        for (kind in listOf(0, 1, 2)) {
            if (kind == 2 && System.getenv(FAKE).isNullOrEmpty()) continue
            val server = makeServer(kind)
            val one = Rig(this@HabitAndLaterTest, server)
            val two = Rig(this@HabitAndLaterTest, server, name = "手机")
            two.put(
                "茶/春/一.md" to words(1 until 6),
                "茶/春/二.md" to words(6 until 11),
                "工作/周报.md" to words(11 until 16),
            )
            two.sync()
            one.habits = only("茶")
            one.sync()
            assertEquals(setOf("茶/春/一.md", "茶/春/二.md"), one.disk.all().keys)

            // 手机端把整夹 "茶" 改名成 "喝的"：one 的勾选自动从 "茶" 跟到 "喝的"！
            two.disk.move("茶/春/一.md", "喝的/春/一.md")
            two.disk.move("茶/春/二.md", "喝的/春/二.md")
            two.disk.file("茶").deleteRecursively()
            two.sync()
            two.sync()

            one.sync()
            one.sync()
            assertTrue(one.habits.folders.holds("喝的"))
            assertEquals(setOf("喝的/春/一.md", "喝的/春/二.md"), one.disk.all().keys)
        }
    }

    @Test
    fun 本地挪到不管的地方对面也跟着过去() = test {
        for (kind in listOf(0, 1, 2)) {
            if (kind == 2 && System.getenv(FAKE).isNullOrEmpty()) continue
            val server = makeServer(kind)
            val one = Rig(this@HabitAndLaterTest, server)
            val two = Rig(this@HabitAndLaterTest, server, name = "手机")
            two.put("茶/一.md" to words(1 until 6), "茶/二.md" to words(6 until 11))
            two.sync()
            one.habits = only("茶")
            one.sync()

            // 在 one 上把 "茶/一.md" 挪到不管的 "归档/一.md"
            one.disk.move("茶/一.md", "归档/一.md")
            one.sync()
            one.sync()
            two.sync()

            assertEquals(words(1 until 6), two.disk.text("归档/一.md"))
            assertEquals(null, two.disk.text("茶/一.md"))
        }
    }

    @Test
    fun 只发模式不拿不盖且可专门取回() = test {
        for (kind in listOf(0, 1, 2)) {
            if (kind == 2 && System.getenv(FAKE).isNullOrEmpty()) continue
            val server = makeServer(kind)
            val one = Rig(this@HabitAndLaterTest, server)
            val two = Rig(this@HabitAndLaterTest, server, name = "手机")
            one.habits = Habits(direction = Direction.Send)
            one.put("共.md" to "初版\n", "删.md" to "待删\n")
            one.sync()
            two.sync()
            assertEquals(mapOf("共.md" to "初版\n", "删.md" to "待删\n"), two.disk.all())

            // 手机端新增 "远新.md" 并修改 "共.md"，one 在本地也修改 "共.md" 并删除 "删.md"
            two.put("远新.md" to "手机写的\n", "共.md" to "手机改的\n")
            two.sync()

            one.put("共.md" to "书房只发改的\n", "书新.md" to "书房新写\n")
            one.disk.file("删.md").delete()
            val report = one.sync()

            // 只发模式：1) 不下载 "远新.md"；2) 不覆盖对面改过的 "共.md"；3) 正常上传 "书新.md" 并删掉对面未改动的 "删.md"！
            assertEquals(null, one.disk.text("远新.md"))
            assertEquals("手机改的\n", server.all["共.md"])
            assertEquals("书房新写\n", server.all["书新.md"])
            assertFalse("删.md" in server.all)
            assertTrue(report.left.any { it.path == "远新.md" })
            assertTrue(report.left.any { it.path == "共.md" })

            // 用 Library 验证 reclaim
            if (kind == 0) {
                val home = scratch()
                val lib = FileLibrary(home.root, File(home.root, "f"), "书房", Secrets(), disks, server, Pace())
                closeLater { lib.close() }
                val place = lib.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
                lib.setHabits(place, Habits(direction = Direction.Send))
                lib.refresh(place)
                assertEquals(0, lib.docs().size)
                val got = lib.reclaim("", place)
                assertTrue(got >= 2)
                assertTrue(lib.docs().map { it.path }.containsAll(listOf("远新.md", "共.md", "书新.md")))
            }
        }
    }

    @Test
    fun 附件按流量与点开再取绝不当成删除() = test {
        for (kind in listOf(0, 1, 2)) {
            if (kind == 2 && System.getenv(FAKE).isNullOrEmpty()) continue
            val server = makeServer(kind)
            val two = Rig(this@HabitAndLaterTest, server, name = "手机")
            val smallPng = ByteArray(1024) { (it % 251).toByte() }
            val bigPng = ByteArray((Habits.BIG + 4096).toInt()) { ((it * 7) % 253).toByte() }
            two.disk.put("看图\n", "笔记.md")
            two.disk.put(smallPng, "图/小.png")
            two.disk.put(bigPng, "图/大.png")
            two.sync()

            // 流量网 + 默认 Thrifty：文档与小图自动取，超 5MB 大图放进 laters，绝不当成删除！
            val one = Rig(this@HabitAndLaterTest, server)
            one.isMetered = true
            val firstReport = one.sync()
            assertEquals("看图\n", one.disk.text("笔记.md"))
            assertTrue(one.disk.file("图/小.png").isFile)
            assertFalse(one.disk.file("图/大.png").exists())
            assertEquals(listOf("图/大.png"), one.laters())
            assertEquals(1, firstReport.later)
            // 再跑两趟，对面的大图依然完好无损！
            one.sync()
            one.sync()
            two.sync()
            assertTrue(two.disk.file("图/大.png").isFile)

            // 切回 Wi-Fi 后下一趟自动把大图取下来
            one.isMetered = false
            one.sync()
            assertContentEquals(bigPng, one.disk.file("图/大.png").readBytes())
            assertTrue(one.laters().isEmpty())

            // Library 层验证：Attaching.Asked + 树上 isLater + read 抛 Away + 未下载改名 + 并发 fetch 合并 + 进回收站先取回
            if (kind == 0) {
                val home = scratch()
                var metered = true
                val meter = object : NetworkMeter {
                    override val isMetered: Boolean get() = metered
                }
                val lib = FileLibrary(home.root, java.io.File(home.root, "f"), "书房", Secrets(), disks, server, Pace(), meter)
                closeLater { lib.close() }
                val place = lib.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码")
                lib.setHabits(place.id, Habits(attachments = Attaching.Asked))
                lib.refresh(place.id)

                val tree = lib.tree(place.id)
                val smallNode = assertNotNull(tree.node("图/小.png"))
                assertTrue(smallNode.isLater)

                val awayErr = throws<Trouble> { lib.read("图/小.png", place.id) }
                assertEquals(Trouble.Code.Away, awayErr.code)

                // 未下载的附件在应用里直接改名：树和对面同步都跟着改！
                lib.move(path = "图/小.png", goal = "图/改名.png", place = place.id)
                lib.refresh(place.id)

                val gotProgress = ArrayList<Fetched>()
                val f1 = async { lib.fetch("图/改名.png", place.id) { synchronized(gotProgress) { gotProgress += it } } }
                val f2 = async { lib.fetch("图/改名.png", place.id) }
                f1.await()
                f2.await()
                assertTrue(gotProgress.isNotEmpty())
                assertContentEquals(smallPng, lib.read("图/改名.png", place.id))
                assertFalse(lib.tree(place.id).node("图/改名.png")!!.isLater)

                // 还没下载的 "图/大.png" 直接删除进回收站：会自动先取回本地放进回收站，能完整还原！
                assertTrue(lib.tree(place.id).node("图/大.png")!!.isLater)
                lib.trash("图/大.png", place.id)
                val binned = lib.binned().firstOrNull { it.path == "图/大.png" }
                assertNotNull(binned)
                lib.restore(binned)
                assertContentEquals(bigPng, lib.read("图/大.png", place.id))
            }
        }
    }

    @Test
    fun 只在点了以后同步模式不自动跑但手动刷新照常() = test {
        val server = FakeDAV()
        server.put("初版\n", "一.md")
        val home = scratch()
        val pace = Pace(look = 50, sync = 60, settle = 30)
        val lib = FileLibrary(home.root, java.io.File(home.root, "f"), "书房", Secrets(), disks, server, pace)
        closeLater { lib.close() }
        val place = lib.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        lib.setHabits(place, Habits(rhythm = SyncRhythm.Asked))
        server.forgetRequests()
        lib.start()
        delay(220)
        assertTrue(server.requests.isEmpty(), "Asked 模式不应自动发起网络同步")

        lib.refresh(place)
        assertEquals(listOf("一.md"), lib.docs().map { it.path })
    }
}
