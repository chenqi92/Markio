package com.welape.markio.text

import java.text.Normalizer

/** 去掉两头的空白。零宽字符不算空白，去掉就和原文对不上了。 */
internal fun String.trimmed(): String = trim { isWhite(it.code) }

internal fun String.trimmedEnd(): String = trimEnd { isWhite(it.code) }

/** 逐字转小写。标准库的会把词尾的 Σ 变成 ς，同一个名字接了别的字就认不出来了。 */
internal fun String.lowered(): String {
    if (all { it.code < 128 && it !in 'A'..'Z' }) return this
    val out = StringBuilder(length)
    forEachCode { code -> if (code == 0x130) out.append("i\u0307") else out.appendCodePoint(Character.toLowerCase(code)) }
    return out.toString()
}

internal inline fun String.forEachCode(body: (Int) -> Unit) {
    var at = 0
    while (at < length) {
        val code = codePointAt(at)
        at += width(code)
        body(code)
    }
}

internal fun String.codes(): IntArray {
    val out = IntArray(length)
    var count = 0
    forEachCode { out[count++] = it }
    return out.copyOf(count)
}

/** 重音合写的那一份。比较名字时合写、拆写算同一个字，查表之前都要先过这里。 */
internal fun String.canon(): String = if (all(::isComposed)) this else Normalizer.normalize(this, Normalizer.Form.NFC)

/** 一定不会和别的字合起来的，常见的文字几乎都是，不用去查表。 */
private fun isComposed(unit: Char): Boolean = when (unit.code) {
    in 0..0x2FF, in 0x2010..0x2027, in 0x3000..0x3029, in 0x3030..0x3098, in 0x309B..0x9FFF, in 0xFF00..0xFFEF -> true
    else -> false
}

internal fun isSameText(a: String, b: String): Boolean = a == b || a.canon() == b.canon()

/** 按码位排。直接比 `String` 是按 UTF-16 排的，表情会排到别处去。 */
internal val byCode = Comparator<String> { one, other ->
    val a = one.canon()
    val b = other.canon()
    val same = a.commonPrefixWith(b).length
    when {
        same == a.length || same == b.length -> a.length - b.length
        else -> a.codePointAt(same).compareTo(b.codePointAt(same))
    }
}

/** 按空白切开，连着的空白算一处。 */
internal fun String.words(): List<String> {
    val out = ArrayList<String>()
    var start = 0
    var at = 0
    while (at < length) {
        val end = Graphemes.next(this, at)
        if (isWhite(this[at].code)) {
            if (start < at) out.add(substring(start, at))
            start = end
        }
        at = end
    }
    if (start < length) out.add(substring(start))
    return out
}

/** 按 `/` 切开，空的不要。 */
internal fun String.steps(): List<String> = split('/').filter { it.isNotEmpty() }

/** 比较名字用的写法：不分大小写，连着的空白算一个空格，重音怎么写都一样。 */
internal fun foldName(name: String): String = name.words().joinToString(" ").lowered().canon()
