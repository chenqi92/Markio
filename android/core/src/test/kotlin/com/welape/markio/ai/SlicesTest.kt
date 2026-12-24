package com.welape.markio.ai

import com.welape.markio.text.Compare
import com.welape.markio.text.Compare.Piece.Kind
import com.welape.markio.text.Edits
import com.welape.markio.text.Span
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

class SlicesTest {
    @Test fun 切开的接起来还是原样() {
        val text = (1..60).joinToString("\n\n") { at -> if (at % 10 == 0) "```kotlin\nval a = $at\n\n\nval b = 2\n```" else if (at % 7 == 0) "- 甲$at\n\n  甲的第二段\n- 乙" else "第 $at 段，" + "说的是一件不大不小的事。".repeat(6) }
        val whole = Slices(text)
        assertTrue(whole.closed.size > 3 && whole.all.all { it.length < 3_000 })
        assertEquals(text, whole.all.joinToString("\n\n"))
        assertTrue(whole.all.all { part -> part.lines().count { it.startsWith("```") } % 2 == 0 }, "没有从代码中间切开")
        assertTrue(whole.all.none { it.startsWith(" ") })
        // 一个字一个字地长，结果一样，定下来的不再变。
        val slow = Slices()
        var last = emptyList<String>()
        for (unit in text) { slow.add("$unit"); assertEquals(last, slow.closed.take(last.size)); last = slow.closed }
        assertEquals(text, slow.all.joinToString("\n\n"))
        assertEquals(listOf("甲"), Slices("\n\n甲\n\n").all)
        assertEquals(emptyList(), Slices("\n").all)
        // 一整块代码再长也不切。
        assertEquals(1, Slices("```\n" + "一行\n\n".repeat(3_000) + "```").all.size)
    }

    @Test fun 一段特别长的在句子后面切() {
        val line = "春天喝**绿茶。不要红茶**，水温（八十度。左右）就好。*要紧*的接着说[一句。话](https://a.b)。".repeat(200)
        val whole = Slices("前言。\n\n$line\n\n后记。")
        assertTrue(whole.all.size > 5 && whole.all.all { it.length < 1_500 }, "${whole.all.map { it.length }}")
        assertEquals("前言。${line}后记。", whole.all.joinToString("").replace("\n", ""))
        assertTrue(whole.all.all { part -> part.count { it == '*' } % 6 == 0 && part.count { it == '（' } == part.count { it == '）' } && part.count { it == '[' } == part.count { it == ']' } }, "没有从加粗、括号和链接中间切开")
        val slow = Slices()
        for (unit in "前言。\n\n$line\n\n后记。") slow.add("$unit")
        assertEquals(whole.all, slow.all)
        // 切开以后不能变成别的东西：编号、列表、标题。
        assertTrue(Slices("甲乙丙丁。1. 不是列表。# 也不是标题。".repeat(300)).all.drop(1).all { it.first().isLetter() })
        // 列表、引用和表格里的长行不切，切了就散架。
        for (sign in listOf("- ", "> ", "| ")) assertEquals(1, Slices(sign + "一句话。".repeat(1_000)).all.size)
    }

    @Test fun 旧的新的并在一起看() {
        val pieces = Compare.merged("水温八十，茶要好喝。\n第二行\n", "水温八十五，茶要好喝。\n第二行\n")
        assertEquals("第二行\n", pieces.last().text.takeLast(4))
        assertEquals("水温八十，茶要好喝。\n第二行\n", pieces.filter { it.kind != Kind.NEW }.joinToString("") { it.text })
        assertEquals("水温八十五，茶要好喝。\n第二行\n", pieces.filter { it.kind != Kind.GONE }.joinToString("") { it.text })
        assertTrue(pieces.any { it.kind == Kind.NEW && "五" in it.text } && pieces.count { it.kind == Kind.SAME } >= 1)
        assertEquals(listOf(Kind.GONE, Kind.NEW), Compare.merged("完全是另一句话", "Totally different words here").map { it.kind })
        assertEquals(listOf(Kind.SAME), Compare.merged("一样\n", "一样\n").map { it.kind })
        assertEquals(listOf(Kind.NEW), Compare.merged("", "新的").map { it.kind })
    }

    @Test fun 放到光标处() {
        fun put(text: String, at: Int) = Edits.apply(listOf(Aim.insert("新\n", text, Span.at(at))), text)
        assertEquals("新", put("", 0))
        assertEquals("甲\n\n新\n\n乙", put("甲\n\n\n\n乙", 3))
        assertEquals("甲乙\n\n新\n\n丙", put("甲乙\n\n丙", 1))
        assertEquals("甲\n\n新", put("甲\n", 2))
        assertEquals(Span(0, 1), Aim.passage("甲\n\n", 3))
    }
}
