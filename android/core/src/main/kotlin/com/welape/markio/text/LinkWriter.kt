package com.welape.markio.text

/** 把一个目标写成链接里的样子，照着原来的写法。 */
internal object LinkWriter {
    /**
     * 改几个链接的目标。`links` 是 `text` 里的全部链接，`wanted` 是要改的位置和没有编码的新目标。
     *
     * 写完要重新解析一遍核对：名字里的 `$`、反引号可能和前面的配成一对，把整个链接变成公式或代码。
     * 遇到这种情况，把有风险的字都编码再试。还不行就是空的。
     */
    fun edits(text: String, links: List<Link>, wanted: Map<Span, String>): List<TextEdit>? {
        for (isCareful in listOf(false, true)) {
            // 几个引用式链接共用一处定义，只改一次。
            val edits = links.distinctBy { it.targetRange }.mapNotNull { link ->
                val range = link.targetRange
                val new = wanted[range] ?: return@mapNotNull null
                val place = LinkPlace.of(link, text)
                // 换成网址时，原来的 `#标题` 是另一篇里的，跟着一起换掉。
                val end = if (place.isExternal(new)) place.anchorEnd(text, range.end) else range.end
                TextEdit(Span(range.start, end), place.write(new, text.cut(range), isCareful))
            }.sortedByDescending { it.range.start }
            if (readsBack(Edits.put(edits, text), links, wanted)) return edits.filter { text.cut(it.range) != it.text }
        }
        return null
    }

    /** 要改的都改对了，其余的链接一个没变。 */
    private fun readsBack(text: String, links: List<Link>, wanted: Map<Span, String>): Boolean {
        val after = analyze(text).links
        return after.size == links.size && links.indices.all { at ->
            val old = links[at]
            val new = after[at]
            var target = old.target
            var anchor = old.anchor
            wanted[old.targetRange]?.let { want ->
                target = want
                if (new.isExternal) {
                    target = want.substringBefore('#')
                    anchor = if ('#' in want) want.substringAfter('#') else null
                }
            }
            // 双链和裸网址读出来是编码过的，查找时会解开。
            new.kind == old.kind && new.anchor == anchor && (new.target == target || Target.decode(new.target) == target)
        }
    }
}

/** 目标写在哪里，决定哪些字符不能直接写。 */
internal enum class LinkPlace {
    WIKI,

    /** `<…>` 里，空格可以直接写。 */
    ANGLE,
    BARE,
    HTML,

    /** 网址本身，后面没有东西把它和正文隔开。 */
    AUTO;

    fun isExternal(target: String): Boolean = if (this == WIKI) Target.named(target, null).isExternal else Target.hasScheme(target)

    /** 目标后面跟着的 `#标题` 到哪里为止，没有就是 `from`。 */
    fun anchorEnd(text: String, from: Int): Int {
        if (from >= text.length || text[from] !in "#?\\&") return from
        for (at in from until text.length) {
            val isEnd = when (this) {
                WIKI -> text[at] == '|' || text.startsWith("]]", at)
                ANGLE -> text[at] == '>'
                else -> text[at].isSpace || text[at] in ")>\"'"
            }
            if (isEnd) return at
        }
        return text.length
    }

    /**
     * `target` 是没有编码过的路径或完整网址，`like` 是原来写的目标。
     *
     * 该编码的才编码：原来写的是 `%E8%8C%B6` 就继续这样写，原来写的是“茶”就还写“茶”。`isCareful` 时
     * 除了字母、数字和路径里常见的几个符号，全部编码。
     */
    fun write(target: String, like: String, isCareful: Boolean): String {
        val letters = target.codes()
        val isExternal = isExternal(target)
        if (this == WIKI) return wiki(letters, isExternal, isCareful)
        val escapesAll = this == AUTO || hasEncodedLetters(like.codes())
        val keepsSpaces = this == ANGLE && "%20" !in like
        val keepsBrackets = matchesBrackets(target)
        val out = StringBuilder()
        letters.forEachIndexed { at, letter ->
            if (letter == '&'.code && startsEntity(letters, at)) {
                out.append("&amp;")
                return@forEachIndexed
            }
            val isPlain = if (isCareful && !isExternal && isRisky(letter)) false else when (if (letter < 128) letter.toChar() else END) {
                ' ' -> keepsSpaces && at > 0 && at < letters.size - 1
                '(', ')' -> keepsBrackets
                '<', '>', '"', '`', '\\', '|', '$' -> false
                '\'' -> this != HTML
                '#', '?' -> isExternal
                '%' -> isExternal || !startsEscape(letters, at)
                else -> !isControl(letter) && (letter < 128 || !escapesAll)
            }
            push(letter, isPlain, out)
        }
        return out.toString()
    }

