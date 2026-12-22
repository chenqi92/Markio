package com.welape.markio.text

import com.welape.markio.text.Edits.Failure.Reason
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith

class EditsTest {
    private fun words(text: String) = FrontMatter.Value.Text(text)
    private fun items(vararg texts: String) = FrontMatter.Value.Items(texts.toList())
    private fun number(value: Double) = FrontMatter.Value.Number(value)
    private fun raw(text: String) = FrontMatter.Value.Raw(text)

    private fun set(text: String, key: String, value: FrontMatter.Value) = Edits.apply(Edits.setField(key, value, text), text)
    private fun remove(text: String, key: String) = Edits.apply(Edits.removeField(key, text), text)
    private fun edit(start: Int, end: Int, text: String) = TextEdit(Span(start, end), text)

    private fun assertRefused(reason: Reason, about: String = "", action: () -> Unit) =
        assertEquals(reason, assertFailsWith<Edits.Failure>(about, action).reason, about)

    @Test fun 几处一起改_顺序不限() {
        assertEquals("ab二c", Edits.apply(listOf(edit(2, 3, "c"), edit(0, 1, ""), edit(1, 1, "a"), edit(1, 1, "b")), "一二三"))
        assertEquals("一二三", Edits.apply(emptyList(), "一二三"))
        assertEquals("一二三!", Edits.apply(listOf(edit(3, 3, "!")), "一二三"))
        assertEquals("xy三", Edits.apply(listOf(edit(0, 1, "x"), edit(1, 2, "y")), "一二三"), "紧挨着不算重叠")
    }

    @Test fun 位置不对的一处也不改() {
        val bad = listOf(
            listOf(edit(0, 5, "")), listOf(edit(6, 6, "")), listOf(edit(-1, 0, "")), listOf(edit(0, 2, "")), listOf(edit(2, 3, "")),
            listOf(edit(0, 3, "a"), edit(1, 4, "b")), listOf(edit(0, 3, "a"), edit(1, 1, "b")),
        )
        for (edits in bad) assertRefused(Reason.INVALID, "$edits") { Edits.apply(edits, "一😀三") }
    }

    @Test fun 没有属性时在最前面加() {
        assertEquals("---\ntitle: 茶经\n---\n# 茶\n", set("# 茶\n", "title", words("茶经")))
        assertEquals("---\r\na: true\r\n---\r\n# 茶\r\n正文", set("# 茶\r\n正文", "a", FrontMatter.Value.Bool(true)))
        assertEquals("\uFEFF---\na: 1.5\n---\n正文", set("\uFEFF正文", "a", number(1.5)))
        assertEquals("---\ntags: [茶, \"a, b\"]\n---\n", set("", "tags", items("茶", "a, b")))
    }

    @Test fun 加了再删回到原样() {
        for (text in listOf("# 茶\n", "", "a\r\nb", "\uFEFF正文", "---\n正文\n---\n", "---\nx: 1 # 注\n---\n正文", "---\n---\n正文")) {
            for (value in listOf(words("茶: 经"), items("a", "b"), items(), FrontMatter.Value.Bool(false), words(""))) {
                assertEquals(if (text == "---\n---\n正文") "正文" else text, remove(set(text, "新加", value), "新加"))
            }
        }
    }

    @Test fun 只换值_引号和注释都留着() {
        val text = "---\ntitle:  \"旧\"   # 注释\nauthor: '陆羽'\nyear: 760\n---\n正文"
        assertEquals(text.replace("\"旧\"", "\"新 \\\"名\\\"\""), set(text, "title", words("新 \"名\"")))
        assertEquals(text.replace("'陆羽'", "'it''s'"), set(text, "author", words("it's")))
        assertEquals(text.replace("760", "\"760\""), set(text, "year", words("760")), "文字要加引号，否则又读成数字")
        assertEquals(text.replace("760", "761"), set(text, "year", number(761.0)))
        assertEquals(text, set(text, "year", number(760.0)))
    }

    @Test fun 值的种类可以变() {
        val text = "---\r\na: x\r\nb:\r\n  - 1\r\n  - 2\r\nc:\r\n---\r\n"
        assertEquals(text.replace("a: x", "a:\r\n  - x\r\n  - z"), set(text, "a", items("x", "z")), "照着别的列表写")
        assertEquals("---\r\na: x\r\nb: 茶\r\nc:\r\n---\r\n", set(text, "b", words("茶")))
        assertEquals("---\r\na: x\r\nb: []\r\nc:\r\n---\r\n", set(text, "b", items()))
        assertEquals(text.replace("c:", "c: 茶"), set(text, "c", words("茶")))
        assertEquals(text.replace("a: x", "a:"), set(text, "a", words("")))
        assertEquals("---\na: z\nb: 1\n---\n", set("---\na: |\n  x\n  y\nb: 1\n---\n", "a", words("z")))
    }

