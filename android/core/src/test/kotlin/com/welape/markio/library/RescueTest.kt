package com.welape.markio.library

import com.welape.markio.text.Merge
import java.time.Instant
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.json.JSONObject

/** 没存进去的字先留在应用自己这里，下次打开接着写。 */
class RescueTest : Bench() {
    private suspend fun Desk.stuck(path: String, text: String): Rescue {
        val opened = library.open(card(path).id)
        library.setReadOnly(place, true)
        assertEquals(Trouble.Code.ReadOnly, throws<Trouble> { library.save(opened.card.id, text, opened.version) }.code)
        return Rescue(opened.card, text, opened.text, opened.version).also { library.rescue(it) }
    }

    /** 编辑器打开一篇以后做的事：有底稿就从底稿接着写，再照常存。 */
    private suspend fun Desk.goOn(opened: OpenedDoc): String {
        val rescue = assertNotNull(opened.rescue)
        val id = opened.card.id
        var text = rescue.text
        var (base, version) = rescue.base to rescue.version
        while (true) {
            val result = library.save(id, text, version)
            if (result !is SaveResult.ChangedOnDisk) break
            when (val merged = Merge.text(base, text, result.text)) {
                is Merge.Result.Merged -> text = merged.text
                Merge.Result.Clash -> library.setAside(id, result.text)
            }
            base = result.text
            version = result.version
        }
        library.forgetRescue(id)
        return text
    }

    @Test
    fun 存不进去的留着重开以后接着写() = test {
        val desk = desk("会议/纪要.md" to "一、开场\n\n二、讨论\n\n三、散会\n")
        val one = desk.stuck("会议/纪要.md", "一、开场\n\n二、讨论了很久\n\n三、散会\n")
        assertEquals(listOf(one), desk.library.rescues())
        desk.library.close()

        val again = Desk(desk.home, desk.folder, library(desk.home.root), desk.place)
        assertEquals(listOf(one), again.library.rescues())
        assertEquals("会议/纪要.md" to "纪要", again.library.rescues().single().let { it.path to it.name })
        // 还是写不进去的时候也看得到自己写的。
        assertEquals(one, again.library.open(one.id).rescue)
        again.library.setReadOnly(desk.place, false)
        // 这期间别处也改过，改的不是同一处。
        desk.folder.put("一、开场\n\n二、讨论\n\n三、散会了\n", "会议/纪要.md")
        val both = "一、开场\n\n二、讨论了很久\n\n三、散会了\n"
        assertEquals(both, again.goOn(again.library.resume(one)))
        assertEquals(both, desk.folder.text("会议/纪要.md"))
        assertTrue(again.library.rescues().isEmpty())
        assertNull(again.library.open(one.id).rescue)
        assertEquals(1, again.library.docs().size)
    }

