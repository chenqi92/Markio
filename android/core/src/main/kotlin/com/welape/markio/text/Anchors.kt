package com.welape.markio.text

/**
 * 给同一篇文档的标题依次发锚点，重复的加 `-1`、`-2`。
 *
 * 规则和 GitHub 一致：转小写，只留字母（含汉字）、附标、数字、连接符、连字符，空格变成连字符。
 * 旧文档里写好的 `#锚点` 因此都还能跳。
 */
internal class Anchors {
    private val used = HashSet<String>()

    /** 同一个锚点下次从几开始试，免得一千个同名标题每次都从头数。 */
    private val next = HashMap<String, Int>()

    fun assign(heading: String): String {
        val base = slug(heading)
        val key = base.canon()
        // 只有表情或标点的标题算出来是空的，空锚点跳不过去，也从 -1 开始编。
        var serial = next[key] ?: if (base.isEmpty()) 1 else 0
        while (true) {
            val tail = if (serial == 0) "" else "-$serial"
            serial++
            if (used.add(key + tail)) {
                next[key] = serial
                return base + tail
            }
        }
    }

    companion object {
        fun slug(text: String): String {
            val out = StringBuilder(text.length)
            text.lowered().forEachCode { code ->
                if (code == ' '.code || code == '-'.code) out.append('-') else if (keeps(code)) out.appendCodePoint(code)
            }
            return out.toString()
        }

        private fun keeps(code: Int): Boolean {
            if (isAlphabet(code) || isMark(code)) return true
            val type = Character.getType(code).toByte()
            return type == Character.DECIMAL_DIGIT_NUMBER || type == Character.CONNECTOR_PUNCTUATION
        }
    }
}

/** 一篇文档的标题表。写锚点和写标题的原文都认。 */
internal class HeadingIndex(headings: List<Heading>) {
    private val anchors = HashMap<String, Int>()

    /** 同名的标题按出现顺序排。 */
    private val texts = HashMap<String, MutableList<Int>>()

    init {
        headings.forEachIndexed { at, heading ->
            anchors.getOrPut(heading.anchor.canon()) { at }
            texts.getOrPut(Links.key(heading.text.trimmed())) { ArrayList() }.add(at)
        }
    }

    /** `第二章#小结` 先找到“第二章”，再从那里往后找“小结”。没有就是空的。 */
    fun find(wanted: String): Int? {
        // 标题里可能本来就有井号，例如“C# 入门”，所以先当一整个找。
        after(0, wanted)?.let { return it }
        var at: Int? = null
        for (part in wanted.split('#')) {
            if (part.all { isWhite(it.code) }) continue
            at = after(if (at == null) 0 else at + 1, part) ?: return null
        }
        return at
    }

    /** 一层里写的是什么，是第几个标题。 */
    class Step(val part: String, val at: Int)

    /** 一层层写的，每一层各是哪个标题。本来就是一整个的只有一层，找不到就是空的。 */
    fun chain(wanted: String): List<Step> {
        after(0, wanted)?.let { return listOf(Step(wanted, it)) }
        val out = ArrayList<Step>()
        for (part in wanted.split('#')) {
            if (part.all { isWhite(it.code) }) continue
            out.add(Step(part, after(if (out.isEmpty()) 0 else out.last().at + 1, part) ?: return emptyList()))
        }
        return out
    }

    /** 从第 `from` 个标题往后找。 */
    private fun after(from: Int, words: String): Int? {
        val wanted = words.trimmed()
        if (wanted.isEmpty()) return null
        fun anchor(name: String): Int? = anchors[name.canon()]?.takeIf { it >= from }
        return anchor(wanted) ?: texts[Links.key(wanted)]?.firstOrNull { it >= from } ?: anchor(Anchors.slug(wanted))
    }
}
