package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

class LookTest {
    private fun painted(text: String, caret: Span? = null): List<PaintLine> = Draft(text).paint(0, caret).lines

    private fun kinds(text: String): List<PaintKind> = painted(text).map { it.kind }

    /** 收起标记以后看到的字。 */
    private fun shown(text: String, caret: Span? = null): String {
        val hidden = painted(text, caret).flatMap { it.hidden }
        return text.filterIndexed { at, _ -> hidden.none { at in it } }
    }

    private fun runs(text: String): List<String> = painted(text).flatMap { it.runs }.map { "${text.cut(it.range)} ${it.kind}" }

    private fun before(words: String, text: String): Span = Span.at(text.indexOf(words))

    @Test fun 行内的样子和收起来的标记() {
        val text = "这是**重点**、*斜*、~~删~~、==亮==、`码`、\$x^2$ 和 #茶/绿茶 😀**粗**"
        assertEquals("这是重点、斜、删、亮、码、 和 #茶/绿茶 😀粗", shown(text))
        val want = listOf(
            "**重点** Strong", "*斜* Emphasis", "~~删~~ Strike", "==亮== Highlight", "`码` Code", "\$x^2$ Formula(source=x^2)", "#茶/绿茶 Tag", "**粗** Strong",
        )
        assertEquals(want, runs(text))
        assertEquals("都要 和 里面有码 *不是斜体*", shown("***都要*** 和 **里面有`码`** \\*不是斜体\\*"))
        assertEquals(listOf("**上 Strong", "下** Strong"), runs("**上\n下**"), "跨行的强调两行各记一段")
    }

    @Test fun 中文标点旁边的加粗也认() = assertEquals("他说：“茶”好。（一）源", shown("他说：**“茶”**好。**（一）**源"))

    @Test fun 光标碰到哪里只露出那里的标记() {
        val text = "# 茶经\n\n用**山水**上，*江水*中\n\n```rust\na\n```\n"
        fun at(words: String) = shown(text, before(words, text))
        assertEquals("茶经\n\n用山水上，江水中\n\n\na\n\n", shown(text))
        assertEquals("# 茶经\n\n用山水上，江水中\n\n\na\n\n", at("经"))
        assertEquals("茶经\n\n用**山水**上，江水中\n\n\na\n\n", at("**山水"))
        assertEquals("茶经\n\n用**山水**上，江水中\n\n\na\n\n", at("上，"), "紧挨着也算碰到")
        assertEquals("茶经\n\n用山水上，江水中\n\n\na\n\n", at("，"))
        assertEquals("茶经\n\n用山水上，江水中\n\n```rust\na\n```\n", at("a\n"))
        assertEquals("# 茶经\n\n用山水上，江水中\n\n\na\n\n", shown(text, Span(0, text.length)), "全选只看两头，中间的不冒出来")
    }

    @Test fun 露出来的标记单独报_账号块平时整行收着() {
        val text = "用**山水**上\n\n```credential\n密码 1\n```\n尾"
        fun signs(at: Int) = painted(text, Span.at(at)).flatMap { it.shown }.map(text::cut)
        assertEquals(emptyList(), signs(0))
        assertEquals(listOf("**", "**"), signs(2))
        assertEquals("用山水上\n\n\n\n\n尾", shown(text))
        assertEquals("用山水上\n\n```credential\n密码 1\n```\n尾", shown(text, before("密码", text)))
    }

    @Test fun 链接收起地址_图片单独成段才占一整块() {
        val text = "见 [水经注](读书/水经注.md#河水)、[[茶|喝茶]]、[[茶]]、<https://a.cn/x>、https://b.cn"
        assertEquals("见 水经注、喝茶、茶、https://a.cn/x、https://b.cn", shown(text))
        val want = listOf(
            PaintRun.Kind.Link("读书/水经注.md", "河水", false), PaintRun.Kind.Link("茶", null, false), PaintRun.Kind.Link("茶", null, false),
            PaintRun.Kind.Link("https://a.cn/x", null, true), PaintRun.Kind.Link("https://b.cn", null, true),
        )
        assertEquals(want, painted(text).flatMap { it.runs }.map { it.kind })
        val pictures = listOf(
            PaintKind.Picture("手写/一张.svg", "先温杯"), PaintKind.Gap, PaintKind.Picture("图/壶.png", ""), PaintKind.Gap, PaintKind.Body,
        )
        assertEquals(pictures, kinds("![先温杯](手写/一张.svg)\n\n![[图/壶.png]]\n\n字里的 ![小图](a.png)"))
    }

