package com.welape.markio.text

/**
 * 读人写的正则。写法照 Java、ICU 共有的那些。
 *
 * 换行按这里的规矩：`^`、`$` 是每一行的开头和末尾，`.` 不管换行，`\n` 对得上 `\r\n`。写错了抛 [Finder.Failure]，说清楚是哪里。
 */
internal class RuleReader(words: String, private var isCaseBlind: Boolean) {
    private val codes = words.codes()
    private var at = 0

    /** 一共几组，和起了名字的是第几组。 */
    var groups = 0
        private set
    private val names = HashMap<String, Int>()

    private var isDotAll = false
    private var isByLine = true
    private var isLoose = false

    /** `\Q` 到 `\E` 之间都照字面。 */
    private var isQuoted = false

    fun read(): Rule {
        val rule = choice()
        if (at < codes.size) fail("有一个 ) 前面没有 (，要找括号本身就写成 \\)")
        return rule
    }

    private fun fail(text: String): Nothing = throw Finder.Failure(text)

    private fun unknown(): Nothing = fail(UNKNOWN)

    private fun peek(step: Int = 0): Int = if (at + step < codes.size) codes[at + step] else -1

    private fun take(sign: Char): Boolean = (peek() == sign.code).also { if (it) at++ }

    private fun written(from: Int, to: Int): String = String(codes, from, to - from)

    private fun choice(): Rule {
        val items = arrayListOf(row())
        while (take('|')) items.add(row())
        return if (items.size == 1) items[0] else Rule.Choice(items)
    }

    private fun row(): Rule {
        val items = ArrayList<Rule>()
        while (at < codes.size && (isQuoted || peek() != '|'.code && peek() != ')'.code)) {
            val atom = atom() ?: continue
            items.add(repeated(atom))
        }
        return items.singleOrNull() ?: Rule.Row(items)
    }

    // region 重复

    private fun repeated(atom: Rule): Rule {
        if (isQuoted) return atom
        skipLoose()
        val from = at
        val (least, most) = times() ?: return atom
        if (least > most) fail("${written(from, at)} 里最少比最多还大")
        val way = if (take('?')) Rule.Way.LEAST else if (take('+')) Rule.Way.FIRM else Rule.Way.MOST
        return Rule.Times(atom, least, most, way)
    }

    /** 没有写重复几次的是空的，看过的也不算。 */
    private fun times(): Pair<Int, Int>? {
        if (take('*')) return 0 to Rule.ENDLESS
        if (take('+')) return 1 to Rule.ENDLESS
        if (take('?')) return 0 to 1
        if (peek() != '{'.code) return null
        val from = at++
        val least = number()
        val most = if (take(',')) (number() ?: Rule.ENDLESS) else least
        if (least != null && most != null && take('}')) return least to most
        // 不是写次数的，就是普通的花括号。
        at = from
        return null
    }

    private fun number(): Int? {
        val from = at
        var value = 0L
        while (peek() in '0'.code..'9'.code) value = minOf(value * 10 + (codes[at++] - '0'.code), Rule.ENDLESS.toLong())
        return if (at == from) null else value.toInt()
    }

    // endregion
    // region 一样东西

