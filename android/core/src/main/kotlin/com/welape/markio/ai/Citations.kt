package com.welape.markio.ai

import com.welape.markio.text.Span
import com.welape.markio.text.analyze
import kotlin.math.abs

/** 回答里的 `[3]`。 */
object Citations {
    /** 方括号里一个或几个编号。双链、链接、图片都不是。 */
    private val MARK = Regex("(?<![\\[\\\\!])(?:\\[(\\d{1,2}(?:[ ]*[,，、][ ]*\\d{1,2})*)\\](?![\\(\\]])|【(\\d{1,2}(?:[ ]*[,，、][ ]*\\d{1,2})*)】)")
    private val CODE = Regex("(?s)(?:^|\\n)[ \\t]*(`{3,}|~{3,}).*?(?:\\n[ \\t]*\\1|\\z)|(`+)[^`].*?\\2")

    /** 换成能点的链接，看上去还是 `[3]`，编号对不上的去掉。代码里的不动。没有找过笔记的回答里，方括号就是方括号。 */
    fun mark(text: String, cites: List<Cite>): String {
        if (cites.isEmpty() || '[' !in text && '【' !in text) return text
        val known = cites.mapTo(HashSet()) { it.number }
        return replace(text) { number -> if (number in known) "[\\[$number\\]]($SCHEME$number)" else "" }
    }

    /** 存成笔记时，编号换成指向那一篇的双链。 */
    fun links(text: String, cites: List<Cite>): String {
        val names = cites.associate { it.number to it }
        return if (cites.isEmpty()) text else replace(text) { number -> names[number]?.let { "[[${it.name}${if (it.section.isEmpty() || it.section.any { sign -> sign in "[]|#^" }) "" else "#" + it.section}]]" } ?: "" }
    }

    private fun replace(text: String, make: (Int) -> String): String {
        val codes = CODE.findAll(text).map { it.range }.toList()
        val out = StringBuilder(text.length)
        var at = 0
        for (one in MARK.findAll(text)) {
            if (codes.any { one.range.first in it }) continue
            val words = one.groupValues[1].ifEmpty { one.groupValues[2] }.split(',', '，', '、').joinToString("") { make(it.trim().toInt()) }
            out.append(text, at, one.range.first)
            // 去掉了的，前面多出来的空格也去掉。
            if (words.isEmpty()) while (out.isNotEmpty() && out.last() == ' ') out.deleteCharAt(out.length - 1)
            out.append(words)
            at = one.range.last + 1
        }
        return out.append(text, at, text.length).toString()
    }

    /** 出处现在在正文的哪里。记着的位置上开头对得上就是它，对不上就找开头一样、离得最近的一段；都没有是空的，那就是后来改过了。 */
    fun find(cite: Cite, text: String): Span? {
        if (cite.opening.isEmpty()) return cite.range.takeIf { it.end <= text.length }
        val same = analyze(text).blocks.filter { it.text.startsWith(cite.opening) }
        return same.minByOrNull { abs(it.range.start - cite.range.start) }?.range
    }

    /** 点了哪一个。不是记号的是空的。 */
    fun number(target: String): Int? = if (target.startsWith(SCHEME)) target.substring(SCHEME.length).toIntOrNull() else null
    private const val SCHEME = "cite:"
}
