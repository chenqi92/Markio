import Foundation
import Testing
@testable import MarkioText

private func painted(_ text: String, _ caret: Range<Int>? = nil) -> [PaintLine] { Draft(text).paint(since: 0, select: caret).lines }

private func cut(_ text: String, _ range: Range<Int>) -> String { String(units: text.units[range]) }

private func kinds(_ text: String) -> [PaintKind] { painted(text).map(\.kind) }

/// 收起标记以后看到的字。
private func shown(_ text: String, _ caret: Range<Int>? = nil) -> String {
    let hidden = painted(text, caret).flatMap(\.hidden)
    return String(units: text.units.enumerated().filter { at, _ in !hidden.contains { $0.contains(at) } }.map(\.element))
}

private func runs(_ text: String) -> [String] { painted(text).flatMap(\.runs).map { "\(cut(text, $0.range)) \($0.kind)" } }

/// 光标在 `words` 前面。
private func before(_ words: String, in text: String) -> Range<Int> {
    let at = text.range(of: words)!.lowerBound.utf16Offset(in: text)
    return at..<at
}

@Suite struct 样子 {
    @Test func 行内的样子和收起来的标记() {
        let text = "这是**重点**、*斜*、~~删~~、==亮==、`码`、$x^2$ 和 #茶/绿茶 😀**粗**"
        #expect(shown(text) == "这是重点、斜、删、亮、码、 和 #茶/绿茶 😀粗")
        #expect(
            runs(text) == [
                "**重点** strong", "*斜* emphasis", "~~删~~ strike", "==亮== highlight", "`码` code", "$x^2$ formula(\"x^2\")", "#茶/绿茶 tag", "**粗** strong",
            ])
        #expect(shown("***都要*** 和 **里面有`码`** \\*不是斜体\\*") == "都要 和 里面有码 *不是斜体*")
        #expect(runs("**上\n下**") == ["**上 strong", "下** strong"], "跨行的强调两行各记一段")
    }

    @Test func 中文标点旁边的加粗也认() {
        #expect(shown("他说：**“茶”**好。**（一）**源") == "他说：“茶”好。（一）源")
    }

    @Test func 光标碰到哪里只露出那里的标记() {
        let text = "# 茶经\n\n用**山水**上，*江水*中\n\n```rust\na\n```\n"
        func at(_ words: String) -> String { shown(text, before(words, in: text)) }
        #expect(shown(text) == "茶经\n\n用山水上，江水中\n\n\na\n\n")
        #expect(at("经") == "# 茶经\n\n用山水上，江水中\n\n\na\n\n")
        #expect(at("**山水") == "茶经\n\n用**山水**上，江水中\n\n\na\n\n")
        #expect(at("上，") == "茶经\n\n用**山水**上，江水中\n\n\na\n\n", "紧挨着也算碰到")
        #expect(at("，") == "茶经\n\n用山水上，江水中\n\n\na\n\n")
        #expect(at("a\n") == "茶经\n\n用山水上，江水中\n\n```rust\na\n```\n")
        #expect(shown(text, 0..<text.utf16.count) == "# 茶经\n\n用山水上，江水中\n\n\na\n\n", "全选只看两头，中间的不冒出来")
    }

    @Test func 露出来的标记单独报_账号块平时整行收着() {
        let text = "用**山水**上\n\n```credential\n密码 1\n```\n尾"
        func signs(_ at: Int) -> [String] { painted(text, at..<at).flatMap(\.shown).map { cut(text, $0) } }
        #expect(signs(0) == [])
        #expect(signs(2) == ["**", "**"])
        #expect(shown(text) == "用山水上\n\n\n\n\n尾")
        #expect(shown(text, before("密码", in: text)) == "用山水上\n\n```credential\n密码 1\n```\n尾")
    }

    @Test func 链接收起地址_图片单独成段才占一整块() {
        let text = "见 [水经注](读书/水经注.md#河水)、[[茶|喝茶]]、[[茶]]、<https://a.cn/x>、https://b.cn"
        #expect(shown(text) == "见 水经注、喝茶、茶、https://a.cn/x、https://b.cn")
        #expect(
            painted(text).flatMap(\.runs).map(\.kind) == [
                .link(target: "读书/水经注.md", anchor: "河水", isExternal: false), .link(target: "茶", anchor: nil, isExternal: false),
                .link(target: "茶", anchor: nil, isExternal: false), .link(target: "https://a.cn/x", anchor: nil, isExternal: true),
                .link(target: "https://b.cn", anchor: nil, isExternal: true),
            ])
        #expect(
            kinds("![先温杯](手写/一张.svg)\n\n![[图/壶.png]]\n\n字里的 ![小图](a.png)") == [
                .picture(target: "手写/一张.svg", label: "先温杯"), .gap, .picture(target: "图/壶.png", label: ""), .gap, .body,
            ])
    }

    @Test func 每一行是什么() {
        let text = """
            ---
            title: 茶
            ---
            # 茶经 #

            正文
            第二行

            ```rust
            let a = 1;
            ```

            | a | b |
            |---|---|
            | 1 | 2 |

            ---

            $$
            x
            $$

            $$E=mc^2$$

            <div>
            </div>

            [^1]: 注

            小标题
            ---

            """
        func drawing(_ isFirst: Bool, _ isLast: Bool, _ source: String = "x", isFence: Bool = true) -> PaintKind {
            .drawing(Drawing(kind: .formula, source: source, isFirst: isFirst, isLast: isLast, isFence: isFence))
        }
        #expect(
            kinds(text) == [
                .front, .front, .front, .heading(level: 1), .gap, .body, .body, .gap, .fence, .code, .fence, .gap,
                .tableHead, .tableRule, .table, .gap, .rule, .gap, drawing(true, false), drawing(false, false, isFence: false), drawing(false, true), .gap,
                drawing(true, true, "E=mc^2", isFence: false), .gap, .html, .html, .gap,
                .footnote, .gap, .heading(level: 2), .heading(level: 2), .blank,
            ])
        let seen = shown(text)
        #expect(seen.contains("\n茶经\n") && seen.contains("\nlet a = 1;\n") && !seen.contains("rust"))
        #expect(seen.contains("\n小标题\n\n") && !seen.contains("mc"))
    }

    @Test func 公式和图表整块收放() {
        let text = "上\n\n$$\na\n\n+ b\n$$\n\n```mermaid\ngraph TD\n```\n\n$\\无 x$ 和 $a$"
        func open(_ caret: Int?) -> [String] {
            Draft(text).paint(since: 0, select: caret.map { $0..<$0 }).lines.compactMap { line in
                if case .drawing(let it) = line.kind { "\(it.kind) \(it.isOpen) \(line.hidden.count) \(line.shown.count)" } else { nil }
            }
        }
        let shut = ["formula false 1 0", "formula false 1 0", "formula false 0 0", "formula false 1 0", "formula false 1 0"]
        let wide = ["diagram false 1 0", "diagram false 1 0", "diagram false 1 0"]
        #expect(open(nil) == shut + wide)
        #expect(open(0) == shut + wide)
        // 光标在里面空着的一行，整块都露出来。
        #expect(open(8) == ["formula true 0 1", "formula true 0 1", "formula true 0 0", "formula true 0 1", "formula true 0 1"] + wide)
        // 排不出来的照原文放着。
        #expect(shown(text).hasSuffix("\\无 x 和 "))
    }

    @Test func 代码照语言分色() {
        func inks(_ text: String) -> [String] {
            let units = Array(text.utf16)
            return Draft(text).paint(since: 0, select: nil).lines.flatMap { line in
                line.runs.compactMap { run in if case .ink(let ink) = run.kind { "\(String(decoding: units[run.range], as: UTF16.self)) \(ink)" } else { nil } }
            }
        }
        #expect(inks("```swift\nlet a = \"茶\" // 注\nfoo(1, Tea.x)\n```") == ["let keyword", "\"茶\" string", "// 注 comment", "foo name", "1 number", "Tea name"])
        #expect(inks("```js\n/* 一\n二 */ a\n```") == ["/* 一 comment", "二 */ comment"])
        #expect(inks("> - ```py\n>   x = '''一\n>   二'''\n>   ```") == ["'''一 string", "二''' string"])
        #expect(inks("```html\n<a href=\"#\">if</a>\n```") == ["a keyword", "href name", "\"#\" string", "a keyword"])
        #expect(inks("```json\n{\"a\": \"b\", \"c\": 1.5}\n```") == ["\"a\" name", "\"b\" string", "\"c\" name", "1.5 number"])
        #expect(inks("```diff\n+ 加\n- 减\n 照旧\n```") == ["+ 加 string", "- 减 keyword"])
        #expect(inks("```sql\nSELECT a -- 注\n```") == ["SELECT keyword", "-- 注 comment"])
        #expect(inks("```没听说过\nlet a = 1\n```").isEmpty && inks("```\nlet a = 1\n```").isEmpty)
        // 引号没收尾，只到这一行。
        #expect(inks("```c\nchar *a = \"b\nint c;\n```") == ["char keyword", "\"b string", "int keyword"])
    }

    @Test func 空行是段距还是真的空着() {
        #expect(kinds("上\n\n下\n\n\n\n尾\n\n") == [.body, .gap, .body, .gap, .blank, .gap, .body, .gap, .blank])
        #expect(kinds("") == [.blank])
        #expect(kinds("\n上") == [.blank, .body])
        #expect(kinds("\n\n\n") == [.blank, .blank, .blank, .blank])
    }

    @Test func 列表引用提示块套在一起() {
        let text = "> [!tip]- 水温\n> 九十度\n>\n> - 绿茶\n>   八十度\n>   1. 头泡\n>   2. [x] 二泡\n\n- [ ] 买茶\n  - 白茶\n    ```\n      缩进两格\n    ```\n"
        let look = painted(text)
        #expect(
            look.map { "\($0.quote) \($0.level) \($0.bullet.map { cut(text, $0.range) } ?? "")" } == [
                "1 0 ", "1 0 ", "1 0 ", "1 1 - ", "1 1 ", "1 2 1. ", "1 2 2. [x] ", "0 0 ", "0 1 - [ ] ", "0 2 - ", "0 2 ", "0 2 ", "0 2 ", "0 0 ",
            ])
        #expect(look[0].kind == .callout(kind: "tip") && look[2].kind == .gap)
        guard case .task(done: true, let mark)? = look[6].bullet?.kind else { Issue.record("第二泡是勾上的"); return }
        #expect(cut(text, mark..<mark + 1) == "x")
        #expect(
            shown(text) == "水温\n九十度\n\n- 绿茶\n八十度\n1. 头泡\n2. [x] 二泡\n\n- [ ] 买茶\n- 白茶\n\n  缩进两格\n\n",
            "该收的缩进都收起来，代码自己的留着")
    }

    @Test func 表格给出每一格在哪里() {
        let text = "| 茶类 | 水温 |  |\n|:--|--:|:-:|\n| 绿茶 | **80** \\| 85 |  |\n白茶|90\n"
        let look = painted(text)
        func cells(_ line: Int) -> [String] { look[line].cells.map { "\(cut(text, $0.range)) \($0.align)" } }
        #expect(cells(0) == ["茶类 start", "水温 end", " center"])
        #expect(cells(2)[1] == "**80** \\| 85 end")
        #expect(cells(3).prefix(2) == ["白茶 start", "90 end"])
        #expect(shown(text) == "茶类水温\n\n绿茶80 | 85\n白茶90\n")
    }

    @Test func 账号块只说有一块() {
        let text = "```server\nhost: a\npassword: 暗号\n```\n"
        #expect(painted(text).prefix(4).allSatisfy { $0.kind == .credential && $0.runs.isEmpty })
        #expect(shown(text) == "\n\n\n\n")
    }

    @Test func 改一处只重涂那一行_光标离开的那行也跟着收起() {
        let page = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。\n\n- 绿茶\n- 白茶\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n"
        let text = String(repeating: page, count: 50), draft = Draft(text)
        let first = draft.paint(since: 0, select: 5..<5)
        let at = before("同一", in: text).lowerBound
        draft.edit(at..<at, with: "字")
        let second = draft.paint(since: first.ticket, select: at + 1..<at + 1)
        #expect(second.lines.count == 2, "只涂这一行，和光标离开的标题")
        #expect(draft.paint(since: second.ticket, select: at + 1..<at + 1).lines.isEmpty)
        #expect(draft.paint(since: 12345, select: 0..<0).lines.count > 500, "认不得的票据就给整篇")
    }

    @Test func 没在写时标记全收着_来回切换只重涂碰到的行() {
        let text = "# 题\n\n用**山水**上\n\n*江水*中\n\n```credential\n密码 1\n```\n", draft = Draft(text)
        let first = draft.paint(since: 0, select: nil)
        #expect(first.lines.allSatisfy(\.shown.isEmpty) && first.lines[0].hidden == [0..<2])
        let caret = before("山水", in: text)
        let writing = draft.paint(since: first.ticket, select: caret)
        #expect(writing.lines.map(\.range) == [5..<14] && writing.lines[0].shown.count == 2)
        let still = draft.paint(since: writing.ticket, select: caret)
        #expect(still.lines.isEmpty)
        let away = draft.paint(since: still.ticket, select: nil)
        #expect(away.lines == [first.lines[2]])
        #expect(draft.paint(since: away.ticket, select: nil).lines.isEmpty)
        #expect(draft.paint(since: away.ticket, select: 0..<0).lines.map(\.range) == [0..<4], "光标在开头时标题的井号要露出来")
    }

    @Test func 结尾有空行时也只重涂那一行() {
        let draft = Draft("甲\n\n乙\n\n丙\n"), first = draft.paint(since: 0, select: 0..<0)
        draft.edit(1..<1, with: "一")
        #expect(draft.paint(since: first.ticket, select: 2..<2).lines.count == 1)
    }
}
