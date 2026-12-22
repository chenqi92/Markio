package com.welape.markio.text

import kotlin.random.Random

/** 固定种子的随机数，出了错能原样再来一遍。 */
class Dice(seed: Int) {
    private val random = Random(seed)

    fun roll(range: IntRange): Int = random.nextInt(range.first, range.last + 1)

    fun chance(odds: Double): Boolean = random.nextDouble() < odds

    /** 随便拼一段。 */
    fun scramble(most: Int): String = (0 until roll(0..most)).joinToString("") { pieces.random(random) }

    /** 从 `from` 到 `to` 里挑一个不切开字的位置。 */
    fun edge(text: String, from: Int = 0, to: Int = text.length): Int {
        while (true) {
            val at = roll(from..minOf(to, text.length))
            if (text.isEdge(at)) return at
        }
    }

    private companion object {
        /** 能改变后面意思的写法多放几个。 */
        val pieces = listOf(
            "茶", "茶", "水😀", " ", "\n", "\n", "\n", "\n\n", "\n\n", "\r\n", "\r", "**", "*", "==", "~~", "`", "```", "```\n", "~~~",
            "$", "$$", "$$\n", "\n$$\n", "# ", "## ", "> ", "> ", "- ", "- ", "  ", "1. ", "2. ", "- [ ] ", "[x] ", "[", "]", "(", ")", "[[", "]]",
            "|", "![", "#标签", "\\", "---\n", "---\n", "===\n", "    ", "\t", "<b>", "<div>\n", "<!--", "-->", "https://a.cn", "[^1]", "[^1]: ",
            "> [!tip] ", "| a | b |\n|---|---|\n", "a: b\n", "title: 茶\n", "[甲]", "[甲]: x.md\n", "[甲]: y.md 't'\n", "```server\n", "\u200d", "\u3000",
            "a\n", "正文\n", "x@y.cn",
        )
    }
}

/** `at` 在文字里面，没有切开一个字。 */
fun String.isEdge(at: Int): Boolean = at == length || at in indices && !this[at].isLowSurrogate()

/** 照着改动自己改一遍，结果要和引擎里的一样。 */
fun String.with(edits: List<TextEdit>): String = edits.fold(this) { text, (range, new) -> text.replaceRange(range.start, range.end, new) }

/** 出错时把换行这些也写出来。 */
fun String.quoted(): String = org.json.JSONObject.quote(this)
