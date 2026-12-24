package com.welape.markio.text

/**
 * 一篇文字和它的语法树。改了哪里就只重算碰到的那几块，其余的原样接着用。
 *
 * [isPlain] 的不是 Markdown，或者太大了，只当一串字：没有语法树，块都是空的。
 */
internal class Document(text: String, val isPlain: Boolean = false) {
    // 大文件多留一点地方，头一次打字不用把整篇搬走。
    private val units = CharList(text, spare = if (isPlain) 1 shl 16 else 0)

    /** 每一块从哪里开始，和 `chunks` 一一对应。两个都是换新的，不在原来的上面改，屏幕那边留着旧的在比。 */
    var starts = IntArray(0)
        private set
    var chunks: List<Chunk> = emptyList()
        private set
    private var names = Names()

    /** 没有考虑混在别处的账号块时的样子。这种文档极少，多数时候和 `chunks` 是同一份。 */
    private var plain: List<Chunk> = emptyList()
    private var hidden: List<Span> = emptyList()

    init {
        if (!isPlain) parseAll()
    }

    val front: Front? get() = chunks.firstOrNull()?.front
    val count: Int get() = units.count

    /** 整篇的原文。再改一次就不能用了。 */
    val text: Units get() = units.view()

    fun string(): String = units.string()

    fun string(span: Span): String = units.string(span.start, span.end)

    // region 整篇

    private fun parseAll() {
        val text = text
        val sketches = ArrayList<Sketch>()
        var at = 0
        Front.read(text)?.let {
            sketches.add(sketch(it))
            at = it.body
        }
        val parser = BlockParser(text)
        while (at < text.count) {
            val sketch = parser.parse(at)
            sketches.add(sketch)
            at += sketch.chunk.length
        }
        settle(listOf(Piece(fresh = sketches)))
    }

    private fun sketch(front: Front): Sketch = Sketch(0).also {
        it.chunk.front = front
        it.chunk.length = front.body
    }

    // endregion
    // region 改几处

    fun edit(range: Span, new: String) = edit(listOf(Step.Patch(range.start, string(range), new)))

    /** 几处从前往后排，位置都按改之前的算。 */
    fun edit(patches: List<Step.Patch>) {
        if (patches.isEmpty()) return
        if (isPlain) return units.splice(patches)
        // 每一处从哪一块开始重算，要看改之前那一行到哪里为止。
        val firsts = firstChunks(patches)
        units.splice(patches)
        val text = text

        // 属性整块有没有、到哪里为止变了，正文的起点就变了，不如从头来。
        // 开头是 `---` 的，后面哪里补上了结尾，前面一整段就成了属性。
        val pieces = ArrayList<Piece>()
        var done = 0
        var shift = 0
        val old = front
        val start = patches[0].at
        if (if (old != null) start <= old.body else start < 5 || text.has("---", 0) || text[0] == '\uFEFF') {
            val front = Front.read(text)
            if ((front == null) != (old == null)) return parseAll()
            if (old != null && front != null) {
                while (done < patches.size && patches[done].at <= old.body) {
                    val patch = patches[done++]
                    if (patch.end >= old.body) return parseAll()
                    shift += patch.new.length - patch.old.length
                }
                if (front.body != old.body + shift) return parseAll()
                pieces.add(Piece(fresh = listOf(sketch(front))))
            }
        }
        // 前面有没写完的 `$$`，后面哪一处补上了结尾，就从那里重算。
        val open = plain.indexOfFirst { it.hasOpenMath }
        if (open >= 0) reopen(open, patches, firsts, text)

        // 前几块照旧，碰到的重算，算到开头和原来对上了，又照旧，直到下一处。
        var next = if (pieces.isEmpty()) 0 else 1
        val floor = if (old == null) 0 else 1
        val parser = BlockParser(text)
        while (done < patches.size) {
            val first = maxOf(firsts[done], next, floor)
            if (first > next) pieces.add(Piece(kept = plain.subList(next, first)))
            next = first
            val sketches = ArrayList<Sketch>()
            var at = if (first < starts.size) starts[first] + shift else text.count
            var isMet = false
            while (at < text.count && !isMet) {
                val sketch = parser.parse(at)
                sketches.add(sketch)
                at += sketch.chunk.length
                while (done < patches.size && patches[done].at + shift + patches[done].new.length <= at) shift += patches[done++].let { it.new.length - it.old.length }
                if (done < patches.size && patches[done].at + shift < at) continue
                // 后面的开头和原来对上了，剩下的照旧。
                while (next < starts.size && starts[next] + shift < at) next++
                isMet = next < starts.size && starts[next] + shift == at && (done == 0 || starts[next] >= patches[done - 1].end)
            }
            pieces.add(Piece(fresh = sketches))
            if (!isMet) {
                done = patches.size
                next = starts.size
            }
        }
        if (next < plain.size) pieces.add(Piece(kept = plain.subList(next, plain.size)))
        settle(pieces)
    }

    /** 每一处从哪一块开始重算。要在改之前问。 */
    private fun firstChunks(patches: List<Step.Patch>): IntArray {
        val line = LineCursor(text)
        var chunk = -1
        return IntArray(patches.size) { index ->
            val patch = patches[index]
            val first = starts.lastAt(patch.at)
            if (first != chunk) {
                chunk = first
                line.next = starts[first]
                line.read()
            }
            // 一块的第一行变了，可能就并到前一块里去了；公式少了结尾，也会变回普通文字并过去。
            val isNear = patch.at < line.next || line.next == count || plain[first].nodes.firstOrNull()?.kind == Kind.MATH
            if (isNear) maxOf(0, first - 1) else first
        }
    }

