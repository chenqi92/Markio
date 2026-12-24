package com.welape.markio.text

/**
 * 某一次涂完以后屏幕上的样子。留着语法树就能算出来，不用把每一行都存一份。
 *
 * `select` 是空的表示没在写，标记全收着。
 */
internal class Screen(document: Document, val ticket: Int, private val select: Span?) {
    /** 只有刚建好的时候能用，文字一改就不对了。旧的那一份每一行都算过，不会再来问。 */
    private val text = document.text
    private val chunks = document.chunks
    private val starts = document.starts

    /** 涂好以后又改过的一段，按现在的位置算。新打的字还没有样子，这一段总要重涂。 */
    private var touched: Span? = null
    val isTouched: Boolean get() = touched != null

    fun edit(range: Span, count: Int) {
        val old = touched ?: range
        val end = maxOf(old.end, range.end) - range.length + count
        touched = Span(minOf(old.start, range.start), maxOf(end, range.start + count))
    }

    /** 位置 `at` 在第几块里。 */
    fun chunk(at: Int): Int = starts.lastAt(at)

    /** 位置 `at` 在这一块的第几行。 */
    fun row(at: Int, chunk: Int): Int {
        val rows = rows(chunk)
        val place = at - starts[chunk]
        var low = 0
        var high = rows.size
        while (high - low > 1) {
            val middle = (low + high) / 2
            if (rows[middle].start <= place) low = middle else high = middle
        }
        return low
    }

    fun rowCount(chunk: Int): Int = rows(chunk).size

    /** 第 `chunk` 块的第 `index` 行，没有算上光标。 */
    fun line(chunk: Int, index: Int): Page.Line {
        val start = starts[chunk]
        val row = rows(chunk)[index]
        return Page.Line(look(chunk, index).shifted(start + row.start), start + row.inner, start + row.end)
    }

    // region 一行

    private fun rows(chunk: Int): List<Row> = chunks[chunk].let { it.rows(text.part(minOf(starts[chunk], text.count), it.length)) }

    private fun look(chunk: Int, index: Int): PaintLine {
        val line = rows(chunk)[index].line
        return if (isGap(chunk, index)) line.copy(kind = PaintKind.Gap) else line
    }

    /** 连着的空行里，挨着上一段和下一段的那两行只是间隔。文档开头和末尾的不算，光标要能停。 */
    private fun isGap(chunk: Int, index: Int): Boolean {
        val rows = rows(chunk)
        if (!rows[index].isBlank) return false
        val before = if (index > 0) rows[index - 1] else if (chunk > 0) rows(chunk - 1).last() else return false
        val after = if (index + 1 < rows.size) rows[index + 1] else if (chunk + 1 < chunks.size) rows(chunk + 1)[0] else return false
        return !before.isBlank || !after.isBlank
    }

    /** 旁边的几行那时都画过，才说得出它是不是间隔。 */
    private fun knowsGap(chunk: Int, index: Int): Boolean =
        (index > 0 || chunk == 0 || chunks[chunk - 1].isPainted) && (index + 1 < rows(chunk).size || chunk + 1 == chunks.size || chunks[chunk + 1].isPainted)

    /** 选了一大段时只看两头：全选不该让整篇的标记一起冒出来。 */
    private fun shows(mark: Row.Mark, chunk: Int): Boolean {
        if (select == null) return false
        val start = starts[chunk]
        return select.start - start in mark.from..mark.to || select.end - start in mark.from..mark.to
    }

    private fun isSame(chunk: Int, index: Int, old: Screen, oldChunk: Int, oldIndex: Int): Boolean {
        val row = rows(chunk)[index]
        val twin = old.rows(oldChunk)[oldIndex]
        if (row !== twin && (row.line != twin.line || row.marks.size != twin.marks.size)) return false
        if (row.isBlank && (!old.knowsGap(oldChunk, oldIndex) || isGap(chunk, index) != old.isGap(oldChunk, oldIndex))) return false
        return row.marks.indices.all { at ->
            val mark = row.marks[at]
            val other = twin.marks[at]
            mark.start == other.start && mark.end == other.end && shows(mark, chunk) == old.shows(other, oldChunk)
        }
    }

    private fun draw(chunk: Int, index: Int): PaintLine {
        val row = rows(chunk)[index]
        val start = starts[chunk] + row.start
        val line = look(chunk, index).shifted(start).let {
            val drawing = it.kind as? PaintKind.Drawing ?: return@let it
            it.copy(kind = drawing.copy(isOpen = row.marks.any { mark -> shows(mark, chunk) }))
        }
        if (row.marks.isEmpty()) return line
        val hidden = ArrayList<Span>()
        val shown = ArrayList<Span>(0)
        // 图表里空着的一行，收的是零个字。
        for (mark in row.marks) if (mark.start < mark.end) add(Span(start + mark.start, start + mark.end), if (shows(mark, chunk)) shown else hidden)
        return line.copy(hidden = hidden, shown = shown)
    }

