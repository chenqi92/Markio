package com.welape.markio.text

// 各种写法的链接。

// region 方括号

internal fun InlineParser.openBracket(isImage: Boolean) {
    brackets.lastOrNull()?.hasInner = true
    val start = at
    at += if (isImage) 2 else 1
    brackets.add(InlineParser.Bracket(isImage, start, at, signs.size))
}

private fun InlineParser.dropBracket() {
    brackets.removeAt(brackets.size - 1)
    deadBrackets = minOf(deadBrackets, brackets.size)
}

internal fun InlineParser.closeBracket() {
    val close = at
    at++
    val open = brackets.lastOrNull() ?: return
    // 链接里不能再套链接。
    if (!open.isImage && brackets.size <= deadBrackets) return dropBracket()
    val kind = if (open.isImage) Link.Kind.IMAGE else Link.Kind.MARKDOWN
    val found = destination()
    if (found != null) {
        val url = Entity.unescape(text, found.place.start, found.place.end)
        val range = Target.place(text, found.place.start, found.place.end, url)
        at = found.end
        return addLink(open, close, LinkNode(kind, Target.of(url), place = origin(range.start, range.end)))
    }
    // `[文字][名字]`、`[名字][]`、`[名字]`。
    var key = ""
    var end = at
    val label = LinkScan.label(text, at)
    if (label >= 0) {
        key = foldName(text.string(at + 1, label - 1))
        end = label
    }
    if (key.isEmpty() && !open.hasInner) key = foldName(text.string(open.from, close))
    if (key.isNotEmpty()) {
        chunk.asked.add(key)
        val target = names.links[key]
        if (target != null) {
            at = end
            return addLink(open, close, LinkNode(kind, target, definition = key))
        }
    }
    if (!open.hasInner && !open.isImage && text[open.from] == '^' && close > open.from + 1) footnoteMark(open, close)
    dropBracket()
}

private fun InlineParser.footnoteMark(open: InlineParser.Bracket, close: Int) {
    val name = foldName(text.string(open.from + 1, close))
    chunk.asked.add("^$name")
    if (name !in names.notes) return
    pieces.removeAll { it.start > open.start }
    entities.removeAll { it.start > open.start }
    forgetSigns(open.signs)
    pieces.add(InlineParser.Piece(Kind.FOOTNOTE_MARK, open.start, at, chunk.names.size, 0))
    chunk.names.add(text.string(open.from + 1, close))
}

/** `(目标 "标题")`，从 `(` 开始。 */
private fun InlineParser.destination(): LinkScan.Destination? {
    if (text[at] != '(') return null
    val found = LinkScan.destination(text, LinkScan.skipSpaces(text, at + 1)) ?: return null
    var end = LinkScan.skipSpaces(text, found.end)
    val title = if (end > found.end) LinkScan.title(text, end) else -1
    if (title >= 0) end = LinkScan.skipSpaces(text, title)
    if (text[end] != ')') return null
    return LinkScan.Destination(text.trim(found.place.start, found.place.end), end + 1)
}

private fun InlineParser.addLink(open: InlineParser.Bracket, close: Int, link: LinkNode) {
    marks.add(InlineParser.Mark(Kind.LINK, open.start, open.from, close, at, chunk.links.size))
    chunk.links.add(link)
    dropBracket()
    pairSigns(open.signs)
    forgetSigns(open.signs)
    if (!open.isImage) deadBrackets = brackets.size
}

/** 里面不再认别的的链接。裸网址显示出来的就是地址自己，在 `words`。 */
private fun InlineParser.addLeaf(link: LinkNode, start: Int, words: Span = Span.at(0)) {
    pieces.add(InlineParser.Piece(Kind.LINK, start, at, words.start, words.end, chunk.links.size))
    chunk.links.add(link)
}

// endregion
// region 双链

