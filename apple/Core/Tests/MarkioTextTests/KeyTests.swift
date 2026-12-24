import Foundation
import Testing
@testable import MarkioText

/// `|` 是光标，`‹ ›` 是选区。表里的竖线会和光标混，那里用 `^`。
private func on(_ marked: String, caret sign: Character = "|", _ key: TextKey) -> String {
    let signs: [Character] = sign == "|" ? ["|", "‹", "›"] : [sign]
    func at(_ sign: Character) -> Int? {
        marked.firstIndex(of: sign).map { marked[..<$0].filter { !signs.contains($0) }.utf16.count }
    }
    let text = marked.filter { !signs.contains($0) }
    let start = at(sign) ?? at("‹")!, end = at(sign) ?? at("›")!
    let draft = Draft(text)
    guard let change = draft.press(key, select: start..<end) else { return "照平常" }
    var units = text.units
    for edit in change.edits { units.replaceSubrange(edit.range, with: edit.text.utf16) }
    #expect(String(units: units) == draft.text, "给出去的改动和自己改的一样")
    let select = change.select ?? 0..<0
    if select.isEmpty {
        units.insert(contentsOf: String(sign).utf16, at: select.lowerBound)
    } else {
        units.insert(contentsOf: "›".utf16, at: select.upperBound)
        units.insert(contentsOf: "‹".utf16, at: select.lowerBound)
    }
    return String(units: units)
}

private func table(_ marked: String, _ key: TextKey) -> String { on(marked, caret: "^", key) }

@Suite struct 按键 {
    @Test func 回车另起一段_列表接着往下写() {
        #expect(on("茶|水", .enter) == "茶\n\n|水")
        #expect(on("茶|\n\n水", .enter) == "茶\n\n|\n\n水")
        #expect(on("# 题|", .enter) == "# 题\n\n|")
        #expect(on("- 绿茶|", .enter) == "- 绿茶\n- |")
        #expect(on("  * 绿|茶", .enter) == "  * 绿\n  * |茶")
        #expect(on("- [x] 买茶|", .enter) == "- [x] 买茶\n- [ ] |")
        #expect(on("1. [x] 买茶|\n2. [ ] 烧水\n3. 坐下", .enter) == "1. [x] 买茶\n2. [ ] |\n3. [ ] 烧水\n4. 坐下")
        #expect(on("1. 温杯|\n2. 投茶\n3. 冲水\n", .enter) == "1. 温杯\n2. |\n3. 投茶\n4. 冲水\n")
        #expect(on("1. 温杯|\n   - 用沸水\n2. 投茶", .enter) == "1. 温杯\n2. |\n   - 用沸水\n3. 投茶")
        #expect(on("> 山水上|", .enter) == "> 山水上\n>\n> |")
        #expect(on("> - 山水|", .enter) == "> - 山水\n> - |")
        #expect(on("- 茶\n  后半|句", .enter) == "- 茶\n  后半\n\n  |句")
        #expect(on("```\n  a|\n```", .enter) == "```\n  a\n  |\n```")
        #expect(on("|- 茶", .enter) == "照平常")
        #expect(on("上|\r\n下\r\n", .enter) == "上\r\n\r\n|\r\n下\r\n")
    }

    @Test func 空着的一项再按回车就退出来() {
        #expect(on("- 茶\n- |", .enter) == "- 茶\n\n|")
        #expect(on("- 茶\n  - 绿\n  - |", .enter) == "- 茶\n  - 绿\n- |")
        #expect(on("> 山\n> |", .enter) == "> 山\n\n|")
        #expect(on("> 山\n>\n> |", .enter) == "> 山\n>\n|")
        #expect(on("> - 山\n> - |", .enter) == "> - 山\n>\n> |")
        #expect(on("茶\n|", .enter) == "照平常")
    }

    @Test func 退格先去掉记号再并到上一段() {
        #expect(on("- |茶", .backspace) == "|茶")
        #expect(on("- 水\n- |茶", .backspace) == "- 水\n\n|茶")
        #expect(on("- 水\n  - |茶", .backspace) == "- 水\n- |茶")
        #expect(on("- [ ] |茶", .backspace) == "|茶")
        #expect(on("## |茶", .backspace) == "|茶")
        #expect(on("> |茶", .backspace) == "|茶")
        #expect(on("> 水\n> |茶", .backspace) == "> 水\n\n|茶")
        #expect(on("水\n\n|茶", .backspace) == "水|茶")
        #expect(on("水\n\n|", .backspace) == "水|")
        #expect(on("水|茶", .backspace) == "照平常")
        #expect(on("```\na\n```\n\n|茶", .backspace) == "照平常", "不并进代码块")
    }

