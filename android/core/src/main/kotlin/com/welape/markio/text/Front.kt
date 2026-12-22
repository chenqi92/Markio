package com.welape.markio.text

/**
 * 文档开头的 YAML 属性。
 *
 * 只解释常用的写法：文字、数字、布尔、列表、多行文字。嵌套的、带锚点的一律原样留成 `Raw`，
 * 不丢也不改。每个值都记着自己在原文里的位置，编辑时只换那一段。
 */
internal data class Front(
    /** 含上下两条 `---`，不含最后的换行。 */
    val range: Span,
    /** 结束那条 `---` 的行首，新字段加在这里。 */
    val close: Int,
    /** 正文从哪里开始。 */
    val body: Int,
    val entries: List<Entry>,
    /** 字段以外还有注释或看不懂的行。 */
    val hasOtherLines: Boolean,
) {
    data class Entry(
        val key: String,
        val value: FrontMatter.Value,
        val shape: Shape,
        /** 从键名到值的末尾。 */
        val range: Span,
        /** 冒号后面那个位置。 */
        val afterColon: Int,
        /** 只有值。空着的时候是冒号后面那个位置。 */
        val valueRange: Span,
        /** 列表的每一项。 */
        val items: List<Item>,
        /** 占的整行，含最后的换行。 */
        val lines: Span,
    )

    /** 值是怎么写的，改的时候照着写。 */
    sealed interface Shape {
        data object Empty : Shape
        data class Scalar(val quote: Quote) : Shape

        /** `[a, b]` */
        data object FlowList : Shape

        /** 每项一行，`- ` 前面空几格。 */
        data class BlockList(val indent: Int) : Shape

        /** 跨行的文字、嵌套和其他写法。 */
        data object Other : Shape
    }

    enum class Quote { NONE, SINGLE, DOUBLE }

    /** `range` 含引号，`inner` 不含。 */
    data class Item(val text: String, val range: Span, val inner: Span, val quote: Quote = Quote.NONE)

    val matter: FrontMatter get() = FrontMatter(range, entries.map { FrontMatter.Field(it.key, it.value, it.range) })

    /** 重复的键以第一个为准。 */
    fun entry(key: String): Entry? = entries.firstOrNull { isSameText(it.key, key) }

    /** 标签写在 `tags` 或 `tag` 里，可以是列表，也可以是逗号、空格隔开的一行。 */
    fun tags(text: Units): List<Item> = entries.filter { it.key.lowered() in setOf("tags", "tag") }.flatMap { entry ->
        when {
            entry.value is FrontMatter.Value.Items -> entry.items
            entry.shape is Shape.Scalar -> tagLine(text, entry.valueRange, if (entry.shape.quote == Quote.NONE) 0 else 1)
            else -> emptyList()
        }
    }

    private fun tagLine(text: Units, range: Span, side: Int): List<Item> {
        val words = ArrayList<Item>()
        val end = range.end - side
        var start = range.start + side
        for (at in start..maxOf(start, end)) {
            val unit = if (at < end) text[at] else ','
            if (!isWhite(unit.code) && unit != ',' && unit != '，' && unit != '、') continue
            if (start < at) words.add(Item(text.string(start, at), Span(start, at), Span(start, at)))
            start = at + 1
        }
        return words
    }

    companion object {
        /** 没有属性、没写完、或者两条 `---` 之间不像属性时是空的，整篇都是正文。 */
        fun read(text: Units): Front? {
            val start = if (text[0] == '\uFEFF') 1 else 0
            if (text[start] != '-') return null
            val line = LineCursor(text, start)
            line.read()
            if (!isFence(line, text)) return null
            val open = line.start
            val inner = ArrayList<Span>()
            while (true) {
                if (line.next >= text.count) return null
                line.read()
                if (isFence(line, text)) break
                inner.add(Span(line.start, line.end))
            }
            // 开头是分隔线的正文里，两条线之间是普通文字。
            val first = inner.firstOrNull { !text.isWhite(it.start, it.end) && text[it.start] != '#' }
            if (first != null && FrontReader.key(text, first.start, first.end) == null) return null
            // 混着账号块的也是正文，当属性读会把密码带进搜索。
            if (inner.any { Credential.opener(text, it.start, it.end) != null }) return null
            val (entries, hasOthers) = FrontReader.entries(text, inner, line.start)
            return Front(Span(open, line.end), line.start, line.next, entries, hasOthers)
        }

        private fun isFence(line: LineCursor, text: Units): Boolean =
            text.run('-', line.start) == 3 && line.isBlankFrom(line.start + 3)
    }
}
