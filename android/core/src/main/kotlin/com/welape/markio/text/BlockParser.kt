package com.welape.markio.text

/** 一块的骨架：只有块，行内的还没认。位置按整篇算。 */
internal class Sketch(val start: Int) {
    /** 叶子的 `from`、`to` 是 `segments` 的下标。 */
    val nodes = ArrayList<Node>()
    val segments = ArrayList<Segment>()
    val fences = ArrayList<Fence>()
    val chunk = Chunk()

    /** `node` 是 `nodes` 里的下标，`info` 是围栏后面写的语言。 */
    class Fence(val node: Int, val mark: Char, val length: Int, val info: Span) {
        var isClosed = false
    }
}

/** 按行认出块的结构。从一个顶层块的开头起，到下一个顶层块为止。一行开头的记号在 `BlockStarts.kt`。 */
internal class BlockParser(val text: Units) {
    var out = Sketch(0)
    var line = LineCursor(text)

    /** 还没结束的块，从外到里。 */
    val opens = ArrayList<Open>()

    /** 新的块放在前几层里面。 */
    var depth = 0

    /** 正在的这张表格每一列怎么对齐。 */
    var aligns: List<PaintCell.Align> = emptyList()

    /** 已经有过一块了，再开始一块就是下一个顶层块。 */
    private var isBegun = false
    var isOver = false
        private set

    /** 上一行的开头和结尾。 */
    private var lastStart = -1
    private var lastEnd = 0

    /** `- - - x` 每一层都想当分隔线，扫过一次不成就不再扫。 */
    var noRuleBefore = 0

    /** 在 `node` 里面，到 `end` 为止都没有能配上的 `$$`。 */
    class Unclosed(val node: Int, val end: Int)

    var unclosedMath: Unclosed? = null
    private val openers = ArrayList<Stray>()

    class Open(
        val node: Int,
        val kind: Kind,
        /** 从哪一行开始的。 */
        val line: Int,
        /** 列表项：后面的行要缩进多少。围栏：围栏自己缩进了多少。 */
        val width: Int = 0,
        /** 列表符号、围栏字符。 */
        val mark: Char = END,
        /** 围栏长度，0 是缩进出来的代码；HTML 块是第几类。 */
        val length: Int = 0,
    ) {
        /** 里面最后一块到哪里，空的是里面还没有东西。 */
        var childEnd: Int? = null

        /** 试过不是表格，后面的行不用再试。 */
        var isTried = false
    }

    val container: Kind? get() = if (depth == 0) null else opens[depth - 1].kind

    fun parse(start: Int): Sketch {
        out = Sketch(start)
        isOver = false
        isBegun = false
        depth = 0
        line.next = start
        lastStart = -1
        lastEnd = start
        // 节点的下标换了一块就不作数了，整篇的还能接着用。
        if ((unclosedMath?.node ?: -1) >= 0) unclosedMath = null
        openers.clear()
        do {
            line.read()
            readLine()
            if (isOver) {
                line.next = line.start
                break
            }
            Credential.opener(text, line.start, line.end)?.let(openers::add)
            lastStart = line.start
            lastEnd = line.end
        } while (line.next < text.count)
        closeTo(0)
        out.chunk.length = line.next - start
        if (openers.isNotEmpty()) out.chunk.strays = Credential.strays(openers, out)
        return out
    }

    // region 一行

    private fun readLine() {
        val matched = match(opens.size)
        if (matched < 0) return
        depth = matched
        noRuleBefore = 0
        val innermost = opens.lastOrNull()
        val wasParagraph = innermost?.kind == Kind.PARAGRAPH
        // `> [!note]` 下一行直接写字，也算提示块里的。
        val wasCallout = innermost?.kind == Kind.CALLOUT && innermost.line == lastStart && innermost.childEnd == null
        val mayBeLazy = matched != opens.size && !line.isBlank && (wasParagraph || wasCallout)
        var isNew = false
        while (!isLiteral(container) && startBlock(isLazy = !isNew && (wasParagraph || mayBeLazy))) {
            if (isOver) return
            isNew = true
            if (container == Kind.PARAGRAPH) break
        }
        if (mayBeLazy && !isNew) {
            // 省掉了 `>` 或缩进的下一行，还算上面那一段。
            depth = opens.size
            if (wasCallout) push(Kind.PARAGRAPH, line.head)
        } else {
            closeTo(depth)
        }
        fill()
    }