    @Test func 列表里按制表键换一层() {
        #expect(on("- 水\n- 茶|\n  - 绿\n- 杯", .tab) == "- 水\n  - 茶|\n    - 绿\n- 杯")
        #expect(on("- 水\n  - 茶|\n    - 绿\n- 杯", .backTab) == "- 水\n- 茶|\n  - 绿\n- 杯")
        #expect(on("1. 水\n2. 茶|", .tab) == "1. 水\n   2. 茶|")
        #expect(on("- [ ] 水\n- [ ] 茶|", .tab) == "- [ ] 水\n  - [ ] 茶|")
        #expect(on("> - 水\n> - 茶|", .tab) == "> - 水\n>   - 茶|")
        #expect(on("- 茶|", .tab) == "- 茶|", "第一项没有上一项可跟")
        #expect(on("- 茶|", .backTab) == "- 茶|")
        #expect(on("茶|", .tab) == "茶|", "正文行首加空格会变成代码")
        #expect(on("```\n|a\n```", .tab) == "```\n    |a\n```")
        #expect(on("```\n‹a\n  b›\n```", .tab) == "```\n    ‹a\n      b›\n```")
        #expect(on("```\n    ‹a\n  b›\n```", .backTab) == "```\n‹a\nb›\n```")
    }

    @Test func 表格里回车加一行_制表键换格() {
        let sheet = "| a | b |\n|---|---|\n"
        #expect(table("| a^ | b |\n|---|---|\n| 1 | 2 |", .enter) == "| a | b |\n|---|---|\n| ^ |  |\n| 1 | 2 |")
        #expect(table("\(sheet)| 1^ | 2 |", .enter) == "\(sheet)| 1 | 2 |\n| ^ |  |")
        #expect(table("\(sheet)| 1 | 2 |\n|  |^  |", .enter) == "\(sheet)| 1 | 2 |\n\n^")
        #expect(table("\(sheet)| 1^ | 2 |", .tab) == "\(sheet)| 1 | ‹2› |")
        #expect(table("| a | b^ |\n|---|---|\n| 1 | 2 |", .tab) == "\(sheet)| ‹1› | 2 |")
        #expect(table("\(sheet)| 1 | 2^ |", .tab) == "\(sheet)| 1 | 2 |\n| ^ |  |")
        #expect(table("\(sheet)| 1^ | 2 |", .backTab) == "| a | ‹b› |\n|---|---|\n| 1 | 2 |")
        #expect(table("\(sheet)| 1 | ^2 |", .backspace) == "\(sheet)| 1^ | 2 |")
    }

    @Test func 加上样式再按一次去掉() {
        #expect(on("用‹山水›上", .strong) == "用**‹山水›**上")
        #expect(on("用**‹山水›**上", .strong) == "用‹山水›上")
        #expect(on("用‹**山水**›上", .strong) == "用‹山水›上")
        #expect(on("用‹ 山水 ›上", .highlight) == "用‹ ==山水== ›上")
        #expect(on("用|上", .strong) == "用**|**上")
        #expect(on("用**|**上", .strong) == "用|上")
        #expect(on("用**山|水**上", .strong) == "用山|水上")
        #expect(on("‹用**山水**上›", .strong) == "**‹用山水上›**")
        #expect(on("‹用**山›水**上", .emphasis) == "*‹用**山›水***上")
        #expect(on("‹甲\n\n- 乙›", .strong) == "**‹甲**\n\n- **乙›**")
        #expect(on("```\n‹a›\n```", .strong) == "照平常")
    }

    @Test func 链接() {
        #expect(on("见‹水经注›。", .link) == "见[水经注](|)。")
        #expect(on("见|。", .link) == "见[|]()。")
        #expect(on("|", .link) == "[|]()")
        #expect(on("```\n‹a›\n```", .link) == "照平常", "代码里没有链接")
    }

    @Test func 换成标题列表引用() {
        #expect(on("茶|", .heading(level: 2)) == "## 茶|")
        #expect(on("## 茶|", .heading(level: 2)) == "茶|")
        #expect(on("- 茶|", .heading(level: 1)) == "# 茶|")
        #expect(on("‹甲\n乙\n丙›", .numbers) == "1. ‹甲\n2. 乙\n3. 丙›")
        #expect(on("- ‹甲\n- 乙›", .tasks) == "- [ ] ‹甲\n- [ ] 乙›")
        #expect(on("‹甲\n\n乙›", .quote) == "> ‹甲\n>\n> 乙›")
        #expect(on("> ‹甲\n>\n> 乙›", .quote) == "‹甲\n\n乙›")
        #expect(on("- 甲|\n- 乙", .body) == "甲|\n- 乙")
        #expect(on("|", .dots) == "- |")
    }

    @Test func 勾选() {
        for (text, want) in [("- [ ] 买茶", "- [x] 买茶"), ("- [x] 买茶", "- [ ] 买茶")] {
            let draft = Draft(text)
            #expect(draft.press(.check, select: 7..<7)?.edits.count == 1)
            #expect(draft.text == want)
        }
        #expect(Draft("茶").press(.check, select: 0..<0) == nil)
    }

