package com.welape.markio.text

/** 正文里的 `#标签`。只在普通文字里找，代码、公式、网址、转义过的井号在语法树里是别的节点。 */
internal object Tags {
    /** 在 `from` 到 `to` 这段普通文字里找，前一个字到这一段外面去看。 */
    inline fun scan(text: Units, from: Int, to: Int, found: (Span) -> Unit) {
        var hash = text.find('#', from, to)
        while (hash >= 0) {
            val end = if (mayStart(text, hash)) nameEnd(text, hash + 1, to) else hash
            val isFound = end > hash && isName(text, hash + 1, end)
            if (isFound) found(Span(hash, end))
            hash = text.find('#', if (isFound) end else hash + 1, to)
        }
    }

    /** 属性里写的标签：去掉可能带着的井号和多余的斜杠。 */
    fun normalize(text: String): String? = text.trimmed().trimStart('#').trim('/').trimmed().ifEmpty { null }

    /**
     * 前面得是空白、标点或行首。跟在字、数字、`/`、`=`、`&` 后面的井号多半是网址锚点、颜色、
     * 编号，`{#…}` 是别的软件给标题指定锚点的写法。
     */
    fun mayStart(text: Units, hash: Int): Boolean {
        if (hash == 0) return true
        val last = text[hash - 1]
        // `==#标签==` 是高亮里的标签，单个等号是 `color=#…`。
        if (last == '=') return hash > 1 && text[hash - 2] == '='
        if (last.isPunctuation) return last in "([<>\"',;:!|*_~`)]}"
        val code = text.codeBefore(hash)
        return !isAlphabetOrNumber(code) && !isMark(code)
    }

    fun nameEnd(text: Units, from: Int, to: Int): Int {
        var at = from
        var isAfterSlash = true
        while (at < to) {
            val code = text.codeAt(at)
            val isSlash = code == '/'.code
            if (if (isSlash) isAfterSlash else !isNamePart(code)) break
            isAfterSlash = isSlash
            at += width(code)
        }
        while (at > from && (text[at - 1] == '/' || text[at - 1] == '-')) at--
        return at
    }

    private fun isNamePart(code: Int): Boolean = code == '_'.code || code == '-'.code || isAlphabetOrNumber(code) || isMark(code)

    /** 以数字开头的是编号，`#fff`、`#ff8800` 是颜色，`#___` 是留着填的空。 */
    fun isName(text: Units, from: Int, end: Int): Boolean {
        if (from >= end || isNumeric(text.codeAt(from))) return false
        var at = from
        var hasLetter = false
        var isHex = true
        while (at < end) {
            val code = text.codeAt(at)
            hasLetter = hasLetter || isAlphabet(code)
            isHex = isHex && code < 128 && code.toChar().isHexDigit
            at += width(code)
        }
        return hasLetter && !(isHex && (end - from).let { it == 3 || it == 4 || it == 6 || it == 8 })
    }
}
