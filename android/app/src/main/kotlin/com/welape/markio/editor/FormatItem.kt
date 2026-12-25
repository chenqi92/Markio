package com.welape.markio.editor

import android.view.KeyEvent
import com.welape.markio.design.Glyph
import com.welape.markio.text.TextKey

/** 一个排版按钮。`key` 是配着 Ctrl 按的键，没有的是零。`aliases` 是拼音、英文怎么找得到它。 */
class FormatItem(
    val name: String, val glyph: Glyph, val does: TextKey, val key: Int = 0, val isShift: Boolean = false, val isAlt: Boolean = false, private val aliases: String = "",
    /** 不是一段文字，要另外去挑、去画的。 */
    val extra: Extra? = null,
) {
    enum class Extra { Picture, Ink, Underline, QueryBuilder }

    private fun words() = listOf(name) + aliases.split(' ')
    fun isLike(words: String) = words.isEmpty() || name.contains(words, ignoreCase = true) || words().any { it.startsWith(words, ignoreCase = true) }

    /** 说的正好就是它。 */
    fun isExactly(words: String) = words().any { it.equals(words, ignoreCase = true) }

    companion object {
        val headings = listOf(
            FormatItem("正文", Glyph.Menu, TextKey.Body, KeyEvent.KEYCODE_0, isAlt = true),
            FormatItem("大标题", Glyph.Heading, TextKey.Heading(1), KeyEvent.KEYCODE_1, isAlt = true, aliases = "dabiaoti dbt h1 title"),
            FormatItem("标题", Glyph.Heading, TextKey.Heading(2), KeyEvent.KEYCODE_2, isAlt = true, aliases = "biaoti bt h2 heading"),
            FormatItem("小标题", Glyph.Heading, TextKey.Heading(3), KeyEvent.KEYCODE_3, isAlt = true, aliases = "xiaobiaoti xbt h3"),
            FormatItem("四级标题", Glyph.Heading, TextKey.Heading(4), KeyEvent.KEYCODE_4, isAlt = true, aliases = "sijibiaoti h4"),
            FormatItem("五级标题", Glyph.Heading, TextKey.Heading(5), KeyEvent.KEYCODE_5, isAlt = true, aliases = "wujibiaoti h5"),
            FormatItem("六级标题", Glyph.Heading, TextKey.Heading(6), KeyEvent.KEYCODE_6, isAlt = true, aliases = "liujibiaoti h6"),
        )
        val strong = FormatItem("加粗", Glyph.Bold, TextKey.Strong, KeyEvent.KEYCODE_B)
        val emphasis = FormatItem("强调", Glyph.Italic, TextKey.Emphasis, KeyEvent.KEYCODE_I)
        val underline = FormatItem("下划线", Glyph.Underline, TextKey.Body, KeyEvent.KEYCODE_U, aliases = "xiahuaxian xhx underline u", extra = Extra.Underline)
        val highlight = FormatItem("划重点", Glyph.Mark, TextKey.Highlight, KeyEvent.KEYCODE_H, isShift = true)
        val strike = FormatItem("删除线", Glyph.Strike, TextKey.Strike, KeyEvent.KEYCODE_X, isShift = true)
        val code = FormatItem("代码", Glyph.Code, TextKey.Code, KeyEvent.KEYCODE_E, isAlt = true)
        val link = FormatItem("链接", Glyph.Link, TextKey.Link, KeyEvent.KEYCODE_K, isAlt = true)
        val blocks = listOf(
            FormatItem("列表", Glyph.Bullets, TextKey.Dots, KeyEvent.KEYCODE_8, isShift = true, aliases = "liebiao lb list ul"),
            FormatItem("编号", Glyph.Numbers, TextKey.Numbers, KeyEvent.KEYCODE_7, isShift = true, aliases = "bianhao bh ol number"),
            FormatItem("待办", Glyph.Todo, TextKey.Tasks, KeyEvent.KEYCODE_9, isShift = true, aliases = "daiban db todo task"),
            FormatItem("引用", Glyph.Quote, TextKey.Quote, KeyEvent.KEYCODE_APOSTROPHE, isShift = true, aliases = "yinyong yy quote"),
        )

        val query = FormatItem("查询", Glyph.Filter, TextKey.Body, aliases = "chaxun cx query view", extra = Extra.QueryBuilder)

        /** 另起一段放进去的，光标停在里面接着写。 */
        val inserts = listOf(
            FormatItem("表格", Glyph.Table, TextKey.Open("|  |  |\n| --- | --- |\n|  |  |", 2), aliases = "biaoge bg table"),
            FormatItem("代码块", Glyph.Encoding, TextKey.Open("```\n\n```", 3), KeyEvent.KEYCODE_C, isShift = true, aliases = "daimakuai dmk code"),
            FormatItem("公式", Glyph.Formula, TextKey.Open("$$\n\n$$", 3), KeyEvent.KEYCODE_M, isShift = true, aliases = "gongshi gs math formula"),
            FormatItem("图表", Glyph.Diagram, TextKey.Open("```mermaid\nflowchart LR\n  A[开始] --> B[结束]\n```", 28), aliases = "tubiao tb mermaid chart diagram"),
            FormatItem("提示块", Glyph.Tip, TextKey.Open("> [!tip] \n> ", 12), aliases = "tishikuai tsk callout tip note"),
            FormatItem("分隔线", Glyph.Rule, TextKey.Insert("---"), KeyEvent.KEYCODE_MINUS, isShift = true, aliases = "fengexian fgx hr line divider"),
        )
        private val extras = listOf(
            FormatItem("图片", Glyph.Image, TextKey.Body, aliases = "tupian tp image picture", extra = Extra.Picture),
            FormatItem("手写", Glyph.Pen, TextKey.Body, aliases = "shouxie sx ink draw", extra = Extra.Ink),
            query,
        )
        val all = headings + listOf(strong, emphasis, underline, highlight, strike, code, link) + blocks + inserts

        /** 行首打 `/` 时列出来的。 */
        val commands = headings.drop(1) + blocks + extras + inserts
    }
}
