package com.welape.markio.library

import java.io.File
import java.util.concurrent.CountDownLatch
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch

/** 把应用自己建的那一处整个搬到用户选的文件夹里。 */
class RehomeTest : Bench() {
    /** 选来的文件夹：没法一下子换掉整个文件。写到第几下时整个应用没了，或者停下来等人放行。 */
    private inner class Goal : Trees {
        val disk = scratch()
        val path: String get() = disk.root.path
        var left = Int.MAX_VALUE
        var before: (String) -> Unit = {}

        override fun open(tree: String): Tree {
            val real = disks.open(tree)
            return object : Tree by real {
                override val isSteady = false
                override fun create(path: String, data: ByteArray) = put(path, data, real::create)
                override fun replace(path: String, data: ByteArray) = put(path, data, real::replace)
            }
        }

        private fun put(path: String, data: ByteArray, work: (String, ByteArray) -> Unit) {
            before(path)
            if (--left >= 0) return work(path, data)
            // 只写了前一半。
            if (left == -1) work(path, data.copyOf(data.size / 2))
            throw Closed()
        }

        /** 用户看得见的。 */
        fun all() = disk.all()
    }

    private class Kit(val home: Scratch, val library: FileLibrary, val place: PlaceID) {
        val old: File get() = home.file("随手记们/随手记")
        suspend fun card(path: String) = library.docs().first { it.path == path }
        suspend fun edit(path: String, text: String) = card(path).id.let { assertIs<SaveResult.Written>(library.save(it, text, library.open(it).version)) }
        suspend fun texts() = library.docs().associate { it.path to library.open(it.id).text }
    }

    private val files = mapOf("茶.md" to "春茶\n", "读书/一.md" to "第一章\n见 [[茶]]\n", "读书/二.md" to "第二章\n", "空的.md" to "")

    private suspend fun kit(goal: Goal): Kit {
        val home = scratch()
        val library = library(home.root, trees = goal)
        val place = library.addOwn("随手记").id
        for ((path, text) in files) library.write(text.toByteArray(), path, place)
        library.attach("一张图".toByteArray(), "图.png", "读书/附件", place)
        library.write("不要了".toByteArray(), "旧的.md", place)
        library.trash(library.docs().first { it.path == "旧的.md" }.id)
        home.put("{}", "随手记们/随手记/.obsidian/app.json")
        library.refresh(place)
        return Kit(home, library, place)
    }

    private fun same(goal: Goal, texts: Map<String, String> = files) = assertEquals(texts + ("读书/附件/图.png" to "一张图"), goal.all())

    @Test
    fun 整个搬过去编号历史回收站都在() = test {
        val goal = Goal()
        val kit = kit(goal)
        kit.edit("茶.md", "春茶一两\n")
        kit.home.put("很久以前", "随手记们/随手记/老.md")
        kit.old.resolve("老.md").setLastModified(1_700_000_000_000)
        kit.library.refresh(kit.place)
        val before = kit.library.docs()
        kit.library.rehome(kit.place, goal.path)
        kit.library.refresh(kit.place)
        same(goal, files + mapOf("茶.md" to "春茶一两\n", "老.md" to "很久以前"))
        assertEquals("{}", goal.disk.text(".obsidian/app.json"), "藏着的也带走")
        assertFalse(kit.old.exists(), "旧的那份清掉了")
        assertEquals(before, kit.library.docs(), "次序也没乱")
        assertEquals("老.md", kit.library.docs().last().path)
        assertEquals(listOf("春茶\n"), kit.library.history(kit.card("茶.md").id).map { it.text })
        assertEquals(Place.Origin.Folder(goal.path), kit.library.places().single().origin)
        val status = kit.library.status(kit.place)
        assertTrue(status.trouble == null && status.progress == null)

        kit.library.restore(kit.library.binned().single { it.path == "旧的.md" })
        kit.edit("茶.md", "秋茶\n")
        assertEquals("秋茶\n" to "不要了", goal.disk.text("茶.md") to goal.disk.text("旧的.md"))
        // 重开以后也在新地方，旧地方也不会又冒出来。
        kit.library.close()
        val again = library(kit.home.root, trees = goal)
        again.refresh(kit.place)
        assertEquals(6, again.docs().size)
        assertEquals("随手记", again.addOwn("随手记").let { File(kit.home.root, "随手记们").list()!!.single() })
    }

    @Test
    fun 断在哪一步都能接着来() = test {
        var left = 0
        while (true) {
            val goal = Goal()
            val kit = kit(goal)
            goal.left = left++
            val isDone = try {
                kit.library.rehome(kit.place, goal.path)
                true
            } catch (_: Closed) {
                false
            }
            kit.library.close()
            goal.left = Int.MAX_VALUE
            val again = Kit(kit.home, library(kit.home.root, trees = goal), kit.place)
            again.library.refresh(kit.place)
            assertEquals(files, again.texts(), "断在第 $left 下")
            if (isDone) break
            // 断开以后接着在原来的地方写，也删了一篇。
            again.edit("茶.md", "断了以后又写的\n")
            again.library.trash(again.card("读书/二.md").id)
            again.library.rehome(kit.place, goal.path)
            again.library.refresh(kit.place)
            same(goal, files - "读书/二.md" + ("茶.md" to "断了以后又写的\n"))
            assertEquals(setOf("旧的.md", "读书/二.md"), again.library.binned().map { it.path }.toSet())
            assertFalse(kit.old.exists())
            assertTrue(kit.home.file("写到一半/${kit.place}").list().orEmpty().isEmpty() && kit.home.file("搬家").list().orEmpty().isEmpty())
        }
        assertTrue(left > files.size, "一共断了 $left 次")
    }

