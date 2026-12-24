package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

class PageTest {
    /** `|` 是光标，`‹ ›` 是选区。表里的竖线会和光标混，那里用 `^`。 */
    private fun on(marked: String, key: TextKey, sign: Char = '|'): String {
        val signs = if (sign == '|') "|‹›" else "$sign"
        fun at(sign: Char): Int? = marked.indexOf(sign).takeIf { it >= 0 }?.let { end -> marked.take(end).count { it !in signs } }
        val text = marked.filter { it !in signs }
        val select = Span(at(sign) ?: at('‹')!!, at(sign) ?: at('›')!!)
        val draft = Draft(text)
        val change = draft.press(key, select) ?: return "照平常"
        val now = text.with(change.edits)
        assertEquals(now, draft.text, "给出去的改动和自己改的一样")
        val (start, end) = change.select!!
        return now.take(start) + (if (start == end) "$sign" else "‹${now.substring(start, end)}›") + now.drop(end)
    }

    private fun check(key: TextKey, vararg cases: Pair<String, String>, sign: Char = '|') {
        for ((from, want) in cases) assertEquals(want, on(from, key, sign), from.quoted())
    }

    @Test fun 回车另起一段_列表接着往下写() = check(
        TextKey.Enter,
        "茶|水" to "茶\n\n|水",
        "茶|\n\n水" to "茶\n\n|\n\n水",
        "# 题|" to "# 题\n\n|",
        "- 绿茶|" to "- 绿茶\n- |",
        "  * 绿|茶" to "  * 绿\n  * |茶",
        "- [x] 买茶|" to "- [x] 买茶\n- [ ] |",
        "1. [x] 买茶|\n2. [ ] 烧水\n3. 坐下" to "1. [x] 买茶\n2. [ ] |\n3. [ ] 烧水\n4. 坐下",
        "1. 温杯|\n2. 投茶\n3. 冲水\n" to "1. 温杯\n2. |\n3. 投茶\n4. 冲水\n",
        "1. 温杯|\n   - 用沸水\n2. 投茶" to "1. 温杯\n2. |\n   - 用沸水\n3. 投茶",
        "> 山水上|" to "> 山水上\n>\n> |",
        "> - 山水|" to "> - 山水\n> - |",
        "- 茶\n  后半|句" to "- 茶\n  后半\n\n  |句",
        "```\n  a|\n```" to "```\n  a\n  |\n```",
        "|- 茶" to "照平常",
        "上|\r\n下\r\n" to "上\r\n\r\n|\r\n下\r\n",
    )

    @Test fun 空着的一项再按回车就退出来() = check(
        TextKey.Enter,
        "- 茶\n- |" to "- 茶\n\n|",
        "- 茶\n  - 绿\n  - |" to "- 茶\n  - 绿\n- |",
        "> 山\n> |" to "> 山\n\n|",
        "> 山\n>\n> |" to "> 山\n>\n|",
        "> - 山\n> - |" to "> - 山\n>\n> |",
        "茶\n|" to "照平常",
    )

    @Test fun 退格先去掉记号再并到上一段() = check(
        TextKey.Backspace,
        "- |茶" to "|茶",
        "- 水\n- |茶" to "- 水\n\n|茶",
        "- 水\n  - |茶" to "- 水\n- |茶",
        "- [ ] |茶" to "|茶",
        "## |茶" to "|茶",
        "> |茶" to "|茶",
        "> 水\n> |茶" to "> 水\n\n|茶",
        "水\n\n|茶" to "水|茶",
        "水\n\n|" to "水|",
        "水|茶" to "照平常",
        // 不并进代码块。
        "```\na\n```\n\n|茶" to "照平常",
    )

    @Test fun 列表里按制表键换一层() {
        check(
            TextKey.Tab,
            "- 水\n- 茶|\n  - 绿\n- 杯" to "- 水\n  - 茶|\n    - 绿\n- 杯",
            "1. 水\n2. 茶|" to "1. 水\n   2. 茶|",
            "- [ ] 水\n- [ ] 茶|" to "- [ ] 水\n  - [ ] 茶|",
            "> - 水\n> - 茶|" to "> - 水\n>   - 茶|",
            // 第一项没有上一项可跟。
            "- 茶|" to "- 茶|",
            // 正文行首加空格会变成代码。
            "茶|" to "茶|",
            "```\n|a\n```" to "```\n    |a\n```",
            "```\n‹a\n  b›\n```" to "```\n    ‹a\n      b›\n```",
        )
        check(
            TextKey.BackTab,
            "- 水\n  - 茶|\n    - 绿\n- 杯" to "- 水\n- 茶|\n  - 绿\n- 杯",
            "- 茶|" to "- 茶|",
            "```\n    ‹a\n  b›\n```" to "```\n‹a\nb›\n```",
        )
    }

