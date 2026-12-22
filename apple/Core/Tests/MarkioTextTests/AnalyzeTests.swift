import Foundation
import Testing
@testable import MarkioText

private func cut(_ text: String, _ range: Range<Int>) -> String { String(units: text.units[range]) }

private func tags(_ text: String) -> [String] {
    analyze(text).tags.map { tag in
        #expect(cut(text, tag.range) == "#\(tag.name)", "位置切出来正好是井号加名字")
        return tag.name
    }
}

private func value(_ text: String) -> FrontMatter.Value? { analyze("---\nk: \(text)\n---\n").front?["k"] }

@Suite struct 分析 {
    /// 每个链接写成一行，位置切出来的原文也一起比。
    @Test func 链接的种类和位置() {
        let text = "[文字](茶.md#泡法 \"题\") ![图](<a b.png>) [引用][ref] <https://a.com/x#y> a@b.com\n\n[ref]: ./%E4%B9%99.md '名'\n"
        let lines = analyze(text).links.map {
            "\($0.kind) \($0.target)\($0.anchor.map { "#\($0)" } ?? "")\($0.label.map { "|\($0)" } ?? "") 〔\(cut(text, $0.range))〕〔\(cut(text, $0.targetRange))〕"
        }
        #expect(
            lines == [
                "markdown 茶.md#泡法|文字 〔[文字](茶.md#泡法 \"题\")〕〔茶.md〕", "image a b.png|图 〔![图](<a b.png>)〕〔a b.png〕",
                "markdown ./乙.md|引用 〔[引用][ref]〕〔./%E4%B9%99.md〕", "auto https://a.com/x#y 〔<https://a.com/x#y>〕〔https://a.com/x〕",
                "auto mailto:a@b.com 〔a@b.com〕〔a@b.com〕",
            ])
    }

    @Test func 小节按标题划分_引用里的标题不影响外面() {
        let got = analyze("开头\n\n# 一\n\n甲\n\n> ## 引用里\n> 乙\n\n丙\n\n## 二\n\n丁\n")
        #expect(
            got.blocks.map { "\($0.text) \($0.section.map(String.init) ?? "-")" }
                == ["开头 -", "一 0", "甲 0", "引用里 1", "乙 1", "丙 0", "二 2", "丁 2"])
        #expect(got.title == "一")
    }

    @Test func 折行的中文接回去没有空格() {
        #expect(analyze("第一行，\n第二行\nabc\ndef").blocks.map(\.text) == ["第一行，第二行 abc def"])
        #expect(analyze("一  \n二<br>三").blocks.map(\.text) == ["一 二 三"])
    }

    @Test func 图片说明里再套图片() {
        let links = analyze("![甲 ![乙](b.png)](a.png) ![丙](c.png)").links
        #expect(links.map(\.target) == ["a.png", "b.png", "c.png"] && links.map(\.label) == ["甲 乙", nil, "丙"])
    }

    @Test func 标签认得出的写法() {
        #expect(tags("#茶 和 #读书/唐代 以及 #todo-list、#a_b") == ["茶", "读书/唐代", "todo-list", "a_b"])
        #expect(tags("（#括号里）“#引号里”，#逗号后。#句号后") == ["括号里", "引号里", "逗号后", "句号后"])
        #expect(tags("#话题# 后面") == ["话题"])
        #expect(tags("**#粗** ==#亮==") == ["粗", "亮"])
        #expect(tags("#v1.0") == ["v1"], "点不能写进标签")
        #expect(tags("#tháng_12 #ไทย") == ["tháng_12", "ไทย"])
        #expect(tags("#读书/ #读书//唐代 #/x #读书- #a/-") == ["读书", "读书", "读书", "a"])
        #expect(tags("#fffff #abcde") == ["fffff", "abcde"], "5 位不是颜色")
    }

    @Test func 不算标签的() {
        for text in [
            "#123", "#3号楼", "#fff", "#FF8800", "#ff8800cc", "#abcd", "C#", "茶#水", "a#b", "/#x", "?a=#x", "&#x41;", "##标题", "# 标题", "#",
            "#！", "#-", "a.#b", "\\#x", "标题 {#id}", "#___", "#_1",
        ] { #expect(tags(text) == [], "\(text) 不该有标签") }
    }

    @Test func 锚点避开重复的() {
        func anchors(_ names: String...) -> [String] {
            var used = Anchors()
            return names.map { used.assign($0) }
        }
        #expect(anchors("用法", "用法", "用法-1", "用法") == ["用法", "用法-1", "用法-1-1", "用法-2"])
        #expect(anchors("a-1", "a", "a") == ["a-1", "a", "a-2"])
        #expect(anchors("🍵", "！！") == ["-1", "-2"])
    }
}

