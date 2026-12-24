package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull

private fun catalog(files: String) = Links.Catalog(files.split(' '))

class LinksTest {
    /** `files` 用空格隔开。唯一的写成路径，多个用 `|` 隔开，找不到是空的。 */
    private fun go(files: String, from: String, target: String): String = Links.resolve(target, from, catalog(files)).joinToString("|")

    @Test fun 先相对再从根再全库() {
        val files = "茶.md a/茶.md a/b/茶.md a/笔记.md c/水.md"
        assertEquals("a/茶.md", go(files, "a/笔记.md", "茶"))
        assertEquals("茶.md", go(files, "c/水.md", "茶"))
        assertEquals("a/b/茶.md", go(files, "a/笔记.md", "b/茶"))
        assertEquals("a/b/茶.md", go(files, "c/水.md", "b/茶"))
        assertEquals("c/水.md", go(files, "a/b/茶.md", "水"))
        assertEquals("a/b/茶.md", go(files, "a/b/茶.md", ""), "空的就是本文")
    }

    @Test fun 写明从哪里算起的不到别处找() {
        val files = "茶.md a/茶.md a/笔记.md c/水.md"
        assertEquals("茶.md", go(files, "a/笔记.md", "/茶.md"))
        assertEquals("茶.md", go(files, "a/笔记.md", "../茶"))
        assertEquals("a/茶.md", go(files, "a/笔记.md", "./茶"))
        assertEquals("", go(files, "c/水.md", "./茶"))
        assertEquals("", go(files, "a/笔记.md", "/水"))
        assertEquals("", go(files, "a/笔记.md", "../../茶.md"), "越过根")
        assertEquals("c/水.md", go(files, "a/笔记.md", "../c/./水.md"))
        assertEquals("c/水.md", go(files, "a/笔记.md", "..\\c\\水.md"))
    }

    @Test fun 扩展名可以省略() {
        val files = "v1.0.md 图.png 旧.markdown 茶.md 茶.markdown 画.excalidraw.md 无扩展名"
        assertEquals("v1.0.md", go(files, "x.md", "v1.0"))
        assertEquals("旧.markdown", go(files, "x.md", "旧"))
        assertEquals("茶.md", go(files, "x.md", "茶"), "几种扩展名都有时，`.md` 优先")
        assertEquals("茶.markdown", go(files, "x.md", "茶.markdown"))
        assertEquals("画.excalidraw.md", go(files, "x.md", "画.excalidraw"))
        assertEquals("", go(files, "x.md", "图"), "附件要写全")
        assertEquals("无扩展名", go(files, "x.md", "无扩展名"))
    }

    @Test fun 写法不同也认得出_但一字不差的优先() {
        val files = "Tea.md tea.md Caf\u00e9.md 读书/ΑΒΓ.MD"
        assertEquals("tea.md", go(files, "x.md", "tea"))
        assertEquals("Tea.md", go(files, "x.md", "Tea"))
        assertEquals("Tea.md|tea.md", go(files, "x.md", "TEA"))
        assertEquals("Caf\u00e9.md", go(files, "x.md", "Cafe\u0301"))
        assertEquals("Caf\u00e9.md", go(files, "x.md", "CAFE\u0301.MD"))
        assertEquals("读书/ΑΒΓ.MD", go(files, "x.md", "αβγ"))
    }

    @Test fun 几个都合适就都列出来_近的在前() {
        val files = "a/茶.md b/c/茶.md b/茶.md b/d/笔记.md"
        assertEquals("b/茶.md|b/c/茶.md|a/茶.md", go(files, "b/d/笔记.md", "茶"))
        assertEquals("b/c/茶.md", go(files, "b/d/笔记.md", "c/茶"))
    }