    @Test fun 每一行是什么() {
        val text = "---\ntitle: 茶\n---\n# 茶经 #\n\n正文\n第二行\n\n```rust\nlet a = 1;\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n---\n\n" +
            "$$\nx\n$$\n\n\$\$E=mc^2$$\n\n<div>\n</div>\n\n[^1]: 注\n\n小标题\n---\n"
        val want = "Front Front Front Heading(level=1) Gap Body Body Gap Fence Code Fence Gap TableHead TableRule Table Gap Rule Gap " +
            "Drawing Drawing Drawing Gap Drawing Gap Html Html Gap Footnote Gap Heading(level=2) Heading(level=2) Blank"
        assertEquals(want, kinds(text).joinToString(" ") { if (it is PaintKind.Drawing) "Drawing" else "$it" })
        val seen = shown(text)
        assertTrue("\n茶经\n" in seen && "\nlet a = 1;\n" in seen && "rust" !in seen)
        assertTrue("\n小标题\n\n" in seen && "mc" !in seen)
        assertTrue(PaintKind.Drawing(false, "E=mc^2", isFirst = true, isLast = true, isFence = false) in kinds(text))
    }

    @Test fun 公式和图表整块收放() {
        val text = "上\n\n$$\na\n\n+ b\n$$\n\n```mermaid\ngraph TD\n```\n\n$\\无 x$ 和 \$a$"
        fun open(caret: Int?) = painted(text, caret?.let(Span::at)).mapNotNull { line ->
            (line.kind as? PaintKind.Drawing)?.let { "${if (it.isDiagram) "图表" else "公式"} ${if (it.isOpen) "开" else "收"} ${line.hidden.size} ${line.shown.size}" }
        }
        val shut = listOf("公式 收 1 0", "公式 收 1 0", "公式 收 0 0", "公式 收 1 0", "公式 收 1 0")
        val wide = List(3) { "图表 收 1 0" }
        assertEquals(shut + wide, open(null))
        assertEquals(shut + wide, open(0))
        // 光标在里面空着的一行，整块都露出来。
        assertEquals(listOf("公式 开 0 1", "公式 开 0 1", "公式 开 0 0", "公式 开 0 1", "公式 开 0 1") + wide, open(8))
        // 排不出来的照原文放着，不认得的图表照代码放着。
        assertTrue(shown(text).endsWith("\\无 x 和 "))
        assertEquals("Fence Code Fence", kinds("```dot\ndigraph {}\n```").joinToString(" "))
        assertEquals("Fence Math Fence", kinds("$$\n\\没有这个命令\n$$").joinToString(" "))
    }

    @Test fun 光标进出公式只重涂那一块() {
        val text = "上 \$a$ 下\n\n$$\nx\n\ny\n$$\n\n尾"
        val draft = Draft(text)
        val first = draft.paint(0, Span.at(0))
        val inside = draft.paint(first.ticket, before("y", text))
        assertEquals(5, inside.lines.size)
        assertTrue(inside.lines.all { (it.kind as PaintKind.Drawing).isOpen })
        val out = draft.paint(inside.ticket, Span.at(3))
        assertEquals(6, out.lines.size)
        assertEquals(listOf(Span(2, 5)), out.lines[0].shown)
    }

    @Test fun 去掉打的几个字再换样子算一步() {
        val draft = Draft("上\n\n/待\n\n下")
        val change = draft.instead(TextKey.Tasks, Span(3, 5))
        assertEquals("上\n\n- [ ] \n\n下", draft.text)
        assertEquals(Span.at(9), change.select)
        assertEquals("上\n\n/待\n\n下", Edits.apply(draft.undo()!!.edits, "上\n\n- [ ] \n\n下"))
        assertEquals(false, draft.canUndo)
        draft.instead(null, Span(3, 5))
        assertEquals("上\n\n\n\n下", draft.text)
    }

    @Test fun 空行是段距还是真的空着() {
        assertEquals("Body Gap Body Gap Blank Gap Body Gap Blank", kinds("上\n\n下\n\n\n\n尾\n\n").joinToString(" "))
        assertEquals("Blank", kinds("").joinToString(" "))
        assertEquals("Blank Body", kinds("\n上").joinToString(" "))
        assertEquals("Blank Blank Blank Blank", kinds("\n\n\n").joinToString(" "))
    }

