package com.welape.markio.library

import com.welape.markio.text.TextCodec
import com.welape.markio.text.analyze
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** 标题换了说法，指着它的链接一起换：先看，再改，能撤销，别人改过的不盖。 */
class HeadingTest : Bench() {
    private val files = mapOf(
        "茶.md" to "# 茶\n\n## 水温\n\n见 [[#水温]]\n", "笔记.md" to "甲\n[[茶#水温]] [乙](茶.md#水温)\n",
        "旧/茶.md" to "# 茶\n\n## 水温\n\n[[#水温]]\n", "别的.md" to "[[茶#茶]] `[[茶#水温]]`\n",
    )

    private suspend fun tea() = desk(*files.toList().toTypedArray())

    @Test
    fun 先看再改一次撤销() = test {
        val desk = tea()
        val plan = desk.library.retitling(desk.card("茶.md").id, 1, "冲泡的水温")
        assertTrue(plan.files.map { it.path } == listOf("茶.md", "笔记.md") && plan.links == 3 && plan.left.isEmpty())
        assertEquals(listOf(true, false), plan.files[0].lines.map { it.isHeading })
        assertEquals(listOf(2 to "冲泡的水温", 2 to "冲泡的水温"), plan.files[1].lines.map { it.hit.line to it.new })
        // 只是看，一个字节都没动。
        assertEquals(files, desk.folder.all())
        val report = desk.library.retitle(plan)
        assertTrue(report.changed.map { it.path } == listOf("茶.md", "笔记.md") && report.skipped.isEmpty() && report.count == 4)
        val done = files + mapOf("茶.md" to "# 茶\n\n## 冲泡的水温\n\n见 [[#冲泡的水温]]\n", "笔记.md" to "甲\n[[茶#冲泡的水温]] [乙](茶.md#冲泡的水温)\n")
        assertEquals(done, desk.folder.all())
        val back = desk.library.undo(report)
        assertTrue(back.skipped.isEmpty() && desk.folder.all() == files)
        desk.library.undo(back)
        assertEquals(done, desk.folder.all())
    }

    /** 在正文里直接改了标题，存好以后再来问。 */
    @Test
    fun 已经改好的标题也问得到() = test {
        val desk = tea()
        val id = desk.card("茶.md").id
        val opened = desk.library.open(id)
        val before = analyze(opened.text).headings
        desk.library.save(id, opened.text.replace("## 水温", "## 热水"), opened.version)
        val plan = desk.library.retitling(id, before)
        assertTrue(plan.links == 3 && plan.files.flatMap { it.lines }.none { it.isHeading })
        desk.library.retitle(plan, setOf(plan.files[1].lines[1].id))
        assertEquals("甲\n[[茶#热水]] [乙](茶.md#水温)\n", desk.folder.text("笔记.md"))
        // 改了两个标题，认不出谁是谁。
        val now = desk.library.open(id)
        desk.library.save(id, "# 茶叶\n\n## 冷水\n", now.version)
        assertEquals(emptyList(), desk.library.retitling(id, analyze(now.text).headings).files)
    }

    @Test
    fun 看过以后又变了的不动() = test {
        val desk = tea()
        val id = desk.card("茶.md").id
        var plan = desk.library.retitling(id, 1, "热水")
        desk.folder.put("别人写的\n[[茶#水温]]\n", "笔记.md")
        var report = desk.library.retitle(plan)
        assertEquals(listOf("茶.md") to listOf("笔记.md"), report.changed.map { it.path } to report.skipped.map { it.path })
        assertEquals("别人写的\n[[茶#水温]]\n", desk.folder.text("笔记.md"))
        // 标题在的那一篇变了，别的也一处都不动。
        desk.library.undo(report)
        plan = desk.library.retitling(id, 1, "热水")
        desk.folder.put("# 茶\n\n别人写的\n\n## 水温\n", "茶.md")
        report = desk.library.retitle(plan)
        assertEquals(emptyList<String>() to listOf("茶.md"), report.changed.map { it.path } to report.skipped.map { it.path })
        assertEquals("别人写的\n[[茶#水温]]\n", desk.folder.text("笔记.md"))
        // 撤销的时候，后来又改过的留着。
        report = desk.library.retitle(desk.library.retitling(id, 1, "热水"))
        desk.folder.put("后来写的 [[茶#热水]]\n", "笔记.md")
        assertEquals(listOf("笔记.md"), desk.library.undo(report).skipped.map { it.path })
        assertEquals("后来写的 [[茶#热水]]\n", desk.folder.text("笔记.md"))
    }

    @Test
    fun 编码和换行都照旧() = test {
        val desk = desk("茶.md" to "# 水温\n")
        val encodings = TextCodec.Encoding.entries
        for (encoding in encodings) desk.folder.put(TextCodec.encode("甲\r\n[[茶#水温]]\n乙", encoding), "${encoding.code}.md")
        desk.library.refresh(desk.place)
        val report = desk.library.retitle(desk.library.retitling(desk.card("茶.md").id, 0, "热水"))
        assertTrue(report.changed.size == 6 && report.skipped.isEmpty())
        for (encoding in encodings) assertEquals(TextCodec.encode("甲\r\n[[茶#热水]]\n乙", encoding).toList(), desk.folder.file("${encoding.code}.md").readBytes().toList(), encoding.title)
    }

    @Test
    fun 改不了的说得清楚() = test {
        val desk = tea()
        val id = desk.card("茶.md").id
        assertEquals(Trouble.Code.InvalidName, reason { desk.library.retitling(id, 1, " ") }.code)
        assertEquals("这个标题已经不在了", reason { desk.library.retitling(id, 9, "热水") }.message)
        val opened = desk.library.open(desk.card("笔记.md").id)
        desk.library.rescue(Rescue(opened.card, "没存进去\n", opened.text, opened.version))
        assertEquals(listOf("笔记.md" to "还有没存进去的字"), desk.library.retitling(id, 1, "热水").left.map { it.path to it.why })
        desk.library.setReadOnly(desk.place, true)
        assertEquals(Trouble.Code.ReadOnly, reason { desk.library.retitling(id, 1, "热水") }.code)
        assertEquals(files, desk.folder.all())
    }
}
