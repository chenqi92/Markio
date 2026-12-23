package com.welape.markio.library

import com.welape.markio.text.Span
import com.welape.markio.text.forEachCode
import com.welape.markio.text.isAlphabetOrNumber
import com.welape.markio.text.isMark
import java.text.Normalizer

/**
 * 把文字切成索引里的词。写入、查询、标出命中用的是同一套切法，结果才对得上。改了切法要把索引的 `layout` 加一。
 *
 * 汉字之间没有空格，切成重叠的两字组，每一段最后一个字再单独算一个：“中文检索”是 中文、文检、检索、索。
 * 查两个字以上时，挨着的两字组正好拼出原来的字；查一个字时找以它开头的词，段末的字也找得到。
 * 英文和数字按词切。不分大小写、全角半角、有没有重音。
 */
internal class Fold(text: String) {
    /** 折叠以后的字，零是断开的地方；和它在原文里的头尾。 */
    private var codes = IntArray(text.length + 8)
    private var starts = IntArray(codes.size)
    private var ends = IntArray(codes.size)
    private var size = 0

    init {
        var at = 0
        var last = NONE
        text.forEachCode { code ->
            val end = at + Character.charCount(code)
            fold(code) { folded ->
                val script = script(folded)
                // 重音符号跟着前面的字，不打断它。
                if (script == MARK) return@fold
                if (script != last && last != NONE) add(0, at, at)
                if (script != NONE) add(folded, at, end)
                last = script
            }
            at = end
        }
        if (size > 0 && codes[size - 1] == 0) size -= 1
    }

    private fun add(code: Int, start: Int, end: Int) {
        if (size == codes.size) {
            codes = codes.copyOf(size * 2)
            starts = starts.copyOf(size * 2)
            ends = ends.copyOf(size * 2)
        }
        codes[size] = code
        starts[size] = start
        ends[size++] = end
    }

    val isEmpty: Boolean get() = size == 0

    /** 索引里存的样子：词和词用空格隔开。 */
    val words: String get() = tokens(isQuery = false)

    /** 查的时候要连着出现的那几个词，最后一个只要开头对得上。 */
    val phrase: String get() = "\"${tokens(isQuery = true)}\" *"

    private fun tokens(isQuery: Boolean): String {
        val out = StringBuilder(size * 3)
        var start = 0
        while (start < size) {
            var end = start
            while (end < size && codes[end] != 0) end++
            if (script(codes[start]) != DENSE) {
                // 粘进来的密钥、编码过的图片会连成几万个字母，整个存下来没有用处。
                word(out, start, minOf(end, start + 64))
            } else {
                val isLast = isQuery && end == size && end - start > 1
                for (at in start until if (isLast) end - 1 else end) word(out, at, minOf(at + 2, end))
            }
            start = end + 1
        }
        return out.toString()
    }

    private fun word(out: StringBuilder, start: Int, end: Int) {
        if (out.isNotEmpty()) out.append(' ')
        for (at in start until end) out.appendCodePoint(codes[at])
    }

    /** `query` 在这段文字里的每一处，给的是原文里的头和尾。 */
    fun ranges(query: Fold): List<Span> {
        val out = ArrayList<Span>()
        if (query.isEmpty) return out
        val isDense = script(query.codes[0]) == DENSE
        var at = 0
        while (at + query.size <= size) {
            // 英文要从词头对起，和索引的认法一致。
            val begins = isDense || at == 0 || codes[at - 1] == 0
            if (begins && (0 until query.size).all { codes[at + it] == query.codes[it] }) {
                out.add(Span(starts[at], ends[at + query.size - 1]))
                at += query.size
            } else {
                at += 1
            }
        }
        return out
    }

    /** 折叠以后是不是一样。 */
    fun isSame(other: Fold): Boolean = size == other.size && (0 until size).all { codes[it] == other.codes[it] }

    private companion object {
        const val NONE = 0

        /** 词和词之间不打空格的：汉字、假名、韩文、泰文这些。 */
        const val DENSE = 1
        const val SPACED = 2
        const val MARK = 3

        inline fun fold(code: Int, body: (Int) -> Unit) = when (code) {
            in 0x41..0x5a -> body(code + 32)
            in 0..0x7f, in 0x3040..0x30ff, in 0x3400..0x9fff, in 0xac00..0xd7a3 -> body(code)
            // 全角的字母、数字、标点。
            in 0xff21..0xff3a -> body(code - 0xfee0 + 32)
            in 0xff01..0xff5e -> body(code - 0xfee0)
            else -> Normalizer.normalize(String(Character.toChars(code)), Normalizer.Form.NFKD).forEachCode { body(Character.toLowerCase(it)) }
        }

        fun script(code: Int): Int = when (code) {
            in 0x30..0x39, in 0x61..0x7a -> SPACED
            in 0..0x7f -> NONE
            in 0x3005..0x3007, in 0x3041..0x3096, in 0x309d..0x309f, in 0x30a1..0x30fa, in 0x30fc..0x30ff, in 0x3400..0x4dbf, in 0x4e00..0x9fff,
            in 0xac00..0xd7a3, in 0xf900..0xfaff, in 0x20000..0x3ffff, in 0x0e01..0x0e7f, in 0x0e81..0x0eff, in 0x1000..0x109f, in 0x1780..0x17d3 -> DENSE
            else -> if (isMark(code)) MARK else if (isAlphabetOrNumber(code)) SPACED else NONE
        }
    }
}
