package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** 不能崩，不能慢得等不了，位置不能出界。 */
class ExtremeTest {
    @Test fun 短的() {
        val texts = listOf(
            "", "\n", "\r", "\r\n", "\n\n\n", "\uFEFF", "\u200b", "\u200d\n\u200d", "😀", "\t", " ", "-", "- ", ">", "#", "|", "```", "$$", "[", "![", "[[",
            "---", "---\n---", "- [ ]", "- [ ] ", "[^", "[^1]:", "\\", "&", "<", "**", "==", "\u0000", "a\u0000b", "\uD83C", "a\uDF75**b**", "[\uD83C](\uDF75)",
        )
        texts.forEach(::check)
    }

    @Test fun 套很多层() {
        val pairs = listOf(
            "> " to "", "- " to "", "1. " to "", "> - " to "", "[" to "]", "![a " to "](x)", "[[" to "]]", "**" to "", "*a " to "", "==" to "==",
            "<b>" to "", "`" to "", "(" to ")", "$" to "", "[a](" to ")", "~~a" to "", "\\" to "", "&" to "", "<!--" to "", "|" to "", "[^" to "]",
            "a@" to "", "https://" to "", "[a]: " to "",
        )
        for ((open, close) in pairs) check(open.repeat(MANY / 4) + "茶" + close.repeat(MANY / 4))
        assertEquals(MANY, analyze("![a ".repeat(MANY) + "](x)".repeat(MANY)).links.size, "一层套一层也走得完")
    }

    @Test fun 很多行() {
        val lines = listOf(
            "- 茶\n", "> 茶\n", "| a | b |\n|---|---|\n", "# 茶\n", "[a]: b\n", "[^1]: 茶\n", "```\n", "\n", "  - a\n", "a\n---\n", "\r", "$$\n", "* * *\n",
            "<div>\n",
        )
        for (line in lines) check(line.repeat(MANY / 4))
        check((0 until 300).joinToString("") { "  ".repeat(it) + "- 茶\n" })
    }

    @Test fun 十万字一行() {
        val words = listOf("茶", "a ", "😀", "**茶** ", "`a` ", "[a](b) ", "[[茶]]", "#茶 ", "a@b.cn ", "\$x$ ", "==茶==", "\u200d", "_a")
        for (word in words) check(word.repeat(100_000 / word.length))
    }

    private fun check(text: String) {
        val count = text.length
        val draft = Draft(text)
        val lines = draft.paint(0, Span.at(count)).lines
        assertTrue(lines.first().range.start == 0 && lines.last().range.end == count)
        val found = analyze(text)
        assertTrue(found.links.all { it.range.end <= count } && found.blocks.all { it.range.end <= count })
        for (at in listOf(0, count / 2, count)) {
            if (!text.isEdge(at)) continue
            draft.edit(Span.at(at), "茶")
            draft.press(TextKey.Enter, Span.at(at))
            draft.undo()
            draft.undo()
        }
        assertEquals(text, draft.text)
    }

    private companion object {
        const val MANY = 20_000
    }
}