    @Test
    fun 搬着的时候照样能写() = test {
        val goal = Goal()
        val kit = kit(goal)
        val reached = CompletableDeferred<Unit>()
        val open = CountDownLatch(1)
        goal.before = {
            // 别的都抄过去了，最后一个停一停。
            if (it == "读书/附件/图.png") {
                reached.complete(Unit)
                open.await()
            }
        }
        val moving = launch(Dispatchers.Default) { kit.library.rehome(kit.place, goal.path) }
        reached.await()
        throws<Trouble> { kit.library.rehome(kit.place, goal.path) }
        kit.edit("茶.md", "搬着的时候写的\n")
        kit.library.create(kit.place, "", "新的", "刚写的")
        kit.library.trash(kit.card("空的.md").id)
        open.countDown()
        moving.join()
        kit.library.refresh(kit.place)
        same(goal, files - "空的.md" + mapOf("茶.md" to "搬着的时候写的\n", "新的.md" to "刚写的"))
        assertFalse(kit.old.exists())
    }

    @Test
    fun 换过去的那一下写的也丢不了() = test {
        repeat(20) { round ->
            val goal = Goal()
            val kit = kit(goal)
            val id = kit.card("茶.md").id
            val moving = launch(Dispatchers.Default) { kit.library.rehome(kit.place, goal.path) }
            // 搬得太快，一次都没存进去的，那边就是原来的。
            var last = files.getValue("茶.md")
            var at = 0
            while (!moving.isCompleted) {
                val text = "第 ${++at} 次\n"
                try {
                    val version = kit.library.open(id).version
                    if (kit.library.save(id, text, version) is SaveResult.Written) last = text
                } catch (trouble: Trouble) {
                    assertTrue("搬家" in trouble.message, trouble.message)
                }
            }
            moving.join()
            assertEquals(last, goal.disk.text("茶.md"), "第 $round 回")
            assertFalse(kit.old.exists())
        }
    }

    @Test
    fun 不想搬了还在原来的地方() = test {
        val goal = Goal()
        val kit = kit(goal)
        val reached = CompletableDeferred<Unit>()
        val open = CountDownLatch(1)
        goal.before = {
            reached.complete(Unit)
            open.await()
        }
        val moving = launch(Dispatchers.Default) { kit.library.rehome(kit.place, goal.path) }
        reached.await()
        moving.cancel()
        open.countDown()
        moving.join()
        goal.before = {}
        assertEquals(Place.Origin.Own, kit.library.places().single().origin)
        assertNull(kit.library.status(kit.place).progress)
        assertEquals(files, kit.texts())
        kit.library.rehome(kit.place, goal.path)
        same(goal)
    }

    @Test
    fun 那边有不一样的同名文件就不搬() = test {
        val goal = Goal()
        goal.disk.put("别人的\n", "读书/一.md")
        goal.disk.put("春茶\n", "茶.md")
        goal.disk.put("本来就在的", "别的.md")
        val kit = kit(goal)
        val trouble = throws<Trouble> { kit.library.rehome(kit.place, goal.path) }
        assertEquals(Trouble.Code.Exists, trouble.code)
        assertTrue("一.md" in trouble.message)
        assertEquals(mapOf("读书/一.md" to "别人的\n", "茶.md" to "春茶\n", "别的.md" to "本来就在的"), goal.all(), "一个字都没往里放")
        assertEquals(files, kit.texts())
        // 挪开以后就能搬了，本来就在的也进了书架。
        goal.disk.file("读书/一.md").delete()
        kit.library.rehome(kit.place, goal.path)
        kit.library.refresh(kit.place)
        assertEquals(files + ("别的.md" to "本来就在的"), kit.texts())
    }

    @Test
    fun 选了它自己或者它里面的不搬() = test {
        val goal = Goal()
        val kit = kit(goal)
        for (tree in listOf(kit.old, kit.old.resolve("读书"))) {
            assertEquals(Trouble.Code.Exists, throws<Trouble> { kit.library.rehome(kit.place, tree.path) }.code, tree.path)
        }
        kit.library.refresh(kit.place)
        assertEquals(files, kit.texts())
        assertEquals(setOf(".markio", ".obsidian", "茶.md", "空的.md", "读书"), kit.old.list()!!.toSet())
    }

    @Test
    fun 搬不了的说得清楚() = test {
        val goal = Goal()
        val kit = kit(goal)
        val picked = scratch()
        val folder = kit.library.addFolder(picked.root.path, "资料").id
        throws<Trouble> { kit.library.rehome(folder, goal.path) }
        assertEquals(Trouble.Code.Exists, throws<Trouble> { kit.library.rehome(kit.place, picked.root.path) }.code)
        throws<Trouble> { kit.library.rehome(kit.place, "${goal.path}/没有") }
        assertEquals(files, kit.texts())
    }

    @Test
    fun 旧的没清完下次打开接着清() = test {
        val goal = Goal()
        val kit = kit(goal)
        val locked = kit.old.resolve("读书")
        // 换成管理员也拦不住的系统，这一条试不出来。
        if (!locked.setWritable(false) || File(locked, "试试").runCatching { createNewFile() }.getOrDefault(false)) return@test
        try {
            kit.library.rehome(kit.place, goal.path)
        } finally {
            locked.setWritable(true)
        }
        same(goal)
        assertTrue(kit.old.exists())
        kit.library.close()
        val again = library(kit.home.root, trees = goal)
        again.start()
        until { !kit.old.exists() }
        until { again.docs().size == files.size }
        same(goal)
        assertEquals(1, again.places().size)
    }
}
