package com.welape.markio.text

/** 解析一篇文档。账号块只留下位置，内容不会出现在结果的任何地方。 */
fun analyze(text: String): Analysis = Analyzer(Document(text)).analysis()

/** 从一篇文档里取出标题、链接、标签、任务和内容块。 */
internal class Analyzer(private val document: Document) {
    private val text = document.text
    private val anchors = Anchors()

    /** 引用式链接的目标写在哪里。 */
    private val places = HashMap<String, Span>()

    private var title: String? = null
    private val headings = ArrayList<Heading>()
    private val links = ArrayList<Link>()
    private val tags = ArrayList<Tag>()
    private val tasks = ArrayList<TaskItem>()
    private val blocks = ArrayList<Block>()

    /** 正在哪个小节里。 */
    private var section: Int? = null

    /** 离得最近的容器决定段落算哪一类。 */
    private var container: Block.Kind? = null

    /** 进容器之前的状态，出来时还原。 */
    private class Frame(val stop: Int, val section: Int?, val container: Block.Kind?)

    private val frames = ArrayList<Frame>()

    fun analysis(): Analysis {
        document.chunks.forEachIndexed { index, chunk ->
            for (it in chunk.definitions) places.getOrPut(it.name) { it.place.shifted(document.starts[index]) }
        }
        document.front?.let(::read)
        document.chunks.forEachIndexed { index, chunk -> if (chunk.nodes.isNotEmpty()) read(chunk, document.starts[index]) }
        return Analysis(title, document.front?.matter, headings, links, tags, tasks, blocks)
    }

    private fun read(front: Front) {
        front.tags(text).mapNotNullTo(tags) { item -> Tags.normalize(item.text)?.let { Tag(it, item.inner) } }
        // 题目按原文取，`title: 2026` 也是题目。
        val entry = front.entry("title") ?: return
        title = when (val value = entry.value) {
            is FrontMatter.Value.Text -> value.value.trimmed()
            is FrontMatter.Value.Number, is FrontMatter.Value.Bool -> text.string(entry.valueRange)
            else -> ""
        }.ifEmpty { null }
    }

    private fun read(chunk: Chunk, start: Int) {
        val local = text.part(start, chunk.length)
        val plain = PlainText(chunk, local)
        // 到这个下标为止都在链接的文字里，那里的井号不算标签；都在图片的说明里，再套的图不会显示。
        var linkStop = 0
        var imageStop = 0
        frames.clear()
        for (at in chunk.nodes.indices) {
            while (frames.isNotEmpty() && frames[frames.size - 1].stop <= at) restore(frames.removeAt(frames.size - 1))
            val node = chunk.nodes[at]
            when (node.kind) {
                Kind.QUOTE -> enter(node, Block.Kind.QUOTE)
                Kind.CALLOUT -> enter(node, Block.Kind.CALLOUT)
                Kind.FOOTNOTE -> enter(node, Block.Kind.FOOTNOTE)
                Kind.ITEM -> enter(node, Block.Kind.LIST_ITEM)
                Kind.TASK -> {
                    enter(node, Block.Kind.LIST_ITEM)
                    addTask(chunk, at, start, plain)
                }
                Kind.HEADING -> addHeading(node, at, start, plain)
                Kind.LINK -> {
                    val link = chunk.links[node.from]
                    addLink(link, node, at, start, plain, isNested = at < imageStop)
                    linkStop = maxOf(linkStop, node.stop)
                    if (link.kind == Link.Kind.IMAGE) imageStop = maxOf(imageStop, node.stop)
                }
                Kind.TEXT -> if (at >= linkStop) {
                    Tags.scan(text, start + node.start, start + node.end) { tags.add(Tag(text.string(it.start + 1, it.end), it)) }
                }
                Kind.HTML_SPAN -> addHtmlLinks(node, start)
                Kind.HTML -> {
                    addBlock(Block.Kind.HTML, HtmlScan.words(chunk.words(node, local)), node, start)
                    addHtmlLinks(node, start)
                }
                Kind.TABLE -> addBlock(Block.Kind.TABLE, plain.string(at), node, start)
                Kind.CODE, Kind.INDENTED -> addBlock(Block.Kind.CODE, plain.string(at), node, start)
                Kind.MATH -> addBlock(Block.Kind.MATH, plain.string(at), node, start)
                Kind.DIAGRAM -> addBlock(Block.Kind.DIAGRAM, plain.string(at), node, start)
                Kind.CREDENTIAL -> addBlock(Block.Kind.CREDENTIAL, "", node, start)
                Kind.BLOCK_ID -> {
                    val name = chunk.names[node.from]
                    if (blocks.isNotEmpty() && blocks[blocks.size - 1].id == null) {
                        blocks[blocks.size - 1] = blocks[blocks.size - 1].copy(id = name)
                    }
                }
                Kind.PARAGRAPH, Kind.CALLOUT_TITLE -> {
                    val words = plain.string(at)
                    if (chunk.isFormula(at)) {
                        addBlock(Block.Kind.MATH, words.trimmed(), node, start)
                    } else {
                        addBlock(container ?: Block.Kind.PARAGRAPH, words, node, start, blockIdIn(chunk, at, local))
                    }
                }
                else -> {}
            }
        }
        frames.firstOrNull()?.let(::restore)
    }

