package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals

class AnalyzeTest {
    private fun tags(text: String): List<String> = analyze(text).tags.map {
        assertEquals("#${it.name}", text.cut(it.range), "位置切出来正好是井号加名字")
        it.name
    }

    /** 每个链接写成一行，位置切出来的原文也一起比。 */
    @Test fun 链接的种类和位置() {
        val text = "[文字](茶.md#泡法 \"题\") ![图](<a b.png>) [引用][ref] <https://a.com/x#y> a@b.com\n\n[ref]: ./%E4%B9%99.md '名'\n"
        val lines = analyze(text).links.map {
            val name = it.target + (it.anchor?.let { "#$it" } ?: "") + (it.label?.let { "|$it" } ?: "")
            "${it.kind.code} $name 〔${text.cut(it.range)}〕〔${text.cut(it.targetRange)}〕"
        }
        val want = listOf(
            "markdown 茶.md#泡法|文字 〔[文字](茶.md#泡法 \"题\")〕〔茶.md〕", "image a b.png|图 〔![图](<a b.png>)〕〔a b.png〕",
            "markdown ./乙.md|引用 〔[引用][ref]〕〔./%E4%B9%99.md〕", "auto https://a.com/x#y 〔<https://a.com/x#y>〕〔https://a.com/x〕",
            "auto mailto:a@b.com 〔a@b.com〕〔a@b.com〕",
        )
        assertEquals(want.joinToString("\n"), lines.joinToString("\n"))
    }

    @Test fun 小节按标题划分_引用里的标题不影响外面() {
        val got = analyze("开头\n\n# 一\n\n甲\n\n> ## 引用里\n> 乙\n\n丙\n\n## 二\n\n丁\n")
        val want = listOf("开头 null", "一 0", "甲 0", "引用里 1", "乙 1", "丙 0", "二 2", "丁 2")
        assertEquals(want, got.blocks.map { "${it.text} ${it.section}" })
        assertEquals("一", got.title)
    }

    @Test fun 折行的中文接回去没有空格() {
        assertEquals(listOf("第一行，第二行 abc def"), analyze("第一行，\n第二行\nabc\ndef").blocks.map { it.text })
        assertEquals(listOf("一 二 三"), analyze("一  \n二<br>三").blocks.map { it.text })
    }

    @Test fun 图片说明里再套图片() {
        val links = analyze("![甲 ![乙](b.png)](a.png) ![丙](c.png)").links
        assertEquals(listOf("a.png" to "甲 乙", "b.png" to null, "c.png" to "丙"), links.map { it.target to it.label })
    }

    @Test fun 标签认得出的写法() {
        val good = mapOf(
            "#茶 和 #读书/唐代 以及 #todo-list、#a_b" to listOf("茶", "读书/唐代", "todo-list", "a_b"),
            "（#括号里）“#引号里”，#逗号后。#句号后" to listOf("括号里", "引号里", "逗号后", "句号后"),
            "#话题# 后面" to listOf("话题"),
            "**#粗** ==#亮==" to listOf("粗", "亮"),
            // 点不能写进标签。
            "#v1.0" to listOf("v1"),
            "#tháng_12 #ไทย" to listOf("tháng_12", "ไทย"),
            "#读书/ #读书//唐代 #/x #读书- #a/-" to listOf("读书", "读书", "读书", "a"),
            // 5 位不是颜色。
            "#fffff #abcde" to listOf("fffff", "abcde"),
        )
        for ((text, want) in good) assertEquals(want, tags(text), text)
    }

    @Test fun 不算标签的() {
        val bad = listOf(
            "#123", "#3号楼", "#fff", "#FF8800", "#ff8800cc", "#abcd", "C#", "茶#水", "a#b", "/#x", "?a=#x", "&#x41;", "##标题", "# 标题", "#",
            "#！", "#-", "a.#b", "\\#x", "标题 {#id}", "#___", "#_1",
        )
        for (text in bad) assertEquals(emptyList(), tags(text), "$text 不该有标签")
    }

    @Test fun 锚点避开重复的() {
        fun anchors(vararg names: String): List<String> = Anchors().let { used -> names.map(used::assign) }
        assertEquals(listOf("用法", "用法-1", "用法-1-1", "用法-2"), anchors("用法", "用法", "用法-1", "用法"))
        assertEquals(listOf("a-1", "a", "a-2"), anchors("a-1", "a", "a"))
        assertEquals(listOf("-1", "-2"), anchors("🍵", "！！"))
        assertEquals(listOf("caf\u00e9", "cafe\u0301-1"), anchors("Caf\u00e9", "Cafe\u0301"), "重音合写、拆写算重复")
    }

    /** 混在列表里、没有好好结尾的账号块，后面再跟一个正常的。密码一个字也不能漏出去。 */
    @Test fun 账号块的内容哪里都不出现() {
        val block = "```server\nhost: a\npassword: 暗号\n```\n"
        val texts = listOf(
            block, "> " + block.replace("\n", "\n> "), "- 甲\n  " + block.replace("\n", "\n  "),
            "- ```js\n  a\n  ```server\n  password: 暗号\n  ```\n\n  ```server\n  password: 暗号\n  ```\n",
            "- | a |\n  |---|\n  | ```server |\n  | 甲 |\n  ```\n\n  ```server\n  password: 暗号\n  ```\n",
        )
        for (text in texts) {
            assertEquals(false, "暗号" in analyze(text).toString(), text)
            assertEquals(false, "暗号" in Draft(text).paint(0, null).lines.toString(), text)
        }
    }
}