    @Test fun 列表引用提示块套在一起() {
        val text = "> [!tip]- 水温\n> 九十度\n>\n> - 绿茶\n>   八十度\n>   1. 头泡\n>   2. [x] 二泡\n\n- [ ] 买茶\n  - 白茶\n    ```\n      缩进两格\n    ```\n"
        val look = painted(text)
        val want = listOf(
            "1 0 ", "1 0 ", "1 0 ", "1 1 - ", "1 1 ", "1 2 1. ", "1 2 2. [x] ", "0 0 ", "0 1 - [ ] ", "0 2 - ", "0 2 ", "0 2 ", "0 2 ", "0 0 ",
        )
        assertEquals(want, look.map { "${it.quote} ${it.level} ${it.bullet?.let { sign -> text.cut(sign.range) } ?: ""}" })
        assertTrue(look[0].kind == PaintKind.Callout("tip") && look[2].kind == PaintKind.Gap)
        assertEquals(PaintBullet.Kind.Task(true, text.indexOf("x]")), look[6].bullet?.kind)
        val seen = "水温\n九十度\n\n- 绿茶\n八十度\n1. 头泡\n2. [x] 二泡\n\n- [ ] 买茶\n- 白茶\n\n  缩进两格\n\n"
        assertEquals(seen, shown(text), "该收的缩进都收起来，代码自己的留着")
    }

    @Test fun 表格给出每一格在哪里() {
        val text = "| 茶类 | 水温 |  |\n|:--|--:|:-:|\n| 绿茶 | **80** \\| 85 |  |\n白茶|90\n"
        val look = painted(text)
        fun cells(line: Int) = look[line].cells.map { "${text.cut(it.range)} ${it.align}" }
        assertEquals(listOf("茶类 START", "水温 END", " CENTER"), cells(0))
        assertEquals("**80** \\| 85 END", cells(2)[1])
        assertEquals(listOf("白茶 START", "90 END"), cells(3).take(2))
        assertEquals("茶类水温\n\n绿茶80 | 85\n白茶90\n", shown(text))
    }

    @Test fun 账号块只说有一块() {
        val text = "```server\nhost: a\npassword: 暗号\n```\n"
        assertTrue(painted(text).take(4).all { it.kind == PaintKind.Credential && it.runs.isEmpty() })
        assertEquals("\n\n\n\n", shown(text))
    }

    @Test fun 改一处只重涂那一行_光标离开的那行也跟着收起() {
        val page = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。\n\n- 绿茶\n- 白茶\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n"
        val text = page.repeat(50)
        val draft = Draft(text)
        val first = draft.paint(0, Span.at(5))
        val at = text.indexOf("同一")
        draft.edit(Span.at(at), "字")
        val second = draft.paint(first.ticket, Span.at(at + 1))
        assertEquals(2, second.lines.size, "只涂这一行，和光标离开的标题")
        assertEquals(emptyList(), draft.paint(second.ticket, Span.at(at + 1)).lines)
        assertTrue(draft.paint(12345, Span.at(0)).lines.size > 500, "认不得的票据就给整篇")
    }

    @Test fun 没在写时标记全收着_来回切换只重涂碰到的行() {
        val text = "# 题\n\n用**山水**上\n\n*江水*中\n\n```credential\n密码 1\n```\n"
        val draft = Draft(text)
        val first = draft.paint(0, null)
        assertTrue(first.lines.all { it.shown.isEmpty() } && first.lines[0].hidden == listOf(Span(0, 2)))
        val caret = before("山水", text)
        val writing = draft.paint(first.ticket, caret)
        assertEquals(listOf(Span(5, 14)), writing.lines.map { it.range })
        assertEquals(2, writing.lines[0].shown.size)
        val still = draft.paint(writing.ticket, caret)
        assertEquals(emptyList(), still.lines)
        val away = draft.paint(still.ticket, null)
        assertEquals(listOf(first.lines[2]), away.lines)
        assertEquals(emptyList(), draft.paint(away.ticket, null).lines)
        assertEquals(listOf(Span(0, 4)), draft.paint(away.ticket, Span.at(0)).lines.map { it.range }, "光标在开头时标题的井号要露出来")
    }

    @Test fun 结尾有空行时也只重涂那一行() {
        val draft = Draft("甲\n\n乙\n\n丙\n")
        val first = draft.paint(0, Span.at(0))
        draft.edit(Span.at(1), "一")
        assertEquals(1, draft.paint(first.ticket, Span.at(2)).lines.size)
    }
}
