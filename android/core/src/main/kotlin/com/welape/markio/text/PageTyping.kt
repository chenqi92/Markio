package com.welape.markio.text

/**
 * 排版视图里打字的帮手：括号和引号配对、选中包裹、跳过收尾、退格成对删除、美元符号公式与可选弯引号。
 * 规则和用例在 `dialect/typing.json`。
 */
object PageTyping {
    data class Outcome(val text: String, val selection: Span)

    private val bracketPairs = listOf(
        "(" to ")", "[" to "]", "{" to "}",
        "（" to "）", "《" to "》", "「" to "」", "『" to "』", "【" to "】", "〈" to "〉",
        "“" to "”", "‘" to "’",
    )

    private val deletePairs = setOf(
        "()", "[]", "{}", "（）", "《》", "「」", "『』", "【】", "〈〉",
        "\"\"", "''", "“”", "‘’", "``", "$$",
    )

    private val symmetricWrappers = setOf("*", "_", "~", "`", "=", "$")
    private val alwaysTriggers: Set<String> = buildSet {
        add("\"")
        add("$")
        for ((open, close) in bracketPairs) {
            add(open)
            add(close)
        }
    }

    fun mayHandleTyping(input: String, hasSelection: Boolean, smartQuotes: Boolean): Boolean {
        if (input.isEmpty() || input.codePointCount(0, input.length) != 1) return false
        if (input in alwaysTriggers) return true
        if (input == "'") return smartQuotes || hasSelection
        return hasSelection && input in symmetricWrappers
    }

    /** 打进一个字符 `input`（单个码位）。不用帮忙时返回 `null`，由编辑器照常规输入。 */
    fun type(input: String, text: String, selection: Span, smartQuotes: Boolean = false): Outcome? {
        if (selection.start < 0 || selection.end > text.length || selection.start > selection.end) return null
        if (!mayHandleTyping(input, !selection.isEmpty, smartQuotes)) return null

        val zone = contextZone(selection.start, text)
        if (zone == Zone.Forbidden) return null
        if (isEscapedByBackslash(text, selection.start)) return null

        if (!selection.isEmpty) {
            if (zone == Zone.Math) {
                val close = bracketClose(input, asciiOrCjkOnly = true) ?: return null
                return wrapSelection(text, selection, input, close)
            }
            val selectedText = text.substring(selection.start, selection.end)
            if (selectedText.contains('\n') || selectedText.contains('\r')) return null
            if (smartQuotes && input == "\"") return wrapSelection(text, selection, "“", "”")
            if (smartQuotes && input == "'") return wrapSelection(text, selection, "‘", "’")
            bracketClose(input, asciiOrCjkOnly = false)?.let { close ->
                return wrapSelection(text, selection, input, close)
            }
            if (input == "\"" || input == "'" || input in symmetricWrappers) {
                return wrapSelection(text, selection, input, input)
            }
            return null
        }

        val caret = selection.start
        val before = charBefore(text, caret)
        val after = charAfter(text, caret)

        // `$‸$` 里接着打 `$` 升级成 `$$‸$$`
        if (input == "$" && before == "$" && after == "$") {
            val beforePrev = if (caret >= 2) charBefore(text, caret - 1) else null
            if (beforePrev != "$") {
                return replace(text, Span(caret, caret), "$$", 1)
            }
        }

        if (zone == Zone.Math) {
            val close = bracketClose(input, asciiOrCjkOnly = true)
            if (close != null && (after == "$" || canPairBefore(after))) {
                return replace(text, Span(caret, caret), input + close, input.length)
            }
            if (isBracketCloser(input) && after == input) {
                return Outcome(text, Span(caret + input.length, caret + input.length))
            }
            return null
        }

        // 弯引号模式
        if (smartQuotes && input == "\"") {
            if (after == "”") return Outcome(text, Span(caret + 1, caret + 1))
            if (canPairBefore(after)) return replace(text, Span(caret, caret), "“”", 1)
            val mark = if (before == null || isWhitespaceOrOpener(before)) "“" else "”"
            return replace(text, Span(caret, caret), mark, 1)
        }
        if (smartQuotes && input == "'") {
            if (after == "’") return Outcome(text, Span(caret + 1, caret + 1))
            if (before != null && isWordScalar(before)) return replace(text, Span(caret, caret), "’", 1)
            if (canPairBefore(after)) return replace(text, Span(caret, caret), "‘’", 1)
            return replace(text, Span(caret, caret), "’", 1)
        }

        if (isBracketCloser(input)) {
            if (after == input) return Outcome(text, Span(caret + input.length, caret + input.length))
            return null
        }

        bracketClose(input, asciiOrCjkOnly = false)?.let { close ->
            if (!canPairBefore(after)) return null
            return replace(text, Span(caret, caret), input + close, input.length)
        }

        if (input == "$") {
            if (after == "$") return Outcome(text, Span(caret + 1, caret + 1))
            val allowedBefore = before == null || isWhitespaceOrOpener(before)
            if (!allowedBefore || !canPairBefore(after)) return null
            return replace(text, Span(caret, caret), "$$", 1)
        }

        if (input == "\"") {
            if (after == "\"") return Outcome(text, Span(caret + 1, caret + 1))
            val allowedBefore = before == null || (!isAsciiAlphaNum(before) && before != "\"")
            if (!allowedBefore || !canPairBefore(after)) return null
            return replace(text, Span(caret, caret), "\"\"", 1)
        }

        return null
    }

