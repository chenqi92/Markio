package com.welape.markio.library

import java.io.File
import java.util.concurrent.CountDownLatch
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 断了的接回来：改地址、换密码、重新指文件夹。编号和以前的版本都还在。 */
class ReconnectTest : Bench() {
    private val origin = Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈")
    private val moved = Place.Origin.WebDAV("https://xin.example/dav/笔记", "小陈")

    /** 按主机名分给两台服务器。 */
    private class Two(val old: FakeDAV, val new: FakeDAV) : Transport {
        override suspend fun send(request: HttpRequest) = (if (request.url.host == "xin.example") new else old).send(request)
    }

    private class Kit(val home: Scratch, val servers: Two, val secrets: Secrets, val library: FileLibrary, val place: PlaceID) {
        suspend fun card(path: String) = library.docs().first { it.path == path }
        suspend fun edit(path: String, text: String) = card(path).id.let { library.save(it, text, library.open(it).version) }
        suspend fun paths() = library.docs().map { it.path }.sorted()
        fun local(path: String) = home.text("Files/$place/$path")
    }

    private suspend fun kit(vararg files: Pair<String, String>): Kit {
        val home = scratch()
        val servers = Two(FakeDAV(), FakeDAV())
        for ((path, text) in files) servers.old.put(text, path)
        val secrets = Secrets()
        val library = library(home.root, secrets = secrets, transport = servers)
        val place = library.addRemote("家里", origin, "密码").id
        library.refresh(place)
        return Kit(home, servers, secrets, library, place)
    }

    @Test
    fun 换了密码接着用() = test {
        val kit = kit("茶.md" to "春茶", "酒.md" to "黄酒")
        kit.edit("茶.md", "春茶一两")
        val before = kit.card("茶.md")
        kit.servers.old.password = "新密码"
        throws<Trouble> { kit.library.refresh(kit.place) }
        assertTrue(kit.library.status(kit.place).needsYou())

        // 填错了的不记，也不动原来的。
        val secrets = kit.secrets.all.toMap()
        assertEquals("账号或密码不对", throws<Trouble> { kit.library.reconnect(kit.place, origin, "错的") }.message)
        assertEquals("账号或密码不对", throws<Trouble> { kit.library.reconnect(kit.place, origin, "") }.message)
        assertEquals(secrets, kit.secrets.all.toMap())

        kit.library.reconnect(kit.place, origin, "新密码")
        val status = kit.library.status(kit.place)
        assertNull(status.trouble)
        assertFalse(status.needsYou())
        kit.library.refresh(kit.place)
        assertEquals(mapOf("茶.md" to "春茶一两", "酒.md" to "黄酒"), kit.servers.old.all)
        assertEquals(before.id, kit.card("茶.md").id)
        assertEquals(listOf("春茶"), kit.library.history(before.id).map { it.text })
        assertEquals(1, kit.library.places().size)
    }

    @Test
    fun 换了地址两边重新对一遍谁也不删() = test {
        val kit = kit("茶.md" to "春茶", "酒.md" to "黄酒", "旧的.md" to "只有旧的那边有")
        val id = kit.card("茶.md").id
        kit.servers.new.put("春茶", "茶.md")
        kit.servers.new.put("只有新的那边有", "新的.md")
        // 密码空着就是没换。
        kit.library.reconnect(kit.place, moved, "")
        assertNull(kit.library.status(kit.place).lastSynced, "还没和新的那边同步过")
        kit.servers.old.forgetRequests()
        kit.library.refresh(kit.place)
        val all = mapOf("茶.md" to "春茶", "酒.md" to "黄酒", "旧的.md" to "只有旧的那边有", "新的.md" to "只有新的那边有")
        assertEquals(all, kit.servers.new.all)
        assertEquals(all.keys.sorted(), kit.paths())
        assertEquals(id, kit.card("茶.md").id)
        assertTrue(kit.servers.old.requests.isEmpty() && kit.servers.new.requests.none { it.method == "DELETE" && !Paths.name(it.place).startsWith(".") })
        assertEquals(moved, kit.library.places().single().origin)

        // 重开以后还是新的地址。
        kit.library.close()
        val again = library(kit.home.root, secrets = kit.secrets, transport = kit.servers)
        kit.servers.new.put("又一篇", "又.md")
        again.refresh(kit.place)
        assertEquals(5, again.docs().size)
    }