    /** 空的是没有东西要对：注释、只开关选项的括号。 */
    private fun atom(): Rule? {
        val from = at
        val code = codes[at++]
        if (isQuoted) {
            // 收尾写在这个字后面的顺手过掉，再后面的次数说的就是这个字。
            val isSign = code != '\\'.code || peek() != 'E'.code
            if (isSign && (peek() != '\\'.code || peek(1) != 'E'.code)) return literal(code)
            at += if (isSign) 2 else 1
            isQuoted = false
            return if (isSign) literal(code) else null
        }
        return when (code.toChar().takeIf { code < 128 }) {
            '\\' -> escape()
            '[' -> Rule.Letter(set(blind = isCaseBlind))
            '(' -> group()
            '.' -> Rule.Letter(if (isDotAll) any else inLine)
            '^' -> Rule.At(if (isByLine) Rule.Spot.LINE_START else Rule.Spot.TEXT_START)
            '$' -> Rule.At(if (isByLine) Rule.Spot.LINE_END else Rule.Spot.LAST_LINE_END)
            '*', '+', '?' -> code.toChar().let { fail("$it 前面没有要重复的字，要找 $it 本身就写成 \\$it") }
            '{' -> {
                at = from
                if (times() != null) unknown()
                at = from + 1
                literal(code)
            }
            ' ', '\t', '\n', '\r', '#' -> if (isLoose) {
                at = from
                skipLoose()
                null
            } else {
                literal(code)
            }
            else -> literal(code)
        }
    }

    /** `(?x)` 里空白和 `#` 后面的都不算。 */
    private fun skipLoose() {
        while (isLoose && at < codes.size) {
            if (codes[at] == '#'.code) {
                while (at < codes.size && codes[at] != 10) at++
            } else if (isWhite(codes[at])) {
                at++
            } else {
                return
            }
        }
    }

    private fun literal(code: Int): Rule {
        if (code == 10) return Rule.Break(isAny = false)
        if (code < 0x10000) {
            val unit = if (isCaseBlind) LetterCase.small[code] else code.toChar()
            return Rule.Letter(Letters(if (isCaseBlind) { it -> it < 0x10000 && LetterCase.small[it] == unit } else { it -> it == code }), unit, isCaseBlind)
        }
        val small = Character.toLowerCase(code)
        return Rule.Letter(Letters { it == code || isCaseBlind && Character.toLowerCase(it) == small })
    }

    private fun escape(): Rule? {
        val code = if (at < codes.size) codes[at++] else fail("末尾的 \\ 后面还少一个字，要找 \\ 本身就写成 \\\\")
        when (code.toChar().takeIf { code < 128 }) {
            'Q' -> return null.also { isQuoted = true }
            'E' -> return null
            'b' -> return Rule.At(Rule.Spot.WORD)
            'B' -> return Rule.At(Rule.Spot.NOT_WORD)
            'A' -> return Rule.At(Rule.Spot.TEXT_START)
            'z' -> return Rule.At(Rule.Spot.TEXT_END)
            'Z' -> return Rule.At(Rule.Spot.LAST_LINE_END)
            'R' -> return Rule.Break(isAny = true)
            'k' -> {
                if (!take('<')) unknown()
                val name = name('>')
                return Rule.Same(names[name] ?: fail("没有叫 $name 的一组"), isCaseBlind)
            }
            in '1'..'9' -> {
                var number = code - '0'.code
                // 两位的真有那么多组才算两位。
                while (peek() in '0'.code..'9'.code && number * 10 + (peek() - '0'.code) <= groups) number = number * 10 + (codes[at++] - '0'.code)
                if (number > groups) fail("\\$number 前面没有第 $number 组")
                return Rule.Same(number, isCaseBlind)
            }
            else -> Unit
        }
        val kind = kind(code)
        return if (kind != null) Rule.Letter(Letters(kind)) else literal(sign(code))
    }

    /** `\d` 这样的一类字，不是的就是空的。 */
    private fun kind(code: Int): ((Int) -> Boolean)? {
        // 大写的是反过来。
        var isNot = code in 'A'.code..'Z'.code
        val test: (Int) -> Boolean = when (code.toChar().takeIf { code < 128 }) {
            'd', 'D' -> { it -> Character.getType(it).toByte() == Character.DECIMAL_DIGIT_NUMBER }
            'w', 'W' -> ::isWordLetter
            's', 'S' -> ::isWhite
            'h', 'H' -> { it -> it == 9 || Character.getType(it).toByte() == Character.SPACE_SEPARATOR }
            'v', 'V' -> { it -> it in 10..13 || it == 0x85 || it == 0x2028 || it == 0x2029 }
            'p', 'P' -> {
                val from = at - 2
                val name = if (take('{')) name('}') else if (at < codes.size) written(at, ++at) else unknown()
                if (name.startsWith("^")) isNot = !isNot
                property(name.removePrefix("^")) ?: fail("不认识 ${written(from, at)}")
            }
            else -> return null
        }
        return if (isNot) { it -> !test(it) } else test
    }

