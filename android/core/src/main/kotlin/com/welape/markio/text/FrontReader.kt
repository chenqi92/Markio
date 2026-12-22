package com.welape.markio.text

/** 属性里一个字段的值怎么读。`more` 是键后面属于它的几行。 */
internal class FrontReader private constructor(private val text: Units, private val more: List<Span>) {
    private class Found(val value: FrontMatter.Value, val shape: Front.Shape, val range: Span, val items: List<Front.Item> = emptyList())

    private val moreStart: Int? get() = more.firstOrNull { !text.isWhite(it.start, it.end) }?.start

    private fun read(after: Int, end: Int): Found {
        val start = text.skipWhite(after, end)
        inline(start, end)?.let { return it }
        // 看不懂的原样留着。
        val from = if (isEmpty(text, after, end)) moreStart ?: start else start
        val range = Span(from, maxOf(from, more.lastOrNull()?.let { text.trimWhite(it.start, it.end).end } ?: end))
        return Found(FrontMatter.Value.Raw(text.string(range)), Front.Shape.Other, range)
    }

    private fun inline(start: Int, end: Int): Found? {
        if (isEmpty(text, start, end)) {
            return if (more.isEmpty()) Found(FrontMatter.Value.Text(""), Front.Shape.Empty, Span.at(start)) else blockList()
        }
        return when (text[start]) {
            '"', '\'' -> if (more.isEmpty()) line(start, end) else null
            '[' -> flowList(start, more.lastOrNull()?.end ?: end)
            '|', '>' -> blockText(start, end)
            '{', '&', '*', '!', '%', '@', '`' -> null
            else -> if (isItem(text, start, end)) null else if (more.isEmpty()) line(start, end) else folded(start, end)
        }
    }

    /** 一行里写完的文字、数字、布尔。 */
    private fun line(start: Int, end: Int): Found? {
        val item = scalar(start, end) ?: return null
        val value = if (item.quote == Front.Quote.NONE) YamlScalar.typed(item.text) else FrontMatter.Value.Text(item.text)
        return Found(value, Front.Shape.Scalar(item.quote), item.range)
    }

    /** 从 `start` 到行尾的一个值，去掉行尾注释。 */
    private fun scalar(start: Int, end: Int): Front.Item? {
        if (start < end && (text[start] == '"' || text[start] == '\'')) {
            val item = quoted(start, end) ?: return null
            val rest = text.skipWhite(item.range.end, end)
            return item.takeIf { rest == end || text[rest] == '#' && rest > item.range.end }
        }
        val comment = (start + 1 until end).firstOrNull { text[it] == '#' && text[it - 1].isBlank }
        return plain(start, text.trimWhite(start, comment ?: end).end)
    }

    private fun quoted(start: Int, end: Int): Front.Item? {
        val found = YamlScalar.unquote(text, start, end) ?: return null
        val quote = if (text[start] == '\'') Front.Quote.SINGLE else Front.Quote.DOUBLE
        return Front.Item(found.text, Span(start, found.end), Span(start + 1, found.end - 1), quote)
    }

    private fun plain(start: Int, end: Int): Front.Item {
        val range = Span(start, maxOf(start, end))
        return Front.Item(text.string(range), range, range)
    }

    private fun list(items: List<Front.Item>, shape: Front.Shape, range: Span): Found =
        Found(FrontMatter.Value.Items(items.map { it.text }), shape, range, items)

    /** `[a, "b", c]`，可以跨行。里面再套列表或映射的不读。 */
    private fun flowList(start: Int, limit: Int): Found? {
        val items = ArrayList<Front.Item>()
        var at = start + 1
        while (true) {
            at = text.skipWhite(at, limit)
            if (at >= limit) return null
            when (text[at]) {
                ']' -> return if (hasOnlyComments(at + 1, limit)) list(items, Front.Shape.FlowList, Span(start, at + 1)) else null
                ',' -> at++
                '[', '{', '&', '*', '!' -> return null
                '"', '\'' -> {
                    val item = quoted(at, limit) ?: return null
                    items.add(item)
                    at = item.range.end
                }
                else -> {
                    val close = (at until limit).firstOrNull { text[it] == ',' || text[it] == ']' } ?: return null
                    val item = plain(at, text.trimWhite(at, close).end)
                    if (isNested(item.text) || item.text.any { it.isNewline }) return null
                    items.add(item)
                    at = item.range.end
                }
            }
        }
    }

    /** 列表后面还有别的内容就是没写对，整个原样留着。 */
    private fun hasOnlyComments(from: Int, limit: Int): Boolean {
        var at = from
        while (at < limit) {
            val end = (at until limit).firstOrNull { text[it].isNewline } ?: limit
            if (!isEmpty(text, at, end)) return false
            at = end + 1
        }
        return true
    }

    private fun isNested(text: String): Boolean = ": " in text || text.endsWith(":")

