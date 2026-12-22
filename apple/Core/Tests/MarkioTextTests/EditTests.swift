import Foundation
import Testing
@testable import MarkioText

private func set(_ text: String, _ key: String, _ value: FrontMatter.Value) throws -> String {
    try Edits.apply(Edits.setField(key, to: value, in: text), to: text)
}

private func remove(_ text: String, _ key: String) throws -> String { try Edits.apply(Edits.removeField(key, in: text), to: text) }

private func edit(_ start: Int, _ end: Int, _ text: String) -> TextEdit { TextEdit(range: start..<end, text: text) }

extension String {
    fileprivate func with(_ old: String, _ new: String) -> String { replacingOccurrences(of: old, with: new) }
}

@Suite struct 最小改动 {
    @Test func 几处一起改_顺序不限() throws {
        #expect(try Edits.apply([edit(2, 3, "c"), edit(0, 1, ""), edit(1, 1, "a"), edit(1, 1, "b")], to: "一二三") == "ab二c")
        #expect(try Edits.apply([], to: "一二三") == "一二三")
        #expect(try Edits.apply([edit(3, 3, "!")], to: "一二三") == "一二三!")
        #expect(try Edits.apply([edit(0, 1, "x"), edit(1, 2, "y")], to: "一二三") == "xy三", "紧挨着不算重叠")
    }

    @Test func 位置不对的一处也不改() {
        for bad in [
            [edit(0, 5, "")], [edit(6, 6, "")], [edit(-1, 0, "")], [edit(0, 2, "")], [edit(2, 3, "")],
            [edit(0, 3, "a"), edit(1, 4, "b")], [edit(0, 3, "a"), edit(1, 1, "b")],
        ] {
            #expect(throws: Edits.Failure.invalid, "\(bad)") { try Edits.apply(bad, to: "一😀三") }
        }
    }

    @Test func 没有属性时在最前面加() throws {
        #expect(try set("# 茶\n", "title", .text("茶经")) == "---\ntitle: 茶经\n---\n# 茶\n")
        #expect(try set("# 茶\r\n正文", "a", .bool(true)) == "---\r\na: true\r\n---\r\n# 茶\r\n正文")
        #expect(try set("\u{FEFF}正文", "a", .number(1.5)) == "\u{FEFF}---\na: 1.5\n---\n正文")
        #expect(try set("", "tags", .list(["茶", "a, b"])) == "---\ntags: [茶, \"a, b\"]\n---\n")
    }

    @Test func 加了再删回到原样() throws {
        for text in ["# 茶\n", "", "a\r\nb", "\u{FEFF}正文", "---\n正文\n---\n", "---\nx: 1 # 注\n---\n正文", "---\n---\n正文"] {
            for value in [FrontMatter.Value.text("茶: 经"), .list(["a", "b"]), .list([]), .bool(false), .text("")] {
                #expect(try remove(set(text, "新加", value), "新加") == (text == "---\n---\n正文" ? "正文" : text))
            }
        }
    }

    @Test func 只换值_引号和注释都留着() throws {
        let text = "---\ntitle:  \"旧\"   # 注释\nauthor: '陆羽'\nyear: 760\n---\n正文"
        #expect(try set(text, "title", .text("新 \"名\"")) == text.with("\"旧\"", "\"新 \\\"名\\\"\""))
        #expect(try set(text, "author", .text("it's")) == text.with("'陆羽'", "'it''s'"))
        #expect(try set(text, "year", .text("760")) == text.with("760", "\"760\""), "文字要加引号，否则又读成数字")
        #expect(try set(text, "year", .number(761)) == text.with("760", "761"))
        #expect(try set(text, "year", .number(760)) == text)
    }

    @Test func 值的种类可以变() throws {
        let text = "---\r\na: x\r\nb:\r\n  - 1\r\n  - 2\r\nc:\r\n---\r\n"
        #expect(try set(text, "a", .list(["x", "z"])) == text.with("a: x", "a:\r\n  - x\r\n  - z"), "照着别的列表写")
        #expect(try set(text, "b", .text("茶")) == "---\r\na: x\r\nb: 茶\r\nc:\r\n---\r\n")
        #expect(try set(text, "b", .list([])) == "---\r\na: x\r\nb: []\r\nc:\r\n---\r\n")
        #expect(try set(text, "c", .text("茶")) == text.with("c:", "c: 茶"))
        #expect(try set(text, "a", .text("")) == text.with("a: x", "a:"))
        #expect(try set("---\na: |\n  x\n  y\nb: 1\n---\n", "a", .text("z")) == "---\na: z\nb: 1\n---\n")
    }