/** `[[目标#标题|显示]]`。跨行的、目标和标题都空着的，不是双链。 */
internal fun InlineParser.wiki(isEmbed: Boolean): Boolean {
    val start = at
    val from = at + if (isEmbed) 3 else 2
    var end = from
    var bar = -1
    while (end < text.count && end - from <= 2000) {
        val unit = text[end]
        if (unit == ']' || unit == '[' || unit == '\n') break
        if (unit == '|' && bar < 0) bar = end
        if (unit == '\\' && text[end + 1].isPunctuation) {
            if (text[end + 1] == '|' && bar < 0) bar = end + 1
            end++
        }
        end++
    }
    if (text[end] != ']' || text[end + 1] != ']') return false
    var stop = if (bar < 0) end else bar
    if (bar >= 0 && stop > from && text[stop - 1] == '\\') stop--
    val hash = text.find('#', from, stop)
    val name = text.trimWhite(from, if (hash < 0) stop else hash)
    val anchor = if (hash < 0) Span.at(stop) else text.trimWhite(hash + 1, stop)
    if (name.isEmpty && anchor.isEmpty) return false
    val label = if (bar < 0) null else text.string(text.trimWhite(bar + 1, end)).replace("\\|", "|").ifEmpty { null }
    at = end + 2
    val target = Target.named(text.string(name), if (anchor.isEmpty) null else text.string(anchor))
    val place = if (name.isEmpty) origin(from, from) else origin(name.start, name.end)
    addLeaf(LinkNode(if (isEmbed) Link.Kind.EMBED else Link.Kind.WIKI, target, label, place), start)
    deadBrackets = brackets.size
    return true
}

// endregion
// region 尖括号

/** `<https://…>`、`<a@b.com>`、HTML 标签和注释。 */
internal fun InlineParser.angle(): Boolean {
    val start = at
    val close = text.addressEnd(start + 1)
    val isUrl = close >= 0 && text.isUrl(start + 1, close)
    if (isUrl || close >= 0 && text.isMail(start + 1, close)) {
        at = close + 1
        val url = (if (isUrl) "" else "mailto:") + Entity.unescape(text, start + 1, close)
        val place = Target.place(text, start + 1, close, url)
        addLeaf(LinkNode(Link.Kind.AUTO, Target.of(url), place = origin(place.start, place.end)), start, Span(start + 1, close))
        return true
    }
    val end = markup(start)
    if (end < 0) return false
    at = end
    pieces.add(InlineParser.Piece(Kind.HTML_SPAN, start, end, start, end))
    return true
}

/** `>` 在哪里，中间有空白就是 -1。 */
private fun Units.addressEnd(from: Int): Int {
    if (!this[from].isAsciiWord && !this[from].isPunctuation) return -1
    var end = from
    while (end < count && this[end] > ' ' && this[end] != '<' && this[end] != '>') end++
    return if (this[end] == '>') end else -1
}

private fun Units.isUrl(from: Int, to: Int): Boolean {
    val colon = find(':', from, minOf(to, from + 33))
    if (colon - from < 2 || !this[from].isAsciiLetter) return false
    return (from until colon).all { this[it].isAsciiWord || this[it] in "+-." }
}

private fun Units.isMail(from: Int, to: Int): Boolean {
    val sign = find('@', from, to)
    if (sign <= from || !(from until sign).all { this[it].isAsciiWord || this[it] in ".!#$%&'*+/=?^_`{|}~-" }) return false
    return string(sign + 1, to).split('.').all { part ->
        part.length in 1..63 && part.first() != '-' && part.last() != '-' && part.all { it.isAsciiWord || it == '-' }
    }
}

/** 标签、注释、声明到哪里为止，不是就是 -1。 */
private fun InlineParser.markup(start: Int): Int = when (text[start + 1]) {
    '?' -> find("?>", start + 2, '?')
    '!' -> when {
        text.has("--", start + 2) -> when {
            text[start + 4] == '>' -> start + 5
            text.has("->", start + 4) -> start + 6
            else -> find("-->", start + 4, '-')
        }
        text.has("[cdata[", start + 2) -> find("]]>", start + 9, '[')
        text[start + 2].isAsciiLetter -> find(">", start + 3, '!')
        else -> -1
    }
    else -> HtmlScan.tag(text, start, text.count)
}

/** 没有结尾的只找一次，一长串没写完的注释不会越来越慢。 */
private fun InlineParser.find(close: String, from: Int, kind: Char): Int {
    if (kind in unclosed) return -1
    for (at in from until text.count) if (text.has(close, at)) return at + close.length
    unclosed.add(kind)
    return -1
}

// endregion
// region 裸网址

/** 停在 `:` 或 `w` 上，看看是不是网址。 */
internal fun InlineParser.bareLink(): Boolean {
    if (brackets.isNotEmpty()) return false
    var start = at
    if (text[at] == ':') {
        if (text[at + 1] != '/' || text[at + 2] != '/') return false
        val floor = floor
        while (start > floor && at - start < 6 && text[start - 1].isAsciiLetter) start--
    } else {
        if (!text.has("www.", at)) return false
        if (at > 0 && !text[at - 1].isSpace && text[at - 1] !in "*_~([") return false
    }
    var length = BareLink.length(text, start)
    if (length == 0) return false
    if (length > 2 && text[start + length - 1] == '=' && text[start + length - 2] == '=' && isInHighlight()) length -= 2
    if (!BareLink.hasHost(text, start, start + length)) return false
    at = start + length
    val shown = text.string(start, at)
    val url = if (text[start].asciiLower == 'w') "http://$shown" else shown
    val place = Target.place(text, start, at, url)
    addLeaf(LinkNode(Link.Kind.AUTO, Target.of(url), place = origin(place.start, place.end)), start, Span(start, at))
    return true
}

