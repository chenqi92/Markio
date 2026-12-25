package com.welape.markio.text

import java.util.Locale

/**
 * 没连上的提及：正文里提到了某篇标题或别名、又没写成链接的地方，可逐处或全部连成双链。
 * 规则和用例在 `dialect/mention.json`。
 */
object Mentions {
    data class Hit(
        val range: Span,
        val lineRange: Span,
        val matched: String,
        val markedLine: String,
    )

    fun find(text: String, title: String, aliases: List<String> = emptyList()): List<Hit> {
        val seen = HashSet<String>()
        val terms = (listOf(title) + aliases)
            .map { it.trim() }
            .filter { isSearchableName(it) && seen.add(it.lowercase(Locale.ROOT)) }
            .sortedByDescending { it.length }
        if (terms.isEmpty()) return emptyList()

        val excluded = excludedRanges(text)
        fun isExcluded(span: Span): Boolean {
            for (r in excluded) {
                if (r.end <= span.start) continue
                if (r.start >= span.end) break
                return true
            }
            return false
        }

        class TermSpec(val raw: String, val lower: String, val startsLatin: Boolean, val endsLatin: Boolean)
        val specs = terms.map { term ->
            val firstCp = term.codePointAt(0)
            val lastCp = term.codePointBefore(term.length)
            TermSpec(term, term.lowercase(Locale.ROOT), isLatinWordScalar(firstCp), isLatinWordScalar(lastCp))
        }

        val hits = ArrayList<Hit>()
        var lineStart = 0
        while (lineStart < text.length) {
            var lineEnd = lineStart
            while (lineEnd < text.length && text[lineEnd] != '\n' && text[lineEnd] != '\r') lineEnd++
            val lineRange = Span(lineStart, lineEnd)

            var pos = lineStart
            while (pos < lineEnd) {
                if (isExcluded(Span(pos, pos + 1))) {
                    pos++
                    continue
                }
                var matchedHere: Span? = null
                for (candidate in specs) {
                    val len = candidate.raw.length
                    if (pos + len > lineEnd) continue
                    val span = Span(pos, pos + len)
                    if (isExcluded(span)) continue
                    if (!text.regionMatches(pos, candidate.raw, 0, len, ignoreCase = true)) continue
                    if (candidate.startsLatin && pos > 0 && isLatinWordScalar(text.codePointBefore(pos))) continue
                    if (candidate.endsLatin && pos + len < text.length && isLatinWordScalar(text.codePointAt(pos + len))) continue
                    matchedHere = span
                    break
                }
                if (matchedHere != null) {
                    val matchedText = text.substring(matchedHere.start, matchedHere.end)
                    val before = text.substring(lineStart, matchedHere.start)
                    val after = text.substring(matchedHere.end, lineEnd)
                    hits.add(Hit(matchedHere, lineRange, matchedText, "$before‹$matchedText›$after"))
                    pos = matchedHere.end
                } else {
                    pos += Character.charCount(text.codePointAt(pos))
                }
            }

            lineStart = lineEnd
            if (lineStart < text.length && text[lineStart] == '\r') lineStart++
            if (lineStart < text.length && text[lineStart] == '\n') lineStart++
        }
        return hits
    }

    fun link(text: String, at: Int, title: String, aliases: List<String> = emptyList()): String? {
        val all = find(text, title, aliases)
        if (at !in all.indices) return null
        return applyLinks(listOf(all[at]), text, title)
    }

    fun linkAll(text: String, title: String, aliases: List<String> = emptyList()): String? {
        val all = find(text, title, aliases)
        if (all.isEmpty()) return null
        return applyLinks(all, text, title)
    }

    private fun applyLinks(targets: List<Hit>, text: String, title: String): String {
        val tableBlocks = analyze(text).blocks.filter { it.kind == Block.Kind.TABLE }.map { it.range }
        fun isInTable(range: Span): Boolean = tableBlocks.any { range.start >= it.start && range.end <= it.end }

        val sb = StringBuilder(text.length + targets.size * 8)
        var cursor = 0
        for (hit in targets.sortedBy { it.range.start }) {
            sb.append(text, cursor, hit.range.start)
            if (hit.matched == title) {
                sb.append("[[").append(title).append("]]")
            } else {
                val sep = if (isInTable(hit.range)) "\\|" else "|"
                sb.append("[[").append(title).append(sep).append(hit.matched).append("]]")
            }
            cursor = hit.range.end
        }
        sb.append(text, cursor, text.length)
        return sb.toString()
    }

    private fun isSearchableName(name: String): Boolean {
        if (name.isEmpty()) return false
        var cpCount = 0
        var hasCjk = false
        var i = 0
        while (i < name.length) {
            val cp = name.codePointAt(i)
            cpCount++
            if (isCjkScalar(cp)) hasCjk = true
            i += Character.charCount(cp)
        }
        return if (hasCjk) cpCount >= 2 else cpCount >= 3
    }

    private fun isCjkScalar(cp: Int): Boolean =
        cp in 0x3400..0x4DBF ||
            cp in 0x4E00..0x9FFF ||
            cp in 0xF900..0xFAFF ||
            cp in 0x20000..0x2FA1F ||
            cp in 0x3040..0x30FF ||
            cp in 0xAC00..0xD7AF

    private fun isLatinWordScalar(cp: Int): Boolean {
        if (isCjkScalar(cp)) return false
        return Character.isLetterOrDigit(cp) || cp == '_'.code
    }

    private fun excludedRanges(text: String): List<Span> {
        val analysis = analyze(text)
        val ranges = ArrayList<Span>()
        analysis.front?.let { ranges.add(Span(0, minOf(text.length, it.range.end + 1))) }
        for (block in analysis.blocks) {
            when (block.kind) {
                Block.Kind.CODE, Block.Kind.CREDENTIAL, Block.Kind.MATH, Block.Kind.DIAGRAM, Block.Kind.HTML ->
                    ranges.add(block.range)
                else -> Unit
            }
        }
        for (link in analysis.links) ranges.add(link.range)

        val preMerged = merge(ranges)
        var i = 0
        while (i < text.length) {
            val hit = preMerged.firstOrNull { i >= it.start && i < it.end }
            if (hit != null) {
                i = hit.end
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
                    ranges.add(Span(i, found))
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
                    ranges.add(Span(i, found))
                    i = found
                    continue
                }
            }
            if (u == '<') {
                var close = i + 1
                while (close < text.length && text[close] != '\n' && text[close] != '\r' && text[close] != '>') close++
                if (close < text.length && text[close] == '>') {
                    val inner = text.substring(i + 1, close)
                    if (inner.contains("://") || inner.startsWith("mailto:")) {
                        ranges.add(Span(i, close + 1))
                        i = close + 1
                        continue
                    }
                }
            }
            i++
        }
        return merge(ranges)
    }

    private fun merge(ranges: List<Span>): List<Span> {
        val sorted = ranges.filter { !it.isEmpty }.sortedBy { it.start }
        val out = ArrayList<Span>(sorted.size)
        for (r in sorted) {
            val last = out.lastOrNull()
            if (last != null && r.start <= last.end) {
                out[out.lastIndex] = Span(last.start, maxOf(last.end, r.end))
            } else {
                out.add(r)
            }
        }
        return out
    }
}