    @Test
    fun 正同步着的时候换不会两边混着写() = test {
        val gate = CompletableDeferred<Unit>()
        val reached = CompletableDeferred<Unit>()
        val servers = Two(FakeDAV(), FakeDAV())
        for (at in 1..20) servers.old.put("第 $at 篇", "$at.md")
        val library = library(scratch().root, transport = {
            if (it.method == "GET" && it.url.host != "xin.example" && it.place.endsWith("/7.md")) {
                reached.complete(Unit)
                gate.await()
            }
            servers.send(it)
        })
        val place = library.addRemote("家里", origin, "密码").id
        val syncing = launch { throws<Trouble> { library.refresh(place) } }
        reached.await()
        // 停得下来，不用等那一个取完。
        library.reconnect(place, moved, "")
        syncing.join()
        val taken = library.also { it.refresh(place) }.docs().map { it.path }.toSet()
        assertEquals(taken, servers.new.all.keys)
        assertFalse("7.md" in taken)
        gate.complete(Unit)
    }

    @Test
    fun 正换着的时候不看也不同步() = test {
        val kit = kit("茶.md" to "春茶")
        val site = kit.library.sites.site(kit.place)
        kit.servers.old.forgetRequests()
        site.isSwapping = true
        withContext(kit.library.sites.lane) {
            throws<Trouble> { kit.library.sites.keeper.survey(kit.place) }
            throws<Trouble> { kit.library.sites.keeper.sync(kit.place) }
        }
        assertTrue(kit.servers.old.requests.isEmpty())
        site.isSwapping = false
        kit.library.refresh(kit.place)
        assertTrue(kit.servers.old.requests.isNotEmpty())
    }

    @Test
    fun 接不上的说得清楚也什么都不动() = test {
        val kit = kit("茶.md" to "春茶")
        val other = kit.library.addRemote("另一处", moved, "密码").id
        val own = kit.library.addOwn("随手记").id
        assertEquals("已经连着了，就是“另一处”", throws<Trouble> { kit.library.reconnect(kit.place, moved, "") }.message)
        for (address in listOf("", "nas", "https://小陈:密码@nas.example/dav/笔记")) {
            assertEquals(Trouble.Code.BadServer, throws<Trouble> { kit.library.reconnect(kit.place, origin.copy(address = address), "") }.code)
        }
        throws<Trouble> { kit.library.reconnect(own, origin, "密码") }
        throws<Trouble> { kit.library.reconnect(kit.place, Place.Origin.Own, "密码") }
        kit.library.remove(other)
        kit.servers.new.fail { Fault.Lost }
        assertEquals(Trouble.Code.Offline, throws<Trouble> { kit.library.reconnect(kit.place, moved, "") }.code)
        assertEquals(origin, kit.library.places().first().origin)
        kit.edit("茶.md", "秋茶")
        kit.library.refresh(kit.place)
        assertEquals("秋茶", kit.servers.old.all["茶.md"])
    }

    @Test
    fun 只看不改的重新连上也不往里写() = test {
        val kit = kit("茶.md" to "春茶")
        kit.library.setReadOnly(kit.place, true)
        kit.servers.old.password = "新密码"
        kit.servers.old.forgetRequests()
        kit.library.reconnect(kit.place, origin, "新密码")
        kit.library.refresh(kit.place)
        assertTrue(kit.servers.old.requests.all { it.method in setOf("GET", "HEAD", "PROPFIND") })
        assertTrue(kit.library.places().single().isReadOnly)
    }

    // 用户选的文件夹

    @Test
    fun 文件夹挪了地方重新指给它() = test {
        val desk = desk("读书/茶.md" to "春茶", "酒.md" to "黄酒", "图.png" to "图")
        desk.edit("读书/茶.md", "春茶一两")
        val before = desk.card("读书/茶.md")
        val goal = scratch()
        for (name in listOf("读书", "酒.md", "图.png")) desk.folder.move(name, goal.file("笔记/$name"))
        desk.folder.root.deleteRecursively()
        throws<Trouble> { desk.library.refresh(desk.place) }
        assertTrue(desk.library.status(desk.place).needsYou())

        val tree = goal.file("笔记").path
        assertEquals(Overlap(2, 2), desk.library.overlap(desk.place, tree))
        desk.library.relocate(desk.place, tree)
        assertFalse(desk.library.status(desk.place).needsYou())
        desk.library.refresh(desk.place)
        assertEquals(listOf("读书/茶.md", "酒.md"), desk.paths())
        assertEquals(before.id, desk.card("读书/茶.md").id)
        assertEquals(before.modified, desk.card("读书/茶.md").modified)
        assertEquals(listOf("春茶"), desk.library.history(before.id).map { it.text })
        desk.edit("酒.md", "白酒")
        assertEquals("白酒", goal.text("笔记/酒.md"))
        assertEquals(Place.Origin.Folder(tree), desk.library.places().single().origin)
        assertEquals("资料", desk.library.places().single().name)
    }

