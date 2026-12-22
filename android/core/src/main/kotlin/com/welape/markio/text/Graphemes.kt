package com.welape.markio.text

/**
 * 看起来是一个字的几个码位算一个字，规则是 UAX #29。
 *
 * 不用系统的 `BreakIterator`：各版安卓带的表不一样，同一篇在两台手机上会比出不同的改动。
 */
internal object Graphemes {
    /** 从 `at` 开始的一个字到哪里为止。 */
    fun next(text: String, at: Int): Int {
        var code = text.codePointAt(at)
        var end = at + width(code)
        // 绝大多数字后面跟的都是另一个字，不用往下细看。
        if (end >= text.length || isSimple(code) && isSimple(text[end].code)) return end
        if (code == CR) return if (text[end].code == LF) end + 1 else end
        var state = State(code)
        while (end < text.length) {
            code = text.codePointAt(end)
            if (!state.joins(code)) break
            state = state.after(code)
            end += width(code)
        }
        return end
    }

    /** 切成一个个字。 */
    fun split(text: String): List<String> {
        val out = ArrayList<String>(text.length)
        var at = 0
        while (at < text.length) {
            val end = next(text, at)
            out.add(text.substring(at, end))
            at = end
        }
        return out
    }

    private const val CR = 13
    private const val LF = 10
    private const val JOINER = 0x200D

    /** 不会和前后并成一个字的。回车除外，它后面可能是换行。 */
    private fun isSimple(code: Int): Boolean = code != CR && code < 0x300 && code != 0xA9 && code != 0xAE ||
        code in 0x3400..0x9FFF || code in 0x3000..0x3029 || code in 0x3031..0x303C || code in 0x3041..0x3098 || code in 0xFF00..0xFF9D

    private enum class Kind { CONTROL, EXTEND, JOINER, SPACING, PREPEND, L, V, T, LV, LVT, FLAG, PICTURE, OTHER }

    /** 到目前为止看过的字里，下一个字能不能接上要知道的几样。 */
    private class State(
        val code: Int,
        val kind: Kind = kind(code),
        /** 国旗是两个两个配的，这是一对里的第一个。 */
        val isHalfFlag: Boolean = kind == Kind.FLAG,
        /** 前面是一个表情，后面只跟过附加符。 */
        val hasPicture: Boolean = kind == Kind.PICTURE,
        /** 印度系文字：辅音后面跟着连写符，再来一个辅音还算一个字。0 不是辅音，1 是辅音，2 是已经有连写符。 */
        val conjunct: Int = if (isConsonant(code)) 1 else 0,
    ) {
        fun joins(code: Int): Boolean {
            val next = kind(code)
            return when {
                kind == Kind.CONTROL || next == Kind.CONTROL -> false
                next == Kind.EXTEND || next == Kind.JOINER || next == Kind.SPACING || kind == Kind.PREPEND -> true
                kind == Kind.L -> next == Kind.L || next == Kind.V || next == Kind.LV || next == Kind.LVT
                kind == Kind.LV || kind == Kind.V -> next == Kind.V || next == Kind.T
                kind == Kind.LVT || kind == Kind.T -> next == Kind.T
                next == Kind.PICTURE -> kind == Kind.JOINER && hasPicture
                next == Kind.FLAG -> isHalfFlag
                else -> conjunct == 2 && isConsonant(code)
            }
        }

        fun after(code: Int): State {
            val next = kind(code)
            return State(
                code, next,
                isHalfFlag = next == Kind.FLAG && !isHalfFlag,
                hasPicture = next == Kind.PICTURE || hasPicture && kind != Kind.JOINER && (next == Kind.EXTEND || next == Kind.JOINER),
                conjunct = when {
                    isConsonant(code) -> 1
                    conjunct == 0 -> 0
                    isLinker(code) -> 2
                    next == Kind.EXTEND || next == Kind.JOINER -> conjunct
                    else -> 0
                },
            )
        }
    }

    private fun kind(code: Int): Kind = when (code) {
        in 0..0x1F, in 0x7F..0x9F -> Kind.CONTROL
        JOINER -> Kind.JOINER
        0x200C, in 0x1F3FB..0x1F3FF, in 0xE0020..0xE007F, 0xFF9E, 0xFF9F -> Kind.EXTEND
        in 0x1100..0x115F, in 0xA960..0xA97C -> Kind.L
        in 0x1160..0x11A7, in 0xD7B0..0xD7C6 -> Kind.V
        in 0x11A8..0x11FF, in 0xD7CB..0xD7FB -> Kind.T
        in 0xAC00..0xD7A3 -> if ((code - 0xAC00) % 28 == 0) Kind.LV else Kind.LVT
        in 0x1F1E6..0x1F1FF -> Kind.FLAG
        0x0E33, 0x0EB3 -> Kind.SPACING
        in 0x0600..0x0605, 0x06DD, 0x070F, 0x0890, 0x0891, 0x08E2, 0x0D4E, 0x110BD, 0x110CD, 0x111C2, 0x111C3, 0x1193F, 0x11941,
        0x11A3A, in 0x11A84..0x11A89, 0x11D46, 0x11F02 -> Kind.PREPEND
        else -> if (code >= 0xA9 && isPicture(code)) Kind.PICTURE else byCategory(code)
    }

    private fun byCategory(code: Int): Kind = when (Character.getType(code).toByte()) {
        Character.NON_SPACING_MARK, Character.ENCLOSING_MARK -> Kind.EXTEND
        Character.COMBINING_SPACING_MARK -> if (code in standing) Kind.OTHER else if (code in clinging) Kind.EXTEND else Kind.SPACING
        Character.LINE_SEPARATOR, Character.PARAGRAPH_SEPARATOR, Character.FORMAT, Character.SURROGATE -> Kind.CONTROL
        else -> Kind.OTHER
    }