    @Test func 每项一行的列表只动变了的那几行() throws {
        let text = "---\ntags:\n  - \"茶\"  # 头\n  - \"水\"\n  - \"火\"\nx: 1\n---\n", head = "---\ntags:\n  - \"茶\"  # 头\n"
        func tags(_ items: String...) throws -> String { try set(text, "tags", .list(items)) }
        #expect(try tags("茶", "水", "火", "土") == text.with("\"火\"", "\"火\"\n  - \"土\""))
        #expect(try tags("茶", "金", "水", "火") == text.with("# 头", "# 头\n  - \"金\""))
        #expect(try tags("土", "茶", "水", "火") == text.with("- \"茶\"", "- \"土\"\n  - \"茶\""))
        #expect(try tags("茶", "火") == head + "  - \"火\"\nx: 1\n---\n")
        #expect(try tags("茶", "水") == head + "  - \"水\"\nx: 1\n---\n")
        #expect(try tags("水", "火") == "---\ntags:\n  - \"水\"\n  - \"火\"\nx: 1\n---\n")
        #expect(try tags("茶", "金", "火") == text.with("水", "金"))
    }

    @Test func 写在一行的列表() throws {
        func tags(_ items: String...) throws -> String { try set("---\ntags: [ 茶,'水' ]\n---\n", "tags", .list(items)) }
        #expect(try tags("茶", "水", "火") == "---\ntags: [ 茶,'水', 火 ]\n---\n")
        #expect(try tags("火", "茶", "水") == "---\ntags: [ 火, 茶,'水' ]\n---\n")
        #expect(try tags("茶") == "---\ntags: [ 茶 ]\n---\n")
        #expect(try tags("水") == "---\ntags: [ '水' ]\n---\n")
        #expect(try tags("a", "b", "c") == "---\ntags: [ a, b, c ]\n---\n")
        #expect(try tags() == "---\ntags: []\n---\n")
        #expect(try set("---\ntags: []\n---\n", "tags", .list(["a"])) == "---\ntags: [a]\n---\n")
    }

    @Test func 删字段() throws {
        let text = "---\n# 说明\na: 1\nlist:\n  - x\n\nb: 2  # 注\n---\n正文"
        #expect(try remove(text, "list") == "---\n# 说明\na: 1\n\nb: 2  # 注\n---\n正文")
        #expect(try remove(text, "b") == "---\n# 说明\na: 1\nlist:\n  - x\n\n---\n正文")
        #expect(try remove(text, "没有") == text)
        #expect(try remove("---\na: 1\n---\n正文", "a") == "正文")
        #expect(try remove("---\n# 说明\na: 1\n---\n正文", "a") == "---\n# 说明\n---\n正文", "注释还在，整块就留着")
        #expect(try remove("---\na: 1\nb: 2\na: 3\n---\n", "a") == "---\nb: 2\n---\n", "重复的一起删")
        #expect(try remove("---\na: 1\n---\n---\nb: 2\n---\n", "a") == "---\n---\n---\nb: 2\n---\n")
    }

    @Test func 看不懂的值原样搬() throws {
        let nested = FrontMatter.Value.raw("  name: 陆羽\n  born: 733"), text = "---\na: 1\nz: 2\n---\n"
        let changed = try set(text, "a", nested)
        #expect(changed == "---\na:\n  name: 陆羽\n  born: 733\nz: 2\n---\n")
        #expect(try Edits.setField("a", to: nested, in: changed).isEmpty)
        #expect(try set(text, "a", .raw("{x: 1}")) == "---\na: {x: 1}\nz: 2\n---\n")
    }

    @Test func 写不进去的要报错() throws {
        let text = "---\na: 1\nz: 2\n---\n正文"
        for value in [FrontMatter.Value.raw("1\n---\n"), .raw("[a\nz: 3"), .raw("茶"), .number(.nan)] {
            #expect(throws: Edits.Failure.invalid, "\(value)") { try Edits.setField("a", to: value, in: text) }
        }
        for key in ["", " ", "a\nb"] {
            #expect(throws: Edits.Failure.invalid, "\(key.debugDescription)") { try Edits.setField(key, to: .text("x"), in: text) }
        }
        #expect(try set(text, "a: b", .text("x")) == "---\na: 1\nz: 2\n\"a: b\": x\n---\n正文")
    }