    @Test
    fun 合不上的两份都在() = test {
        val desk = desk("茶.md" to "春茶\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        desk.library.setReadOnly(desk.place, false)
        desk.folder.put("秋茶二两\n", "茶.md")
        desk.goOn(desk.library.open(one.id))
        assertEquals("春茶一两\n", desk.folder.text("茶.md"))
        desk.library.refresh(desk.place)
        assertEquals(setOf("春茶一两\n", "秋茶二两\n"), desk.folder.all().values.toSet())
        assertTrue(desk.paths().any { "冲突" in it })
    }

    @Test
    fun 来源断开了就在能写的地方另写一篇() = test {
        val desk = desk("会议/纪要.md" to "开场\n")
        val one = desk.stuck("会议/纪要.md", "开场，讨论\n")
        desk.library.remove(desk.place)
        assertEquals("没有能写的来源，先添加一个文件夹", throws<Trouble> { desk.library.resume(one) }.message)
        assertEquals(1, desk.library.rescues().size)
        // 头一个只看不改，第二个文件夹没了，轮到第三个。
        val (locked, lost, own) = Triple(scratch(), scratch(), scratch())
        desk.library.setReadOnly(desk.library.addFolder(locked.root.path, "只看").id, true)
        desk.library.addFolder(lost.root.path, "没了")
        lost.root.deleteRecursively()
        val place = desk.library.addFolder(own.root.path, "能写").id
        val opened = desk.library.resume(one)
        assertEquals(Triple(place, "纪要.md", "开场，讨论\n"), Triple(opened.card.place, opened.card.path, opened.text))
        assertNull(opened.rescue)
        assertEquals("开场，讨论\n", own.text("纪要.md"))
        assertTrue(desk.library.rescues().isEmpty())
        assertEquals("开场\n", desk.folder.text("会议/纪要.md"))
    }

    @Test
    fun 说好放在哪里就放在哪里() = test {
        val desk = desk("茶.md" to "春茶\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        assertEquals(Trouble.Code.ReadOnly, throws<Trouble> { desk.library.rebuild(one, desk.place) }.code)
        val (first, second) = desk.library.addOwn("随手记").id to desk.library.addOwn("备用").id
        val card = desk.library.rebuild(one, second)
        assertEquals(second to "茶.md", card.place to card.path)
        assertTrue(first != second && desk.library.rescues().isEmpty())
    }

    @Test
    fun 点的时候手上那份旧了就用留着的() = test {
        val desk = desk("茶.md" to "春茶\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        // 书架还没来得及换上新的，人已经点了下去。
        desk.library.rescue(one.copy(text = "春茶一两，明前\n", date = one.date.plusSeconds(1)))
        desk.library.remove(desk.place)
        desk.library.addOwn("随手记")
        assertEquals("春茶一两，明前\n", desk.library.resume(one).text)
        assertTrue(desk.library.rescues().isEmpty())
    }

    @Test
    fun 另存的这会儿又留了新的就不删() = test {
        val desk = desk("茶.md" to "春茶\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        val own = desk.library.addOwn("随手记").id
        val newer = one.copy(text = "春茶二两\n", date = one.date.plusSeconds(1))
        desk.library.rescue(newer)
        val card = desk.library.rebuild(one, own)
        assertEquals("春茶一两\n", desk.library.open(card.id).text)
        assertEquals(listOf(newer), desk.library.rescues(), "后来写的还没有别的地方放着")
    }

    @Test
    fun 那一篇看不懂了也拿得到自己写的() = test {
        val desk = desk("茶.md" to "春茶\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        desk.library.setReadOnly(desk.place, false)
        desk.folder.put(byteArrayOf(0, 1, 2, 0, -1), "茶.md")
        assertEquals(Trouble.Code.Unreadable, throws<Trouble> { desk.library.open(one.id) }.code)
        val opened = desk.library.resume(one)
        assertEquals("茶 2.md" to "春茶一两\n", opened.card.path to opened.text)
        assertTrue(desk.library.rescues().isEmpty())
    }

    @Test
    fun 磁盘上已经是这些字就不用留了() = test {
        val desk = desk("茶.md" to "春茶\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        desk.folder.put("春茶一两\n", "茶.md")
        assertNull(desk.library.open(one.id).rescue)
        assertTrue(desk.library.rescues().isEmpty())
    }

    @Test
    fun 同一篇只留最后一份() = test {
        val desk = desk("茶.md" to "春茶\n", "酒.md" to "黄酒\n")
        val one = desk.stuck("茶.md", "春茶一两\n")
        val two = one.copy(text = "春茶二两\n", date = one.date.plusSeconds(1))
        desk.library.rescue(two)
        val other = desk.library.open(desk.card("酒.md").id).let { Rescue(it.card, "白酒\n", it.text, it.version, one.date.plusSeconds(2)) }
        desk.library.rescue(other)
        assertEquals(listOf(other, two), desk.library.rescues(), "最近写的在前")
        assertEquals(setOf("${one.id}.json", "${other.id}.json"), desk.home.file("drafts").list()!!.toSet())
        desk.library.forgetRescue(one.id)
        desk.library.forgetRescue(one.id)
        assertEquals(listOf("${other.id}.json"), desk.home.file("drafts").list()!!.toList())
    }

    @Test
    fun 什么字都原样留得住() = test {
        val home = scratch()
        val text = "引号\"和\\反斜杠\\\\n\n\r\n\t😀 e\u0301 \u0000\u001b\u2028 </script> ${"长".repeat(5_000)}"
        val one = Rescue(UUID.randomUUID(), UUID.randomUUID(), "甲\"乙/丙.md", "名\\字", text, "", "v1", Instant.parse("2026-12-23T08:00:00.123456789Z"))
        library(home.root).also { it.rescue(one) }.close()
        home.put("{\"id\": \"断了", "drafts/${UUID.randomUUID()}.json")
        home.put("半截", "drafts/${Tree.DRAFT}旧")
        assertEquals(listOf(one), library(home.root).rescues(), "别的坏了不碍事")
        val plain = JSONObject(assertNotNull(home.text("drafts/${one.id}.json")))
        assertEquals(setOf("id", "place", "path", "name", "text", "base", "version", "date"), plain.keySet())
        assertEquals(text, plain["text"])
    }

    @Test
    fun 底稿也留不下的说出来() = test {
        val home = scratch()
        home.put("不是文件夹", "drafts")
        val library = library(home.root)
        assertTrue(library.rescues().isEmpty())
        val one = Rescue(UUID.randomUUID(), UUID.randomUUID(), "茶.md", "茶", "春茶", "", "v1", Instant.now())
        assertIs<Trouble>(throws<Trouble> { library.rescue(one) })
        assertTrue(library.rescues().isEmpty(), "没留下的不能说留下了")
    }
}