    companion object {
        fun of(link: Link, text: String): LinkPlace {
            val start = link.targetRange.start
            return when {
                link.kind == Link.Kind.WIKI || link.kind == Link.Kind.EMBED -> WIKI
                link.kind == Link.Kind.AUTO -> AUTO
                text[link.range.start] == '<' -> HTML
                start > 0 && text[start - 1] == '<' -> ANGLE
                else -> BARE
            }
        }

        /** 双链里不解码，能直接写的都直接写。写不了的编码，解析时原样找不到会再解码一次。 */
        private fun wiki(letters: IntArray, isExternal: Boolean, isCareful: Boolean): String {
            val from = letters.indexOfFirst { !isWhite(it) }.let { if (it < 0) letters.size else it }
            val to = letters.indexOfLast { !isWhite(it) }
            fun isPlain(at: Int): Boolean {
                val letter = letters[at]
                if (isControl(letter) || letter < 128 && letter.toChar() in "|[]") return false
                if (!isExternal && (letter == '#'.code || isCareful && isRisky(letter))) return false
                return !isWhite(letter) || at in from..to
            }
            val isClean = letters.indices.all(::isPlain)
            val out = StringBuilder()
            for (at in letters.indices) push(letters[at], isPlain(at) && (isClean || !startsEscape(letters, at)), out)
            return out.toString()
        }

        private fun push(letter: Int, isPlain: Boolean, out: StringBuilder) {
            if (isPlain) {
                out.appendCodePoint(letter)
                return
            }
            for (byte in String(Character.toChars(letter)).toByteArray()) {
                out.append('%').append(DIGITS[byte.toInt() shr 4 and 15]).append(DIGITS[byte.toInt() and 15])
            }
        }

        private const val DIGITS = "0123456789ABCDEF"

        private fun isRisky(letter: Int): Boolean =
            !isAlphabetOrNumber(letter) && letter != '/'.code && letter != '.'.code && letter != '-'.code

        /** `%E8` 这样编码过的非 ASCII 字符。`%20` 不算，那只是不得不编码。 */
        private fun hasEncodedLetters(old: IntArray): Boolean =
            old.all { it < 128 } && old.indices.any { startsEscape(old, it) && old[it + 1] >= '8'.code }

        private fun startsEscape(letters: IntArray, at: Int): Boolean =
            letters[at] == '%'.code && at + 2 < letters.size && isHex(letters[at + 1]) && isHex(letters[at + 2])

        private fun isHex(letter: Int): Boolean = letter < 128 && letter.toChar().isHexDigit

        /** 直接写会被读成实体的 `&…;`。 */
        private fun startsEntity(letters: IntArray, at: Int): Boolean {
            var end = at + 1
            while (end < letters.size && letters[end] < 128 && letters[end].toChar().let { it == '#' || it.isAsciiWord }) end++
            return end > at + 1 && end < letters.size && letters[end] == ';'.code
        }

        /** 括号成对、嵌套不太深时才能直接写在 `(…)` 里。 */
        private fun matchesBrackets(target: String): Boolean {
            var depth = 0
            for (letter in target) {
                if (letter == '(') depth++ else if (letter == ')') depth--
                if (depth !in 0..30) return false
            }
            return depth == 0
        }
    }
}
