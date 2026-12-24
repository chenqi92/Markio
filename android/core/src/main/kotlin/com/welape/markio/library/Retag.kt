package com.welape.markio.library

import com.welape.markio.text.Edits
import com.welape.markio.text.Span
import com.welape.markio.text.Tag
import com.welape.markio.text.TextEdit
import com.welape.markio.text.analyze
import com.welape.markio.text.steps

/** 把一个标签改成另一个名字。规则和用例在 `dialect/retag.json`，几端一样。 */
internal class Retag(old: String, new: String) {
    private val old = clean(old).steps()
    private val new = clean(new)

    init {
        if (this.new.isEmpty()) throw Trouble(Trouble.Code.InvalidName, "要有个名字")
        // 写在正文里还得认得出是这一个标签。
        if (this.old.isEmpty() || analyze("#${this.new}").tags.map { it.name } != listOf(this.new)) {
            throw Trouble(Trouble.Code.InvalidName, "“${this.new}”不能当标签：空格、标点和全是数字的都不行")
        }
    }

    private fun clean(name: String) = name.trim('#', '/', ' ', '\n', '\t')

    /** 一篇里要改的几处。位置由分析器给。 */
    fun edits(text: String): List<TextEdit> {
        val tags = analyze(text).tags
        val hits = tags.map { hit(it, text) }
        val edits = hits.filterNotNull().filter { text.substring(it.start, it.end) != new }.map { TextEdit(it, new) }
        if (edits.isEmpty()) return edits
        val want = tags.mapIndexed { index, tag -> if (hits[index] == null) tag.name.steps() else new.steps() + tag.name.steps().drop(old.size) }
        val after = try {
            analyze(Edits.apply(edits, text)).tags.map { it.name.steps() }
        } catch (_: Edits.Failure) {
            null
        }
        if (after != want) throw Trouble(Trouble.Code.Other, "改了以后认不出来，没有动")
        return edits
    }

    /** 前几层是不是它。是的话，这几层在原文的哪里，井号不算。 */
    private fun hit(tag: Tag, text: String): Span? {
        val parts = tag.name.steps()
        if (parts.size < old.size || old.indices.any { Index.tagKey(parts[it]) != Index.tagKey(old[it]) }) return null
        val from = (tag.range.start until tag.range.end).firstOrNull { text[it] !in "#/ \t" } ?: return null
        var at = from
        var left = old.size
        while (at < tag.range.end) {
            if (text[at] == '/' && at > from && text[at - 1] != '/') left--
            if (left == 0) break
            at++
        }
        while (at > from && text[at - 1] in "/ \t") at--
        return Span(from, at)
    }
}
