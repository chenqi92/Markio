package com.welape.markio.text

import java.math.BigDecimal
import java.math.MathContext
import java.math.RoundingMode
import kotlin.math.floor

/** 属性里一个值的读和写。写出来的必须能被别的 YAML 工具读懂，也必须能被自己读回同样的值。 */
internal object YamlScalar {
    /** 引号里的内容，和引号后面的位置。 */
    class Quoted(val text: String, val end: Int)

    /** 没有在 `end` 之前结束时是空的。 */
    fun unquote(text: Units, from: Int, end: Int): Quoted? {
        if (from >= end) return null
        val quote = text[from]
        if (quote != '\'' && quote != '"') return null
        val out = StringBuilder()
        var at = from + 1
        while (at < end) {
            val unit = text[at++]
            if (unit == quote) {
                if (quote != '\'' || at >= end || text[at] != quote) return Quoted(out.toString(), at)
                out.append(quote)
                at++
            } else if (unit == '\\' && quote == '"') {
                if (at >= end) return null
                val escape = text[at++]
                val digits = when (escape) {
                    'x' -> 2
                    'u' -> 4
                    'U' -> 8
                    else -> 0
                }
                if (digits == 0) {
                    out.append(simple[escape] ?: escape)
                    continue
                }
                if (at + digits > end) return null
                out.appendCodePoint(code(text.string(at, at + digits)) ?: return null)
                at += digits
            } else {
                out.append(unit)
            }
        }
        return null
    }

    private fun code(digits: String): Int? {
        if (!digits.all { it.isHexDigit }) return null
        return digits.toLong(16).takeIf { it <= 0x10FFFF && it !in 0xD800..0xDFFF }?.toInt()
    }

    private val simple = mapOf('n' to '\n', 't' to '\t', 'r' to '\r', '0' to '\u0000', 'e' to '\u001b', 'a' to '\u0007', 'b' to '\b')

    /**
     * 不带引号的值是什么类型。
     *
     * 数字只认写回去还是同一串字的：`1.10`、`007`、`1e3` 都当文字，否则版本号和编号一显示就变样。
     */
    fun typed(plain: String): FrontMatter.Value {
        when (plain) {
            "true", "True", "TRUE" -> return FrontMatter.Value.Bool(true)
            "false", "False", "FALSE" -> return FrontMatter.Value.Bool(false)
            "~", "null", "Null", "NULL" -> return FrontMatter.Value.Raw(plain)
        }
        val number = if (plain.all { it.isAsciiDigit || it == '-' || it == '.' }) plain.toDoubleOrNull() else null
        return if (number != null && write(number) == plain) FrontMatter.Value.Number(number) else FrontMatter.Value.Text(plain)
    }

    /** 写一个数字，不用科学记数法。写不了的返回空的。 */
    fun write(number: Double): String? {
        if (number.isNaN() || number.isInfinite()) return null
        if (number == floor(number) && number >= -LONG_LIMIT && number < LONG_LIMIT) return number.toLong().toString()
        val short = shortest(number).stripTrailingZeros()
        return short.toPlainString().takeIf { -short.scale() in -128..127 }
    }

    /**
     * 读回来还是它的最短写法。旧版安卓的 `Double.toString` 给的不一定最短，所以自己从少到多地试。
     *
     * 正好是 2 的幂的，往大了比往小了宽松，最近的读不回来时进一位可能就行。
     */
    private fun shortest(number: Double): BigDecimal {
        val exact = BigDecimal(number)
        for (digits in 1..16) {
            for (mode in arrayOf(RoundingMode.HALF_EVEN, RoundingMode.UP)) {
                val short = exact.round(MathContext(digits, mode))
                if (short.toDouble() == number) return short
            }
        }
        return exact.round(MathContext(17, RoundingMode.HALF_EVEN))
    }

    private const val LONG_LIMIT = 9.223372036854775807E18

    /** 写一段文字。能照原来的引号写就照着写，写不了才换。`inList` 是写在 `[…]` 里，多几个字要避开。 */
    fun write(text: String, quote: Front.Quote, inList: Boolean): String {
        if (quote == Front.Quote.NONE && isPlainSafe(text, inList)) return text
        if (quote == Front.Quote.SINGLE && text.none { isControl(it.code) }) return "'" + text.replace("'", "''") + "'"
        val out = StringBuilder("\"")
        for (unit in text) {
            when {
                unit == '"' -> out.append("\\\"")
                unit == '\\' -> out.append("\\\\")
                unit == '\n' -> out.append("\\n")
                unit == '\r' -> out.append("\\r")
                unit == '\t' -> out.append("\\t")
                isRisky(unit) -> out.append("\\u").append(Integer.toHexString(unit.code).uppercase().padStart(4, '0'))
                else -> out.append(unit)
            }
        }
        return out.append('"').toString()
    }

    /** 控制字符，和有的工具当成换行的几个字。 */
    private fun isRisky(unit: Char): Boolean = isControl(unit.code) || unit == '\uFEFF' || unit == '\u2028' || unit == '\u2029'

    /** 不加引号会不会被读成别的东西。 */
    private fun isPlainSafe(text: String, inList: Boolean): Boolean {
        if (text.isEmpty() || isWhite(text.first().code) || isWhite(text.last().code)) return false
        if (text.last() == ':' || text.first() in "-?:,[]{}#&*!|>'\"%@`=") return false
        text.forEachIndexed { index, unit ->
            if (isRisky(unit) || inList && unit in ",[]{}") return false
            if (index == 0) return@forEachIndexed
            val before = text[index - 1]
            if (before == ':' && unit == ' ' || before.isBlank && unit == '#') return false
        }
        // 看起来像布尔、空值、数字的文字要加引号，不然读回来就变类型了。
        return typed(text) is FrontMatter.Value.Text && !number.matches(text) && text.lowered() !in words
    }

    /** 别的工具可能读成数字的写法，十六进制和无穷大都算。 */
    private val number = Regex(
        "[+-]?(?:(?:[0-9]+\\.?[0-9]*|\\.[0-9]+)(?:e[+-]?[0-9]+)?|0x(?:[0-9a-f]+\\.?[0-9a-f]*|\\.[0-9a-f]+)(?:p[+-]?[0-9]+)?|inf(?:inity)?|nan(?:\\(.*\\))?)",
        RegexOption.IGNORE_CASE,
    )

    private val words = setOf("yes", "no", "on", "off", "y", "n")
}