    private fun name(end: Char): String {
        val from = at
        while (at < codes.size && codes[at] != end.code) at++
        if (at >= codes.size || at == from) unknown()
        return written(from, at++)
    }

    /** 反斜杠后面写的是哪个字。 */
    private fun sign(code: Int): Int = when (code.toChar().takeIf { code < 128 }) {
        't' -> 9
        'n' -> 10
        'r' -> 13
        'f' -> 12
        'a' -> 7
        'e' -> 27
        'c' -> if (at < codes.size) codes[at++] xor 64 else unknown()
        'x' -> if (take('{')) hex(name('}')) else hex(2)
        'u' -> {
            val first = hex(4)
            val isPair = first in 0xD800..0xDBFF && peek() == '\\'.code && peek(1) == 'u'.code
            val from = at
            val second = if (isPair) hex(4, skip = 2) else 0
            if (isPair && second in 0xDC00..0xDFFF) Character.toCodePoint(first.toChar(), second.toChar()) else first.also { at = from }
        }
        '0' -> {
            var value = 0
            var left = 3
            while (left-- > 0 && peek() in '0'.code..'7'.code) value = value * 8 + (codes[at++] - '0'.code)
            value
        }
        // 别的字母留着没用，写了多半是记错了。
        in 'a'..'z', in 'A'..'Z' -> fail("不认识 \\${code.toChar()}")
        else -> code
    }

    private fun hex(count: Int, skip: Int = 0): Int {
        at += skip
        if (at + count > codes.size) unknown()
        return hex(written(at, at + count)).also { at += count }
    }

    private fun hex(text: String): Int = text.toIntOrNull(16)?.takeIf { it in 0..0x10FFFF } ?: unknown()

    // endregion
    // region 方括号

    /** `[` 已经过去了。 */
    private fun set(blind: Boolean): Letters {
        val open: () -> Nothing = { fail("有一个 [ 没有配上 ]") }
        val isNot = take('^')
        val tests = ArrayList<(Int) -> Boolean>()
        var both: ((Int) -> Boolean)? = null
        var isFirst = true
        while (true) {
            if (at >= codes.size) open()
            val from = at
            val code = codes[at++]
            when {
                isQuoted && (code != '\\'.code || peek() != 'E'.code) -> tests.add { it == code }
                isQuoted -> {
                    at++
                    isQuoted = false
                }
                // 紧跟着的 `]` 是一个字。
                code == ']'.code && !isFirst -> break
                code == '['.code -> tests.add(posix() ?: set(blind = false)::holds)
                code == '&'.code && peek() == '&'.code -> {
                    at++
                    val before = both
                    val now = ArrayList(tests)
                    both = { it -> now.any { test -> test(it) } && (before == null || before(it)) }
                    tests.clear()
                }
                code == '\\'.code && peek() == 'Q'.code -> {
                    at++
                    isQuoted = true
                }
                else -> {
                    if (code == '\\'.code && at >= codes.size) open()
                    val kind = if (code == '\\'.code) kind(codes[at++]).also { if (it == null) at-- } else null
                    if (kind != null) tests.add(kind) else tests.add(span(from, one(code), isNot))
                }
            }
            isFirst = false
        }
        val last = both
        val all: (Int) -> Boolean = { code -> tests.any { it(code) } && (last == null || last(code)) }
        val cased: (Int) -> Boolean = if (!blind) all else { code -> all(code) || all(Character.toLowerCase(code)) || all(Character.toUpperCase(code)) }
        return Letters(if (isNot) { code -> !cased(code) } else cased)
    }

