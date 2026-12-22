package com.welape.markio.text

/** 原样写在 Markdown 里的 HTML：只认标签的边界和属性，不建树。 */
internal object HtmlScan {
    // region 块

    private val blocks = names(
        """
        address article aside base basefont blockquote body caption center col colgroup dd details dialog dir div dl dt
        fieldset figcaption figure footer form frame frameset h1 h2 h3 h4 h5 h6 head header hr html iframe legend li link
        main menu menuitem nav noframes ol optgroup option p param search section summary table tbody td tfoot th thead
        title tr track ul
        """,
    )

    private val raws = setOf("script", "pre", "textarea", "style")

    private fun names(words: String): Set<String> = words.trim().split(Regex("\\s+")).toSet()

    /** CommonMark 的七类 HTML 块。返回是第几类，都不是就是 0。 */
    fun blockStart(text: Units, at: Int, end: Int, inParagraph: Boolean): Int {
        val next = text[at + 1]
        if (next == '?') return 3
        if (next == '!') {
            if (text.has("--", at + 2)) return 2
            if (text.has("[cdata[", at + 2)) return 5
            return if (text[at + 2].isAsciiLetter) 4 else 0
        }
        val isClosing = next == '/'
        val name = tagName(text, at + if (isClosing) 2 else 1, end)
        if (name.end <= at + 1) return 0
        val after = if (name.end < end) text[name.end] else '\n'
        val isApart = after.isSpace || after == '>'
        if (!isClosing && name.text in raws && isApart) return 1
        if (name.text in blocks && (isApart || after == '/' && text[name.end + 1] == '>')) return 6
        // 别的标签要自己占一整行，而且不能打断一段。
        if (inParagraph) return 0
        val close = tag(text, at, end)
        return if (close >= 0 && text.trim(close, end).start == end) 7 else 0
    }

    /** 第 `type` 类的块在这一行有没有结束。 */
    fun closes(type: Int, text: Units, from: Int, to: Int): Boolean {
        fun has(word: String) = (from..to - word.length).any { text.has(word, it) }
        return when (type) {
            1 -> has("</script>") || has("</pre>") || has("</textarea>") || has("</style>")
            2 -> has("-->")
            3 -> has("?>")
            4 -> has(">")
            5 -> has("]]>")
            else -> false
        }
    }

    // endregion
    // region 行内

    private class Name(val text: String, val end: Int)

    private fun tagName(text: Units, from: Int, to: Int): Name {
        if (from >= to || !text[from].isAsciiLetter) return Name("", from)
        var at = from
        while (at < to && isNameUnit(text[at])) at++
        return Name(if (at - from > 12) "" else text.string(from, at).lowered(), at)
    }

    private fun isNameUnit(unit: Char): Boolean = unit.isAsciiWord || unit == '-'

    /** 从 `<` 开始的一个完整的标签，返回 `>` 后面的位置，不是就返回 -1。 */
    fun tag(text: Units, open: Int, end: Int): Int {
        val isClosing = text[open + 1] == '/'
        val from = open + if (isClosing) 2 else 1
        var at = tagName(text, from, end).end
        if (at <= from) return -1
        while (true) {
            val start = at
            while (at < end && text[at].isSpace) at++
            if (at >= end) return -1
            if (text[at] == '>') return at + 1
            if (isClosing) return -1
            if (text[at] == '/') return if (at + 1 < end && text[at + 1] == '>') at + 2 else -1
            if (at == start || !(text[at].isAsciiLetter || text[at] == '_' || text[at] == ':')) return -1
            while (at < end && (isNameUnit(text[at]) || text[at] == '_' || text[at] == ':' || text[at] == '.')) at++
            var value = skipSpaces(text, at, end)
            if (value >= end || text[value] != '=') continue
            value = skipSpaces(text, value + 1, end)
            if (value >= end) return -1
            val quote = text[value]
            if (quote == '"' || quote == '\'') {
                val close = text.find(quote, value + 1, end)
                if (close < 0) return -1
                at = close + 1
            } else {
                at = value
                while (at < end && !text[at].isSpace && text[at] !in "\"'=<>`") at++
                if (at == value) return -1
            }
        }
    }

    private fun skipSpaces(text: Units, from: Int, to: Int): Int {
        var at = from
        while (at < to && text[at].isSpace) at++
        return at
    }

    // endregion
    // region 看得见的字和链接

    /** 一个标签，位置按整段算。 */
    class Tag(val name: String, val isClosing: Boolean, val range: Span)

    /** 这些标签里面是别的语言，或者内容不该显示，连同内容一起略过。 */
    private val opaque = names("script style textarea title xmp iframe noembed noframes noscript template plaintext")

    /** 断行的标签，取纯文字时换成空白，免得前后两个词连起来。 */
    private val breaking = names(
        "br p div li tr td th h1 h2 h3 h4 h5 h6 blockquote summary section article table ul ol dl dt dd hr pre figcaption",
    )