@Suite struct 属性 {
    @Test func 各种值() {
        #expect(value("茶经 # 注释") == .text("茶经"))
        #expect(value("a#b") == .text("a#b"))
        #expect(value("\"a # b\" # c") == .text("a # b"))
        #expect(value("https://a.com/x#y") == .text("https://a.com/x#y"))
        #expect(value("true") == .bool(true))
        #expect(value("3") == .number(3))
        #expect(value("\"3\"") == .text("3"))
        #expect(value("1.10") == .text("1.10"), "写回去会变样的不当数字")
        #expect(value("2026-12-22") == .text("2026-12-22"))
        #expect(value("") == .text(""))
        #expect(value("# 只有注释") == .text(""))
        #expect(value("[茶, \"b, c\", 'd', #e]") == .list(["茶", "b, c", "d", "#e"]))
        #expect(value("[]") == .list([]))
        #expect(value("[a,\n  b]") == .list(["a", "b"]))
    }

    @Test func 多行的写法() {
        #expect(value("\n  - 茶\n  - \"水: 泉\" # x\n  - 'b'") == .list(["茶", "水: 泉", "b"]))
        #expect(value("\n- 茶\n- #水") == .list(["茶", "#水"]), "和键对齐的列表也算")
        #expect(value("|\n  第一行\n    缩进\n\n  第二行") == .text("第一行\n  缩进\n\n第二行"))
        #expect(value(">-\n  one\n  two\n\n  three") == .text("one two\nthree"))
        #expect(value("one\n  two") == .text("one two"))
    }

    @Test func 看不懂的原样留着() {
        for raw in ["{a: 1}", "&x 1", "*x", "!!str 1", "[a, [b]]", "[a: b]", "\"没写完", "[没写完", "\"a\" b"] { #expect(value(raw) == .raw(raw)) }
        #expect(value("\n  name: 陆羽\n  born: 733") == .raw("  name: 陆羽\n  born: 733"))
        #expect(value("\n  - name: x\n    age: 1") == .raw("  - name: x\n    age: 1"))
    }

    @Test func 位置切出来正好() {
        let text = "---\r\ntitle: \"茶经\"  # 注\r\ntags: [茶, 'b']\r\nempty:\r\nlist:\r\n  - x\r\n\r\n# 注释\r\nlast: 1\r\n---\r\n正文"
        let front = analyze(text).front
        #expect(front?.fields.map { cut(text, $0.range) } == ["title: \"茶经\"", "tags: [茶, 'b']", "empty:", "list:\r\n  - x", "last: 1"])
        #expect(front.map { cut(text, $0.range) }?.hasPrefix("---\r\n") == true && front.map { cut(text, $0.range) }?.hasSuffix("\r\n---") == true)
    }

    @Test func 不是属性的当正文() {
        for text in ["", "正文", "---", "---\ntitle: x", "---\n一段话\n---\n", " ---\na: 1\n---", "----\na: 1\n----", "a\n---\nb: 1\n---"] {
            #expect(analyze(text).front == nil, "\(text.debugDescription)")
        }
    }

    @Test func 边角情况() {
        #expect(analyze("---\n---").front?.fields.isEmpty == true)
        #expect(analyze("---\n\n# 只有注释\n--- \n正文").front?.fields.isEmpty == true)
        #expect(analyze("\u{FEFF}---\na: 1\n---\n").front?.fields.count == 1)
        #expect(analyze("---\ra: 1\r---\r正文").blocks.map(\.text) == ["正文"])
        let odd = analyze("---\n\"a b\": 1\n'c:d' : 2\nmy key: 3\nhttp://x\n中文：全角\n---").front
        #expect(odd?.fields.map(\.key) == ["a b", "c:d", "my key"])
    }

    @Test func 标签可以写成一行() {
        func words(_ text: String) -> [String] { analyze("---\n\(text)\n---\n").tags.map(\.name) }
        #expect(words("tags: 茶, 读书/唐代 #水") == ["茶", "读书/唐代"], "井号前有空格，后面是注释")
        #expect(words("Tag: \"茶、水\"") == ["茶", "水"])
        #expect(words("tags:\n  - 茶\n  - ' #读书/唐代/ '\n  - '#'") == ["茶", "读书/唐代"])
        #expect(words("tags:") == [])
    }
}

/// 不能崩，不能慢得等不了，位置不能出界。
@Suite struct 极端的输入 {
    private static let many = 20_000