    private fun isLiteral(kind: Kind?): Boolean = kind == Kind.CODE || kind == Kind.MATH || kind == Kind.HTML || kind == Kind.COMMENT

    /** 这一行还在前 `limit` 层的哪几层里面。整行都用完了是 -1。 */
    fun match(limit: Int, looksAhead: Boolean = false): Int {
        for (at in 0 until limit) {
            val open = opens[at]
            val isInside = when (open.kind) {
                Kind.QUOTE, Kind.CALLOUT -> line.skipQuoteMark()
                Kind.ITEM -> stays(open.width, open.childEnd != null || opens.size > at + 1 || looksAhead)
                Kind.FOOTNOTE -> if (line.indent >= 4) {
                    line.skipColumns(4)
                    true
                } else {
                    line.isBlank
                }
                Kind.CODE, Kind.MATH -> if (open.kind == Kind.CODE && open.length == 0) {
                    stays(4, true)
                } else {
                    if (closes(open)) {
                        closeFence()
                        return -1
                    }
                    repeat(open.width) { line.skipBlank() }
                    true
                }
                Kind.PARAGRAPH -> !line.isBlank
                Kind.TABLE -> !line.isBlank && !(line.headUnit == '|' && line.isBlankFrom(line.head + 1))
                Kind.HTML -> !line.isBlank || open.length < 6
                else -> true
            }
            if (!isInside) return at
        }
        return limit
    }

    /** 缩进够 `width` 列的还在里面；空行只要 `allowsBlank` 也在。 */
    private fun stays(width: Int, allowsBlank: Boolean): Boolean {
        if (line.indent >= width) {
            line.skipColumns(width)
        } else if (line.isBlank && allowsBlank) {
            line.skipTo(line.head)
        } else {
            return false
        }
        return true
    }

    private fun closes(open: Open): Boolean {
        if (open.kind == Kind.MATH) return line.isMathFence
        if (line.indent >= 4 || line.headUnit != open.mark) return false
        val length = text.run(open.mark, line.head)
        return length >= open.length && line.isBlankFrom(line.head + length)
    }

    private fun closeFence() {
        val open = opens[opens.size - 1]
        if (open.kind == Kind.CODE) out.fences[out.fences.size - 1].isClosed = true
        out.nodes[open.node].end = line.end
        closeTo(opens.size - 1)
    }

    /** 没有新的块了，这一行剩下的字放进最里面那一块。 */
    private fun fill() {
        val open = opens.lastOrNull()
        when (open?.kind) {
            Kind.CODE, Kind.MATH -> {
                // 围栏那一行自己不是内容。
                val isFence = open.line == line.start && (open.kind == Kind.MATH || open.length > 0)
                if (!isFence) addLiteral()
            }
            Kind.HTML -> {
                addLiteral()
                if (HtmlScan.closes(open.length, text, line.head, line.end)) closeTo(opens.size - 1)
            }
            Kind.COMMENT -> {
                out.nodes[open.node].end = line.end
                if (open.line != line.start && findPercentClose(text, line.head, line.end) >= 0) closeTo(opens.size - 1)
            }
            Kind.PARAGRAPH -> if (!line.isBlank) addText()
            else -> if (!line.isBlank) {
                push(Kind.PARAGRAPH, line.head)
                if (!isOver) addText()
            }
        }
    }

    private fun addText() = add(Segment(line.head, line.end))

    /** 代码这些，缩进也是内容。 */
    private fun addLiteral() = add(Segment(line.offset + if (line.pad > 0) 1 else 0, line.end, line.pad))

    private fun add(segment: Segment) {
        val node = out.nodes[opens[opens.size - 1].node]
        // 前面几行都是链接的定义，正文从这里才开始。
        if (node.kind == Kind.PARAGRAPH && node.from == out.segments.size) node.start = segment.from
        out.segments.add(segment)
        node.to = out.segments.size
        if (!line.isBlank) node.end = line.end
    }

    // endregion
    // region 开始和结束

