package com.welape.markio.text

// 一个字是哪一类。都收码位，不收 `Char`，增补平面的汉字和表情才不会认错。

internal fun isWhite(code: Int): Boolean = when (code) {
    in 9..13, 0x20 -> true
    0x85, 0xA0, 0x1680, in 0x2000..0x200A, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000 -> true
    else -> false
}

/** 汉字、假名、注音。写的时候词和词之间不加空格。 */
internal fun isHanOrKana(code: Int): Boolean = when (code) {
    in 0x3005..0x3007, in 0x3021..0x3029, in 0x3040..0x30FF, in 0x3100..0x312F, in 0x31A0..0x31BF, in 0x31F0..0x31FF,
    in 0x3400..0x4DBF, in 0x4E00..0x9FFF, in 0xF900..0xFAFF, in 0xFF66..0xFF9F, in 0x20000..0x3FFFD -> true
    else -> false
}

internal fun isHangul(code: Int): Boolean = code in 0x1100..0x11FF || code in 0x3130..0x318F || code in 0xAC00..0xD7AF

/** 中文标点，含全角符号和排版用的引号、破折号、省略号。 */
internal fun isCjkPunctuation(code: Int): Boolean = when (code) {
    in 0x3000..0x3004, in 0x3008..0x3020, in 0x302A..0x303F, in 0xFF01..0xFF0F, in 0xFF1A..0xFF20, in 0xFF3B..0xFF40,
    in 0xFF5B..0xFF65, in 0xFFE0..0xFFE6, in 0xFE30..0xFE4F, 0x2014, in 0x2018..0x201F, 0x2026 -> true
    else -> false
}

/** 两行接起来时中间不该有空格的字。韩文按词分写，不算。 */
internal fun joinsWithoutSpace(code: Int): Boolean = isHanOrKana(code) || isCjkPunctuation(code)

/** 全角的字母和数字。 */
internal fun isFullwidthWord(code: Int): Boolean = code in 0xFF10..0xFF19 || code in 0xFF21..0xFF3A || code in 0xFF41..0xFF5A

internal fun isAlphabet(code: Int): Boolean = when {
    code < 128 -> code.toChar().isAsciiLetter
    code in 0x4E00..0x9FFF -> true
    else -> Character.isAlphabetic(code)
}

internal fun isNumeric(code: Int): Boolean {
    if (code < 128) return code.toChar().isAsciiDigit
    return when (Character.getType(code).toByte()) {
        Character.DECIMAL_DIGIT_NUMBER, Character.LETTER_NUMBER, Character.OTHER_NUMBER -> true
        else -> false
    }
}

internal fun isAlphabetOrNumber(code: Int): Boolean = isAlphabet(code) || isNumeric(code)

/** 写在别的字上面的附标。 */
internal fun isMark(code: Int): Boolean {
    if (code < 0x300) return false
    return when (Character.getType(code).toByte()) {
        Character.NON_SPACING_MARK, Character.COMBINING_SPACING_MARK, Character.ENCLOSING_MARK -> true
        else -> false
    }
}

/** 标点和符号，判断强调从哪里开始用。 */
internal fun isSign(code: Int): Boolean {
    if (code < 128) return code.toChar().isPunctuation
    if (code in 0x4E00..0x9FFF) return false
    return when (Character.getType(code).toByte()) {
        Character.CONNECTOR_PUNCTUATION, Character.DASH_PUNCTUATION, Character.START_PUNCTUATION, Character.END_PUNCTUATION,
        Character.INITIAL_QUOTE_PUNCTUATION, Character.FINAL_QUOTE_PUNCTUATION, Character.OTHER_PUNCTUATION,
        Character.MATH_SYMBOL, Character.CURRENCY_SYMBOL, Character.MODIFIER_SYMBOL, Character.OTHER_SYMBOL -> true
        else -> false
    }
}

/** 中日韩的字和标点，挨着它们时强调的规则放宽。 */
internal fun isWide(code: Int): Boolean = when (code) {
    in 0x1100..0x11FF, 0x20A9, in 0x2329..0x232A, in 0x2630..0x2637, in 0x268A..0x268F, in 0x2E80..0x303E, in 0x3041..0xA4C6,
    in 0xA960..0xA97C, in 0xAC00..0xD7FB, in 0xF900..0xFAFF, in 0xFE10..0xFE19, in 0xFE30..0xFE6B, in 0xFF01..0xFFEE,
    in 0x16FE0..0x18DF2, in 0x1AFF0..0x1B2FB, in 0x1D300..0x1D376, in 0x1F200..0x1F265, in 0x20000..0x3FFFD -> true
    else -> false
}

/** C0、DEL 和 C1 控制字符。 */
internal fun isControl(code: Int): Boolean = code < 32 || code in 127 until 160