    /** 退格：光标夹在一对空的括号/引号中间时一起删掉；否则返回 `null`。 */
    fun backspace(text: String, selection: Span): Outcome? {
        if (!selection.isEmpty) return null
        val caret = selection.start
        if (caret <= 0 || caret >= text.length) return null
        val before = charBefore(text, caret) ?: return null
        val after = charAfter(text, caret) ?: return null
        if ((before + after) !in deletePairs) return null
        if (isEscapedByBackslash(text, caret - before.length)) return null
        if (contextZone(caret, text) == Zone.Forbidden) return null
        return replace(text, Span(caret - before.length, caret + after.length), "", 0)
    }

    private enum class Zone { Prose, Math, Forbidden }

    private fun contextZone(offset: Int, text: String): Zone {
        val analysis = analyze(text)
        val front = analysis.front
        if (front != null && offset >= front.range.start && offset <= front.range.end) return Zone.Forbidden
        for (block in analysis.blocks) {
            if (offset >= block.range.start && offset <= block.range.end) {
                when (block.kind) {
                    Block.Kind.CODE, Block.Kind.CREDENTIAL, Block.Kind.DIAGRAM, Block.Kind.HTML -> return Zone.Forbidden
                    Block.Kind.MATH -> return Zone.Math
                    else -> Unit
                }
            }
        }
        for (link in analysis.links) {
            if (link.kind == Link.Kind.AUTO && offset > link.range.start && offset < link.range.end) return Zone.Forbidden
            if (!link.targetRange.isEmpty && offset >= link.targetRange.start && offset <= link.targetRange.end) return Zone.Forbidden
        }

        var lineStart = offset
        while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r') lineStart--
        var lineEnd = offset
        while (lineEnd < text.length && text[lineEnd] != '\n' && text[lineEnd] != '\r') lineEnd++

        var i = lineStart
        while (i < lineEnd) {
            val u = text[i]
            if (u == '\\') {
                i += 2
                continue
            }
            if (u == '`') {
                var ticks = 1
                while (i + ticks < lineEnd && text[i + ticks] == '`') ticks++
                var close = i + ticks
                var foundClose = -1
                while (close < lineEnd) {
                    if (text[close] == '`') {
                        var run = 1
                        while (close + run < lineEnd && text[close + run] == '`') run++
                        if (run == ticks) {
                            foundClose = close + run
                            break
                        }
                        close += run
                    } else {
                        close++
                    }
                }
                if (foundClose >= 0) {
                    if (offset > i && offset < foundClose) return Zone.Forbidden
                    i = foundClose
                    continue
                }
                i += ticks
                continue
            }
            if (u == '<') {
                val gt = text.indexOf('>', i + 1).takeIf { it in (i + 1) until lineEnd }
                if (gt != null) {
                    val inside = text.substring(i + 1, gt)
                    if (inside.contains("://") || inside.startsWith("mailto:")) {
                        if (offset > i && offset <= gt) return Zone.Forbidden
                        i = gt + 1
                        continue
                    }
                }
            }
            if (u == '$') {
                val double = i + 1 < lineEnd && text[i + 1] == '$'
                val step = if (double) 2 else 1
                var close = i + step
                var foundEnd = -1
                while (close < lineEnd) {
                    if (text[close] == '\\') {
                        close += 2
                        continue
                    }
                    if (text[close] == '$') {
                        if (double) {
                            if (close + 1 < lineEnd && text[close + 1] == '$') {
                                foundEnd = close + 2
                                break
                            }
                        } else {
                            foundEnd = close + 1
                            break
                        }
                    }
                    close++
                }
                if (foundEnd >= 0) {
                    if (offset >= i + step && offset <= foundEnd - step && foundEnd - step > i + step) {
                        return Zone.Math
                    }
                    i = foundEnd
                    continue
                }
            }
            i++
        }
        return Zone.Prose
    }