    @Test fun 别名排在最后() {
        val files = catalog("读书/茶经.md 水.md")
        files.addAlias("茶之为书", "读书/茶经.md")
        files.addAlias("TCP/IP", "水.md")
        files.addAlias("水", "读书/茶经.md")
        fun go(target: String) = Links.resolve(target, "x.md", files)
        assertEquals(listOf("读书/茶经.md"), go("茶之为书"))
        assertEquals(listOf("水.md"), go("tcp/ip"))
        assertEquals(listOf("水.md"), go("水"), "真名优先")
        files.addAlias("茶之为书", "水.md")
        assertEquals(listOf("水.md", "读书/茶经.md"), go("茶之为书"))
        val before = files.copy()
        files.remove("水.md")
        assertEquals(listOf("读书/茶经.md"), go("茶之为书"), "拿掉一篇，它的别名也没了")
        assertEquals(emptyList(), go("tcp/ip"))
        assertEquals(listOf("读书/茶经.md"), go("水"), "真名没了才轮到别名")
        assertEquals(listOf("水.md"), Links.resolve("水", "x.md", before), "抄出来的那份不跟着变")
    }

    @Test fun 编码过的双链() {
        val files = "C#.md 100%25.md a.md"
        assertEquals("C#.md", go(files, "x.md", "C%23"))
        assertEquals("100%25.md", go(files, "x.md", "100%25"), "原样找得到就不解码")
        assertEquals("", go(files, "x.md", "%FF%zz"))
    }

    @Test fun 奇怪的目标只是找不到() {
        val files = "a/b.md x.md"
        for (target in listOf("/", "./", "..", ".", "a/", "a/.", "//", "\\", "a/..", "\u0000", "\u007f", "%", "[[", "a/../..", "b.md/..")) {
            assertEquals("", go(files, "a/b.md", target), target.quoted())
        }
        assertEquals("", go(files, "a/b.md", "长".repeat(5000)))
        assertEquals("a/b.md", go(files, "x.md", "a//b.md"))
    }

    @Test fun 光看写法就知道要去的位置() {
        assertEquals(listOf("a/茶.md", "茶.md"), Links.places("茶.md", "a/笔记.md"))
        assertEquals(listOf("图/一 张.png"), Links.places("../图/一 张.png", "a/笔记.md"))
        assertEquals(listOf("图/a%20b.png", "图/a b.png"), Links.places("/图/a%20b.png", "a/笔记.md"))
        assertEquals(listOf("茶.md"), Links.places("茶.md", "笔记.md"))
        assertEquals(emptyList(), Links.places("../茶.md", "笔记.md"))
    }

    @Test fun 图片的引用() {
        assertEquals("../../图/a.png", Links.relative("图/a.png", "读书/唐代/茶.md"))
        assertEquals("图/a.png", Links.relative("读书/图/a.png", "读书/茶.md"))
        assertEquals("图/一%20张(1)%2520%23%3F.png", Links.destination("图/一 张(1)%20#?.png", "茶.md"))
        assertEquals("a%28b.png", Links.destination("a(b.png", "茶.md"))
        assertEquals("./note:1.md", Links.destination("note:1.md", "茶.md"), "不然会被当成网址")
        assertEquals("![](../手写/一%20张.svg)", Links.picture("手写/一 张.svg", "读书/茶.md"))
        assertEquals("![先\\[温\\]\\*杯\\* 再投茶](a.png)", Links.picture("a.png", "茶.md", "先[温]*杯*\n再投茶"))
        assertEquals("![\\_\u0301](a.png)", Links.picture("a.png", "茶.md", "_\u0301"), "标记后面跟着组合符号，照样要转义")
        assertEquals("![\\[\u0301\u1FEF](a.png)", Links.picture("a.png", "茶.md", "[\u0301\u1FEF"), "长得像反引号的不转")
        for (goal in listOf("图/一 张(1)%20#?.png", "a`$|<b>.png", "it's \"x\".png", "a&amp;b.png", "ab.png")) {
            val link = analyze(Links.picture(goal, "读书/茶.md", "*甲* [乙]")).links.first()
            assertEquals("../$goal" to "*甲* [乙]", link.target to link.label)
        }
    }