    @Test fun 每项一行的列表只动变了的那几行() {
        val text = "---\ntags:\n  - \"茶\"  # 头\n  - \"水\"\n  - \"火\"\nx: 1\n---\n"
        val head = "---\ntags:\n  - \"茶\"  # 头\n"
        fun tags(vararg names: String) = set(text, "tags", items(*names))
        assertEquals(text.replace("\"火\"", "\"火\"\n  - \"土\""), tags("茶", "水", "火", "土"))
        assertEquals(text.replace("# 头", "# 头\n  - \"金\""), tags("茶", "金", "水", "火"))
        assertEquals(text.replace("- \"茶\"", "- \"土\"\n  - \"茶\""), tags("土", "茶", "水", "火"))
        assertEquals(head + "  - \"火\"\nx: 1\n---\n", tags("茶", "火"))
        assertEquals(head + "  - \"水\"\nx: 1\n---\n", tags("茶", "水"))
        assertEquals("---\ntags:\n  - \"水\"\n  - \"火\"\nx: 1\n---\n", tags("水", "火"))
        assertEquals(text.replace("水", "金"), tags("茶", "金", "火"))
    }

    @Test fun 写在一行的列表() {
        fun tags(vararg names: String) = set("---\ntags: [ 茶,'水' ]\n---\n", "tags", items(*names))
        assertEquals("---\ntags: [ 茶,'水', 火 ]\n---\n", tags("茶", "水", "火"))
        assertEquals("---\ntags: [ 火, 茶,'水' ]\n---\n", tags("火", "茶", "水"))
        assertEquals("---\ntags: [ 茶 ]\n---\n", tags("茶"))
        assertEquals("---\ntags: [ '水' ]\n---\n", tags("水"))
        assertEquals("---\ntags: [ a, b, c ]\n---\n", tags("a", "b", "c"))
        assertEquals("---\ntags: []\n---\n", tags())
        assertEquals("---\ntags: [a]\n---\n", set("---\ntags: []\n---\n", "tags", items("a")))
    }

    @Test fun 删字段() {
        val text = "---\n# 说明\na: 1\nlist:\n  - x\n\nb: 2  # 注\n---\n正文"
        assertEquals("---\n# 说明\na: 1\n\nb: 2  # 注\n---\n正文", remove(text, "list"))
        assertEquals("---\n# 说明\na: 1\nlist:\n  - x\n\n---\n正文", remove(text, "b"))
        assertEquals(text, remove(text, "没有"))
        assertEquals("正文", remove("---\na: 1\n---\n正文", "a"))
        assertEquals("---\n# 说明\n---\n正文", remove("---\n# 说明\na: 1\n---\n正文", "a"), "注释还在，整块就留着")
        assertEquals("---\nb: 2\n---\n", remove("---\na: 1\nb: 2\na: 3\n---\n", "a"), "重复的一起删")
        assertEquals("---\n---\n---\nb: 2\n---\n", remove("---\na: 1\n---\n---\nb: 2\n---\n", "a"))
    }

    @Test fun 看不懂的值原样搬() {
        val nested = raw("  name: 陆羽\n  born: 733")
        val text = "---\na: 1\nz: 2\n---\n"
        val changed = set(text, "a", nested)
        assertEquals("---\na:\n  name: 陆羽\n  born: 733\nz: 2\n---\n", changed)
        assertEquals(emptyList(), Edits.setField("a", nested, changed))
        assertEquals("---\na: {x: 1}\nz: 2\n---\n", set(text, "a", raw("{x: 1}")))
    }

    @Test fun 写不进去的要报错() {
        val text = "---\na: 1\nz: 2\n---\n正文"
        for (value in listOf(raw("1\n---\n"), raw("[a\nz: 3"), raw("茶"), number(Double.NaN))) {
            assertRefused(Reason.INVALID, "$value") { Edits.setField("a", value, text) }
        }
        for (key in listOf("", " ", "a\nb")) assertRefused(Reason.INVALID, key.quoted()) { Edits.setField(key, words("x"), text) }
        assertEquals("---\na: 1\nz: 2\n\"a: b\": x\n---\n正文", set(text, "a: b", words("x")))
    }