    /** 在第 `depth` 层里面开始一块。前面放不下它的都先结束。 */
    fun push(kind: Kind, start: Int, width: Int = 0, mark: Char = END, length: Int = 0) {
        if (!prepare(kind)) return
        append(kind, start, line.end)
        opens.add(Open(out.nodes.size - 1, kind, line.start, width, mark, length))
        depth++
    }

    /** 只有一行、马上就结束的块。 */
    fun addLeaf(kind: Kind, start: Int, content: Span, detail: Int = 0) {
        if (!prepare(kind)) return
        append(kind, start, line.end, detail)
        if (!content.isEmpty) out.segments.add(Segment(content.start, content.end))
        seal(out.nodes.size - 1)
        line.skipTo(line.end)
    }

    private fun prepare(kind: Kind): Boolean {
        closeTo(depth)
        while (opens.isNotEmpty()) {
            val outer = opens[opens.size - 1].kind
            if (if (outer == Kind.LIST) kind == Kind.ITEM else outer.holdsBlocks) break
            closeTo(opens.size - 1)
        }
        depth = opens.size
        isOver = opens.isEmpty() && isBegun
        isBegun = true
        return !isOver
    }

    fun append(kind: Kind, start: Int, end: Int, detail: Int = 0) {
        out.nodes.add(Node(kind, start, end, out.segments.size, out.segments.size, detail))
    }

    /** 这一块后面不会再有内容了。 */
    fun seal(node: Int) {
        out.nodes[node].stop = out.nodes.size
        out.nodes[node].to = out.segments.size
        opens.lastOrNull()?.childEnd = out.nodes[node].end
    }

    private fun closeTo(count: Int) {
        while (opens.size > count) {
            val open = opens.removeAt(opens.size - 1)
            val node = out.nodes[open.node]
            when (open.kind) {
                Kind.LIST, Kind.ITEM, Kind.FOOTNOTE -> open.childEnd?.let { node.end = it }
                Kind.QUOTE, Kind.CALLOUT -> node.end = maxOf(lastEnd, node.start)
                Kind.PARAGRAPH -> {
                    val end = settleDefinitions(open.node)
                    if (end >= 0) {
                        out.nodes.removeAt(out.nodes.size - 1)
                        opens.lastOrNull()?.childEnd = end
                        continue
                    }
                }
                else -> {}
            }
            node.stop = out.nodes.size
            opens.lastOrNull()?.childEnd = node.end
        }
    }

    /**
     * 段落开头的链接定义拿出来，剩下的才是正文。
     *
     * 一点正文都没剩时，返回定义到哪里为止；还有正文是 -1。
     */
    fun settleDefinitions(at: Int): Int {
        val node = out.nodes[at]
        val first = node.from
        if (first >= out.segments.size || !mayDefine(out.segments[first])) return -1
        val segments = out.segments.subList(first, out.segments.size)
        val content = Content(segments, text)
        val units = content.text
        var lines = 0
        var from = 0
        while (from < units.count && units[from] == '[') {
            val found = LinkScan.definition(units, from) ?: break
            for (index in from until found.end) if (units[index] == '\n') lines++
            from = found.end
            val start = content.origin(found.place.start)
            val end = if (found.place.isEmpty) start else content.origin(found.place.end - 1) + 1
            val url = Entity.unescape(units, found.place.start, found.place.end)
            out.chunk.definitions.add(Definition(found.key, Target.of(url), Target.place(text, start, end, url).shifted(-out.start)))
        }
        if (lines == 0) return -1
        node.from += lines
        if (lines >= segments.size) return segments[lines - 1].to
        node.start = segments[lines].from
        return -1
    }

    /** `[[双链]]`、`[ ] 任务` 打头的段落多得多，先看一眼就能放过。 */
    private fun mayDefine(line: Segment): Boolean {
        if (text[line.from] != '[') return false
        var at = line.from + 1
        while (at < line.to && text[at] != ']' && text[at] != '[') at += if (text[at] == '\\') 2 else 1
        return at >= line.to || text[at] == ']' && text[at + 1] == ':'
    }

    // endregion

    companion object {
        /** 列表和脚注最多套这么多层，再深的当普通文字。 */
        const val DEEPEST = 100
    }
}
