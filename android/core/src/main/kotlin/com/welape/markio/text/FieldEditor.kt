package com.welape.markio.text

/** 改一个属性。只动那一个字段，引号、列表的写法和换行符都照原来的样子。 */
internal class FieldEditor(private val text: String, private val key: String) {
    private val front = Front.read(Units(text))
    private val start = if (text.startsWith('\uFEFF')) 1 else 0

    /** 整篇用的换行符，以第一处为准。 */
    private val newline = text.indexOf('\n').let { if (it > 0 && text[it - 1] == '\r') "\r\n" else "\n" }

    fun set(value: FrontMatter.Value): List<TextEdit> {
        val entry = front?.entry(key)
        val edit = when {
            entry != null -> if (entry.value == value) return emptyList() else change(entry, value)
            front != null -> TextEdit(Span.at(front.close), line(value) + newline)
            else -> TextEdit(Span.at(start), "---$newline${line(value)}$newline---$newline")
        }
        if (!readsBack(value, listOf(edit))) throw Edits.Failure(Edits.Failure.Reason.INVALID)
        return listOf(edit)
    }

    fun remove(): List<TextEdit> {
        val gone = front?.entries.orEmpty().filter { isSameText(it.key, key) }
        if (front == null || gone.isEmpty()) return emptyList()
        if (gone.size == front.entries.size && !front.hasOtherLines) {
            val whole = listOf(TextEdit(Span(front.range.start, front.body), ""))
            // 正文本身以 `---` 开头时，去掉整块会让正文变成属性，那就留一块空的。
            if (readsBack(null, whole)) return whole
        }
        val edits = gone.asReversed().map { TextEdit(it.lines, "") }
        if (!readsBack(null, edits)) throw Edits.Failure(Edits.Failure.Reason.INVALID)
        return edits
    }

    /**
     * 改完再读一遍：这个字段得是要的值，别的字段和正文不能变。
     *
     * 写得进去不等于读得回来，例如带换行的 `Raw` 可能把后面的字段也吞掉。
     */
    private fun readsBack(value: FrontMatter.Value?, edits: List<TextEdit>): Boolean {
        val changed = Edits.put(edits, text)
        val after = Front.read(Units(changed))
        fun others(front: Front?) = front?.entries.orEmpty().filter { !isSameText(it.key, key) }.map { it.key to it.value }
        return after?.entry(key)?.value == value && others(after) == others(front) &&
            changed.substring(after?.body ?: start) == text.substring(front?.body ?: start)
    }

    /** 新加的一行（列表可能是几行），不含最后的换行。 */
    private fun line(value: FrontMatter.Value): String {
        if (key.trimmed().isEmpty() || key.any { isControl(it.code) }) throw Edits.Failure(Edits.Failure.Reason.INVALID)
        val quote = if (':' in key) Front.Quote.DOUBLE else Front.Quote.NONE
        return YamlScalar.write(key, quote, inList = false) + ":" + afterColon(value, Front.Quote.NONE)
    }

    /** 冒号后面的内容，含开头的空格或换行。 */
    private fun afterColon(value: FrontMatter.Value, quote: Front.Quote): String = when (value) {
        is FrontMatter.Value.Text ->
            if (value.value.isEmpty() && quote == Front.Quote.NONE) "" else " " + YamlScalar.write(value.value, quote, inList = false)
        is FrontMatter.Value.Bool -> " ${value.value}"
        is FrontMatter.Value.Number -> " " + (YamlScalar.write(value.value) ?: throw Edits.Failure(Edits.Failure.Reason.INVALID))
        is FrontMatter.Value.Items -> {
            val written = value.values.map { YamlScalar.write(it, quote, inList = true) }
            val indent = blockIndent()
            if (indent == null || written.isEmpty()) {
                written.joinToString(", ", " [", "]")
            } else {
                written.joinToString("") { newline + " ".repeat(indent) + "- " + it }
            }
        }
        // 嵌套的内容带着自己的缩进，要另起一行。
        is FrontMatter.Value.Raw -> (if (value.value.startsWith(' ') || value.value.startsWith('-')) newline else " ") + value.value
    }

    /** 这篇里别的列表是不是每项一行，是就照着写。 */
    private fun blockIndent(): Int? = front?.entries?.firstNotNullOfOrNull { (it.shape as? Front.Shape.BlockList)?.indent }

    private fun change(entry: Front.Entry, value: FrontMatter.Value): TextEdit {
        if (value is FrontMatter.Value.Items && value.values.isNotEmpty() && entry.items.isNotEmpty()) return changeList(entry, value.values)
        val shape = entry.shape
        val written = afterColon(value, if (shape is Front.Shape.Scalar) shape.quote else Front.Quote.NONE)
        // 一行写完的只换值，冒号后面的空格和行尾的注释都留着。
        val isInline = shape is Front.Shape.Scalar || shape == Front.Shape.FlowList
        if (isInline && written.startsWith(' ')) return TextEdit(entry.valueRange, written.substring(1))
        return TextEdit(Span(entry.afterColon, entry.valueRange.end), written)
    }

    /** 列表只动变了的那几项，前后没变的连引号带注释都留着。两边都不是空的。 */
    private fun changeList(entry: Front.Entry, new: List<String>): TextEdit {
        val old = entry.items
        val most = minOf(old.size, new.size)
        var head = 0
        while (head < most && old[head].text == new[head]) head++
        var tail = 0
        while (tail < most - head && old[old.size - 1 - tail].text == new[new.size - 1 - tail]) tail++
        // 原来每一项都用同一种引号时，新加的也用它。
        val quote = if (old.all { it.quote == old[0].quote }) old[0].quote else Front.Quote.NONE
        val added = new.subList(head, new.size - tail).map { YamlScalar.write(it, quote, inList = true) }
        val shape = entry.shape
        val between = if (shape is Front.Shape.BlockList) newline + " ".repeat(shape.indent) + "- " else ", "
        val gone = old.subList(head, old.size - tail)
        if (gone.isNotEmpty()) {
            if (added.isNotEmpty()) return TextEdit(Span(gone.first().range.start, gone.last().range.end), added.joinToString(between))
            // 只删：连同前面的分隔一起；删的是开头几项时，连同后面的分隔。
            val range = if (head > 0) Span(end(old[head - 1], entry), end(gone.last(), entry)) else Span(gone[0].range.start, old[gone.size].range.start)
            return TextEdit(range, "")
        }
        // 只加：接在前一项后面；加在最前面时，放在第一项前面。
        val at = if (head > 0) end(old[head - 1], entry) else old[0].range.start
        return TextEdit(Span.at(at), added.joinToString("") { if (head > 0) between + it else it + between })
    }

    /** 一项到哪里为止。每项一行的算到行尾，后面的注释跟着它走。 */
    private fun end(item: Front.Item, entry: Front.Entry): Int {
        if (entry.shape !is Front.Shape.BlockList) return item.range.end
        return (item.range.end until text.length).firstOrNull { text[it].isNewline } ?: text.length
    }
}