class FrontMatterTest {
    private fun value(text: String): FrontMatter.Value? = analyze("---\nk: $text\n---\n").front?.get("k")
    private fun words(text: String) = FrontMatter.Value.Text(text)
    private fun items(vararg texts: String) = FrontMatter.Value.Items(texts.toList())

    @Test fun 各种值() {
        assertEquals(words("茶经"), value("茶经 # 注释"))
        assertEquals(words("a#b"), value("a#b"))
        assertEquals(words("a # b"), value("\"a # b\" # c"))
        assertEquals(words("https://a.com/x#y"), value("https://a.com/x#y"))
        assertEquals(FrontMatter.Value.Bool(true), value("true"))
        assertEquals(FrontMatter.Value.Number(3.0), value("3"))
        assertEquals(words("3"), value("\"3\""))
        assertEquals(words("1.10"), value("1.10"), "写回去会变样的不当数字")
        assertEquals(words("2026-12-22"), value("2026-12-22"))
        assertEquals(words(""), value(""))
        assertEquals(words(""), value("# 只有注释"))
        assertEquals(items("茶", "b, c", "d", "#e"), value("[茶, \"b, c\", 'd', #e]"))
        assertEquals(items(), value("[]"))
        assertEquals(items("a", "b"), value("[a,\n  b]"))
    }

    @Test fun 多行的写法() {
        assertEquals(items("茶", "水: 泉", "b"), value("\n  - 茶\n  - \"水: 泉\" # x\n  - 'b'"))
        assertEquals(items("茶", "#水"), value("\n- 茶\n- #水"), "和键对齐的列表也算")
        assertEquals(words("第一行\n  缩进\n\n第二行"), value("|\n  第一行\n    缩进\n\n  第二行"))
        assertEquals(words("one two\nthree"), value(">-\n  one\n  two\n\n  three"))
        assertEquals(words("one two"), value("one\n  two"))
    }

    @Test fun 看不懂的原样留着() {
        for (raw in listOf("{a: 1}", "&x 1", "*x", "!!str 1", "[a, [b]]", "[a: b]", "\"没写完", "[没写完", "\"a\" b")) {
            assertEquals(FrontMatter.Value.Raw(raw), value(raw))
        }
        assertEquals(FrontMatter.Value.Raw("  name: 陆羽\n  born: 733"), value("\n  name: 陆羽\n  born: 733"))
        assertEquals(FrontMatter.Value.Raw("  - name: x\n    age: 1"), value("\n  - name: x\n    age: 1"))
    }

    @Test fun 位置切出来正好() {
        val text = "---\r\ntitle: \"茶经\"  # 注\r\ntags: [茶, 'b']\r\nempty:\r\nlist:\r\n  - x\r\n\r\n# 注释\r\nlast: 1\r\n---\r\n正文"
        val front = analyze(text).front!!
        val want = listOf("title: \"茶经\"", "tags: [茶, 'b']", "empty:", "list:\r\n  - x", "last: 1")
        assertEquals(want, front.fields.map { text.cut(it.range) })
        assertEquals(text.substringBefore("\r\n正文"), text.cut(front.range))
    }

    @Test fun 不是属性的当正文() {
        val texts = listOf("", "正文", "---", "---\ntitle: x", "---\n一段话\n---\n", " ---\na: 1\n---", "----\na: 1\n----", "a\n---\nb: 1\n---")
        for (text in texts) assertEquals(null, analyze(text).front, text.quoted())
    }

    @Test fun 边角情况() {
        assertEquals(0, analyze("---\n---").front?.fields?.size)
        assertEquals(0, analyze("---\n\n# 只有注释\n--- \n正文").front?.fields?.size)
        assertEquals(1, analyze("\uFEFF---\na: 1\n---\n").front?.fields?.size)
        assertEquals(listOf("正文"), analyze("---\ra: 1\r---\r正文").blocks.map { it.text })
        val odd = analyze("---\n\"a b\": 1\n'c:d' : 2\nmy key: 3\nhttp://x\n中文：全角\n---").front
        assertEquals(listOf("a b", "c:d", "my key"), odd?.fields?.map { it.key })
    }

    @Test fun 标签可以写成一行() {
        fun tags(text: String) = analyze("---\n$text\n---\n").tags.map { it.name }
        assertEquals(listOf("茶", "读书/唐代"), tags("tags: 茶, 读书/唐代 #水"), "井号前有空格，后面是注释")
        assertEquals(listOf("茶", "水"), tags("Tag: \"茶、水\""))
        assertEquals(listOf("茶", "读书/唐代"), tags("tags:\n  - 茶\n  - ' #读书/唐代/ '\n  - '#'"))
        assertEquals(emptyList(), tags("tags:"))
    }

    @Test fun 数字怎么写() {
        val cases = mapOf(
            0.1 to "0.1", 1.0 to "1", -3.5 to "-3.5", 1e18 to "1000000000000000000", 0.30000000000000004 to "0.30000000000000004",
            1e22 to "10000000000000000000000", 123456.789 to "123456.789", 1e-7 to "0.0000001", Double.NaN to null, Double.POSITIVE_INFINITY to null,
            // 精确值正好在两种写法中间的取偶数，2 的幂要进一位才最短。
            1400903809876328.25 to "1400903809876328.2", 5.960464477539063e-8 to "0.00000005960464477539063",
        )
        for ((number, want) in cases) assertEquals(want, YamlScalar.write(number))
    }
}
