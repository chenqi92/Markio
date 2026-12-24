package com.welape.markio.text

import java.util.concurrent.CancellationException
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertNotEquals
import kotlin.test.assertTrue

/** `dialect/lines.json`：切成行、行工具、折叠。 */
class LineTest {
    private val all = cases("lines.json", setOf("text", "lines", "folds", "language", "do", "result"))
    private val wrong = ArrayList<String>()

    private fun check(name: String, want: Any?, got: Any?) {
        if (want != got) wrong.add("$name：$got，应该是 $want")
    }

    private fun report() = assertEquals("", wrong.joinToString("\n\n"))

    @Test fun 切成行() {
        for (item in all) {
            if ("lines" !in item) continue
            val text = item.text("text")
            val index = LineIndex(Units(text))
            check(item.name, item["lines"], (0 until index.count).map { text.cut(index.range(it)) })
            for (line in 0 until index.count) {
                check(item.name, line, index.line(index.start(line)))
                for (at in index.range(line).let { it.start until it.end }) check(item.name, line, index.line(at))
            }
            check(item.name, index.count - 1, index.line(text.length))
        }
        report()
    }

    @Test fun 行工具() {
        for (item in all) {
            if ("do" !in item) continue
            val from = Marked.carets(item.text("text"))
            val tool = LineTool.entries.first { it.code == item.text("do") }
            val change = tool.change(Units(from.text), from.ranges, item["language"] as String?)
            if (item["result"] == null || change == null) {
                check(item.name, item["result"], change)
                continue
            }
            val draft = Draft(from.text, isPlain = true)
            draft.edit(change, from.ranges)
            check(item.name, item["result"], Marked.putCarets(change.carets.map { Caret(it.start, it.end) }, draft.text))
            check(item.name, from.ranges, draft.undo()?.carets)
            check(item.name, from.text, draft.text)
        }
        report()
    }

    @Test fun 折叠() {
        for (item in all) {
            if ("folds" !in item) continue
            val units = Units(item.text("text"))
            check(item.name, item["folds"], Folding.all(units, LineIndex(units), item["language"] as String?).map { fold -> listOf(fold.line, fold.first, fold.last).map { it.toDouble() } })
        }
        report()
    }

    @Test fun 每样工具都有用例() {
        assertEquals(emptyList(), LineTool.entries.map { it.code } - all.mapNotNull { it["do"] as String? }.toSet())
    }

    /** 表情、带附标的字母、`\r\n` 都是一个字，哪样工具用完光标都不该停在它们中间。 */
    @Test fun 光标总在字和字之间() {
        val dice = Dice(47)
        val pieces = listOf("a", "bb", "ß", "é", "e\u0301", "🚀", "👩‍🚀", "🇨🇳", "茶", " ", "\t", "7", "\n", "\n", "\r\n")
        fun edges(text: String) = Graphemes.split(text).runningFold(0) { at, one -> at + one.length }.toSet()
        repeat(3000) {
            val text = (0 until dice.roll(1..14)).joinToString("") { pieces[dice.roll(pieces.indices)] }
            val spots = edges(text).toList()
            val carets = List(dice.roll(1..3)) { spots[dice.roll(spots.indices)] }.distinct().sorted().map(Span::at)
            for (tool in LineTool.entries) {
                val change = tool.change(Units(text), carets) ?: continue
                val draft = Draft(text, isPlain = true)
                draft.edit(change, carets)
                val good = edges(draft.text)
                for (caret in change.carets) assertTrue(caret.start in good && caret.end in good, "${tool.code}：“$text” $carets 成了 “${draft.text}” $caret")
            }
        }
    }

    /** 改几处以后跟着改出来的，和从头算的一样。 */
    @Test fun 改过以后行号还对得上() {
        val dice = Dice(31)
        val pieces = listOf("a", "茶", "\n", "\r", "\r\n", "\n\n", "\r\r\n", "🍵")
        fun pick(most: Int) = (0 until dice.roll(0..most)).joinToString("") { pieces[dice.roll(pieces.indices)] }
        repeat(1500) {
            val list = CharList(pick(20))
            val index = LineIndex(list.view())
            repeat(8) {
                val before = list.string()
                val patches = dice.patches(before, 4) { pick(3) }
                list.splice(patches)
                assertEquals(patches.asReversed().fold(before) { text, patch -> text.replaceRange(patch.at, patch.end, patch.new) }, list.string())
                index.edit(patches.map { LineIndex.Change(Span(it.at, it.end), it.new.length) }, list.view())
                assertEquals(LineIndex(list.view()), index, list.string().quoted())
            }
        }
    }

    @Test fun 取消了马上停() {
        val text = Units((0 until 20_000).joinToString("") { "${it * 7919 % 20_000}\n" })
        val lines = LineIndex(text)
        for (tool in listOf(LineTool.SORT, LineTool.SORT_NUMBER, LineTool.UNIQUE, LineTool.UPPER)) {
            assertFailsWith<CancellationException>("$tool") { tool.change(text, listOf(Span.at(0))) { throw CancellationException() } }
        }
        for (language in listOf(null, "md")) assertFailsWith<CancellationException> { Folding.all(text, lines, language) { throw CancellationException() } }
    }

    @Test fun 随便用工具都不会改坏() {
        val dice = Dice(41)
        repeat(300) {
            val text = dice.scramble(16)
            if (text.isEmpty()) return@repeat
            val carets = dice.carets(text).ranges
            for (tool in LineTool.entries) {
                val change = tool.change(Units(text), carets, "swift") ?: continue
                val name = "$tool ${text.quoted()} $carets"
                assertTrue(change.edits.zipWithNext().all { (one, next) -> next.range.end <= one.range.start }, name)
                val new = text.with(change.edits)
                // 两行一样的换了位置，只有光标挪了。
                if (tool != LineTool.MOVE_UP && tool != LineTool.MOVE_DOWN) assertNotEquals(text, new, name)
                assertTrue(change.carets.all { new.isEdge(it.start) && new.isEdge(it.end) }, name)
                // 挪来挪去的，字一个不少，结尾有没有换行也不变。
                if (tool in setOf(LineTool.MOVE_UP, LineTool.MOVE_DOWN, LineTool.SORT, LineTool.SORT_DOWN, LineTool.SORT_NUMBER, LineTool.SORT_LENGTH, LineTool.REVERSE)) {
                    assertEquals(text.toList().sorted(), new.toList().sorted(), name)
                }
                // 空行排到最后的除外：没有字的一行前面总有一个换行。
                val units = Units(text)
                val index = LineIndex(units)
                val hasBlank = (0 until index.count - if (text.last().isNewline) 1 else 0).any { text.cut(index.range(it)).isBlank() }
                if (new.isNotEmpty() && !hasBlank) assertEquals(text.last().isNewline, new.last().isNewline, name)
            }
        }
    }
}
