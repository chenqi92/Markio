package com.welape.markio.text

import java.util.TreeSet

/**
 * 显式“中英文之间加空格”动作：只在用户触发该动作时改，不在存盘时偷偷改。
 * 规则和用例在 `dialect/spacing.json`。
 */
object CjkSpacing {
    /** 对全文或选中范围执行中英文加空格。无需改动时返回 `null`。 */
    fun format(text: String, range: Span? = null): String? {
        val target = range ?: Span(0, text.length)
        if (target.start < 0 || target.end > text.length || target.isEmpty) return null

        val analysis = analyze(text)
        val locked = ArrayList<Span>()
        val codeSpans = ArrayList<Span>()

        analysis.front?.let { front ->
            locked.add(Span(0, minOf(text.length, front.range.end + 1)))
        }
        for (block in analysis.blocks) {
            when (block.kind) {
                Block.Kind.CODE, Block.Kind.CREDENTIAL, Block.Kind.MATH, Block.Kind.DIAGRAM, Block.Kind.HTML ->
                    locked.add(block.range)
                else -> Unit
            }
        }
        for (tag in analysis.tags) locked.add(tag.range)
        for (link in analysis.links) {
            when (link.kind) {
                Link.Kind.WIKI, Link.Kind.EMBED -> {
                    val barOffset = findWikiPipe(text, link.range)
                    if (barOffset != null) {
                        locked.add(Span(link.range.start, barOffset + 1))
                        val closeStart = maxOf(barOffset + 1, link.range.end - 2)
                        locked.add(Span(closeStart, link.range.end))
                    } else {
                        locked.add(link.range)
                    }
                }
                Link.Kind.MARKDOWN, Link.Kind.IMAGE -> {
                    val closeBracket = findMarkdownCloseBracket(text, link.range)
                    if (closeBracket != null) {
                        locked.add(Span(closeBracket, link.range.end))
                    } else {
                        locked.add(link.range)
                    }
                }
                Link.Kind.AUTO -> locked.add(link.range)
            }
        }

        scanInlineCodeAndMath(text, locked, codeSpans, locked)
        val allLocked = mergeRanges(locked + codeSpans)

        fun isLocked(index: Int): Boolean {
            var lo = 0
            var hi = allLocked.size
            while (lo < hi) {
                val mid = (lo + hi) ushr 1
                val r = allLocked[mid]
                when {
                    r.end <= index -> lo = mid + 1
                    r.start > index -> hi = mid
                    else -> return true
                }
            }
            return false
        }

        val insertions = TreeSet<Int>()

        for (span in codeSpans) {
            if (span.start in target.start..target.end) {
                val prev = scalarBefore(text, span.start)
                if (prev != null && isCjkIdeograph(prev)) insertions.add(span.start)
            }
            if (span.end in target.start..target.end) {
                val next = scalarAt(text, span.end)
                if (next != null && isCjkIdeograph(next.first)) insertions.add(span.end)
            }
        }

        var i = target.start
        while (i < target.end) {
            if (isLocked(i)) {
                i++
                continue
            }
            val (leftScalar, leftLen) = scalarAt(text, i) ?: run {
                i++
                continue
            }
            val afterLeft = i + leftLen
            if (afterLeft >= target.end) break

            var markEnd = afterLeft
            while (markEnd < target.end && !isLocked(markEnd) && isEmphasisMark(text[markEnd])) {
                markEnd++
            }
            if (markEnd < target.end && !isLocked(markEnd)) {
                val right = scalarAt(text, markEnd)
                if (right != null) {
                    val hasMarks = markEnd > afterLeft
                    if (isCjkIdeograph(leftScalar) && isLatinOrDigitStart(right.first)) {
                        insertions.add(afterLeft)
                    } else if (isLatinOrDigitEnd(leftScalar, text, i) && isCjkIdeograph(right.first)) {
                        insertions.add(if (hasMarks) markEnd else afterLeft)
                    }
                }
            }
            i = afterLeft
        }

        val validInsertions = insertions.filter { pos ->
            pos in 1 until text.length && text[pos - 1] != ' ' && text[pos] != ' '
        }
        if (validInsertions.isEmpty()) return null

        val sb = StringBuilder(text.length + validInsertions.size)
        var cursor = 0
        for (pos in validInsertions) {
            sb.append(text, cursor, pos)
            sb.append(' ')
            cursor = pos
        }
        sb.append(text, cursor, text.length)
        return sb.toString()
    }

