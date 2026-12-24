package com.welape.markio.text

import java.text.Collator
import java.util.Locale

/** 名字的自然顺序：`第2节` 在 `第10节` 前面，不分大小写，汉字按拼音。 */
object Natural : Comparator<String> {
    /** 一个字一个字地比，头一个不一样的说了算；数字一整串当一个数。 */
    override fun compare(one: String, other: String): Int {
        var i = 0
        var j = 0
        while (i < one.length && j < other.length) {
            if (one[i].isAsciiDigit && other[j].isAsciiDigit) {
                val a = zeros(one, i)
                val b = zeros(other, j)
                i = digits(one, a)
                j = digits(other, b)
                // 位数多的就大，再长也不会算错。
                if (i - a != j - b) return i - a - (j - b)
                for (step in 0 until i - a) if (one[a + step] != other[b + step]) return one[a + step] - other[b + step]
                continue
            }
            val a = one.codePointAt(i)
            val b = other.codePointAt(j)
            if (a != b) LetterOrder.compare(a, b).let { if (it != 0) return it }
            i += width(a)
            j += width(b)
        }
        if (i < one.length || j < other.length) return if (i < one.length) 1 else -1
        // 只差大小写、前面补的零，也要有个定下来的先后。
        return one.compareTo(other)
    }

    /** 一次排好许多个，和挨个比出来的一样，上万个也快。 */
    fun <T> sorted(items: List<T>, name: (T) -> String): List<T> {
        // 少的直接比，摆一张表反而慢：几千个小文件夹，每个都要排一次。
        if (items.size < FEW) return items.sortedWith { one, other -> compare(name(one), name(other)) }
        val names = items.map(name)
        val order = LetterOrder(names)
        val keys = names.map { key(it, order) }
        return items.indices.sortedWith { one, other -> compare(keys[one], keys[other]).let { if (it != 0) it else names[one].compareTo(names[other]) } }.map { items[it] }
    }

    private fun compare(a: IntArray, b: IntArray): Int {
        for (at in 0 until minOf(a.size, b.size)) if (a[at] != b[at]) return a[at].compareTo(b[at])
        return a.size - b.size
    }

    private const val FEW = 64

    /** 每个字换成它排在第几。一整串数字写成“数字、几位、每一位”，一个个比下去就是比大小。 */
    private fun key(name: String, order: LetterOrder): IntArray {
        val out = IntArray(name.length * 3)
        var size = 0
        var at = 0
        while (at < name.length) {
            if (!name[at].isAsciiDigit) {
                out[size++] = order[name[at++]]
                continue
            }
            out[size++] = order['0']
            at = zeros(name, at)
            val end = digits(name, at)
            out[size++] = end - at
            while (at < end) out[size++] = name[at++].code
        }
        return out.copyOf(size)
    }

    private fun zeros(text: String, from: Int): Int {
        var at = from
        while (at < text.length && text[at] == '0') at++
        return at
    }

    private fun digits(text: String, from: Int): Int {
        var at = from
        while (at < text.length && text[at].isAsciiDigit) at++
        return at
    }
}

/**
 * 字和字之间的先后：标点、数字、汉字、字母，不分大小写；汉字按拼音，带重音的跟着原来的字母，都照系统的中文排序规则。
 *
 * 先把用到的字排好，后面比的时候查表就行。
 */
internal class LetterOrder(isUsed: BooleanArray) {
    constructor(texts: Iterable<String>) : this(BooleanArray(1 shl 16).also { used -> for (text in texts) for (unit in text) used[unit.code] = true })

    /** 出现过的每个字排在第几，一样先后的是同一个数。 */
    private val ranks = IntArray(1 shl 16)

    init {
        // 表情这些要两个位置的排在最后，按编号。
        for (unit in 0xD800..0xDFFF) ranks[unit] = (1 shl 20) + unit
        val used = isUsed.indices.filter { (isUsed[it] || it == '0'.code) && it !in 0xD800..0xDFFF }.sortedWith(::compare)
        used.forEachIndexed { index, code -> ranks[code] = if (index > 0 && compare(used[index - 1], code) == 0) ranks[used[index - 1]] else index + 1 }
    }

    operator fun get(unit: Char): Int = ranks[unit.code]

    companion object {
        /** 系统的排序规则里，只有中文的才按拼音。大小写不算差别。 */
        private val chinese: Collator = Collator.getInstance(Locale.SIMPLIFIED_CHINESE).apply { strength = Collator.SECONDARY }

        fun compare(one: Int, other: Int): Int {
            if (one < 128 && other < 128) return ascii[one] - ascii[other]
            // 先分大类再细比：几套规则混着用，会比出“甲在乙前、乙在丙前、丙又在甲前”来。
            val kind = kind(one)
            val order = kind - kind(other)
            return when {
                order != 0 -> order
                kind == HAN || kind == LETTER -> synchronized(chinese) { chinese.compare(one.toChar().toString(), other.toChar().toString()) }
                one < 128 || other < 128 -> if (one < 128) -1 else 1
                else -> one.compareTo(other)
            }
        }

        private const val MARK = 0
        private const val DIGIT = 1
        private const val HAN = 2
        private const val LETTER = 3

        /** 要两个位置的，排在最后。 */
        private const val LAST = 4

        private fun kind(code: Int): Int = when {
            code < 128 -> code.toChar().let { if (it.isAsciiDigit) DIGIT else if (it.isAsciiLetter) LETTER else MARK }
            code > 0xFFFF || code in 0xD800..0xDFFF -> LAST
            Character.isIdeographic(code) -> HAN
            isNumeric(code) -> DIGIT
            isAlphabet(code) -> LETTER
            else -> MARK
        }

        /** 半角字符自己排，比问系统快得多。 */
        private val ascii = IntArray(128).also { ranks ->
            "_-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$0123456789abcdefghijklmnopqrstuvwxyz".forEachIndexed { index, unit -> ranks[unit.code] = index + 33 }
            for (unit in 'A'..'Z') ranks[unit.code] = ranks[unit.code + 32]
        }
    }
}