    @Test func 带换行和怪字符的文字也读得回来() throws {
        for value in ["a\nb", "a: b", "#x", " x ", "'\"\\", "true", "---", "- x", "\u{1}", "null", "𠮷", "a\r\nb", "\u{2028}", "yes"] {
            for text in ["", "---\nk: x\n---\n", "---\nk: \"x\"\n---\n", "---\nk: 'x'\n---\n"] {
                #expect(try analyze(set(text, "k", .text(value))).front?["k"] == .text(value), "\(value.debugDescription)")
            }
        }
    }

    @Test func 勾选只改一个字() throws {
        let text = "- [ ] 一\r\n- [X] 二\r\n", tasks = analyze(text).tasks
        #expect(try Edits.setTask(tasks[0], done: true, in: text) == [edit(3, 4, "x")])
        #expect(try Edits.setTask(tasks[0], done: false, in: text).isEmpty)
        #expect(try Edits.setTask(tasks[1], done: true, in: text).isEmpty, "大写的 X 也是勾上了")
        #expect(try Edits.apply(Edits.setTask(tasks[1], done: false, in: text), to: text) == "- [ ] 一\r\n- [ ] 二\r\n")
    }

    @Test func 拿旧的结果去改新的文字要报冲突() {
        let old = analyze("- [ ] 一 [[茶]]")
        for newer in ["新加一行\n- [ ] 一", "- [", "", "- 「 」"] {
            #expect(throws: Edits.Failure.stale, "\(newer)") { try Edits.setTask(old.tasks[0], done: true, in: newer) }
        }
        #expect(throws: Edits.Failure.stale) { try Edits.setTarget(of: old.links[0], to: "水", in: "短") }
    }

    @Test func 改链接目标() throws {
        func change(_ text: String, _ target: String) throws -> String {
            try Edits.apply(Edits.setTarget(of: analyze(text).links[0], to: target, in: text), to: text)
        }
        let url = "https://a.com/x#top"
        for (text, target, want) in [
            ("见 [[茶#源|经]]。", "读书/水", "见 [[读书/水#源|经]]。"),
            ("[[#源]]", "水", "[[水#源]]"),
            ("[x](<a b.md> 't')", "c d.md", "[x](<c d.md> 't')"),
            ("[x]()", "水.md", "[x](水.md)"),
            ("[x](tea.md)", "茶 经.md", "[x](茶%20经.md)"),
            ("[x](%E8%8C%B6.md#a)", "水 a.md", "[x](%E6%B0%B4%20a.md#a)"),
            ("[x](y.md)", "a&copy;b.md", "[x](a&amp;copy;b.md)"),
            ("[x](y.md)", "a`b$c|d.md", "[x](a%60b%24c%7Cd.md)"),
            ("![[图.png|300]]", "图/二.png", "![[图/二.png|300]]"),
            ("[a][r] [b][r]\n\n[r]: x.md", "y.md", "[a][r] [b][r]\n\n[r]: y.md"),
            ("[[a#b|c]]", "茶 100%25 (1)", "[[茶 100%25 (1)#b|c]]"),
            ("[[a]]", "C# 100%25", "[[C%23 100%2525]]"),
            ("[[a]]", "a|b [c] ", "[[a%7Cb %5Bc%5D%20]]"),
            ("<img src='a.png'>", "it's \"a\".png", "<img src='it%27s%20%22a%22.png'>"),
            // 换成网址时，原来的标题是另一篇里的，不留。
            ("[x](茶.md#源 '题') y", url, "[x](https://a.com/x#top '题') y"),
            ("[x](<茶 经.md?a#源 流>) y", url, "[x](<https://a.com/x#top>) y"),
            ("[[茶#源|x]] y", url, "[[https://a.com/x#top|x]] y"),
            ("<a href=\"茶.md#源\">x</a>", url, "<a href=\"https://a.com/x#top\">x</a>"),
            ("<https://a.com/x>", "https://b.com/茶 y", "<https://b.com/%E8%8C%B6%20y>"),
            ("见 https://a.com/x，好", "https://b.com/茶", "见 https://b.com/%E8%8C%B6，好"),
        ] { #expect(try change(text, target) == want) }

        let text = "[x](茶.md) <https://a.com>", links = analyze(text).links
        #expect(try Edits.setTarget(of: links[0], to: "茶.md", in: text).isEmpty)
        for bad in ["", " ", "a\nb"] { #expect(throws: Edits.Failure.invalid) { try Edits.setTarget(of: links[0], to: bad, in: text) } }
        #expect(throws: Edits.Failure.unsupported) { try Edits.setTarget(of: links[1], to: "水.md", in: text) }
    }
}