    /** 类别是占位的附标，却自己算一个字的。 */
    private val standing = setOf(
        0x102B, 0x102C, 0x1038, 0x1062, 0x1063, 0x1064, 0x1067, 0x1068, 0x1069, 0x106A, 0x106B, 0x106C, 0x106D, 0x1083, 0x1087, 0x1088,
        0x1089, 0x108A, 0x108B, 0x108C, 0x108F, 0x109A, 0x109B, 0x109C, 0x1A61, 0x1A63, 0x1A64, 0xAA7B, 0xAA7D, 0x11720, 0x11721,
    )

    /** 类别是占位的附标，规则里却当不占位的，会影响后面接不接得上。 */
    private val clinging = setOf(
        0x09BE, 0x09D7, 0x0B3E, 0x0B57, 0x0BBE, 0x0BD7, 0x0CC2, 0x0CD5, 0x0CD6, 0x0D3E, 0x0D57, 0x0DCF, 0x0DDF, 0x1B35, 0x302E, 0x302F,
        0x1133E, 0x11357, 0x114B0, 0x114BD, 0x115AF, 0x11930, 0x1D165, 0x1D16E, 0x1D16F, 0x1D170, 0x1D171, 0x1D172,
    )

    private fun isLinker(code: Int): Boolean = when (code) {
        0x094D, 0x09CD, 0x0ACD, 0x0B4D, 0x0C4D, 0x0D4D -> true
        else -> false
    }

    private fun isConsonant(code: Int): Boolean = when (code) {
        in 0x0915..0x0939, in 0x0958..0x095F, in 0x0978..0x097F, in 0x0995..0x09A8, in 0x09AA..0x09B0, 0x09B2, in 0x09B6..0x09B9,
        0x09DC, 0x09DD, 0x09DF, 0x09F0, 0x09F1, in 0x0A95..0x0AA8, in 0x0AAA..0x0AB0, 0x0AB2, 0x0AB3, in 0x0AB5..0x0AB9, 0x0AF9,
        in 0x0B15..0x0B28, in 0x0B2A..0x0B30, 0x0B32, 0x0B33, in 0x0B35..0x0B39, 0x0B5C, 0x0B5D, 0x0B5F, 0x0B71,
        in 0x0C15..0x0C28, in 0x0C2A..0x0C39, in 0x0C58..0x0C5A, in 0x0D15..0x0D3A -> true
        else -> false
    }

    /** 表情和能当表情的符号。安卓上没有现成的查法。 */
    private fun isPicture(code: Int): Boolean {
        var low = 0
        var high = pictures.size / 2
        while (low < high) {
            val middle = (low + high) / 2
            if (pictures[middle * 2 + 1] < code) low = middle + 1 else high = middle
        }
        return low * 2 < pictures.size && pictures[low * 2] <= code
    }

    /** 从小到大，两个一组，头尾都算在内。 */
    private val pictures = intArrayOf(
        0xA9, 0xA9, 0xAE, 0xAE, 0x203C, 0x203C, 0x2049, 0x2049, 0x2122, 0x2122, 0x2139, 0x2139, 0x2194, 0x2199, 0x21A9, 0x21AA,
        0x231A, 0x231B, 0x2328, 0x2328, 0x2388, 0x2388, 0x23CF, 0x23CF, 0x23E9, 0x23F3, 0x23F8, 0x23FA, 0x24C2, 0x24C2, 0x25AA, 0x25AB,
        0x25B6, 0x25B6, 0x25C0, 0x25C0, 0x25FB, 0x25FE, 0x2600, 0x2605, 0x2607, 0x2612, 0x2614, 0x2685, 0x2690, 0x2705, 0x2708, 0x2712,
        0x2714, 0x2714, 0x2716, 0x2716, 0x271D, 0x271D, 0x2721, 0x2721, 0x2728, 0x2728, 0x2733, 0x2734, 0x2744, 0x2744, 0x2747, 0x2747,
        0x274C, 0x274C, 0x274E, 0x274E, 0x2753, 0x2755, 0x2757, 0x2757, 0x2763, 0x2767, 0x2795, 0x2797, 0x27A1, 0x27A1, 0x27B0, 0x27B0,
        0x27BF, 0x27BF, 0x2934, 0x2935, 0x2B05, 0x2B07, 0x2B1B, 0x2B1C, 0x2B50, 0x2B50, 0x2B55, 0x2B55, 0x3030, 0x3030, 0x303D, 0x303D,
        0x3297, 0x3297, 0x3299, 0x3299, 0x1F000, 0x1F0FF, 0x1F10D, 0x1F10F, 0x1F12F, 0x1F12F, 0x1F16C, 0x1F171, 0x1F17E, 0x1F17F,
        0x1F18E, 0x1F18E, 0x1F191, 0x1F19A, 0x1F1AD, 0x1F1E5, 0x1F201, 0x1F20F, 0x1F21A, 0x1F21A, 0x1F22F, 0x1F22F, 0x1F232, 0x1F23A,
        0x1F23C, 0x1F23F, 0x1F249, 0x1F3FA, 0x1F400, 0x1F53D, 0x1F546, 0x1F64F, 0x1F680, 0x1F6FF, 0x1F774, 0x1F77F, 0x1F7D5, 0x1F7FF,
        0x1F80C, 0x1F80F, 0x1F848, 0x1F84F, 0x1F85A, 0x1F85F, 0x1F888, 0x1F88F, 0x1F8AE, 0x1F8FF, 0x1F90C, 0x1F93A, 0x1F93C, 0x1F945,
        0x1F947, 0x1FAFF, 0x1FC00, 0x1FFFD,
    )
}