    @Test
    fun 指错了先看得出来() = test {
        val desk = desk(*(1..6).map { "日记/$it.md" to "第 $it 天" }.toTypedArray())
        val wrong = scratch()
        wrong.put("别的", "日记/1.md")
        wrong.put("别的", "2.md")
        val found = desk.library.overlap(desk.place, wrong.root.path)
        assertEquals(Overlap(1, 6), found)
        assertTrue(found.isDoubtful)
        assertFalse(Overlap(3, 6).isDoubtful)
        assertFalse(Overlap(0, 0).isDoubtful, "原来就没有文档，指哪里都行")
        assertEquals(6, desk.paths().size, "只是看看，什么都不动")
        assertEquals(Trouble.Code.NotFound, throws<Trouble> { desk.library.overlap(desk.place, "${wrong.root.path}/没有") }.code)
    }

    @Test
    fun 不能指到别处正用着的文件夹() = test {
        val desk = desk("茶.md" to "春茶")
        val other = scratch()
        other.put("别的", "里面/甲.md")
        desk.library.addFolder(other.root.path, "另一处")
        for (tree in listOf(other.root.path, other.file("里面").path)) {
            assertEquals(Trouble.Code.Exists, throws<Trouble> { desk.library.relocate(desk.place, tree) }.code)
        }
        throws<Trouble> { desk.library.relocate(desk.place, "${other.root.path}没有") }
        throws<Trouble> { desk.library.relocate(desk.library.addOwn("随手记").id, scratch().root.path) }
        assertEquals("春茶", desk.library.open(desk.card("茶.md").id).text)
        // 权限没了又给回来的，选的还是原来那个。
        desk.library.relocate(desk.place, desk.folder.root.path)
        assertEquals("春茶", desk.library.open(desk.card("茶.md").id).text)
    }

    @Test
    fun 开着的时候换过去接着看新的() = test {
        val home = scratch()
        val (old, new) = scratch() to scratch()
        old.put("春茶", "茶.md")
        new.put("春茶", "茶.md")
        val library = library(home.root, pace = Pace(look = 20))
        val place = library.addFolder(old.root.path, "资料").id
        library.start()
        until { library.docs().size == 1 }
        library.relocate(place, new.root.path)
        new.put("黄酒", "酒.md")
        old.put("旧地方的", "旧.md")
        until { library.docs().size == 2 }
        assertEquals(listOf("茶.md", "酒.md"), library.docs().map { it.path }.sorted())
        assertEquals(new.root.path, File((library.places().single().origin as Place.Origin.Folder).tree).path)
    }

    @Test
    fun 换的时候叫醒了也只有一个在看() = test {
        val home = scratch()
        val (old, new) = scratch() to scratch()
        val reached = CompletableDeferred<Unit>()
        val open = CountDownLatch(1)
        // 旧的那边正看到一半，停不下来。
        val trees = Trees { root -> object : Tree by disks.open(root) {
            override fun list(folder: String) = disks.open(root).list(folder).also {
                if (root == old.root.path && reached.isActive && old.file("茶.md").exists()) {
                    reached.complete(Unit)
                    open.await()
                }
            }
        } }
        val library = library(home.root, trees = trees, pace = Pace(look = 20))
        val place = library.addFolder(old.root.path, "资料").id
        library.start()
        old.put("春茶", "茶.md")
        reached.await()
        // 从系统的选择器里回来，两件事几乎是同时的。
        val moving = launch { library.relocate(place, new.root.path) }
        until { library.sites.site(place).isSwapping }
        library.wake()
        delay(50)
        open.countDown()
        moving.join()
        assertEquals(1, withContext(library.sites.lane) { library.sites.site(place).minding.count { it.isActive } })
        new.put("黄酒", "酒.md")
        until { library.docs().map { it.path } == listOf("酒.md") }
    }
}
