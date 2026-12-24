package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** `dialect/carets.json`：几个光标一起写。 */
class CaretTest {
    private val wrong = ArrayList<String>()

    private fun check(name: String, want: Any?, got: Any?) {
        if (want != got) wrong.add("$name：$got，应该是 $want")
    }

    private fun step(name: Any?) = CaretStep.entries.first { it.code == name }

    /** 只有名字的写成文字，带内容的写成 `{"名字": 内容}`。 */
    private fun action(value: Any?): CaretAction {
        val plain = mapOf(
            "enter" to CaretAction.Enter, "tab" to CaretAction.Tab, "back_tab" to CaretAction.BackTab, "add_above" to CaretAction.AddAbove, "add_below" to CaretAction.AddBelow,
            "next" to CaretAction.Next, "all" to CaretAction.All, "split" to CaretAction.Split, "single" to CaretAction.Single, "everything" to CaretAction.Everything,
        )
        if (value is String) return plain[value] ?: CaretAction.Move(step(value))
        val (name, what) = fieldsOf(value).entries.single()
        return when (name) {
            "type" -> CaretAction.Type(what as String)
            "paste" -> CaretAction.Paste(what as String)
            "delete" -> CaretAction.Delete(step(what))
            "select" -> CaretAction.Select(step(what))
            "column" -> (what as List<*>).map { (it as Double).toInt() }.let { (line, column, toLine, toColumn) -> CaretAction.Column(line, column, toLine, toColumn) }
            else -> error("不认识的动作 $name")
        }
    }

    @Test fun 每条用例() {
        for (item in cases("carets.json", setOf("text", "language", "do", "result"))) {
            val from = Marked.carets(item.text("text"))
            val language = item["language"] as String?
            val actions = item["do"].let { if (it is List<*>) it else listOf(it) }.map(::action)
            val start = Carets.of(from.carets, from.carets.size - 1)
            // Markdown 有没有语法树都一样。
            for (isPlain in if (language == "markdown") listOf(false, true) else listOf(true)) {
                if (isPlain && "代码块" in item.name) continue
                val draft = Draft(from.text, isPlain, language)
                var carets = start
                var screen = from.text
                var edits = 0
                for (action in actions) {
                    val done = draft.act(action, carets)
                    carets = done.carets
                    screen = screen.with(done.change.edits)
                    check(item.name, carets.ranges, done.change.carets)
                    if (done.change.edits.isNotEmpty()) edits++
                }
                check(item.name, item["result"], Marked.putCarets(carets.all, draft.text))
                check("${item.name}：给出去的改动和自己改的一样", draft.text, screen)
                check("${item.name}：没有改字的不算一步", edits > 0, draft.canUndo)
                if (edits == 0) continue
                // 撤销回到原来，重做回到做完，光标也都回去。
                val undone = generateSequence { draft.undo() }.last()
                check(item.name, from.text, draft.text)
                if (actions.size == 1) check(item.name, start.ranges, undone.carets)
                val redone = generateSequence { draft.redo() }.last()
                check(item.name, screen, draft.text)
                if (actions.size == 1) check(item.name, carets.ranges, redone.carets)
            }
        }
        assertEquals("", wrong.joinToString("\n\n"))
    }

    @Test fun 光标怎么动都不出界() {
        val dice = Dice(61)
        repeat(1200) {
            val text = dice.scramble(14)
            val units = Units(text)
            var carets = Carets.of(List(dice.roll(1..4)) { Span.at(dice.edge(text)) })
            repeat(8) {
                val step = CaretStep.entries[dice.roll(CaretStep.entries.indices)]
                val box = CaretAction.Column(dice.roll(0..4), dice.roll(0..6), dice.roll(0..4), dice.roll(0..6))
                val actions = listOf(
                    CaretAction.Move(step), CaretAction.Select(step), CaretAction.AddAbove, CaretAction.AddBelow, CaretAction.Next, CaretAction.All, CaretAction.Split, CaretAction.Single, box,
                )
                val done = carets.act(actions[dice.roll(actions.indices)], units)
                carets = done.carets
                assertTrue(done.change.edits.isEmpty())
                assertTrue(carets.main in carets.all.indices)
                assertTrue(carets.ranges.all { text.isEdge(it.start) && text.isEdge(it.end) }, "${text.quoted()} ${carets.ranges}")
                assertTrue(carets.ranges.zipWithNext().all { (one, next) -> one.end < next.start || one.end == next.start && !one.isEmpty && !next.isEmpty }, "${carets.ranges}")
            }
        }
    }

    @Test fun 文字改短了_留着的光标不出界() {
        val done = Carets.of(listOf(Span(2, 3), Span(9, 12))).act(CaretAction.Type("x"), Units("abc"))
        assertEquals(TextChange(listOf(TextEdit(Span(2, 3), "x")), Span.at(3)), done.change)
        val draft = Draft("- 茶", isPlain = true, language = "md")
        assertEquals(listOf(TextEdit(Span.at(3), "\n- ")), draft.act(CaretAction.Enter, Carets.of(listOf(Span.at(9)))).change.edits)
        assertEquals(listOf(TextEdit(Span(2, 3), "C")), LineTool.UPPER.change(Units("abc"), listOf(Span(2, 9)))?.edits)
    }

    @Test fun 第几列() {
        assertEquals(listOf(0, 2, 3, 4), (0..3).map { Columns.of(it, 0, Units("茶a\tb")) })
    }
}
