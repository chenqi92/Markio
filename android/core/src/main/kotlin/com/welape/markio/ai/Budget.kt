package com.welape.markio.ai

/** 一次给它看多少。估字数：一个汉字算一个，四个西文字母算一个。 */
object Budget {
    /** 不知道它装得下多少的时候。 */
    const val USUAL = 60_000

    /** 说了上下文多长的照它的七成，留三成给它回答。 */
    fun room(length: Int?): Int = if (length == null) USUAL else (length.toLong() * 7 / 10).toInt()

    /** 最多让它写多少。装得少的模型，写的不能比剩下的还多。 */
    fun most(length: Int?): Int = if (length == null) MOST else minOf(MOST, maxOf(256, length * 3L / 10).toInt())

    fun weigh(text: String): Int = Scale().run { for (unit in text) add(unit); weight }

    /** 从头放，放到第几个字为止。能停在一行的末尾就停在那里。 */
    fun head(text: String, room: Int): Int {
        val scale = Scale()
        var at = 0
        while (at < text.length) {
            scale.add(text[at])
            if (scale.weight > room) return whole(text, text.lastIndexOf('\n', at - 1).let { if (it + 1 > at - at / 10) it + 1 else at })
            at++
        }
        return text.length
    }

    /** 从末尾往前放，从第几个字开始。接着写要看的是光标跟前的。 */
    fun tail(text: String, room: Int): Int {
        val scale = Scale()
        for (at in text.indices.reversed()) {
            scale.add(text[at])
            if (scale.weight > room) return text.indexOf('\n', at).let { if (it >= 0 && it - at < (text.length - at) / 10) it + 1 else whole(text, at + 1) }
        }
        return 0
    }

    /** 多少字，空白不算。界面上到处都这么数。 */
    fun count(text: String): Int = text.count { !it.isWhitespace() && !it.isLowSurrogate() }

    /** 别把一个字从中间切开。 */
    private fun whole(text: String, at: Int) = if (at in 1 until text.length && text[at].isLowSurrogate()) at + 1 else at

    private class Scale {
        private var wide = 0
        private var narrow = 0
        val weight get() = wide + (narrow + 3) / 4

        fun add(unit: Char) {
            // 表情这些占两个单元，合起来算一个半，不会算少。
            if (unit.code in 0x2E80..0xD7FF || unit.code in 0xF900..0xFFEF || unit.isHighSurrogate()) wide++ else narrow++
        }
    }

    private const val MOST = 16_000
}