    @Test func 另起一段放进去() {
        let ink = TextKey.insert(block: "![](a.svg)")
        #expect(on("茶|水\n还是这段\n\n下一段", ink) == "茶水\n还是这段\n\n![](a.svg)\n\n|\n\n下一段")
        #expect(on("茶\n\n|\n\n下", ink) == "茶\n\n![](a.svg)\n\n|\n\n下")
        #expect(on("|", ink) == "![](a.svg)\n\n|")
        #expect(on("- 甲|\n- 乙\n\n下", ink) == "- 甲\n- 乙\n\n![](a.svg)\n\n|\n\n下")
        #expect(on("茶|", ink) == "茶\n\n![](a.svg)\n\n|")
        #expect(on("|\n茶", ink) == "![](a.svg)\n\n|\n\n茶")
        #expect(on("# 题|\n茶", ink) == "# 题\n茶\n\n![](a.svg)\n\n|")
    }

    @Test func 写好的一段放在后面() {
        let done = TextKey.place(block: "新的")
        #expect(on("茶|水\n还是这段\n\n下一段", done) == "茶水\n还是这段\n\n新的|\n\n下一段")
        #expect(on("茶\n\n|\n\n下", done) == "茶\n\n新的|\n\n下")
        #expect(on("- 甲|\n  - 子\n- 乙\n\n下", done) == "- 甲\n  - 子\n\n新的|\n\n- 乙\n\n下")
        #expect(on("```\n茶|\n\n水\n```\n后", done) == "```\n茶\n\n水\n```\n\n新的|\n\n后")
        #expect(on("---\ntitle: 茶|\n---\n正文", done) == "---\ntitle: 茶\n---\n\n新的|\n\n正文")
        #expect(on("茶|", done) == "茶\n\n新的|")
        #expect(on("茶|\n", done) == "茶\n\n新的|\n")
        #expect(on("|\n茶", done) == "新的|\n\n茶")
        #expect(on("|", done) == "新的|")
        // 选中的不盖掉，选到下一行开头的算上一行。
        #expect(on("‹茶\n›\n水", done) == "茶\n\n新的|\n\n水")
        #expect(on("喝‹茶›吧", done) == "喝茶吧\n\n新的|")
    }

    /// 代码文件里没有段落，另起一行就行。
    @Test func 一串字里也放得进去() throws {
        for (text, select, out) in [("a\nb", 0..<1, "a\n新\nb"), ("a\nb", 0..<2, "a\n新\nb"), ("a\r\nb", 0..<3, "a\r\n新\r\nb"), ("ab", 1..<1, "ab\n新"), ("", 0..<0, "新")] {
            let draft = Draft(text, isPlain: true), change = try #require(draft.press(.place(block: "新"), select: select))
            #expect(draft.text == out)
            #expect(try Edits.apply(change.edits, to: text) == out)
        }
    }

    /// 不出界、不切开字、改动不重叠，光标还在文字里，内容里的字一个不少。
    @Test func 随便按键都不会改坏() {
        let keys: [TextKey] = [
            .enter, .backspace, .tab, .backTab, .strong, .code, .link, .heading(level: 2), .numbers, .tasks, .quote, .body, .insert(block: "![](a.svg)"), .place(block: "![](a.svg)"),
        ]
        // 只有全角空格的一行算空行，可以整行让给新的一块。
        func words(_ units: [UInt16]) -> [UInt16] { units.filter { $0 > 0xFF && $0 != 0x3000 } }
        var dice = Dice(9)
        for _ in 0..<1500 {
            let text = dice.scramble(18), units = text.units
            let one = dice.edge(units), other = dice.chance(0.5) ? one : dice.edge(units)
            let select = min(one, other)..<max(one, other)
            for key in keys {
                let draft = Draft(text)
                guard let change = draft.press(key, select: select) else { continue }
                var now = units, to = units.count
                for edit in change.edits {
                    #expect(edit.range.upperBound <= to, "从后往前，互不重叠")
                    to = edit.range.lowerBound
                    now.replaceSubrange(edit.range, with: edit.text.utf16)
                }
                let at = change.select ?? 0..<0
                let isInside = at.upperBound <= now.count
                    && [at.lowerBound, at.upperBound].allSatisfy { $0 == now.count || now[$0] & 0xFC00 != 0xDC00 }
                #expect(isInside && draft.document.units == now, "\(key) \(text.debugDescription) \(select)")
                // 选了字再按回车，选中的那几个本来就要换掉。
                if key != .enter || select.isEmpty { #expect(words(now) == words(units), "\(key) \(text.debugDescription) \(select)") }
                _ = draft.undo()
                #expect(draft.document.units == units, "\(key) \(text.debugDescription) 撤销以后和原来一样")
            }
        }
    }
}