    private fun isEscapedByBackslash(text: String, offset: Int): Boolean {
        var count = 0
        var i = offset - 1
        while (i >= 0 && text[i] == '\\') {
            count++
            i--
        }
        return (count and 1) == 1
    }

    private fun bracketClose(open: String, asciiOrCjkOnly: Boolean): String? {
        for ((o, c) in bracketPairs) {
            if (o == open) {
                if (asciiOrCjkOnly && (open == "“" || open == "‘")) return null
                return c
            }
        }
        return null
    }

    private fun isBracketCloser(ch: String): Boolean = bracketPairs.any { it.second == ch }

    private fun canPairBefore(after: String?): Boolean {
        if (after == null || after.isEmpty()) return true
        val cp = after.codePointAt(0)
        if (Character.isWhitespace(cp)) return true
        if (isBracketCloser(after) || after == "\"" || after == "'") return true
        return after.length == 1 && ",;.:!?，。；：！？、".contains(after[0])
    }

    private fun isWhitespaceOrOpener(ch: String): Boolean {
        if (ch.isEmpty()) return true
        if (Character.isWhitespace(ch.codePointAt(0))) return true
        return bracketPairs.any { it.first == ch }
    }

    private fun isAsciiAlphaNum(ch: String): Boolean {
        if (ch.length != 1) return false
        val c = ch[0]
        return (c in '0'..'9') || (c in 'A'..'Z') || (c in 'a'..'z')
    }

    private fun isWordScalar(ch: String): Boolean {
        if (ch.isEmpty()) return false
        val cp = ch.codePointAt(0)
        return Character.isLetterOrDigit(cp) || cp == '_'.code
    }

    private fun charBefore(text: String, offset: Int): String? {
        if (offset <= 0) return null
        if (offset >= 2 && text[offset - 1].isLowSurrogate() && text[offset - 2].isHighSurrogate()) {
            return text.substring(offset - 2, offset)
        }
        return text.substring(offset - 1, offset)
    }

    private fun charAfter(text: String, offset: Int): String? {
        if (offset >= text.length) return null
        if (offset + 1 < text.length && text[offset].isHighSurrogate() && text[offset + 1].isLowSurrogate()) {
            return text.substring(offset, offset + 2)
        }
        return text.substring(offset, offset + 1)
    }

    private fun wrapSelection(text: String, selection: Span, open: String, close: String): Outcome {
        val sb = StringBuilder(text.length + open.length + close.length)
        sb.append(text, 0, selection.start)
        sb.append(open)
        val selStart = sb.length
        sb.append(text, selection.start, selection.end)
        val selEnd = sb.length
        sb.append(close)
        sb.append(text, selection.end, text.length)
        return Outcome(sb.toString(), Span(selStart, selEnd))
    }

    private fun replace(text: String, range: Span, inserted: String, cursorOffsetInInserted: Int): Outcome {
        val sb = StringBuilder(text.length - range.length + inserted.length)
        sb.append(text, 0, range.start)
        sb.append(inserted)
        sb.append(text, range.end, text.length)
        val caret = range.start + cursorOffsetInInserted
        return Outcome(sb.toString(), Span(caret, caret))
    }
}