    private fun blockIdIn(chunk: Chunk, at: Int, local: Units): String? {
        for (k in (at + 1) until chunk.nodes[at].stop) {
            if (chunk.nodes[k].kind == Kind.BLOCK_ID_SPAN) {
                val id = chunk.words(chunk.nodes[k], local).string()
                if (id.isNotEmpty()) return id
            }
        }
        return null
    }

    private fun enter(node: Node, kind: Block.Kind) {
        frames.add(Frame(node.stop, section, container))
        container = kind
    }

    private fun restore(frame: Frame) {
        section = frame.section
        container = frame.container
    }

    /** 结尾的空白不算。 */
    private fun trimmed(from: Int, to: Int): Span {
        var end = to
        while (end > from && isWhite(text[end - 1].code)) end--
        return Span(from, end)
    }

    private fun addBlock(kind: Block.Kind, words: String, node: Node, start: Int, id: String? = null) {
        blocks.add(Block(kind, words, section, trimmed(start + node.start, start + node.end), id))
    }

    private fun addHeading(node: Node, at: Int, start: Int, plain: PlainText) {
        val words = plain.string(at)
        val anchor = anchors.assign(plain.string(at, isAnchor = true))
        // 引用、列表里的标题不是这篇的结构，不拿来当题目。
        if (node.detail == 1 && frames.isEmpty() && title == null) title = words.trimmed().ifEmpty { null }
        section = headings.size
        headings.add(Heading(node.detail, words, anchor, trimmed(start + node.start, start + node.end)))
        val chunkIdx = document.starts.indexOf(start)
        val id = if (chunkIdx >= 0) blockIdIn(document.chunks[chunkIdx], at, text.part(start, document.chunks[chunkIdx].length)) else null
        addBlock(Block.Kind.HEADING, words, node, start, id)
    }

    /** 任务的文字只取它自己那一段，不含下面的子任务。 */
    private fun addTask(chunk: Chunk, at: Int, start: Int, plain: PlainText) {
        val node = chunk.nodes[at]
        val mark = start + node.from
        // 方括号后面可能什么都没写。
        val next = if (at + 1 < node.stop) chunk.nodes[at + 1] else null
        val hasWords = next?.kind == Kind.PARAGRAPH || next?.kind == Kind.HEADING
        val end = if (next != null && hasWords) start + next.end else mark + 2
        val words = if (hasWords) plain.string(at + 1) else ""
        tasks.add(TaskItem(node.isOn, words, trimmed(start + node.start, end), Span(mark, mark + 1)))
    }

    private fun addLink(link: LinkNode, node: Node, at: Int, start: Int, plain: PlainText, isNested: Boolean) {
        val label = when (link.kind) {
            Link.Kind.WIKI, Link.Kind.EMBED -> link.label
            Link.Kind.AUTO -> null
            // 一层套一层时每层都取一遍文字会越来越慢。
            Link.Kind.IMAGE -> if (isNested) null else plain.string(at)
            Link.Kind.MARKDOWN -> plain.string(at)
        }
        val place = if (link.definition == null) link.place.shifted(start) else places[link.definition] ?: Span.at(0)
        links.add(
            Link(
                link.kind, link.target.path, link.target.anchor, label?.takeIf { it.trimmed().isNotEmpty() },
                Span(start + node.start, start + node.end), place, link.target.isExternal,
            ),
        )
    }

    private fun addHtmlLinks(node: Node, start: Int) = HtmlScan.links(text, start + node.start, start + node.end) { links.add(it) }
}
