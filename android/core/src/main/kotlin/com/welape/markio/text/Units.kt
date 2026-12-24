package com.welape.markio.text

/** 越过末尾读到的字。 */
internal const val END = '\u0000'

/** 一段文字。越过末尾读到 [END]，不用处处先看长度。只是看，不抄，原来的数组改了它就不能再用。 */
class Units internal constructor(private val chars: CharArray, private val base: Int, val count: Int) {
    constructor(text: String) : this(text.toCharArray(), 0, text.length)

    operator fun get(at: Int): Char = if (at < count) chars[base + at] else END

    fun string(from: Int = 0, to: Int = count): String = if (from < to) String(chars, base + from, to - from) else ""

    fun string(span: Span): String = string(span.start, span.end)

    /** 另抄一份，原来的再改也不碍事。 */
    fun copy(): Units = Units(chars.copyOfRange(base, base + count), 0, count)

    override fun toString(): String = string()

    /** 从 `from` 起的 `count` 个字，位置重新从 0 数起。 */
    internal fun part(from: Int, count: Int): Units = Units(chars, base + from, count)

    /** 直接在数组上看，几十兆的文字一个字一个字地问 [get] 太慢。 */
    internal inline fun <T> bare(work: (chars: CharArray, base: Int) -> T): T = work(chars, base)

    internal fun isSame(from: Int, to: Int, other: String): Boolean {
        if (to - from != other.length) return false
        for (at in other.indices) if (chars[base + from + at] != other[at]) return false
        return true
    }

    internal fun copyInto(out: CharArray, at: Int, from: Int, to: Int) = System.arraycopy(chars, base + from, out, at, to - from)

    /** 从 `at` 开始的一个字。落单的半个字算作 U+FFFD，所以宽度总能用 [width] 算出来。 */
    internal fun codeAt(at: Int): Int {
        val first = this[at]
        if (!first.isSurrogate()) return first.code
        val second = this[at + 1]
        return if (first.isHighSurrogate() && second.isLowSurrogate()) Character.toCodePoint(first, second) else BROKEN
    }

    /** 到 `at` 为止的一个字，`at` 要大于 0。 */
    internal fun codeBefore(at: Int): Int {
        val last = this[at - 1]
        if (!last.isSurrogate()) return last.code
        return if (last.isLowSurrogate() && at > 1 && this[at - 2].isHighSurrogate()) codeAt(at - 2) else BROKEN
    }

    /** 从 `at` 开始是不是 `word`，不分大小写。`word` 只能是小写的 ASCII。 */
    internal fun has(word: String, at: Int): Boolean {
        if (at + word.length > count) return false
        for (index in word.indices) if (this[at + index].asciiLower != word[index]) return false
        return true
    }

    /** 从 `at` 起连着几个 `unit`。 */
    internal fun run(unit: Char, at: Int): Int {
        var end = at
        while (end < count && this[end] == unit) end++
        return end - at
    }

    /** `from` 到 `to` 里第一个 `unit` 的位置，没有就是 -1。 */
    internal fun find(unit: Char, from: Int, to: Int): Int {
        var at = from
        while (at < to) {
            if (this[at] == unit) return at
            at++
        }
        return -1
    }

    /** 跳过空格和制表符。 */
    internal fun skipBlanks(from: Int, to: Int): Int {
        var at = from
        while (at < to && this[at].isBlank) at++
        return at
    }

    /** 去掉两头 ASCII 的空白。 */
    internal fun trim(from: Int, to: Int): Span {
        var start = from
        var end = to
        while (start < end && this[start].isSpace) start++
        while (end > start && this[end - 1].isSpace) end--
        return Span(start, maxOf(start, end))
    }

    /** 去掉两头的空白，全角空格这些也算。 */
    internal fun trimWhite(from: Int, to: Int): Span {
        val start = skipWhite(from, to)
        var end = to
        while (end > start && isWhite(this[end - 1].code)) end--
        return Span(start, maxOf(start, end))
    }

    internal fun skipWhite(from: Int, to: Int): Int {
        var at = from
        while (at < to && isWhite(this[at].code)) at++
        return at
    }

    internal fun isWhite(from: Int, to: Int): Boolean = skipWhite(from, to) >= to

    /** 换行符照这一篇原来的写法。 */
    internal val newline: String
        get() {
            val first = find('\n', 0, count)
            if (first < 0) return if (find('\r', 0, count) < 0) "\n" else "\r"
            return if (first > 0 && this[first - 1] == '\r') "\r\n" else "\n"
        }

    internal companion object {
        const val BROKEN = 0xFFFD
    }
}