/** `==见 https://a.com==`：结尾的等号是高亮的，不是网址的。 */
private fun InlineParser.isInHighlight(): Boolean {
    var at = lastSign
    while (at >= 0) {
        if (signs[at].unit == '=') return signs[at].canOpen
        at = signs[at].before
    }
    return false
}

// endregion

/** 裸网址到哪里为止。 */
internal object BareLink {
    private val heads = listOf("https://", "http://", "ftp://", "www.")

    /**
     * 从网址开头算起的长度，一个字都不剩时是 0。
     *
     * 遇到汉字、假名、韩文或中文标点就结束：网址本来只有 ASCII，中文后面又不打空格，不停下来
     * 会把整句话都算进去。只有域名本身就是中文时例外，那时到中文标点才结束。
     */
    fun length(text: Units, start: Int): Int {
        val head = heads.firstOrNull { text.has(it, start) }?.length ?: return 0
        var end = start + head
        val isNativeHost = isNative(text.codeAt(end))
        while (end < text.count) {
            val code = text.codeAt(end)
            val isOver = if (code < 128) {
                text[end].isSpace || text[end] == '<'
            } else {
                isWhite(code) || isCjkPunctuation(code) || !isNativeHost && isNative(code)
            }
            if (isOver) break
            end += width(code)
        }
        end = trimTail(text, start, end)
        return if (end > start + head) end - start else 0
    }

    private fun isNative(code: Int): Boolean = isHanOrKana(code) || isHangul(code) || isFullwidthWord(code)

    /** 结尾的标点不算网址：句末标点去掉，多出来的右括号去掉，像 `&amp;` 这样的整个去掉。 */
    private fun trimTail(text: Units, start: Int, from: Int): Int {
        var end = from
        var extra = 0
        for (at in start until end) if (text[at] == ')') extra++ else if (text[at] == '(') extra--
        while (end > start) {
            when (text[end - 1]) {
                '?', '!', '.', ',', ':', '*', '_', '~', '\'', '"' -> end--
                ')' -> {
                    if (extra <= 0) return end
                    extra--
                    end--
                }
                ';' -> {
                    var name = end - 1
                    while (name > start && text[name - 1].isAsciiWord) name--
                    end = if (name < end - 1 && name > start && text[name - 1] == '&') name - 1 else end - 1
                }
                else -> return end
            }
        }
        return end
    }

    /** 域名的样子对不对：开头不是标点，最后两段没有下划线，`www.` 后面还要有一个点。 */
    fun hasHost(text: Units, start: Int, end: Int): Boolean {
        val isWww = text[start].asciiLower == 'w'
        var at = start + 4
        if (!isWww) {
            val colon = text.find(':', start, end)
            if (colon < 0) return false
            at = colon + 3
        }
        if (at >= end || isSign(text.codeAt(at))) return false
        var dots = 0
        var bars = 0
        var lastBars = 0
        while (at < end) {
            val code = text.codeAt(at)
            if (code == '.'.code) {
                lastBars = bars
                bars = 0
                dots++
            } else if (code == '_'.code) {
                bars++
            } else if (code != '-'.code && isSign(code)) {
                break
            }
            at += width(code)
        }
        return dots > 10 || bars == 0 && lastBars == 0 && (dots > 0 || !isWww)
    }

    /** 从 `@` 往两边找出一个邮箱。 */
    fun mail(text: Units, sign: Int, from: Int, to: Int): Span? {
        var start = sign
        while (start > from && (text[start - 1].isAsciiWord || text[start - 1] in ".+-_")) start--
        var end = sign + 1
        if (start >= sign || end >= to || !text[end].isAsciiWord) return null
        val head = start - "mailto:".length
        if (head >= from && text.has("mailto:", head) && (head == 0 || !text[head - 1].isAsciiWord)) start = head
        var dots = 0
        while (end < to) {
            val unit = text[end]
            if (unit == '@') return null
            if (unit == '.' && end + 1 < to && text[end + 1].isAsciiWord) {
                dots++
            } else if (!unit.isAsciiWord && unit != '-' && unit != '_') {
                break
            }
            end++
        }
        return if (dots > 0 && text[end - 1].isAsciiLetter) Span(start, end) else null
    }
}
