package com.welape.markio.editor

import android.view.KeyEvent
import com.welape.markio.design.Glyph
import com.welape.markio.text.TextKey

/** 一个排版按钮。`key` 是配着 Ctrl 按的键。 */
class FormatItem(val name: String, val glyph: Glyph, val does: TextKey, val key: Int, val isShift: Boolean = false, val isAlt: Boolean = false) {
    companion object {
        val headings = listOf(
            FormatItem("正文", Glyph.Menu, TextKey.Body, KeyEvent.KEYCODE_0, isAlt = true),
            FormatItem("大标题", Glyph.Heading, TextKey.Heading(1), KeyEvent.KEYCODE_1, isAlt = true),
            FormatItem("标题", Glyph.Heading, TextKey.Heading(2), KeyEvent.KEYCODE_2, isAlt = true),
            FormatItem("小标题", Glyph.Heading, TextKey.Heading(3), KeyEvent.KEYCODE_3, isAlt = true),
        )
        val strong = FormatItem("加粗", Glyph.Bold, TextKey.Strong, KeyEvent.KEYCODE_B)
        val emphasis = FormatItem("强调", Glyph.Italic, TextKey.Emphasis, KeyEvent.KEYCODE_I)
        val highlight = FormatItem("划重点", Glyph.Mark, TextKey.Highlight, KeyEvent.KEYCODE_H, isShift = true)
        val strike = FormatItem("删除线", Glyph.Strike, TextKey.Strike, KeyEvent.KEYCODE_X, isShift = true)
        val code = FormatItem("代码", Glyph.Code, TextKey.Code, KeyEvent.KEYCODE_E)
        val link = FormatItem("链接", Glyph.Link, TextKey.Link, KeyEvent.KEYCODE_K)
        val blocks = listOf(
            FormatItem("列表", Glyph.Bullets, TextKey.Dots, KeyEvent.KEYCODE_8, isShift = true),
            FormatItem("编号", Glyph.Numbers, TextKey.Numbers, KeyEvent.KEYCODE_7, isShift = true),
            FormatItem("待办", Glyph.Todo, TextKey.Tasks, KeyEvent.KEYCODE_9, isShift = true),
            FormatItem("引用", Glyph.Quote, TextKey.Quote, KeyEvent.KEYCODE_APOSTROPHE, isShift = true),
        )
        val table = TextKey.Insert("| 　 | 　 |\n| --- | --- |\n| 　 | 　 |")
        val all = headings + listOf(strong, emphasis, highlight, strike, code, link) + blocks
    }
}
