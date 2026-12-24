package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

class PlainTest {
    private fun shape(document: Document): List<String> = document.chunks.mapIndexed { index, chunk ->
        "${document.starts[index]} ${chunk.length} ${chunk.nodes} ${chunk.links} ${chunk.names} ${chunk.pool.string().quoted()} ${chunk.definitions} ${chunk.strays} ${chunk.front}"
    }

    @Test fun 几处一起改_只重算碰到的几块_结果和从头解析一样() {
        val dice = Dice(300)
        repeat(900) {
            val document = Document(dice.scramble(90))
            repeat(10) {
                val old = document.string()
                val patches = dice.patches(old, 12) { scramble(if (chance(0.8)) 2 else 6) }
                document.edit(patches)
                val want = shape(Document(document.string()))
                val got = shape(document)
                if (got != want) assertEquals(want.joinToString("\n"), got.joinToString("\n"), "${old.quoted()} 改了 $patches")
            }
        }
    }

    @Test fun 隔得远的几处_中间的块原样接着用() {
        val document = Document((0 until 200).joinToString("\n") { "## 第 $it 节\n\n一段话。\n" })
        val before = document.chunks
        val places = listOf(3, 900, 1800).map { document.starts[document.starts.lastAt(it)] + 1 }
        document.edit(places.map { Step.Patch(it, "", "茶") })
        assertEquals(before.size, document.chunks.size)
        assertTrue(document.chunks.count { chunk -> before.any { it === chunk } } >= before.size - 9)
    }

    @Test fun 一起改算一步_撤销重做光标都放回原处() {
        for (isPlain in listOf(false, true)) {
            val draft = Draft("甲\n\n乙\n\n丙\n", isPlain)
            val change = TextChange(listOf(TextEdit(Span(6, 7), ""), TextEdit(Span(0, 1), "一二")), listOf(Span.at(2), Span.at(7)))
            draft.edit(change, listOf(Span(0, 1), Span(6, 7)))
            assertEquals("一二\n\n乙\n\n\n", draft.text)
            assertEquals(TextChange(listOf(TextEdit(Span.at(7), "丙"), TextEdit(Span(0, 2), "甲")), listOf(Span(0, 1), Span(6, 7))), draft.undo())
            assertEquals(change.carets, draft.redo()?.carets)
            assertEquals("一二\n\n乙\n\n\n", draft.text)
            assertTrue(draft.undo() != null && !draft.canUndo && draft.text == "甲\n\n乙\n\n丙\n")
        }
    }

    @Test fun 几个光标连着打的字算一步() {
        val draft = Draft("a\nb\n", isPlain = true)
        var carets = Carets.of(listOf(Span.at(1), Span.at(3)))
        var now = 100.0
        draft.clock = { now }
        for (letter in listOf("(", "x", "y")) {
            now += 0.2
            carets = draft.act(CaretAction.Type(letter), carets).carets
        }
        carets = draft.act(CaretAction.Delete(CaretStep.LEFT), carets).carets
        assertEquals("a(x)\nb(x)\n", draft.text)
        assertEquals(listOf(Span.at(1), Span.at(3)), draft.undo()?.carets)
        assertTrue(draft.text == "a\nb\n" && !draft.canUndo)
        assertEquals(listOf(Span.at(3), Span.at(8)), draft.redo()?.carets)
        assertEquals("a(x)\nb(x)\n", draft.text)
        now += 0.2
        draft.act(CaretAction.Paste("z"), carets)
        assertTrue(draft.undo() != null && draft.text == "a(x)\nb(x)\n", "粘贴另算一步")
    }

    @Test fun 不涂也不管加粗_只管回车和成对() {
        val draft = Draft("  # 茶\n(", isPlain = true)
        assertTrue(draft.isPlain && draft.paint(0, Span.at(0)).lines.isEmpty() && draft.paintedLines(Span(0, 5)).isEmpty() && draft.looks(Span(0, 5)).isEmpty())
        assertNull(draft.press(TextKey.Strong, Span(2, 3)))
        assertNull(draft.press(TextKey.Backspace, Span.at(7)))
        assertEquals(TextChange(listOf(TextEdit(Span.at(5), "\n  ")), Span.at(8)), draft.press(TextKey.Enter, Span.at(5)))
        draft.edit(Span.at(10), ")")
        assertEquals(TextChange(listOf(TextEdit(Span(9, 11), "")), Span.at(9)), draft.press(TextKey.Backspace, Span.at(10)))
        assertEquals("  # 茶\n  \n", draft.text)
    }

    /** 每一步的文字、行号都和从头来的一样，撤销到底回到原来。 */
    @Test fun 随便改随便撤() {
        val dice = Dice(51)
        repeat(300) { round ->
            val start = dice.scramble(30)
            val draft = Draft(start, isPlain = round % 3 > 0)
            var text = start
            var carets = dice.carets(text)
            repeat(20) {
                if (dice.chance(0.3)) carets = dice.carets(text)
                val change = when (dice.roll(0..6)) {
                    0 -> {
                        val from = dice.edge(text)
                        val edit = TextEdit(Span(from, dice.edge(text, from, from + 4)), dice.scramble(2))
                        draft.edit(edit.range, edit.text)
                        TextChange(listOf(edit))
                    }
                    1 -> TextChange(dice.patches(text, 5) { scramble(2) }.asReversed().map { TextEdit(Span(it.at, it.end), it.new) }).also { draft.edit(it) }
                    2 -> draft.undo()
                    3 -> draft.redo()
                    else -> {
                        val step = CaretStep.entries[dice.roll(CaretStep.entries.indices)]
                        val actions = listOf(
                            CaretAction.Move(step), CaretAction.Select(step), CaretAction.Delete(step), CaretAction.AddBelow, CaretAction.Next, CaretAction.All,
                            CaretAction.Type("茶"), CaretAction.Type("("), CaretAction.Type("\""), CaretAction.Enter, CaretAction.Paste("a\nb"), CaretAction.Tab, CaretAction.BackTab,
                        )
                        draft.act(actions[dice.roll(actions.indices)], carets).also { carets = it.carets }.change
                    }
                }
                text = text.with(change?.edits.orEmpty())
                assertEquals(text, draft.units.string())
                // 有时取一次整篇，行号也是，有时才用到。
                if (dice.chance(0.5)) assertEquals(text, draft.text)
                if (dice.chance(0.5)) assertEquals(LineIndex(Units(text)), draft.lines)
                if (change != null && change.edits.isNotEmpty()) carets = if (change.carets.isEmpty()) dice.carets(text) else Carets.of(change.carets)
            }
            while (draft.undo() != null) Unit
            assertEquals(start, draft.text)
        }
    }

