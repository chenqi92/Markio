package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 仓库写明了不要“草稿”：从仓库里挪进去的还是那一篇，接着同步；一直在里面、私下写的，一个字都不出去。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal open class GitDraftTest : GitPlaceBench() {
    private val diary = "公开的日记\n第二行\n第三行\n"
    private val own = "私下写的，不给人看"

    /** 这台是整个资料库，那台是手机。 */
    private suspend fun drafts(vararg files: Pair<String, String>): Triple<FakeGit, Kit, Rig> {
        val server = git()
        server.commit(".gitignore" to "草稿/\n", "底.md" to "底", "别.md" to "别", "三.md" to "三", *files)
        val kit = connect(server)
        val two = rig(server, "手机")
        fine(two)
        return Triple(server, kit, two)
    }

    private suspend fun Kit.move(from: String, to: String) = library.move(card(from).id, to)

    /** 两台都同步到没事可做，对面和那台一样，那台没有扔过东西。 */
    private suspend fun settle(server: FakeGit, kit: Kit, two: Rig, trashed: List<String> = emptyList()) {
        repeat(2) { kit.refresh() }
        assertNull(kit.status().trouble)
        fine(two)
        assertEquals(server.all.toSortedMap(), two.disk.all().toSortedMap())
        assertEquals(trashed, two.folder.trashed().map { it.path })
        server.check()
    }

    // 哪一篇才是挪过去的

    /** 草稿里已经有一篇同名的，挪没挪成：那一篇还是私下的。 */
    @Test
    fun 没挪成的不能把私下写的推上去() = test {
        for (isAgain in listOf(false, true)) {
            val (server, kit, two) = drafts("日记.md" to diary)
            kit.library.create(kit.place, "草稿", "日记", own)
            kit.refresh()
            assertEquals(Trouble.Code.Exists, reason { kit.move("日记.md", "草稿/日记.md") }.code)
            // 算了，删掉；或者换个名字，挪成了。
            if (isAgain) kit.move("日记.md", "草稿/旧日记.md") else kit.library.trash(kit.card("日记.md").id)
            settle(server, kit, two, if (isAgain) emptyList() else listOf("日记.md"))
            assertTrue(server.all.values.none { own in it }, "${server.all}")
            assertEquals(if (isAgain) diary else null, server.all["草稿/旧日记.md"])
            assertFalse("日记.md" in server.all)
            assertEquals(own, kit.file("草稿/日记.md").readText())
        }
    }

    /** 挪到的那个名字上，别处也新写了一篇，要取来合；取的那一下断了，旧名字上的先不能从仓库里删掉。 */
    @Test
    fun 挪过去的还没合成旧的先不删() = test {
        val (server, one, two) = drafts("日记.md" to diary).let { (server, _, two) -> Triple(server, rig(server), two) }
        fine(one)
        two.put("读书.md" to "手机上另写的一篇\n")
        fine(two)
        one.disk.move("日记.md", "读书.md")
        one.put("读书.md" to diary + "[别](别.md)\n")
        one.books { it.move(listOf("日记.md" to "读书.md")) }
        server.fail { if (it.isFetch && !it.isTrees) Fault.Lost else null }
        one.sync()
        server.fail(null)
        assertEquals(diary, server.all["日记.md"])
        fine(one)
        assertFalse("日记.md" in server.all)
        // 两篇各写各的，合不到一起，就留两份。
        for (said in listOf("公开的日记", "手机上另写的一篇")) assertEquals(1, server.all.values.count { said in it }, said)
        fine(two)
        same(server, one, two)
    }

    /** 整夹没挪成的也一样。 */
    @Test
    fun 一整夹没挪成的也不算挪过() = test {
        val (server, kit, two) = drafts("日记/一.md" to diary)
        kit.library.create(kit.place, "草稿/日记", "一", own)
        kit.refresh()
        assertEquals(Trouble.Code.Exists, reason { kit.library.moveFolder("日记", "草稿/日记", kit.place) }.code)
        kit.library.trashFolder("日记", kit.place)
        settle(server, kit, two, listOf("日记/一.md"))
        assertTrue(server.all.values.none { own in it }, "${server.all}")
    }

    /** 挪进草稿又扔了，再在同一个名字上写一篇私下的：那是另一篇。 */
    @Test
    fun 挪过去又扔了再写的是另一篇() = test {
        for (isFolder in listOf(false, true)) {
            val (server, kit, two) = drafts("日记.md" to diary)
            kit.move("日记.md", "草稿/日记.md")
            if (isFolder) kit.library.trashFolder("草稿", kit.place) else kit.library.trash(kit.card("草稿/日记.md").id)
            kit.library.create(kit.place, "草稿", "日记", own)
            settle(server, kit, two, listOf("日记.md"))
            assertTrue(server.all.values.none { own in it }, "${server.all}")
            assertEquals(own, kit.file("草稿/日记.md").readText())
        }
    }

    /** 挪进草稿以后，在应用外面删了、又写了别的，中间看过一眼：也是另一篇。 */
    @Test
    fun 挪过去又在外面删了的也不算() = test {
        val (server, one, two) = drafts("日记.md" to diary).let { (server, _, two) -> Triple(server, rig(server), two) }
        fine(one)
        one.books { it.move(listOf("日记.md" to "草稿/日记.md")) }
        one.disk.move("日记.md", "草稿/日记.md")
        one.disk.file("草稿/日记.md").delete()
        assertTrue(one.sync(isHolding = true).isWaiting)
        one.put("草稿/日记.md" to own)
        fine(one)
        fine(two)
        assertTrue(server.all.values.none { own in it }, "${server.all}")
    }

    /** 挪走，老地方另写一篇私下的，又挪进草稿：头一篇才是仓库里那一篇。 */
    @Test
    fun 接连挪走两篇只有头一篇是仓库里的() = test {
        val (server, kit, two) = drafts("日记.md" to diary)
        kit.move("日记.md", "草稿/旧日记.md")
        kit.library.create(kit.place, "", "日记", own)
        kit.move("日记.md", "草稿/新日记.md")
        settle(server, kit, two)
        assertEquals(diary, server.all["草稿/旧日记.md"])
        assertTrue(server.all.values.none { own in it }, "${server.all}")
    }

    // 老地方又有了一篇

    /** 挪进草稿，老地方又写了新的：两篇都在仓库里，不能悄悄把旧的盖掉。 */
    @Test
    fun 挪走以后老地方又写了一篇两篇都在() = test {
        for (link in listOf("", "\n[别](别.md)\n")) {
            val (server, kit, two) = drafts("今天.md" to "昨天写了很多\n一\n二\n三\n$link")
            kit.move("今天.md", "草稿/昨天.md")
            kit.library.create(kit.place, "", "今天", "新的一天")
            settle(server, kit, two)
            assertEquals("新的一天", server.all["今天.md"])
            assertContains(server.all["草稿/昨天.md"].orEmpty(), "昨天写了很多\n一\n二\n三\n")
            // 以后照常同步。
            kit.edit("草稿/昨天.md", "昨天的改过了")
            settle(server, kit, two)
            assertEquals("昨天的改过了", server.all["草稿/昨天.md"])
        }
    }

    @Test
    fun 挪走以后别的挪到老地方两篇都在() = test {
        val (server, kit, two) = drafts("甲.md" to "甲写的\n一\n二\n", "乙.md" to "乙写的\n三\n四\n")
        kit.move("甲.md", "草稿/甲.md")
        kit.move("乙.md", "甲.md")
        settle(server, kit, two, listOf("乙.md"))
        assertEquals("乙写的\n三\n四\n" to "甲写的\n一\n二\n", server.all["甲.md"] to server.all["草稿/甲.md"])
        assertFalse("乙.md" in server.all)
    }

    /** 挪到要放进大文件的地方：一个字没改的就是仓库里原来那一份，照样过去；改过的推不上去，要说出来，不能一声不响就只剩这台上有。 */
    @Test
    fun 老地方又画了一张挪走的推不上去要说() = test {
        for (isEdited in listOf(false, true)) {
            val (server, kit, _) = drafts("画.psd" to "原图", ".gitattributes" to "大/*.psd filter=lfs\n")
            kit.library.move("画.psd", "大/画.psd", kit.place)
            if (isEdited) kit.library.write("原图改过".toByteArray(), "大/画.psd", kit.place)
            kit.library.write("新画的".toByteArray(), "画.psd", kit.place)
            repeat(2) { kit.refresh() }
            assertEquals("新画的" to if (isEdited) null else "原图", server.all["画.psd"] to server.all["大/画.psd"])
            if (isEdited) assertContains(kit.status().trouble.orEmpty(), "LFS") else assertNull(kit.status().trouble)
        }
    }

    // 推成了没听到回音，再挪进草稿

    /** 推成了，回音丢了，网一直断到下一次。 */
    private fun cutOff(server: FakeGit) {
        var isOut = false
        server.fail {
            if (isOut) Fault.Lost else if (!it.isPush) null else {
                isOut = true
                Fault.ReplyLost
            }
        }
    }

    /** 其实已经在仓库里、别处也有了的，挪进草稿不能把它从仓库里删掉。 */
    @Test
    fun 推成了没听到再挪进草稿仓库里还在() = test {
        for ((isRenamed, isLinked, isOutside) in listOf(Triple(false, false, false), Triple(false, true, false), Triple(true, true, false), Triple(false, false, true), Triple(true, false, true))) {
            val what = "先改过名 $isRenamed，链接改了 $isLinked，应用外面挪的 $isOutside"
            val text = diary + if (isLinked) "[别](别.md)\n" else ""
            val (server, kit, two) = if (isRenamed) drafts("日记.md" to text) else drafts()
            if (isRenamed) kit.move("日记.md", "新的.md") else kit.library.create(kit.place, "", "新的", text)
            cutOff(server)
            assertEquals(Trouble.Code.Offline, reason { kit.refresh() }.code)
            server.fail(null)
            fine(two)
            assertEquals(text, two.disk.text("新的.md"), what)
            if (isOutside) {
                kit.file("草稿").mkdirs()
                assertTrue(kit.file("新的.md").renameTo(kit.file("草稿/新的.md")))
            } else {
                kit.move("新的.md", "草稿/新的.md")
            }
            repeat(2) { kit.refresh() }
            fine(two)
            assertContains(assertNotNull(server.all["草稿/新的.md"], "$what：${server.all.keys}"), diary)
            assertFalse("新的.md" in server.all || "日记.md" in server.all, what)
            // 链接改过的，别处看着是删一篇、多一篇。
            assertEquals(if (isLinked) listOf("新的.md") else emptyList(), two.folder.trashed().map { it.path }, what)
            assertEquals(server.all.toSortedMap(), two.disk.all().toSortedMap(), what)
        }
    }

    /** 推的那一下在路上耽搁了，人先挪进草稿、同步过一趟，它才到。 */
    @Test
    fun 推的晚到了再认出来是挪走的() = test {
        val (server, one, two) = drafts().let { (server, _, two) -> Triple(server, rig(server), two) }
        fine(one)
        one.put("新的.md" to diary)
        val late = late(server)
        assertEquals(Trouble.Code.Offline, one.sync().stopped?.code)
        server.fail(null)
        one.books { it.move(listOf("新的.md" to "草稿/新的.md")) }
        one.disk.move("新的.md", "草稿/新的.md")
        repeat(2) { one.sync() }
        assertFalse("草稿/新的.md" in server.all)
        assertEquals(200, server.send(late()).status)
        assertEquals(diary, server.all["新的.md"])
        fine(two)
        repeat(2) { one.sync() }
        fine(two)
        assertEquals(diary to null, server.all["草稿/新的.md"] to server.all["新的.md"])
        assertEquals(emptyList(), two.folder.trashed())
        same(server, one, two)
    }

    /** 一直没推成的新的一篇，挪进草稿就是草稿：不能因为记着它打算推过，就推上去。 */
    @Test
    fun 没推成的挪进草稿就不推了() = test {
        val (server, kit, two) = drafts()
        kit.library.create(kit.place, "", "新的", own)
        server.fail { if (it.isPush) Fault.Lost else null }
        assertEquals(Trouble.Code.Offline, reason { kit.refresh() }.code)
        server.fail(null)
        kit.move("新的.md", "草稿/新的.md")
        settle(server, kit, two)
        // 过了很久、别人又推过几次，还是一样。
        server.commit("别人的.md" to "别人写的")
        settle(server, kit, two)
        assertTrue(server.all.values.none { own in it }, "${server.all}")
    }

    // 早就在仓库里的草稿

    /** 对面把它挪走了，这边还有没推的几句：推不上去，要一直说，不能装作已经同步。 */
    @Test
    fun 对面删了的草稿我改过的要说出来() = test {
        val server = git()
        server.commit(".gitignore" to "草稿/\n", "底.md" to "底", "别.md" to "别", "草稿/日记.md" to diary)
        val (one, two) = rig(server) to rig(server, "手机")
        fine(one)
        fine(two)
        one.put("草稿/日记.md" to diary + "书房新写的一大段\n")
        two.disk.move("草稿/日记.md", "日记.md")
        two.put("日记.md" to diary + "手机写的\n")
        fine(two)
        repeat(3) {
            val report = one.sync()
            assertEquals(setOf("草稿/日记.md"), report.troubles.keys)
            assertContains(report.troubles.getValue("草稿/日记.md"), "只在这台设备上")
            one.books { assertEquals(1, Engine.unsent(one.folder, it)) }
        }
        assertEquals(diary + "书房新写的一大段\n", one.disk.text("草稿/日记.md"))
        // 挪到仓库收的地方，就推上去了。
        one.disk.move("草稿/日记.md", "书房的日记.md")
        fine(one)
        assertEquals(diary + "书房新写的一大段\n", server.all["书房的日记.md"])
    }

    /** 问了，答的是没有删：就真的放回去，不能因为写明了不要就什么都不做。 */
    @Test
    fun 答了没有删的草稿真的放回去() = test {
        val server = git()
        val six = (0 until 6).associate { "草稿/$it.md" to "草稿 $it" }
        server.commit("底.md" to "底", *six.toList().toTypedArray())
        val one = rig(server)
        fine(one)
        one.put("草稿/私下.md" to own)
        server.commit(".gitignore" to "草稿/\n", *six.keys.map { it to null }.toTypedArray())
        val held = one.sync().held
        assertEquals(6, held.size)
        // 答了以后头一趟还没推成，也不能忘。
        one.books { Engine(one.folder, server.remote(), it, "书房").putBack(held) }
        server.fail { if (it.isPush) Fault.Lost else null }
        one.sync()
        server.fail(null)
        fine(one)
        assertEquals(six, server.all - "底.md")
        assertEquals(emptyList(), one.sync().held)
        assertFalse("草稿/私下.md" in server.tree())
        // 放回去以后照常：改了推，删了就删。
        one.put("草稿/0.md" to "改过了")
        one.disk.file("草稿/1.md").delete()
        fine(one)
        assertEquals("改过了" to null, server.all["草稿/0.md"] to server.all["草稿/1.md"])
    }
}

/** 编号是 SHA-256 的仓库，再来一遍。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitDraftSha256Test : GitDraftTest() {
    override val format = "sha256"
}