    @Test fun 井号后面找标题() {
        val headings = analyze("# 二章\n\n## 小结\n\n# C# 入门\n\n## 小结\n\n## 小 结\n").headings
        assertEquals(1, Links.heading("小结", headings))
        assertEquals(3, Links.heading("小结-1", headings))
        assertEquals(2, Links.heading("C# 入门", headings))
        assertEquals(3, Links.heading("小结#小结", headings), "从前一个往后找")
        assertEquals(4, Links.heading("小-结", headings))
        assertNull(Links.heading("没有", headings))
        assertNull(Links.heading("", headings))
    }

    @Test
    fun 找到那一节在哪里() {
        val text = "---\ntitle: 部署手册\n---\n# 部署手册\n\n先备份。\n\n## 回滚\n\n倒着来。\n\n```\n## 不是标题\n```\n"
        val span = assertNotNull(Links.section("回滚", text))
        assertEquals("## 回滚", text.substring(span.start, span.end).trim())
        assertEquals(text.indexOf("# 部署手册"), Links.section("部署手册", text)?.start)
        assertNull(Links.section("不是标题", text))
        assertNull(Links.section("没有这一节", text))
    }
}

class RenameTest {
    /** 返回改名以后 `at` 这篇的内容。 */
    private fun renamed(files: String, at: String, text: String, old: String, new: String): String =
        Links.retarget(text, at, old, new, catalog(files)) ?: text

    @Test fun 双链跟着改名() {
        fun to(text: String, new: String) = renamed("读书/茶.md 读书/水.md 笔记.md 图/a.png", "笔记.md", text, "读书/茶.md", new)
        assertEquals("[[绿茶]] [[绿茶#源|x]] [[绿茶.md]]", to("[[茶]] [[茶#源|x]] [[茶.md]]", "读书/绿茶.md"))
        assertEquals("[[读书/绿茶]] [[/读书/绿茶]]", to("[[读书/茶]] [[/读书/茶]]", "读书/绿茶.md"))
        assertEquals("[[./喝/茶]] [[喝/茶.md]]", to("[[./读书/茶]] [[读书\\茶.md]]", "喝/茶.md"))
        assertEquals("[[茶]] [[没有]]", to("[[茶]] [[没有]]", "喝/茶.md"), "只写名字的，搬了家也还找得到")
        assertEquals("[[茶.txt]]", to("[[茶]]", "读书/水/茶.txt"), "不再是文档，扩展名就不能省")
    }

