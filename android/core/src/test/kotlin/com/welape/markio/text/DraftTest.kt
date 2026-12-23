package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 时间由测试说了算的一篇。 */
private class Desk(text: String) {
    var now = 100.0
    val draft = Draft(text).also { it.clock = { now } }

    /** 一个字一个字地打，每个字隔 0.2 秒。 */
    fun type(words: String, at: Int) {
        var place = at
        for (letter in Graphemes.split(words)) {
            now += 0.2
            draft.edit(Span.at(place), letter)
            place += letter.length
        }
    }
}

class DraftTest {
    private fun change(start: Int, end: Int, text: String, caret: Int) = TextChange(listOf(TextEdit(Span(start, end), text)), Span.at(caret))

    @Test fun 连着打的字算一步() {
        val desk = Desk("茶")
        val draft = desk.draft
        assertTrue(!draft.canUndo && !draft.canRedo && draft.undo() == null && draft.redo() == null)
        desk.type("经之源😀", 1)
        assertEquals("茶经之源😀", draft.text)
        assertEquals(change(1, 6, "", 1), draft.undo())
        assertTrue(draft.text == "茶" && !draft.canUndo && draft.canRedo)
        assertEquals(change(1, 1, "经之源😀", 6), draft.redo())
        assertEquals("茶经之源😀", draft.text)
    }

    @Test fun 停下来_换了位置_按了键_都另起一步() {
        val desk = Desk("")
        val draft = desk.draft
        desk.type("甲乙", 0)
        desk.now += 1.5
        desk.type("丙", 2)
        desk.type("丁", 0)
        draft.press(TextKey.Enter, Span.at(4))
        desk.type("戊", 6)
        assertEquals("丁甲乙丙\n\n戊", draft.text)
        val seen = ArrayList<String>()
        while (draft.undo() != null) seen.add(draft.text)
        assertEquals(listOf("丁甲乙丙\n\n", "丁甲乙丙", "甲乙丙", "甲乙", ""), seen)
        while (draft.redo() != null) Unit
        assertEquals("丁甲乙丙\n\n戊", draft.text)
    }

    @Test fun 打字中间退格也在同一步里() {
        val desk = Desk("茶")
        desk.type("精", 1)
        desk.draft.edit(Span(1, 2), "")
        desk.type("经", 1)
        assertEquals("茶经", desk.draft.text)
        desk.draft.undo()
        assertTrue(desk.draft.text == "茶" && !desk.draft.canUndo)
    }

    @Test fun 撤销以后再写就没有重做了() {
        val desk = Desk("")
        desk.type("甲", 0)
        desk.draft.undo()
        desk.type("乙", 0)
        assertTrue(!desk.draft.canRedo && desk.draft.text == "乙")
    }

    @Test fun 整篇换掉只动不一样的地方() {
        val draft = Draft("甲\n\n乙\n\n丙\n")
        assertNull(draft.replace("甲\n\n乙\n\n丙\n"))
        assertFalse(draft.canUndo)
        val edits = draft.replace("甲一\n\n乙\n\n丙丁\n")?.edits
        assertEquals(listOf(TextEdit(Span.at(7), "丁"), TextEdit(Span.at(1), "一")), edits)
        assertEquals("甲一\n\n乙\n\n丙丁\n", draft.text)
        draft.undo()
        assertTrue(draft.text == "甲\n\n乙\n\n丙\n" && !draft.canUndo)
    }

    @Test fun 整篇换掉以后一字不差() {
        for ((old, new) in listOf("caf\u00e9" to "cafe\u0301", "a\r\nb" to "a\nb", "👩‍🚀" to "👩", "" to "茶", "茶" to "")) {
            val draft = Draft(old)
            assertTrue(draft.replace(new) != null && draft.text == new)
        }
    }

    @Test fun 出界的改动收回到文字里面() {
        val draft = Draft("茶")
        draft.edit(Span(-3, 0), "a")
        draft.edit(Span(2, 90), "b")
        assertEquals("a茶b", draft.text)
        assertNull(draft.press(TextKey.Enter, Span.at(9)))
        assertNull(Draft("😀").press(TextKey.Enter, Span.at(1)), "切开了一个字")
    }

    @Test fun 重音换了写法也算换了() {
        val draft = Draft("Caf\u00e9 茶\n")
        assertEquals(listOf(Span(3, 4)), draft.replace("Cafe\u0301 茶\n")?.edits?.map { it.range })
        assertEquals("Cafe\u0301 茶\n", draft.text)
        draft.undo()
        assertEquals("Caf\u00e9 茶\n", draft.text)
    }

    @Test fun 随便改随便换随便撤_文字一直对得上() {
        val dice = Dice(11)
        repeat(120) {
            val desk = Desk(dice.scramble(40))
            val draft = desk.draft
            var history = listOf(draft.text)
            var at = 0
            repeat(25) step@{
                val before = draft.text
                val change = when (dice.roll(0..5)) {
                    0, 1 -> {
                        val start = dice.edge(before)
                        val range = Span(start, dice.edge(before, start, start + 5))
                        val new = dice.scramble(3)
                        desk.now += 10
                        draft.edit(range, new)
                        if (range.isEmpty && new.isEmpty()) null else TextChange(listOf(TextEdit(range, new)))
                    }
                    2 -> draft.replace(dice.scramble(40))
                    3 -> draft.undo()?.also { at -= 2 }
                    4 -> draft.redo()
                    else -> draft.press(TextKey.Enter, Span.at(dice.edge(before)))?.takeIf { it.edits.isNotEmpty() }
                } ?: return@step
                assertEquals(before.with(change.edits), draft.text)
                at++
                if (history.getOrNull(at) != draft.text) history = history.subList(0, at) + draft.text
            }
            while (draft.undo() != null) Unit
            assertEquals(history[0], draft.text)
            while (draft.redo() != null) Unit
            assertTrue(draft.text == history.last() || at < history.size - 1)
        }
    }
}