    private fun isEmphasisMark(ch: Char): Boolean = ch == '*' || ch == '_' || ch == '~' || ch == '='

    private fun isCjkIdeograph(cp: Int): Boolean =
        cp in 0x3400..0x4DBF ||
            cp in 0x4E00..0x9FFF ||
            cp in 0xF900..0xFAFF ||
            cp in 0x20000..0x2FA1F ||
            cp in 0x3040..0x309F ||
            cp in 0x30A0..0x30FF

    private fun isAsciiAlphaNum(cp: Int): Boolean =
        cp in 0x30..0x39 || cp in 0x41..0x5A || cp in 0x61..0x7A

    private fun isLatinOrDigitStart(cp: Int): Boolean = isAsciiAlphaNum(cp)

    private fun isLatinOrDigitEnd(cp: Int, text: String, index: Int): Boolean {
        if (isAsciiAlphaNum(cp)) return true
        if (cp == '%'.code || cp == '℃'.code || cp == '°'.code) {
            val prev = scalarBefore(text, index)
            if (prev != null && prev in 0x30..0x39) return true
        }
        return false
    }

    private fun findWikiPipe(text: String, range: Span): Int? {
        var i = range.start
        while (i < range.end) {
            if (text[i] == '\\') {
                i += 2
                continue
            }
            if (text[i] == '|') return i
            i++
        }
        return null
    }

    private fun findMarkdownCloseBracket(text: String, range: Span): Int? {
        var depth = 0
        var i = range.start
        if (i < range.end && text[i] == '!') i++
        while (i < range.end) {
            val u = text[i]
            if (u == '\\') {
                i += 2
                continue
            }
            if (u == '[') depth++
            else if (u == ']') {
                depth--
                if (depth == 0) return i
            }
            i++
        }
        return null
    }

    private fun scanInlineCodeAndMath(
        text: String,
        existingLocked: List<Span>,
        codeSpans: MutableList<Span>,
        mathSpans: MutableList<Span>,
    ) {
        val locked = mergeRanges(existingLocked)
        fun inLocked(pos: Int): Span? = locked.firstOrNull { pos >= it.start && pos < it.end }

        var i = 0
        while (i < text.length) {
            val skip = inLocked(i)
            if (skip != null) {
                i = skip.end
                continue
            }
            val u = text[i]
            if (u == '\\') {
                i += 2
                continue
            }
            if (u == '`') {
                var ticks = 1
                while (i + ticks < text.length && text[i + ticks] == '`') ticks++
                var close = i + ticks
                var found = -1
                while (close < text.length && text[close] != '\n' && text[close] != '\r') {
                    if (text[close] == '`') {
                        var run = 1
                        while (close + run < text.length && text[close + run] == '`') run++
                        if (run == ticks) {
                            found = close + run
                            break
                        }
                        close += run
                    } else {
                        close++
                    }
                }
                if (found >= 0) {
                    codeSpans.add(Span(i, found))
                    i = found
                    continue
                }
                i += ticks
                continue
            }
            if (u == '$') {
                val double = i + 1 < text.length && text[i + 1] == '$'
                val step = if (double) 2 else 1
                var close = i + step
                var found = -1
                while (close < text.length && (double || (text[close] != '\n' && text[close] != '\r'))) {
                    if (text[close] == '\\') {
                        close += 2
                        continue
                    }
                    if (text[close] == '$') {
                        if (double) {
                            if (close + 1 < text.length && text[close + 1] == '$') {
                                found = close + 2
                                break
                            }
                        } else {
                            found = close + 1
                            break
                        }
                    }
                    close++
                }
                if (found >= 0) {
                    mathSpans.add(Span(i, found))
                    i = found
                    continue
                }
            }
            i++
        }
    }

    private fun mergeRanges(ranges: List<Span>): List<Span> {
        val sorted = ranges.filter { !it.isEmpty }.sortedBy { it.start }
        val merged = ArrayList<Span>(sorted.size)
        for (r in sorted) {
            val last = merged.lastOrNull()
            if (last != null && r.start <= last.end) {
                merged[merged.lastIndex] = Span(last.start, maxOf(last.end, r.end))
            } else {
                merged.add(r)
            }
        }
        return merged
    }

    private fun scalarAt(text: String, index: Int): Pair<Int, Int>? {
        if (index !in text.indices) return null
        val cp = text.codePointAt(index)
        return cp to Character.charCount(cp)
    }

    private fun scalarBefore(text: String, index: Int): Int? {
        if (index <= 0 || index > text.length) return null
        return text.codePointBefore(index)
    }
}