    /** 改过的几行里有 `$$` 的，从 `open` 那一块重算。 */
    private fun reopen(open: Int, patches: List<Step.Patch>, firsts: IntArray, text: Units) {
        var shift = 0
        patches.forEachIndexed { index, patch ->
            val start = patch.at + shift
            val end = start + patch.new.length
            shift += patch.new.length - patch.old.length
            if (firsts[index] <= open) return@forEachIndexed
            val line = LineCursor(text, start)
            while (line.next > 0 && !text[line.next - 1].isNewline) line.next--
            while (line.next < text.count && line.next <= end) {
                line.read()
                if (line.start <= end && line.isMathFence) firsts[index] = open
            }
        }
        // 前面几处也要跟着从那里算起。
        for (index in firsts.size - 2 downTo 0) firsts[index] = minOf(firsts[index], firsts[index + 1])
    }

    /** 照旧的几块，或者重算出来的几块。 */
    private class Piece(val kept: List<Chunk> = emptyList(), val fresh: List<Sketch> = emptyList())

    // endregion
    // region 拼起来

    /** 照旧的和新的接在一起。引用的名字变了的，用到它的也要重算。 */
    private fun settle(pieces: List<Piece>) {
        val text = text
        val most = pieces.sumOf { it.kept.size + it.fresh.size } + 1
        val all = ArrayList<Chunk>(most)
        val isFresh = BooleanArray(most)
        for (piece in pieces) {
            all.addAll(piece.kept)
            for (sketch in piece.fresh) {
                isFresh[all.size] = true
                all.add(sketch.chunk)
            }
        }
        if (all.isNotEmpty() && all[all.size - 1].length == 0) all.removeAt(all.size - 1)
        // 以换行结尾的，后面还有一行可以写字。原来就有的接着用，屏幕上才知道后面没变。
        if (text.count == 0 || text[text.count - 1].isNewline) all.add(plain.lastOrNull()?.takeIf { it.length == 0 } ?: Chunk())
        val places = IntArray(all.size)
        for (index in 1 until all.size) places[index] = places[index - 1] + all[index - 1].length
        starts = places
        hidden = if (all.any { it.strays.isNotEmpty() }) hiddenRanges(all) else emptyList()
        val old = names
        names = names(all)
        for (piece in pieces) for (sketch in piece.fresh) if (sketch.chunk.front == null) ChunkBuilder(sketch, text, names, emptyList()).build()
        val changed = if (old == names) emptySet() else difference(old, names)
        if (changed.isNotEmpty()) {
            for (index in all.indices) if (!isFresh[index] && all[index].asked.any { it in changed }) all[index] = rebuild(starts[index], text, emptyList())
        }
        val views = chunks
        val bases = plain
        plain = all
        chunks = if (hidden.isEmpty()) all else masked(all, views, bases)
    }

    private fun rebuild(start: Int, text: Units, hidden: List<Span>): Chunk =
        ChunkBuilder(BlockParser(text).parse(start), text, names, hidden).build()

    private fun names(chunks: List<Chunk>): Names {
        val links = HashMap<String, Target>()
        val notes = HashSet<String>()
        chunks.forEachIndexed { index, chunk ->
            // 同名的以第一个为准。
            for (it in chunk.definitions) {
                val place = starts[index] + it.place.start
                if (it.name !in links && hidden.none { range -> place in range }) links[it.name] = it.target
            }
            chunk.notes.mapTo(notes, ::foldName)
        }
        return Names(links, notes)
    }

    private fun difference(old: Names, new: Names): Set<String> {
        val changed = HashSet<String>()
        for (name in old.notes) if (name !in new.notes) changed.add("^$name")
        for (name in new.notes) if (name !in old.notes) changed.add("^$name")
        for (name in old.links.keys + new.links.keys) if (old.links[name] != new.links[name]) changed.add(name)
        return changed
    }

    // endregion
    // region 混在别处的账号块

    private fun hiddenRanges(chunks: List<Chunk>): List<Span> {
        val text = text
        val ranges = ArrayList<Span>()
        chunks.forEachIndexed { index, chunk ->
            for (stray in chunk.strays) {
                val at = stray.at + starts[index]
                if (at < (ranges.lastOrNull()?.end ?: 0)) continue
                ranges.add(Span(at, maxOf(at + 1, Credential.end(stray.copy(at = at), text))))
            }
        }
        return ranges
    }

    private fun masked(all: List<Chunk>, views: List<Chunk>, bases: List<Chunk>): List<Chunk> {
        val text = text
        return all.mapIndexed { index, chunk ->
            val start = starts[index]
            val end = start + chunk.length
            if (chunk.length == 0 || hidden.none { it.start < end && it.end > start }) return@mapIndexed chunk
            val view = rebuild(start, text, hidden)
            // 藏起来的还是那几块，就接着用上次的，屏幕上不用重画。
            val same = bases.indexOfFirst { it === chunk }
            if (same >= 0 && views[same].nodes == view.nodes) views[same] else view
        }
    }

    // endregion
}
