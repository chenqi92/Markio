package com.welape.markio.text

/** 一篇文字和它的语法树。改了哪里就只重算碰到的那几块，其余的原样接着用。 */
internal class Document(text: String) {
    private val units = CharList(text)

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
        parseAll()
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
        settle(emptyList(), sketches, emptyList())
    }

    private fun sketch(front: Front): Sketch = Sketch(0).also {
        it.chunk.front = front
        it.chunk.length = front.body
    }

    // endregion
    // region 改一处

    /** 几处从前往后排，位置都按改之前的算。 */
    fun edit(patches: List<Step.Patch>) {
        // 改的地方多了，不如从头来。
        if (patches.size > 8) {
            for (patch in patches.asReversed()) units.replace(patch.at, patch.end, patch.new)
            return parseAll()
        }
        for (patch in patches.asReversed()) edit(Span(patch.at, patch.end), patch.new)
    }

    fun edit(range: Span, new: String) {
        var first = firstTouched(range)
        units.replace(range.start, range.end, new)
        val text = text
        val delta = new.length - range.length
        val changedEnd = range.start + new.length
        // 属性整块有没有、到哪里为止变了，正文的起点就变了，不如从头来。
        // 开头是 `---` 的，后面哪里补上了结尾，前面一整段就成了属性。
        val old = front
        val mayTouchFront = if (old != null) range.start <= old.body else range.start < 5 || text.has("---", 0) || text[0] == '\uFEFF'
        if (mayTouchFront) {
            val front = Front.read(text)
            if ((front == null) != (old == null)) return parseAll()
            if (old != null && front != null) {
                if (range.end >= old.body || front.body != old.body + delta) return parseAll()
                return settle(emptyList(), listOf(sketch(front)), plain.subList(1, plain.size))
            }
        }
        first = reopened(text, first, range.start, changedEnd)
        if (old != null) first = maxOf(first, 1)
        val parser = BlockParser(text)
        val sketches = ArrayList<Sketch>()
        var next = first
        var at = if (first < starts.size) starts[first] else 0
        var isJoined = false
        while (at < text.count && !isJoined) {
            val sketch = parser.parse(at)
            sketches.add(sketch)
            at += sketch.chunk.length
            if (at < changedEnd) continue
            // 后面的开头和原来对上了，剩下的照旧。
            while (next < starts.size && starts[next] + delta < at) next++
            isJoined = next < starts.size && starts[next] >= range.end && starts[next] + delta == at
        }
        settle(plain.subList(0, first), sketches, if (isJoined) plain.subList(next, plain.size) else emptyList())
    }

    /** 从哪一块开始重算。要在改之前问。 */
    private fun firstTouched(range: Span): Int {
        val first = starts.lastAt(range.start)
        // 一块的第一行变了，可能就并到前一块里去了；公式少了结尾，也会变回普通文字并过去。
        val line = LineCursor(text, starts[first])
        line.read()
        val mayJoin = range.start < line.next || line.next == count || plain[first].nodes.firstOrNull()?.kind == Kind.MATH
        return if (mayJoin) maxOf(0, first - 1) else first
    }

    /** 第 `first` 块之前有没写完的 `$$`，这里补上了结尾，就要从它那里重算。 */
    private fun reopened(text: Units, first: Int, start: Int, end: Int): Int {
        val open = (0 until first).firstOrNull { plain[it].hasOpenMath } ?: return first
        val line = LineCursor(text, start)
        while (line.next > 0 && !text[line.next - 1].isNewline) line.next--
        while (line.next < text.count && line.next <= end) {
            line.read()
            if (line.start <= end && line.isMathFence) return open
        }
        return first
    }

    // endregion
    // region 拼起来

    /** 前后的照旧，中间换成新的。引用的名字变了的，用到它的也要重算。 */
    private fun settle(before: List<Chunk>, fresh: List<Sketch>, after: List<Chunk>) {
        val text = text
        val all = ArrayList<Chunk>(before.size + fresh.size + after.size + 1)
        all.addAll(before)
        fresh.mapTo(all) { it.chunk }
        all.addAll(after)
        if (all.isNotEmpty() && all[all.size - 1].length == 0) all.removeAt(all.size - 1)
        // 以换行结尾的，后面还有一行可以写字。原来就有的接着用，屏幕上才知道后面没变。
        if (text.count == 0 || text[text.count - 1].isNewline) all.add(plain.lastOrNull()?.takeIf { it.length == 0 } ?: Chunk())
        val places = IntArray(all.size)
        for (index in 1 until all.size) places[index] = places[index - 1] + all[index - 1].length
        starts = places
        hidden = if (all.any { it.strays.isNotEmpty() }) hiddenRanges(all) else emptyList()
        val old = names
        names = names(all)
        for (sketch in fresh) if (sketch.chunk.front == null) ChunkBuilder(sketch, text, names, emptyList()).build()
        val changed = if (old == names) emptySet() else difference(old, names)
        if (changed.isNotEmpty()) {
            val isFresh = before.size until before.size + fresh.size
            for (index in all.indices) {
                if (index !in isFresh && all[index].asked.any { it in changed }) all[index] = rebuild(starts[index], text, emptyList())
            }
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