/** 一个字占几个 UTF-16 单位。 */
internal fun width(code: Int): Int = if (code >= 0x10000) 2 else 1

/** 能接着往后写的一串字。整篇文字、每一块抄出来的内容都放在这里面。`spare` 是后面多留多少地方。 */
internal class CharList(text: String = "", spare: Int = 0) {
    private var chars = CharArray(text.length + spare).also { text.toCharArray(it, 0, 0, text.length) }
    var count = text.length
        private set

    val last: Char get() = chars[count - 1]
    val isEmpty: Boolean get() = count == 0

    operator fun get(at: Int): Char = chars[at]

    fun view(): Units = Units(chars, 0, count)

    fun view(from: Int, to: Int): Units = Units(chars, from, to - from)

    fun add(unit: Char) {
        reserve(1)
        chars[count++] = unit
    }

    fun add(unit: Char, times: Int) = repeat(times) { add(unit) }

    fun add(text: String) {
        reserve(text.length)
        text.toCharArray(chars, count, 0, text.length)
        count += text.length
    }

    fun add(text: Units, from: Int, to: Int) {
        if (from >= to) return
        reserve(to - from)
        text.copyInto(chars, count, from, to)
        count += to - from
    }

    fun dropLast() {
        count--
    }

    fun clear() {
        count = 0
    }

    /** 只挪后面的那一截，不会整篇抄一遍。 */
    fun replace(from: Int, to: Int, new: String) {
        val delta = new.length - (to - from)
        reserve(delta)
        System.arraycopy(chars, to, chars, to + delta, count - to)
        new.toCharArray(chars, from, 0, new.length)
        count += delta
    }

    /** 几处一起换，中间的每一段只挪一次。几处从前往后排，位置都按换之前的算。 */
    fun splice(patches: List<Step.Patch>) {
        if (patches.size == 1) return patches[0].let { replace(it.at, it.end, it.new) }
        val grown = patches.sumOf { it.new.length - it.old.length }
        when {
            patches.all { it.new.length >= it.old.length } -> {
                // 都是往后挪，就从最后一段搬起，不用另开一份。
                reserve(grown)
                var end = count
                var shift = grown
                for (patch in patches.asReversed()) {
                    System.arraycopy(chars, patch.end, chars, patch.end + shift, end - patch.end)
                    shift -= patch.new.length - patch.old.length
                    patch.new.toCharArray(chars, patch.at + shift, 0, patch.new.length)
                    end = patch.at
                }
            }
            patches.all { it.new.length <= it.old.length } -> {
                var to = patches[0].at
                patches.forEachIndexed { index, patch ->
                    patch.new.toCharArray(chars, to, 0, patch.new.length)
                    to += patch.new.length
                    val end = if (index + 1 < patches.size) patches[index + 1].at else count
                    System.arraycopy(chars, patch.end, chars, to, end - patch.end)
                    to += end - patch.end
                }
            }
            else -> {
                val out = CharArray(maxOf(chars.size, count + grown))
                var from = 0
                var to = 0
                for (patch in patches) {
                    System.arraycopy(chars, from, out, to, patch.at - from)
                    to += patch.at - from
                    patch.new.toCharArray(out, to, 0, patch.new.length)
                    to += patch.new.length
                    from = patch.end
                }
                System.arraycopy(chars, from, out, to, count - from)
                chars = out
            }
        }
        count += grown
    }

    fun string(from: Int = 0, to: Int = count): String = String(chars, from, to - from)

    private fun reserve(more: Int) {
        if (count + more > chars.size) chars = chars.copyOf(maxOf(count + more, count + count / 4 + 16))
    }
}

// ASCII。标准库里同名的几个按 Unicode 算，全角数字也是数字，这里不能用。

internal val Char.isBlank: Boolean get() = this == ' ' || this == '\t'
internal val Char.isNewline: Boolean get() = this == '\n' || this == '\r'

/** ASCII 的空白，含换行。 */
internal val Char.isSpace: Boolean get() = this == ' ' || this in '\t'..'\r'
internal val Char.isAsciiDigit: Boolean get() = this in '0'..'9'
internal val Char.asciiLower: Char get() = if (this in 'A'..'Z') this + 32 else this
internal val Char.isAsciiLetter: Boolean get() = asciiLower in 'a'..'z'
internal val Char.isAsciiWord: Boolean get() = isAsciiLetter || isAsciiDigit
internal val Char.isHexDigit: Boolean get() = isAsciiDigit || asciiLower in 'a'..'f'

/** 能用反斜杠转义的标点。 */
internal val Char.isPunctuation: Boolean get() = this > ' ' && this < '\u007f' && !isAsciiWord