    /** 每项一行。缩进要一致，每项只能是一个值，否则不读。 */
    private fun blockList(): Found? {
        val items = ArrayList<Front.Item>()
        var indent = -1
        for ((start, end) in more) {
            if (text.isWhite(start, end)) continue
            val width = text.run(' ', start)
            val sign = start + width
            if (text[sign] == '#') continue
            if (indent >= 0 && indent != width || text[sign] != '-') return null
            indent = width
            if (sign + 1 != end && !text[sign + 1].isBlank) return null
            val from = text.skipWhite(sign + 1, end)
            var item = scalar(from, end) ?: return null
            if (item.quote == Front.Quote.NONE) {
                // `- # 说明` 整个是注释；`- #茶` 不合 YAML，但很多人这样写标签，当文字。
                if (item.text == "#" || item.text.startsWith("# ")) item = plain(from, from)
                val isOther = item.text.isNotEmpty() && item.text[0] in "[{&*!|>"
                if (isOther || item.text.startsWith("- ") || isNested(item.text)) return null
            }
            items.add(item)
        }
        val last = items.lastOrNull() ?: return null
        val start = moreStart ?: return null
        return list(items, Front.Shape.BlockList(indent), Span(start, last.range.end))
    }

    /** `|` 保留换行，`>` 把连着的行接起来。结尾的空行不要。 */
    private fun blockText(start: Int, end: Int): Found? {
        var at = start + 1
        var explicit: Int? = null
        while (at < end && !text[at].isBlank) {
            val unit = text[at]
            val isGood = unit == '+' || unit == '-' || unit in '1'..'9'
            if (!isGood || at - start > 2) return null
            if (unit.isAsciiDigit && explicit == null) explicit = unit - '0'
            at++
        }
        if (!isEmpty(text, at, end) || more.isEmpty()) return null
        val indent = explicit ?: moreStart?.let { text.run(' ', it) } ?: return null
        val lines = more.map { text.string(it.start + minOf(indent, text.run(' ', it.start)), it.end) }
        val content = if (text[start] == '|') lines.joinToString("\n") else fold(lines)
        return other(content.trimmedEnd(), start)
    }

    /** 没有引号、直接折到下一行的文字。 */
    private fun folded(start: Int, end: Int): Found? {
        val first = text.string(start, text.trimWhite(start, end).end)
        if (" #" in first || more.isEmpty()) return null
        return other(fold(listOf(first) + more.map { text.string(text.trimWhite(it.start, it.end)) }), start)
    }

    private fun other(words: String, start: Int): Found {
        val last = more[more.size - 1]
        return Found(FrontMatter.Value.Text(words), Front.Shape.Other, Span(start, text.trimWhite(last.start, last.end).end))
    }

    companion object {
        /** `after` 是冒号后面的位置。 */
        class Key(val name: String, val after: Int)

        /** `key:` 后面跟空白或行尾才算；`https://…` 不算。 */
        fun key(text: Units, start: Int, end: Int): Key? {
            if (start >= end || text[start] in " \t#[{" || isItem(text, start, end)) return null
            fun endsAt(colon: Int) = text[colon] == ':' && (colon + 1 >= end || text[colon + 1].isBlank)
            YamlScalar.unquote(text, start, end)?.let { quoted ->
                val colon = text.skipWhite(quoted.end, end)
                return if (colon < end && endsAt(colon)) Key(quoted.text, colon + 1) else null
            }
            val colon = (start until end).firstOrNull(::endsAt) ?: return null
            val name = text.trimWhite(start, colon)
            return if (name.isEmpty) null else Key(text.string(start, name.end), colon + 1)
        }

        private fun isItem(text: Units, start: Int, end: Int): Boolean =
            text[start] == '-' && (start + 1 == end || text[start + 1] == ' ')

        /** 返回字段，以及有没有字段以外的内容。`end` 是结束那条 `---` 的行首。 */
        fun entries(text: Units, lines: List<Span>, end: Int): Pair<List<Front.Entry>, Boolean> {
            val entries = ArrayList<Front.Entry>()
            var hasOthers = false
            var at = 0
            while (at < lines.size) {
                val line = lines[at]
                val key = key(text, line.start, line.end)
                if (key == null) {
                    hasOthers = hasOthers || !text.isWhite(line.start, line.end)
                    at++
                    continue
                }
                val next = lastLine(text, lines, at, isEmpty(text, key.after, line.end))
                val found = FrontReader(text, lines.subList(at + 1, next)).read(key.after, line.end)
                // 空值的位置放在冒号后面，补值时好加空格。
                val range = if (found.shape == Front.Shape.Empty) Span.at(key.after) else found.range
                val stop = if (next < lines.size) lines[next].start else end
                entries.add(
                    Front.Entry(
                        key.name, found.value, found.shape, Span(line.start, range.end), key.after, range, found.items, Span(line.start, stop),
                    ),
                )
                at = next
            }
            return entries to hasOthers
        }

        /** 缩进的行，以及和键对齐的 `- ` 列表，都属于第 `at` 行的字段。返回到哪一行为止，不含。 */
        private fun lastLine(text: Units, lines: List<Span>, at: Int, isOpen: Boolean): Int {
            var next = at + 1
            for (index in at + 1 until lines.size) {
                val (start, end) = lines[index]
                if (text.isWhite(start, end) || text[start] == '#') continue
                if (!text[start].isBlank && !(isOpen && isItem(text, start, end))) break
                next = index + 1
            }
            return next
        }

        private fun isEmpty(text: Units, from: Int, end: Int): Boolean {
            val start = text.skipWhite(from, end)
            return start == end || text[start] == '#'
        }

        private fun fold(lines: List<String>): String {
            val out = StringBuilder()
            for (line in lines.map { it.trimmedEnd() }) {
                if (line.isEmpty()) {
                    out.append('\n')
                    continue
                }
                if (out.isNotEmpty() && out[out.length - 1] != '\n') out.append(' ')
                out.append(line)
            }
            return out.toString()
        }
    }
}