    @Test(arguments: [
        "", "\n", "\r", "\r\n", "\n\n\n", "\u{FEFF}", "\u{200b}", "\u{200d}\n\u{200d}", "😀", "\t", " ", "-", "- ", ">", "#", "|", "```", "$$", "[", "![", "[[", "---", "---\n---",
        "- [ ]", "- [ ] ", "[^", "[^1]:", "\\", "&", "<", "**", "==", "\0", "a\0b",
    ]) func 短的(text: String) { check(text) }

    @Test func 套很多层() {
        let many = Self.many
        for (open, close) in [
            ("> ", ""), ("- ", ""), ("1. ", ""), ("> - ", ""), ("[", "]"), ("![a ", "](x)"), ("[[", "]]"), ("**", ""), ("*a ", ""), ("==", "=="), ("<b>", ""), ("`", ""), ("(", ")"),
            ("$", ""), ("[a](", ")"), ("~~a", ""), ("\\", ""), ("&", ""), ("<!--", ""), ("|", ""), ("[^", "]"), ("a@", ""), ("https://", ""), ("[a]: ", ""),
        ] { check(String(repeating: open, count: many / 4) + "茶" + String(repeating: close, count: many / 4)) }
        #expect(analyze(String(repeating: "![a ", count: many) + String(repeating: "](x)", count: many)).links.count == many, "一层套一层也走得完")
    }

    @Test func 很多行() {
        for line in ["- 茶\n", "> 茶\n", "| a | b |\n|---|---|\n", "# 茶\n", "[a]: b\n", "[^1]: 茶\n", "```\n", "\n", "  - a\n", "a\n---\n", "\r", "$$\n", "* * *\n", "<div>\n"] {
            check(String(repeating: line, count: Self.many / 4))
        }
        check((0..<300).map { String(repeating: "  ", count: $0) + "- 茶\n" }.joined())
    }

    @Test func 十万字一行() {
        for word in ["茶", "a ", "😀", "**茶** ", "`a` ", "[a](b) ", "[[茶]]", "#茶 ", "a@b.cn ", "$x$ ", "==茶==", "\u{200d}", "_a"] {
            check(String(repeating: word, count: 100_000 / word.count))
        }
    }

    private func check(_ text: String) {
        let count = text.utf16.count, draft = Draft(text)
        let lines = draft.paint(since: 0, select: count..<count).lines
        #expect(lines.last?.range.upperBound == count && lines.first?.range.lowerBound == 0)
        let found = analyze(text)
        #expect(found.links.allSatisfy { $0.range.upperBound <= count } && found.blocks.allSatisfy { $0.range.upperBound <= count })
        for at in [0, count / 2, count] where text.isEmpty || !UTF16.isTrailSurrogate(Array(text.utf16.dropFirst(at)).first ?? 0) {
            draft.edit(at..<at, with: "茶")
            _ = draft.press(.enter, select: at..<at)
            _ = draft.undo()
            _ = draft.undo()
        }
        #expect(draft.text.utf16.elementsEqual(text.utf16))
    }
}
