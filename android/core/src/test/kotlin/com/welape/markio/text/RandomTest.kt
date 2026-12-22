package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** 屏幕上每个字现在的样子。界面就是这么做的：先按原来的挪，再把给出来的几行重新涂。 */
private class Canvas(count: Int) {
    data class Dot(val line: PaintLine, val at: Int)

    val dots = ArrayList<Dot?>(List(count) { null })

    /** 新打的字先跟着前一个字的样子，和系统的文本控件一样。 */
    fun edit(range: Span, count: Int) {
        val near = if (range.start > 0) dots[range.start - 1] else null
        dots.subList(range.start, range.end).clear()
        dots.addAll(range.start, List(count) { near })
    }

    fun lay(lines: List<PaintLine>) {
        for (line in lines) {
            val shape = line.shifted(-line.range.start)
            for (at in 0 until line.range.length) dots[line.range.start + at] = Dot(shape, at)
        }
    }
}

class RandomTest {
    private fun shape(document: Document): List<String> = document.chunks.mapIndexed { index, chunk ->
        "${document.starts[index]} ${chunk.length} ${chunk.nodes} ${chunk.links} ${chunk.names} ${chunk.pool.string().quoted()} " +
            "${chunk.definitions} ${chunk.strays} ${chunk.front}"
    }

    @Test fun 改一处只重算几块_结果和整篇重算完全一样() {
        val dice = Dice(100)
        repeat(900) {
            val document = Document(dice.scramble(70))
            repeat(20) {
                val before = document.string()
                val start = dice.edge(before)
                val range = Span(start, if (dice.chance(0.5)) dice.edge(before, start, start + 8) else start)
                val new = dice.scramble(if (dice.chance(0.8)) 2 else 8)
                document.edit(range, new)
                val text = document.string()
                assertEquals(before.replaceRange(range.start, range.end, new), text)
                assertEquals(shape(Document(text)).joinToString("\n"), shape(document).joinToString("\n")) {
                    "${before.quoted()} 的 $range 换成 ${new.quoted()}"
                }
            }
        }
    }

    @Test fun 只涂变了的几行_屏幕上和全部重涂一样() {
        val dice = Dice(200)
        var redrawn = 0
        var total = 0
        repeat(360) {
            val draft = Draft(dice.scramble(60))
            val canvas = Canvas(draft.text.length)
            var ticket = 0
            repeat(30) step@{ step ->
                val old = draft.text
                if (dice.chance(0.7)) {
                    val start = dice.edge(old)
                    val range = Span(start, if (dice.chance(0.4)) dice.edge(old, start, start + 6) else start)
                    // 有时原样贴回去：文字没变，样子却丢了。
                    val new = if (dice.chance(0.1)) old.cut(range) else dice.scramble(3)
                    draft.edit(range, new)
                    canvas.edit(range, new.length)
                } else if (dice.chance(0.5)) {
                    val change = if (dice.chance(0.5)) draft.undo() else draft.redo()
                    for ((range, new) in change?.edits.orEmpty()) canvas.edit(range, new.length)
                }
                val text = draft.text
                val one = dice.edge(text)
                val other = if (dice.chance(0.7)) one else dice.edge(text)
                val select = if (dice.chance(0.2)) null else Span(minOf(one, other), maxOf(one, other))
                val paint = draft.paint(ticket, select)
                // 有时候算完已经晚了，这一次不用。
                if (step < 29 && dice.chance(0.3)) return@step
                canvas.lay(paint.lines)
                ticket = paint.ticket
                val lines = Draft(text).paint(0, select).lines
                val whole = Canvas(text.length).also { it.lay(lines) }
                val at = text.indices.firstOrNull { canvas.dots[it] != whole.dots[it] } ?: -1
                assertEquals(whole.dots.getOrNull(at), canvas.dots.getOrNull(at)) { "${text.quoted()}，第 $at 个字" }
                redrawn += paint.lines.size
                total += lines.size
            }
        }
        assertTrue(redrawn * 2 < total, "多数时候只重涂一小半：$redrawn / $total")
    }

    @Test fun 乱写也不会出界() {
        val dice = Dice(5)
        repeat(6000) {
            val text = dice.scramble(24)
            var at = 0
            for (line in Draft(text).paint(0, Span.at(dice.edge(text))).lines) {
                assertEquals(at, line.range.start, text.quoted())
                at = line.range.end
                fun isInside(range: Span) =
                    line.range.start <= range.start && range.end <= at && text.isEdge(range.start) && text.isEdge(range.end)
                val signs = line.hidden + line.shown
                val isGood = line.runs.all { !it.range.isEmpty && isInside(it.range) } &&
                    line.hidden.zipWithNext().all { (one, next) -> one.end < next.start } &&
                    signs.all { sign -> !sign.isEmpty && isInside(sign) && text.cut(sign).none { it.isNewline } } &&
                    line.cells.all { isInside(it.range) } &&
                    line.bullet?.let { !it.range.isEmpty && isInside(it.range) } ?: true
                assertTrue(isGood, "${text.quoted()} $line")
            }
            assertEquals(text.length, at, text.quoted())

            val found = analyze(text)
            val ranges = found.headings.map { it.range } + found.tags.map { it.range } + found.blocks.map { it.range } +
                found.links.flatMap { listOf(it.range, it.targetRange) } + found.tasks.flatMap { listOf(it.range, it.mark) } +
                (found.front?.let { front -> front.fields.map { it.range } + front.range } ?: emptyList())
            assertTrue(ranges.all { text.isEdge(it.start) && text.isEdge(it.end) }, text.quoted())
        }
    }

    /** 说明要拼很长的字，只在对不上时才拼。 */
    private inline fun assertEquals(want: Any?, got: Any?, about: () -> String) {
        if (want != got) assertEquals(want, got, about())
    }
}