    @Test fun 表格里回车加一行_制表键换格() {
        val sheet = "| a | b |\n|---|---|\n"
        check(
            TextKey.Enter,
            "| a^ | b |\n|---|---|\n| 1 | 2 |" to "| a | b |\n|---|---|\n| ^ |  |\n| 1 | 2 |",
            "$sheet| 1^ | 2 |" to "$sheet| 1 | 2 |\n| ^ |  |",
            "$sheet| 1 | 2 |\n|  |^  |" to "$sheet| 1 | 2 |\n\n^",
            sign = '^',
        )
        check(
            TextKey.Tab,
            "$sheet| 1^ | 2 |" to "$sheet| 1 | ‹2› |",
            "| a | b^ |\n|---|---|\n| 1 | 2 |" to "$sheet| ‹1› | 2 |",
            "$sheet| 1 | 2^ |" to "$sheet| 1 | 2 |\n| ^ |  |",
            sign = '^',
        )
        check(TextKey.BackTab, "$sheet| 1^ | 2 |" to "| a | ‹b› |\n|---|---|\n| 1 | 2 |", sign = '^')
        check(TextKey.Backspace, "$sheet| 1 | ^2 |" to "$sheet| 1^ | 2 |", sign = '^')
    }

    @Test fun 加上样式再按一次去掉() {
        check(
            TextKey.Strong,
            "用‹山水›上" to "用**‹山水›**上",
            "用**‹山水›**上" to "用‹山水›上",
            "用‹**山水**›上" to "用‹山水›上",
            "用|上" to "用**|**上",
            "用**|**上" to "用|上",
            "用**山|水**上" to "用山|水上",
            "‹用**山水**上›" to "**‹用山水上›**",
            "‹甲\n\n- 乙›" to "**‹甲**\n\n- **乙›**",
            "```\n‹a›\n```" to "照平常",
        )
        check(TextKey.Highlight, "用‹ 山水 ›上" to "用‹ ==山水== ›上")
        check(TextKey.Emphasis, "‹用**山›水**上" to "*‹用**山›水***上")
    }

    @Test fun 链接() = check(
        TextKey.Link,
        "见‹水经注›。" to "见[水经注](|)。",
        "见|。" to "见[|]()。",
        "|" to "[|]()",
        // 代码里没有链接。
        "```\n‹a›\n```" to "照平常",
    )

    @Test fun 换成标题列表引用() {
        check(TextKey.Heading(2), "茶|" to "## 茶|", "## 茶|" to "茶|")
        check(TextKey.Heading(1), "- 茶|" to "# 茶|")
        check(TextKey.Numbers, "‹甲\n乙\n丙›" to "1. ‹甲\n2. 乙\n3. 丙›")
        check(TextKey.Tasks, "- ‹甲\n- 乙›" to "- [ ] ‹甲\n- [ ] 乙›")
        check(TextKey.Quote, "‹甲\n\n乙›" to "> ‹甲\n>\n> 乙›", "> ‹甲\n>\n> 乙›" to "‹甲\n\n乙›")
        check(TextKey.Body, "- 甲|\n- 乙" to "甲|\n- 乙")
        check(TextKey.Dots, "|" to "- |")
    }

    @Test fun 勾选() {
        check(TextKey.Check, "- [ ] 买|茶" to "- [x] 买|茶", "- [x] 买|茶" to "- [ ] 买|茶")
        assertNull(Draft("茶").press(TextKey.Check, Span.at(0)))
    }

    @Test fun 另起一段放进去() = check(
        TextKey.Insert("![](a.svg)"),
        "茶|水\n还是这段\n\n下一段" to "茶水\n还是这段\n\n![](a.svg)\n\n|\n\n下一段",
        "茶\n\n|\n\n下" to "茶\n\n![](a.svg)\n\n|\n\n下",
        "|" to "![](a.svg)\n\n|",
        "- 甲|\n- 乙\n\n下" to "- 甲\n- 乙\n\n![](a.svg)\n\n|\n\n下",
        "茶|" to "茶\n\n![](a.svg)\n\n|",
        "|\n茶" to "![](a.svg)\n\n|\n\n茶",
        "# 题|\n茶" to "# 题\n茶\n\n![](a.svg)\n\n|",
    )

    /** 不出界、不切开字、改动不重叠，光标还在文字里，内容里的字一个不少。 */
    @Test fun 随便按键都不会改坏() {
        val keys = listOf(
            TextKey.Enter, TextKey.Backspace, TextKey.Tab, TextKey.BackTab, TextKey.Strong, TextKey.Code, TextKey.Link, TextKey.Heading(2),
            TextKey.Numbers, TextKey.Tasks, TextKey.Quote, TextKey.Body, TextKey.Insert("![](a.svg)"),
        )
        // 只有全角空格的一行算空行，可以整行让给新的一块。
        fun words(text: String) = text.filter { it.code > 0xFF && it != '\u3000' }
        val dice = Dice(9)
        repeat(1500) {
            val text = dice.scramble(18)
            val one = dice.edge(text)
            val other = if (dice.chance(0.5)) one else dice.edge(text)
            val select = Span(minOf(one, other), maxOf(one, other))
            for (key in keys) {
                val draft = Draft(text)
                val (edits, carets) = draft.press(key, select) ?: continue
                val caret = carets.single()
                val about = "$key ${text.quoted()} $select"
                assertTrue(edits.zipWithNext().all { (later, earlier) -> earlier.range.end <= later.range.start }, "从后往前，互不重叠：$about")
                val now = text.with(edits)
                assertEquals(now, draft.text, about)
                assertTrue(now.isEdge(caret.start) && now.isEdge(caret.end), about)
                // 选了字再按回车，选中的那几个本来就要换掉。
                if (key != TextKey.Enter || select.isEmpty) assertEquals(words(text), words(now), about)
                draft.undo()
                assertEquals(text, draft.text, "撤销以后和原来一样：$about")
            }
        }
    }
}