    /** 长文先画看得见的，剩下的慢慢取；中间改了字也不能画错。 */
    @Test fun 先画一段_和整篇画的一样() {
        val dice = Dice(9)
        repeat(400) {
            val text = dice.scramble(60)
            val draft = Draft(text)
            val whole = Draft(text).paint(0, null).lines
            val from = dice.edge(text)
            val first = Span(from, dice.edge(text, from))
            val want = whole.filter { it.range.start <= first.end && it.range.end >= first.start }
            val got = draft.paint(0, null, first).lines
            assertTrue(want.filter { it.range.start < first.end && it.range.end > first.start }.all { it in got }, text.quoted())
            assertTrue(got.all { it in whole })
            assertEquals(whole, draft.paintedLines(Span(0, text.length)))
            assertEquals(whole.filter { it in got }, draft.looks(first).map { line -> whole.first { it.range == line.range } })
        }
    }

    @Test fun 只画过一段就接着写_给出来的盖得住变了的() {
        val dice = Dice(19)
        repeat(500) {
            val draft = Draft(dice.scramble(60))
            val from = dice.edge(draft.text)
            // 界面上先画了一段，别的都还没有样子。
            val shown = HashMap<Int, PaintLine>()
            val first = draft.paint(0, null, Span(from, dice.edge(draft.text, from, from + 10)))
            var known = first.lines
            var ticket = first.ticket
            repeat(6) {
                val at = dice.edge(draft.text)
                val range = Span(at, dice.edge(draft.text, at, at + 5))
                val new = dice.scramble(2)
                draft.edit(range, new)
                val shift = new.length - range.length
                // 没碰到的跟着挪，碰到的不算画过。
                known = known.mapNotNull { line -> if (line.range.end < range.start) line else if (line.range.start > range.end) line.shifted(shift) else null }
                val paint = draft.paint(ticket, null)
                ticket = paint.ticket
                shown.clear()
                for (line in known + paint.lines) shown[line.range.start] = line
                val whole = Draft(draft.text).paint(0, null).lines.associateBy { it.range.start }
                for (line in shown.values) if (line in paint.lines || whole[line.range.start]?.range == line.range) assertEquals(whole[line.range.start], line, draft.text.quoted())
                known = shown.values.filter { it == whole[it.range.start] }
            }
        }
    }

    @Test fun 切成两半的字() {
        val draft = Draft("a🍵茶🍵b", isPlain = true)
        for ((range, new) in listOf(Span(1, 2) to "x", Span.at(4) to "水", Span(0, 1) to "", Span(4, 5) to "🍵")) {
            draft.edit(range, new)
            assertEquals(draft.units.string(), draft.text)
        }
        while (draft.undo() != null) assertEquals(draft.units.string(), draft.text)
        assertEquals("a🍵茶🍵b", draft.text)
    }

    @Test fun 代码分颜色() {
        val inks = SourceInk.runs(Units("let a = 1 // \"茶\"\nlet b = \"x\"\n"), "swift").map { it.range to (it.kind as PaintRun.Kind.Ink).ink }
        assertEquals(
            listOf(
                Span(0, 3) to CodeInk.KEYWORD, Span(8, 9) to CodeInk.NUMBER, Span(10, 16) to CodeInk.COMMENT, Span(17, 20) to CodeInk.KEYWORD, Span(25, 28) to CodeInk.STRING,
            ),
            inks,
        )
        assertEquals("yaml", SourceInk.language("甲/config.YAML"))
        assertEquals("dockerfile", SourceInk.language("Dockerfile"))
        assertNull(SourceInk.language("a.txt"))
        assertNull(SourceInk.language(".swift.md"))
        val lines = Draft("> ```js\n> const a = `x\n> y`\n> ```\n").paint(0, null).lines
        assertEquals(listOf(Span(10, 15) to CodeInk.KEYWORD, Span(20, 22) to CodeInk.STRING), lines[1].runs.map { it.range to (it.kind as PaintRun.Kind.Ink).ink })
        assertEquals(listOf(Span(25, 27) to CodeInk.STRING), lines[2].runs.map { it.range to (it.kind as PaintRun.Kind.Ink).ink }, "跨行的一行一段")
    }

    @Test fun 每门语言随便给什么都不出界() {
        val dice = Dice(3)
        val names = listOf("swift", "kt", "py", "sh", "sql", "css", "html", "json", "yaml", "diff", "lua", "hs", "rb", "docker")
        repeat(1500) {
            val text = dice.scramble(20)
            for (name in names) {
                val runs = SourceInk.runs(Units(text), name)
                assertTrue(runs.all { !it.range.isEmpty && it.range.end <= text.length } && runs.zipWithNext().all { (one, next) -> one.range.end <= next.range.start }, "$name ${text.quoted()}")
            }
        }
    }
}