    @Test fun 双链改名以后重名就加长() {
        val files = "读书/茶.md 喝/绿茶.md 笔记.md"
        assertEquals("[[读书/绿茶]]", renamed(files, "笔记.md", "[[茶]]", "读书/茶.md", "读书/绿茶.md"))
        assertEquals("[[喝/绿茶]]", renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "读书/绿茶.md"), "没改名的也要写清楚")
        assertEquals("[[喝/绿茶]]", renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "绿茶.md"), "不能被新来的顶掉")
        assertEquals("[[茶]]", renamed("a/x/茶.md a/笔记.md x/绿茶.md", "a/笔记.md", "[[茶]]", "a/x/茶.md", "x/茶.md"))
    }

    @Test fun 普通链接照相对路径改() {
        val files = "读书/茶.md 读书/笔记.md 图/a.png 笔记.md"
        val text = "[x](茶.md#源) ![](../图/a.png \"题\") [y](./茶.md) [z](/读书/茶.md) [w](茶)"
        assertEquals(
            "[x](../喝/绿%20茶.md#源) ![](../图/a.png \"题\") [y](../喝/绿%20茶.md) [z](/喝/绿%20茶.md) [w](../喝/绿%20茶)",
            renamed(files, "读书/笔记.md", text, "读书/茶.md", "喝/绿 茶.md"),
        )
        assertEquals(text.replace("../图", "图"), renamed(files, "读书/笔记.md", text, "图", "读书/图"), "整个文件夹搬走")
    }

    @Test fun 文档自己搬家_相对路径也要改() {
        val files = "读书/茶.md 读书/笔记.md 图/a.png 读书/图/b.png"
        val text = "[x](茶.md) ![](../图/a.png) <img src=\"图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)"
        assertEquals(
            "[x](../../读书/茶.md) ![](../../图/a.png) <img src=\"../../读书/图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)",
            renamed(files, "读书/笔记.md", text, "读书/笔记.md", "草稿/2026/笔记.md"),
        )
        assertEquals(text.replace("](../图", "](../../图"), renamed(files, "读书/笔记.md", text, "读书", "旧/读书"))
    }

    @Test fun 编码和括号照原样() {
        fun to(text: String) = renamed("读书/茶.md 笔记.md", "笔记.md", text, "读书/茶.md", "读书/水 (1.md")
        assertEquals("[x](%E8%AF%BB%E4%B9%A6/%E6%B0%B4%20%281.md)", to("[x](%E8%AF%BB%E4%B9%A6/%E8%8C%B6.md)"))
        assertEquals("[x](<读书/水 %281.md>)", to("[x](<读书/茶.md>)"))
        assertEquals("[a][r] [b][r]\n\n[r]: 读书/水%20%281.md 't'\n", to("[a][r] [b][r]\n\n[r]: 读书/茶.md 't'\n"))
    }

    @Test fun 名字里有特殊字符也指得回去() {
        val files = catalog("a/茶.md b/笔记.md").also { it.addAlias("别名", "a/茶.md") }
        for (name in listOf("C# 入门.md", "a|b.md", "100%25.md", "[x].md", "说明:1.md", "a&lt;b.md", "什么?.md", "a`$.md", " x .md")) {
            for (to in listOf("a/$name", "b/$name", name)) {
                for (text in listOf("[[茶]]", "[[a/茶.md]]", "[x](../a/茶.md)", "[x](a/茶)", "[x](<茶.md>)", "| [[a/茶\\|x]] |\n| - |\n")) {
                    val changed = Links.retarget(text, "b/笔记.md", "a/茶.md", to, files) ?: text
                    val found = Links.resolve(analyze(changed).links[0].target, "b/笔记.md", Links.Catalog(listOf(to, "b/笔记.md")))
                    assertEquals(listOf(to), found, "$text 改成了 $changed")
                }
            }
        }
        assertNull(Links.retarget("[[别名]]", "b/笔记.md", "a/茶.md", "a/水.md", files))
        assertEquals("[[茶]]", Links.retarget("[[别名]]", "b/笔记.md", "b/笔记.md", "别名.md", files), "别名被真名顶掉了")
    }

    @Test fun 只改大小写也跟着写对() {
        assertEquals("[[tea]] [x](tea.md) [[tea]]", renamed("Tea.md 笔记.md", "笔记.md", "[[Tea]] [x](Tea.md) [[tea]]", "Tea.md", "tea.md"))
    }

    @Test fun 有歧义和找不到的不动() {
        for (text in listOf("[[茶]]", "[x](没有.md)", "[[#标题]]", "[x](#标题)", "[x]()")) {
            assertEquals(text, renamed("a/茶.md b/茶.md 笔记.md", "笔记.md", text, "a/茶.md", "a/水.md"))
        }
    }

    @Test fun 挪了以后在哪里() {
        assertEquals("x/y/b/c.md", Links.moved("a/b/c.md", "a", "x/y"))
        assertEquals("ab/c.md", Links.moved("ab/c.md", "a", "x"))
        assertEquals("b.md", Links.moved("a.md", "a.md", "b.md"))
    }

    @Test fun 会和前文配成一对的才全部编码() {
        fun to(text: String, new: String) = renamed("x.md 笔记.md", "笔记.md", text, "x.md", new)
        assertEquals("[[US$ (1)]] $", to("[[x]] $", "US$ (1).md"))
        assertEquals("cost $5, see [[US%24%20%281%29]]", to("cost $5, see [[x]]", "US$ (1).md"))
    }
}
