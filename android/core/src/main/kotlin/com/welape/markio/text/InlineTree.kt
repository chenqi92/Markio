package com.welape.markio.text

/** 把扫出来的几样按位置排成树。 */
internal fun InlineParser.emit() = InlineTree(this).build()

private class InlineTree(private val from: InlineParser) {
    private val chunk = from.chunk
    private val text = from.text
    private val pieces = from.pieces
    private val marks = from.marks
    private val entities = from.entities

    /** 用到第几个实体了。 */
    private var entity = 0

    /** 还没走完的几层。 */
    private val opens = ArrayList<InlineParser.Mark>()

    fun build() {
        if (marks.size > 1) marks.sortWith(compareBy<InlineParser.Mark> { it.start }.thenByDescending { it.end })
        var cursor = 0
        var piece = 0
        var mark = 0
        var links = 0
        while (true) {
            val stop = opens.lastOrNull()?.to ?: text.count
            val nextPiece = if (piece < pieces.size) pieces[piece].start else Int.MAX_VALUE
            val nextMark = if (mark < marks.size) marks[mark].start else Int.MAX_VALUE
            val next = minOf(stop, nextPiece, nextMark)
            words(cursor, next, isLinked = links > 0)
            if (next == nextMark && nextMark < stop) {
                val it = marks[mark++]
                val range = from.origin(it.start, it.end)
                it.node = chunk.nodes.size
                opens.add(it)
                chunk.nodes.add(Node(it.kind, range.start, range.end, it.link))
                if (it.kind == Kind.LINK) links++
                cursor = it.from
            } else if (next == nextPiece && nextPiece < stop) {
                val it = pieces[piece++]
                add(it)
                cursor = it.end
            } else if (opens.isNotEmpty()) {
                val it = opens.removeAt(opens.size - 1)
                chunk.nodes[it.node].stop = chunk.nodes.size
                if (it.kind == Kind.LINK) links--
                cursor = it.end
            } else {
                break
            }
        }
    }

    private fun add(piece: InlineParser.Piece) {
        val isBreak = piece.kind == Kind.SOFT_BREAK || piece.kind == Kind.HARD_BREAK
        val range = if (isBreak) from.origin(piece.from, piece.to) else from.origin(piece.start, piece.end)
        val node = Node(piece.kind, range.start, range.end, piece.from, piece.to, piece.detail)
        chunk.nodes.add(node)
        when (piece.kind) {
            Kind.LINK -> {
                node.from = piece.link
                node.to = 0
                if (piece.from < piece.to) append(piece.from, piece.to)
            }
            Kind.CODE_SPAN, Kind.MATH_SPAN, Kind.ESCAPE, Kind.HTML_SPAN, Kind.BLOCK_ID_SPAN -> setContent(node, piece.from, piece.to)
            else -> {}
        }
        node.stop = chunk.nodes.size
    }

    /** 两样东西中间的文字。 */
    private fun words(start: Int, to: Int, isLinked: Boolean) {
        if (start >= to) return
        var cursor = start
        if (from.hasMail && !isLinked) {
            var sign = text.find('@', cursor, to)
            while (sign >= 0) {
                val mail = BareLink.mail(text, sign, cursor, to)?.takeIf { !hasEntity(it) }
                if (mail != null) {
                    plain(cursor, mail.start)
                    addMail(mail)
                    cursor = mail.end
                }
                sign = text.find('@', mail?.end ?: (sign + 1), to)
            }
        }
        plain(cursor, to)
    }

    private fun addMail(mail: Span) {
        val shown = text.string(mail)
        val place = from.origin(mail.start, mail.end)
        val node = Node(Kind.LINK, place.start, place.end, chunk.links.size)
        chunk.nodes.add(node)
        val url = if (shown.lowered().startsWith("mailto:")) shown else "mailto:$shown"
        chunk.links.add(LinkNode(Link.Kind.AUTO, Target.of(url), place = place))
        append(mail.start, mail.end)
        node.stop = chunk.nodes.size
    }

    private fun hasEntity(range: Span): Boolean = entities.any { it.start < range.end && it.end > range.start }

    private fun plain(start: Int, to: Int) {
        if (start >= to) return
        while (entity < entities.size && entities[entity].end <= start) entity++
        if (entity >= entities.size || entities[entity].start >= to) return append(start, to)
        val range = from.origin(start, to)
        val begin = chunk.pool.count
        var at = start
        while (entity < entities.size && entities[entity].start < to) {
            val it = entities[entity++]
            chunk.pool.add(text, at, it.start)
            chunk.pool.add(it.text)
            at = it.end
        }
        chunk.pool.add(text, at, to)
        chunk.nodes.add(
            Node(Kind.TEXT, range.start, range.end, begin, chunk.pool.count, stop = chunk.nodes.size + 1, isPooled = true),
        )
    }

    private fun append(start: Int, to: Int) {
        val range = from.origin(start, to)
        val node = Node(Kind.TEXT, range.start, range.end, stop = chunk.nodes.size + 1)
        setContent(node, start, to)
        chunk.nodes.add(node)
    }

    /** 内容在原文里是连着的就指向原文，不然抄到 `pool` 里。 */
    private fun setContent(node: Node, start: Int, to: Int) {
        val range = from.origin(start, to)
        val isCode = node.kind == Kind.CODE_SPAN
        val hasBreak = (isCode || from.isCopied) && text.find('\n', start, to) >= 0
        if (range.length == to - start && !hasBreak) {
            node.from = range.start
            node.to = range.end
            return
        }
        node.isPooled = true
        node.from = chunk.pool.count
        for (at in start until to) chunk.pool.add(if (isCode && text[at] == '\n') ' ' else text[at])
        node.to = chunk.pool.count
    }
}
