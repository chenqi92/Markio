package com.welape.markio.text

/** 骨架有了，再认每一块里面的字。`hidden` 是混在别处的账号块，碰到的都藏起来，位置按整篇算。 */
internal class ChunkBuilder(private val sketch: Sketch, private val text: Units, private val names: Names, private val hidden: List<Span>) {
    private val chunk = sketch.chunk
    private val inline = InlineParser(text, names, chunk, sketch.start)
    private var fence = 0

    fun build(): Chunk {
        val nodes = sketch.nodes
        chunk.nodes.ensureCapacity(nodes.size * 3)
        // 骨架里的下标对应到新的下标。
        val moved = IntArray(nodes.size + 1)
        val kept = ArrayList<Int>(nodes.size)
        var at = 0
        while (at < nodes.size) {
            val node = nodes[at]
            moved[at] = chunk.nodes.size
            if (node.kind == Kind.TABLE && isHidden(node)) {
                moved.fill(chunk.nodes.size, at, node.stop + 1)
                add(Kind.CREDENTIAL, node)
                kept.add(at)
                at = node.stop
                continue
            }
            if (add(at, node, isFirst = at > 0 && nodes[at - 1].kind == Kind.ITEM)) kept.add(at)
            at++
        }
        moved[at] = chunk.nodes.size
        for (index in kept) chunk.nodes[moved[index]].stop = moved[nodes[index].stop]
        return chunk
    }

    private fun isHidden(node: Node): Boolean = hidden.any { it.start < node.end && it.end > node.start }

    private fun add(kind: Kind, node: Node): Node {
        val hasIndex = kind.holdsBlocks
        val moved = Node(
            kind, node.start - sketch.start, node.end - sketch.start, if (hasIndex) node.from else 0, if (hasIndex) node.to else 0, node.detail,
        )
        chunk.nodes.add(moved)
        return moved
    }

    /** `isFirst` 是列表项里的第一块。返回有没有留下。 */
    private fun add(at: Int, node: Node, isFirst: Boolean): Boolean {
        if (node.kind.isLeaf && isHidden(node)) {
            add(Kind.CREDENTIAL, node)
            skipFences(at + 1)
            return true
        }
        // 提示块、脚注的 `from` 不是内容的位置。
        val segments = if (node.kind.holdsBlocks) emptyList() else sketch.segments.subList(node.from, maxOf(node.from, node.to))
        when (node.kind) {
            Kind.CODE -> code(at, node, segments)
            Kind.MATH -> literal(add(Kind.MATH, node), segments, trimsEnd = true)
            Kind.HTML -> literal(add(Kind.HTML, node), segments)
            Kind.PARAGRAPH -> return paragraph(node, segments, isFirst)
            Kind.HEADING, Kind.CALLOUT_TITLE, Kind.CELL -> {
                add(node.kind, node)
                inline.parse(segments)
            }
            else -> add(node.kind, node)
        }
        return true
    }

    private fun paragraph(node: Node, segments: List<Segment>, isFirst: Boolean): Boolean {
        val line = segments.firstOrNull()
        if (!isFirst || line == null || !isTask(line)) {
            add(Kind.PARAGRAPH, node)
            inline.parse(segments)
            return true
        }
        val item = chunk.nodes[chunk.nodes.size - 1]
        item.kind = Kind.TASK
        item.detail = if (text[line.from + 1].asciiLower == 'x') 1 else 0
        item.from = line.from + 1 - sketch.start
        val next = text.skipBlanks(line.from + 3, line.to)
        val rest = segments.drop(1)
        val words = if (next < line.to) listOf(line.copy(from = next)) + rest else rest
        if (words.isEmpty()) return false
        add(Kind.PARAGRAPH, node).start = words[0].from - sketch.start
        inline.parse(words)
        return true
    }

    /** `[ ] ` 或 `[x] ` 打头。 */
    private fun isTask(line: Segment): Boolean {
        if (line.to - line.from < 3 || text[line.from] != '[' || text[line.from + 2] != ']') return false
        if (line.to - line.from > 3 && !text[line.from + 3].isBlank) return false
        val mark = text[line.from + 1]
        if (mark.asciiLower != 'x') return mark.isBlank
        chunk.asked.add("x")
        return "x" !in names.links
    }

    // region 照原样的内容

    /** 第 `stop` 个节点之前的围栏都用过了。藏起来的也要数进去，不然后面的围栏全会错位。 */
    private fun skipFences(stop: Int) {
        while (fence < sketch.fences.size && sketch.fences[fence].node < stop) fence++
    }

    private fun code(at: Int, node: Node, segments: List<Segment>) {
        val found = sketch.fences.getOrNull(fence)
        if (found == null || found.node != at) {
            // 缩进出来的代码，结尾的空行不算。
            val lines = segments.dropLastWhile { text.skipBlanks(it.from, it.to) == it.to }
            return literal(add(Kind.INDENTED, node), lines)
        }
        fence++
        val info = Entity.unescape(text, found.info.start, found.info.end)
        val isSecret = Units(info).let { Credential.isNamed(it, 0, it.count) }
        if (isSecret) {
            add(Kind.CREDENTIAL, node)
            return
        }
        val kind = when (info.takeWhile { it != ' ' && it != '\t' && it != '{' }.lowered()) {
            "mermaid", "chart", "charts", "markio-chart", "dot", "graphviz", "plantuml", "puml" -> Kind.DIAGRAM
            "math" -> Kind.MATH
            else -> Kind.CODE
        }
        literal(add(kind, node), segments)
    }

    /** 几行接起来，最后没有换行。 */
    private fun literal(node: Node, segments: List<Segment>, trimsEnd: Boolean = false) {
        if (segments.isEmpty()) return
        if (Content.isContiguous(segments, text)) {
            val from = segments[0].from
            var end = segments[segments.size - 1].to
            while (trimsEnd && end > from && text[end - 1].isSpace) end--
            node.from = from - sketch.start
            node.to = end - sketch.start
            return
        }
        val pool = chunk.pool
        node.isPooled = true
        node.from = pool.count
        segments.forEachIndexed { index, line ->
            if (index > 0) pool.add('\n')
            pool.add(' ', line.pad)
            pool.add(text, line.from, line.to)
        }
        while (trimsEnd && pool.count > node.from && pool.last.isSpace) pool.dropLast()
        node.to = pool.count
    }

    // endregion
}