    /** 从头到尾看一遍，分别给出文字和标签。注释、声明、脚本的内容都不给。 */
    private inline fun walk(text: Units, from: Int, end: Int, words: (Int, Int) -> Unit, tag: (Tag) -> Unit) {
        var at = from
        while (at < end) {
            if (text[at] != '<') {
                val next = text.find('<', at, end).orElse(end)
                words(at, next)
                at = next
                continue
            }
            if (text.has("<!--", at)) {
                at = comment(text, at, end)
                continue
            }
            if (text[at + 1] == '!' || text[at + 1] == '?') {
                at = text.find('>', at, end).let { if (it < 0) end else it + 1 }
                continue
            }
            val isClosing = text[at + 1] == '/'
            val start = at + if (isClosing) 2 else 1
            val name = tagName(text, start, end)
            if (name.end <= start) {
                words(at, at + 1)
                at++
                continue
            }
            val close = tagEnd(text, name.end, end)
            if (close < 0) return
            tag(Tag(name.text, isClosing, Span(at, close)))
            at = close
            if (!isClosing && name.text in opaque) at = closing(name.text, text, at, end)
        }
    }

    private fun Int.orElse(other: Int): Int = if (this < 0) other else this

    private fun comment(text: Units, at: Int, end: Int): Int {
        if (text[at + 4] == '>') return at + 5
        if (text.has("->", at + 4)) return at + 6
        val close = (at + 4 until end - 2).firstOrNull { text.has("-->", it) } ?: return end
        return close + 3
    }

    /** 标签到哪个 `>` 为止，引号里的不算。 */
    private fun tagEnd(text: Units, from: Int, to: Int): Int {
        var quote = END
        var isValue = false
        for (at in from until to) {
            val unit = text[at]
            if (quote != END) {
                if (unit == quote) quote = END
            } else if (unit == '>') {
                return at + 1
            } else if (isValue && (unit == '"' || unit == '\'')) {
                quote = unit
            }
            isValue = unit == '=' || isValue && unit.isSpace
        }
        return -1
    }

    private fun closing(name: String, text: Units, from: Int, to: Int): Int {
        var at = text.find('<', from, to)
        while (at >= 0) {
            if (text[at + 1] == '/' && tagName(text, at + 2, to).text == name) return at
            at = text.find('<', at + 1, to)
        }
        return to
    }

    /** 属性的值在哪里，不含引号。重复的以第一个为准。 */
    private fun attribute(name: String, tag: Tag, text: Units): Span? {
        val end = tag.range.end
        var at = tag.range.start + 1
        while (at < end && isNameUnit(text[at])) at++
        while (at < end) {
            if (text[at].isSpace || text[at] == '/' || text[at] == '>') {
                at++
                continue
            }
            val from = at++
            while (at < end && !text[at].isSpace && text[at] != '=' && text[at] != '/' && text[at] != '>') at++
            val isFound = text.string(from, at).lowered() == name
            var value = skipSpaces(text, at, end)
            if (value >= end || text[value] != '=') {
                if (isFound) return Span.at(at)
                continue
            }
            value = skipSpaces(text, value + 1, end)
            val quote = text[value]
            if (quote == '"' || quote == '\'') {
                val close = text.find(quote, value + 1, end).orElse(end)
                if (isFound) return Span(value + 1, maxOf(value + 1, close))
                at = close + 1
            } else {
                at = value
                while (at < end && !text[at].isSpace && text[at] != '>') at++
                if (isFound) return Span(value, at)
            }
        }
        return null
    }

    /** 去掉标签以后看得见的文字，给搜索用。 */
    fun words(text: Units): String {
        val out = StringBuilder()
        walk(text, 0, text.count, { from, to -> out.append(Entity.decode(text, from, to)) }) { if (it.name in breaking) out.append(' ') }
        return out.toString().words().joinToString(" ")
    }

    /** 直接写的 `<a href>` 和 `<img src>` 也是链接：改名时不跟着改，图就断了。位置按 `text` 算。 */
    fun links(text: Units, from: Int, to: Int, found: (Link) -> Unit) {
        walk(text, from, to, { _, _ -> }) { tag ->
            val isImage = tag.name == "img"
            if (tag.isClosing || !isImage && tag.name != "a") return@walk
            val value = attribute(if (isImage) "src" else "href", tag, text) ?: return@walk
            val place = text.trim(value.start, value.end)
            if (place.isEmpty) return@walk
            val url = Entity.decode(text, place.start, place.end)
            val target = Target.of(url)
            val alt = attribute("alt", tag, text)?.let { Entity.decode(text, it.start, it.end) }
            found(
                Link(
                    if (isImage) Link.Kind.IMAGE else Link.Kind.MARKDOWN, target.path, target.anchor, alt?.takeIf { it.trimmed().isNotEmpty() },
                    tag.range, Target.place(text, place.start, place.end, url), target.isExternal,
                ),
            )
        }
    }

    // endregion
}