    @Test fun 带换行和怪字符的文字也读得回来() {
        val values = listOf(
            "a\nb", "a: b", "#x", " x ", "'\"\\", "true", "---", "- x", "\u0001", "null", "𠮷", "a\r\nb", "\u2028", "yes", "0x1F", "+.5e3", "NaN", "-inf",
        )
        for (value in values) for (text in listOf("", "---\nk: x\n---\n", "---\nk: \"x\"\n---\n", "---\nk: 'x'\n---\n")) {
            assertEquals(words(value), analyze(set(text, "k", words(value))).front?.get("k"), value.quoted())
        }
    }

    @Test fun 勾选只改一个字() {
        val text = "- [ ] 一\r\n- [X] 二\r\n"
        val tasks = analyze(text).tasks
        assertEquals(listOf(edit(3, 4, "x")), Edits.setTask(tasks[0], true, text))
        assertEquals(emptyList(), Edits.setTask(tasks[0], false, text))
        assertEquals(emptyList(), Edits.setTask(tasks[1], true, text), "大写的 X 也是勾上了")
        assertEquals("- [ ] 一\r\n- [ ] 二\r\n", Edits.apply(Edits.setTask(tasks[1], false, text), text))
    }

    @Test fun 拿旧的结果去改新的文字要报冲突() {
        val old = analyze("- [ ] 一 [[茶]]")
        for (newer in listOf("新加一行\n- [ ] 一", "- [", "", "- 「 」")) {
            assertRefused(Reason.STALE, newer) { Edits.setTask(old.tasks[0], true, newer) }
        }
        assertRefused(Reason.STALE) { Edits.setTarget(old.links[0], "水", "短") }
    }

    @Test fun 改链接目标() {
        val url = "https://a.com/x#top"
        val cases = listOf(
            Triple("见 [[茶#源|经]]。", "读书/水", "见 [[读书/水#源|经]]。"),
            Triple("[[#源]]", "水", "[[水#源]]"),
            Triple("[x](<a b.md> 't')", "c d.md", "[x](<c d.md> 't')"),
            Triple("[x]()", "水.md", "[x](水.md)"),
            Triple("[x](tea.md)", "茶 经.md", "[x](茶%20经.md)"),
            Triple("[x](%E8%8C%B6.md#a)", "水 a.md", "[x](%E6%B0%B4%20a.md#a)"),
            Triple("[x](y.md)", "a&copy;b.md", "[x](a&amp;copy;b.md)"),
            Triple("[x](y.md)", "a`b\$c|d.md", "[x](a%60b%24c%7Cd.md)"),
            Triple("![[图.png|300]]", "图/二.png", "![[图/二.png|300]]"),
            Triple("[a][r] [b][r]\n\n[r]: x.md", "y.md", "[a][r] [b][r]\n\n[r]: y.md"),
            Triple("[[a#b|c]]", "茶 100%25 (1)", "[[茶 100%25 (1)#b|c]]"),
            Triple("[[a]]", "C# 100%25", "[[C%23 100%2525]]"),
            Triple("[[a]]", "a|b [c] ", "[[a%7Cb %5Bc%5D%20]]"),
            Triple("<img src='a.png'>", "it's \"a\".png", "<img src='it%27s%20%22a%22.png'>"),
            // 换成网址时，原来的标题是另一篇里的，不留。
            Triple("[x](茶.md#源 '题') y", url, "[x](https://a.com/x#top '题') y"),
            Triple("[x](<茶 经.md?a#源 流>) y", url, "[x](<https://a.com/x#top>) y"),
            Triple("[[茶#源|x]] y", url, "[[https://a.com/x#top|x]] y"),
            Triple("<a href=\"茶.md#源\">x</a>", url, "<a href=\"https://a.com/x#top\">x</a>"),
            Triple("<https://a.com/x>", "https://b.com/茶 y", "<https://b.com/%E8%8C%B6%20y>"),
            Triple("见 https://a.com/x，好", "https://b.com/茶", "见 https://b.com/%E8%8C%B6，好"),
        )
        for ((text, target, want) in cases) assertEquals(want, Edits.apply(Edits.setTarget(analyze(text).links[0], target, text), text))

        val text = "[x](茶.md) <https://a.com>"
        val links = analyze(text).links
        assertEquals(emptyList(), Edits.setTarget(links[0], "茶.md", text))
        for (bad in listOf("", " ", "a\nb")) assertRefused(Reason.INVALID) { Edits.setTarget(links[0], bad, text) }
        assertRefused(Reason.UNSUPPORTED) { Edits.setTarget(links[1], "水.md", text) }
    }
}