    private fun one(code: Int): Int {
        if (code != '\\'.code) return code
        if (at >= codes.size) fail("有一个 [ 没有配上 ]")
        val next = codes[at++]
        // 方括号里的 `\b` 是退格符。
        return if (next == 'b'.code) 8 else sign(next)
    }

    /** 一个字，或者 `a-z` 这样的一段。`[^\n]` 说的是不要换行，`\r` 也不要。 */
    private fun span(from: Int, first: Int, isNot: Boolean): (Int) -> Boolean {
        val isRange = peek() == '-'.code && at + 1 < codes.size && peek(1) != ']'.code && peek(1) != '['.code
        if (!isRange) return if (first == 10 && isNot) { it -> it == 10 || it == 13 } else { it -> it == first }
        val dash = at++
        val code = codes[at++]
        if (code == '\\'.code && peek().let { it >= 0 && it < 128 && it.toChar() in "dDwWsShHvVpP" }) {
            // `[a-\d]` 里的横线就是横线。
            at = dash
            return { it == first }
        }
        val last = one(code)
        if (last < first) fail("${written(from, at)} 的前后反了")
        return { it in first..last }
    }

    /** `[:alpha:]` 这样的。 */
    private fun posix(): ((Int) -> Boolean)? {
        if (peek() != ':'.code) return null
        val end = (at + 1 until codes.size - 1).firstOrNull { codes[it] == ':'.code && codes[it + 1] == ']'.code } ?: return null
        val name = written(at + 1, end)
        val test = property(name.removePrefix("^")) ?: return null
        at = end + 2
        return if (name.startsWith("^")) { it -> !test(it) } else test
    }

    // endregion
    // region 括号

