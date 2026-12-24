package com.welape.markio.text

/**
 * 最小改动的编辑：只给出“把哪一段换成什么”，没提到的字一个不动。
 *
 * 返回的几处从后往前、互不重叠，和 [TextChange.edits] 一样。已经是那个样子就是空的。
 */
object Edits {
    class Failure(val reason: Reason) : Exception(reason.name) {
        enum class Reason {
            /** 文字已经变了，手里的结果是旧的，要重新解析。 */
            STALE,

            /** 要写的内容不合规矩，例如空的属性名、写进去就读不回来的值。 */
            INVALID,

            /** 这种地方不能这么改，例如把裸网址换成站内链接。 */
            UNSUPPORTED,
        }
    }

    /** 改一个属性，没有就加上；整篇没有属性时在最前面加一块。 */
    fun setField(key: String, value: FrontMatter.Value, text: String): List<TextEdit> = FieldEditor(text, key).set(value)

    /** 删一个属性，连同那几行。删完什么都不剩时，把整块属性也去掉。 */
    fun removeField(key: String, text: String): List<TextEdit> = FieldEditor(text, key).remove()

    fun setTask(task: TaskItem, isDone: Boolean, text: String): List<TextEdit> {
        val mark = task.mark
        if (mark.length != 1 || mark.start < 1 || mark.end >= text.length || text[mark.start - 1] != '[' || text[mark.end] != ']') {
            throw Failure(Failure.Reason.STALE)
        }
        val was = when (text[mark.start]) {
            ' ' -> false
            'x', 'X' -> true
            else -> throw Failure(Failure.Reason.STALE)
        }
        return if (was == isDone) emptyList() else listOf(TextEdit(mark, if (isDone) "x" else " "))
    }

    /**
     * 改一个链接的目标，`#标题`、显示文字和其余写法都留着。`target` 是没有编码的路径或完整网址。
     *
     * 换成网址时原来的 `#标题` 不留。引用式链接改的是定义，用同一个定义的会一起变。
     */
    fun setTarget(link: Link, target: String, text: String): List<TextEdit> {
        val links = analyze(text).links
        if (link !in links) throw Failure(Failure.Reason.STALE)
        if (target.trimmed().isEmpty() || target.any { isControl(it.code) }) throw Failure(Failure.Reason.INVALID)
        if (link.kind == Link.Kind.AUTO && !Target.hasScheme(target)) throw Failure(Failure.Reason.UNSUPPORTED)
        // 目标藏在引用的写法里，没找到该改哪几个字。
        if (link.targetRange.isEmpty && link.target.isNotEmpty()) throw Failure(Failure.Reason.UNSUPPORTED)
        return LinkWriter.edits(text, links, mapOf(link.targetRange to target)) ?: throw Failure(Failure.Reason.INVALID)
    }

    /** 第几个标题改叫什么。井号、收尾的井号、下面画的线都留着。写了好几行的报 `UNSUPPORTED`。 */
    fun setHeading(at: Int, name: String, text: String): List<TextEdit> {
        val headings = analyze(text).headings
        val new = name.trimmed()
        val old = headings.getOrNull(at) ?: throw Failure(Failure.Reason.STALE)
        if (new.isEmpty() || new.any { isControl(it.code) }) throw Failure(Failure.Reason.INVALID)
        val range = words(old, text) ?: throw Failure(Failure.Reason.UNSUPPORTED)
        if (text.cut(range) == new) return emptyList()
        val edits = listOf(TextEdit(range, new))
        // 写进去还得是同一级的标题，别的标题一个不动。
        val after = analyze(put(edits, text)).headings
        val isGood = after.size == headings.size && after[at].level == old.level && after[at].text.trimmed().isNotEmpty() &&
            headings.indices.all { it == at || headings[it].text == after[it].text }
        return if (isGood) edits else throw Failure(Failure.Reason.INVALID)
    }

    /** 标题的字在哪里，不算记号。写了好几行的不认。 */
    private fun words(heading: Heading, text: String): Span? {
        val units = Units(text)
        val (start, stop) = units.trim(heading.range.start, heading.range.end)
        val marks = minOf(units.run('#', start), stop - start)
        if (marks in 1..6 && marks == heading.level && (start + marks == stop || units[start + marks].isSpace)) {
            val inner = units.trim(start + marks, stop)
            var end = inner.end
            while (end > inner.start && units[end - 1] == '#') end--
            // 收尾的井号前面要空着，不然是标题里的字。
            if (end > inner.start && !units[end - 1].isSpace) end = inner.end
            return units.trim(inner.start, end)
        }
        // 下面画线的：字在头一行，线在第二行。
        val first = units.lineEnd(start)
        val next = units.lineAfter(first)
        return if (next < 0 || units.lineEnd(next) < stop) null else units.trim(start, first)
    }

    /**
     * 几处一起改完。顺序不限，位置都按改之前的算；出界、切在字中间、互相重叠的一处也不改，报 `INVALID`。
     * 同一处的几个插入按给出的顺序排。
     */
    fun apply(edits: List<TextEdit>, text: String): String {
        fun isEdge(at: Int) = at == text.length || at in text.indices && !text[at].isLowSurrogate()
        val out = StringBuilder(text.length)
        var from = 0
        for ((range, new) in edits.inOrder()) {
            if (range.start < from || !isEdge(range.start) || !isEdge(range.end)) throw Failure(Failure.Reason.INVALID)
            out.append(text, from, range.start).append(new)
            from = range.end
        }
        return out.append(text, from, text.length).toString()
    }

    /** 已经知道没有错的几处，从后往前排好了。 */
    internal fun put(edits: List<TextEdit>, text: String): String {
        val out = StringBuilder(text)
        for ((range, new) in edits) out.replace(range.start, range.end, new)
        return out.toString()
    }
}