    private fun add(range: Span, ranges: ArrayList<Span>) {
        val last = ranges.lastOrNull()
        if (last != null && last.end >= range.start) {
            ranges[ranges.size - 1] = Span(last.start, maxOf(last.end, range.end))
        } else {
            ranges.add(range)
        }
    }

    // endregion
    // region 比较

    /** 整篇。 */
    fun lines(): List<PaintLine> = chunks.indices.flatMap { chunk -> rows(chunk).indices.map { draw(chunk, it) } }

    /** `range` 碰到的几行。 */
    fun lines(range: Span): List<PaintLine> {
        val out = ArrayList<PaintLine>()
        for (chunk in chunk(range.start)..chunk(range.end)) {
            val rows = rows(chunk)
            for (index in row(maxOf(range.start, starts[chunk]), chunk) until rows.size) {
                val start = starts[chunk] + rows[index].start
                // 篇末那个空行也要给出去。
                if (start >= range.end && start > range.start && start < text.count) break
                out.add(draw(chunk, index))
            }
        }
        return out
    }

    /** 和 `old` 那一次不一样的几行。 */
    fun lines(old: Screen): List<PaintLine> {
        val count = chunks.size
        val before = old.chunks.size
        val shared = minOf(count, before)
        var head = 0
        while (head < shared && chunks[head] === old.chunks[head]) head++
        var tail = 0
        while (tail < shared - head && chunks[count - 1 - tail] === old.chunks[before - 1 - tail]) tail++
        val near = near(old, head, tail)
        val out = ArrayList<PaintLine>()
        // 那时没轮到它画的，现在原文已经不在了，比不出来，整个重画。
        val isKnown = (head until before - tail).all { old.chunks[it].isPainted }
        for (chunk in near) if (chunk in 0 until head) compare(chunk, old, chunk, out)
        if (isKnown) changed(head until count - tail, old, head until before - tail, out) else for (now in places(head until count - tail)) out.add(draw(now.chunk, now.index))
        for (chunk in near) if (chunk in count - tail until count) compare(chunk, old, chunk - count + before, out)
        return out
    }

    /** 没换过的块里，只有光标碰着的、挨着改动的、刚改过的可能不一样。 */
    private fun near(old: Screen, head: Int, tail: Int): List<Int> {
        val near = sortedSetOf(head - 1, chunks.size - tail)
        select?.let { near.add(chunk(it.start)); near.add(chunk(it.end)) }
        old.select?.let { ends ->
            for (chunk in listOf(old.chunk(ends.start), old.chunk(ends.end))) {
                near.add(if (chunk < old.chunks.size - tail) chunk else chunk - old.chunks.size + chunks.size)
            }
        }
        old.touched?.let { near.addAll(chunk(it.start)..chunk(it.end)) }
        return near.toList()
    }

    private fun compare(chunk: Int, old: Screen, twin: Int, out: ArrayList<PaintLine>) {
        for (index in rows(chunk).indices) {
            if (old.isTouched(this, chunk, index) || !isSame(chunk, index, old, twin, index)) out.add(draw(chunk, index))
        }
    }

    /** 某一块的某一行。 */
    private class Place(val chunk: Int, val index: Int)

    private fun places(chunks: IntRange): List<Place> = chunks.flatMap { chunk -> rows(chunk).indices.map { Place(chunk, it) } }

    /** 换过的几块。改动前面的行从头数，后面的从尾数，和原来的对着比。 */
    private fun changed(middle: IntRange, old: Screen, gone: IntRange, out: ArrayList<PaintLine>) {
        val places = places(middle)
        val olds = old.places(gone)
        places.forEachIndexed { at, now ->
            if (!old.isTouched(this, now.chunk, now.index)) {
                val start = starts[now.chunk] + rows(now.chunk)[now.index].start
                val isPast = old.touched?.let { start > it.end } ?: false
                val twin = olds.getOrNull(if (isPast) at - places.size + olds.size else at)
                if (twin != null && isSame(now.chunk, now.index, old, twin.chunk, twin.index)) return@forEachIndexed
            }
            out.add(draw(now.chunk, now.index))
        }
    }

    /** `now` 里的这一行，是不是在这一次以后改过。 */
    private fun isTouched(now: Screen, chunk: Int, index: Int): Boolean {
        val touched = touched ?: return false
        val row = now.rows(chunk)[index]
        val start = now.starts[chunk] + row.start
        val end = start + row.line.range.length
        val isLast = chunk == now.chunks.size - 1 && index == now.rowCount(chunk) - 1
        return start <= touched.end && (end > touched.start || isLast)
    }

    // endregion
}