    private fun group(): Rule? {
        val flags = listOf(isCaseBlind, isDotAll, isByLine, isLoose)
        fun close(rule: Rule): Rule {
            if (!take(')')) fail("有一个 ( 没有配上 )")
            isCaseBlind = flags[0]
            isDotAll = flags[1]
            isByLine = flags[2]
            isLoose = flags[3]
            return rule
        }
        if (!take('?')) {
            val number = ++groups
            return close(Rule.Group(number, choice()))
        }
        val from = at
        when (if (at < codes.size) codes[at++].toChar() else fail("有一个 ( 没有配上 )")) {
            ':' -> return close(choice())
            '=' -> return close(Rule.Look(choice(), isBehind = false, isNot = false))
            '!' -> return close(Rule.Look(choice(), isBehind = false, isNot = true))
            '>' -> return close(Rule.Firm(choice()))
            '#' -> {
                while (at < codes.size && codes[at] != ')'.code) at++
                if (!take(')')) fail("有一个 ( 没有配上 )")
                return null
            }
            'P', '<' -> {
                if (codes[from] == 'P'.code && !take('<')) unknown()
                if (peek() == '='.code || peek() == '!'.code) {
                    val isNot = codes[at++] == '!'.code
                    val rule = Rule.Look(choice(), isBehind = true, isNot)
                    if (rule.inner.reach().most == null) fail("${if (isNot) "(?<!" else "(?<="} 里面要有个最长，不能用 * 和 +")
                    return close(rule)
                }
                val number = ++groups
                names[name('>')] = number
                return close(Rule.Group(number, choice()))
            }
            else -> at = from
        }
        var isOn = true
        while (true) {
            when (if (at < codes.size) codes[at++].toChar() else fail("有一个 ( 没有配上 )")) {
                '-' -> isOn = false
                'i' -> isCaseBlind = isOn
                's' -> isDotAll = isOn
                'm' -> isByLine = isOn
                'x' -> isLoose = isOn
                'u', 'U' -> Unit
                // 只开关选项的，管到外面这一层括号为止。
                ')' -> return null
                ':' -> return close(choice())
                else -> unknown()
            }
        }
    }

    // endregion

    companion object {
        const val UNKNOWN = "这个正则写得不对"

        private val any = Letters { true }
        private val inLine = Letters { it != 10 && it != 13 }

        /** `\w`：字母、数字、下划线和附标，汉字也算。 */
        fun isWordLetter(code: Int): Boolean = isAlphabetOrNumber(code) || isMark(code) || code == '_'.code

        private val letters = mapOf(
            "Lu" to Character.UPPERCASE_LETTER, "Ll" to Character.LOWERCASE_LETTER, "Lt" to Character.TITLECASE_LETTER, "Lm" to Character.MODIFIER_LETTER, "Lo" to Character.OTHER_LETTER,
            "Mn" to Character.NON_SPACING_MARK, "Me" to Character.ENCLOSING_MARK, "Mc" to Character.COMBINING_SPACING_MARK,
            "Nd" to Character.DECIMAL_DIGIT_NUMBER, "Nl" to Character.LETTER_NUMBER, "No" to Character.OTHER_NUMBER,
            "Zs" to Character.SPACE_SEPARATOR, "Zl" to Character.LINE_SEPARATOR, "Zp" to Character.PARAGRAPH_SEPARATOR,
            "Cc" to Character.CONTROL, "Cf" to Character.FORMAT, "Co" to Character.PRIVATE_USE, "Cs" to Character.SURROGATE, "Cn" to Character.UNASSIGNED,
            "Pd" to Character.DASH_PUNCTUATION, "Ps" to Character.START_PUNCTUATION, "Pe" to Character.END_PUNCTUATION, "Pc" to Character.CONNECTOR_PUNCTUATION,
            "Po" to Character.OTHER_PUNCTUATION, "Pi" to Character.INITIAL_QUOTE_PUNCTUATION, "Pf" to Character.FINAL_QUOTE_PUNCTUATION,
            "Sm" to Character.MATH_SYMBOL, "Sc" to Character.CURRENCY_SYMBOL, "Sk" to Character.MODIFIER_SYMBOL, "So" to Character.OTHER_SYMBOL,
        )

        /** `\p{…}` 里写的名字。 */
        private fun property(name: String): ((Int) -> Boolean)? {
            val plain = name.substringAfter('=').lowercase().filter { it != ' ' && it != '_' && it != '-' }.removePrefix("is").removePrefix("posix")
            val kinds = letters.filterKeys { it.lowercase() == plain || plain.length == 1 && it.take(1).lowercase() == plain }.values
            if (kinds.isNotEmpty()) return { it -> Character.getType(it).toByte() in kinds }
            return when (plain) {
                "alphabetic", "alpha", "letter" -> Character::isAlphabetic
                "digit" -> { it -> Character.getType(it).toByte() == Character.DECIMAL_DIGIT_NUMBER }
                "alnum" -> ::isAlphabetOrNumber
                "upper", "uppercase" -> Character::isUpperCase
                "lower", "lowercase" -> Character::isLowerCase
                "space", "whitespace" -> ::isWhite
                "blank" -> { it -> it == 9 || Character.getType(it).toByte() == Character.SPACE_SEPARATOR }
                "punct", "punctuation" -> { it -> letters.any { (key, kind) -> key[0] == 'P' && Character.getType(it).toByte() == kind } }
                "cntrl" -> { it -> Character.getType(it).toByte() == Character.CONTROL }
                "xdigit" -> { it -> it < 128 && it.toChar().isHexDigit }
                "ascii" -> { it -> it < 128 }
                "any" -> { _ -> true }
                "word" -> ::isWordLetter
                "ideographic" -> Character::isIdeographic
                else -> try {
                    val script = Character.UnicodeScript.forName(name.substringAfter('=').removePrefix("Is"))
                    return { it -> Character.UnicodeScript.of(it) == script }
                } catch (_: IllegalArgumentException) {
                    null
                }
            }
        }
    }
}
