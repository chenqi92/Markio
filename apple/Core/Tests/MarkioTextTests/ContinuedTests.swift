import Foundation
@testable import MarkioText
import Testing

/// 续写接在光标那里。`⏐` 是光标，前面是写进去之前，后面是写进去以后。
struct ContinuedTests {
    private func on(_ marked: String, _ words: String, isPlain: Bool = false) -> String? {
        let at = (marked as NSString).range(of: "⏐").location, draft = Draft(marked.replacingOccurrences(of: "⏐", with: ""), isPlain: isPlain)
        let isBroken = words.hasPrefix("\n")
        guard let one = draft.continued(at: at, with: String(words.drop { $0 == "\n" }), isBroken: isBroken) else { return nil }
        draft.edit(TextChange(edits: [TextEdit(range: at..<at, text: one.text)]))
        return draft.text
    }

    /// 换行是两个字符的也要一样。
    private func check(_ marked: String, _ words: String, _ want: String?, isPlain: Bool = false) {
        #expect(on(marked, words, isPlain: isPlain) == want, "\(marked)")
        func wide(_ text: String) -> String { text.replacingOccurrences(of: "\n", with: "\r\n") }
        #expect(on(wide(marked), words, isPlain: isPlain).map { Array($0.utf16) } == want.map { Array(wide($0).utf16) }, "\(marked)，两个字符的换行")
    }

    @Test func 西文的词中间有空格() {
        check("The water is hot.⏐\n", " Then pour it.", "The water is hot. Then pour it.\n")
        check("The water is hot.⏐\n", "Then pour it.", "The water is hot. Then pour it.\n")
        check("Hot water,⏐\n", "then tea.", "Hot water, then tea.\n")
        check("I like ⏐\n", "tea", "I like tea\n")
        check("I like⏐\n", "tea", "I like tea\n")
        check("I like ⏐tea\n", "hot", "I like hot tea\n")
        check("Tea⏐\n", " (hot)", "Tea (hot)\n")
        check("水温是 2.⏐\n", "5 倍", "水温是 2.5 倍\n")
        check("大家没有意见。⏐\n", "散会以后各自去忙。", "大家没有意见。散会以后各自去忙。\n")
        check("大家没有意见⏐\n", "，散会了。", "大家没有意见，散会了。\n")
        check("用 Swift⏐\n", "写的", "用 Swift写的\n")
        check("“⏐”\n", "你好", "“你好”\n")
        check("say \"⏐\n", "hello", "say \"hello\n")
    }

    /// 标题、图、分隔线是一行一样东西，放到它后面去。
    @Test func 标题里不添正文() {
        check("# 春游⏐\n", "\n\n四月的风还有点凉。", nil)
        check("# 春⏐游\n", "四月的风还有点凉。", nil)
        check("春游⏐\n===\n", "四月的风还有点凉。", nil)
        check("---⏐\n\n后\n", "四月", nil)
        check("| 茶 | 度 |⏐\n| --- | --- |\n", "| 甲 | 1 |", nil)
        check("# ⏐\n", "春游", "# 春游\n")
        check("# 春游\n\n⏐\n", "四月的风还有点凉。", "# 春游\n\n四月的风还有点凉。\n")
        check("> [!tip] 别忘了⏐\n", "带伞。", "> [!tip] 别忘了\n> 带伞。\n")
    }

    @Test func 记号不多写一遍() {
        check("- 买茶\n- ⏐", "- 洗壶\n- 擦桌子", "- 买茶\n- 洗壶\n- 擦桌子")
        check("- 买茶\n- ⏐\n", "洗壶", "- 买茶\n- 洗壶\n")
        check("- [ ] 买茶\n- [ ] ⏐\n", "- [ ] 洗壶\n- [ ] 擦桌子", "- [ ] 买茶\n- [ ] 洗壶\n- [ ] 擦桌子\n")
        check("- [ ] ⏐\n", "- 洗壶", "- [ ] 洗壶\n")
        check("- ⏐\n", "- [ ] 洗壶", "- [ ] 洗壶\n")
        check("1. 买茶\n2. ⏐\n", "2. 洗壶\n3. 擦桌子", "1. 买茶\n2. 洗壶\n3. 擦桌子\n")
        check("- 茶\n  - 白茶\n  - ⏐\n", "- 绿茶\n- 红茶", "- 茶\n  - 白茶\n  - 绿茶\n  - 红茶\n")
        check("- 茶\n  - ⏐\n", "- 绿茶\n- 红茶", "- 茶\n  - 绿茶\n  - 红茶\n")
        check("要买的\n- ⏐\n", "- 绿茶\n- 红茶", "要买的\n- 绿茶\n- 红茶\n")
        check("> ⏐\n", "> 山水上。\n>\n> 江水中。", "> 山水上。\n>\n> 江水中。\n")
        check("> 山\n> ⏐\n", "山水上。\n\n江水中。", "> 山\n> 山水上。\n>\n> 江水中。\n")
    }

    @Test func 接着写的列表只换一行() {
        check("- 买茶⏐\n", "- 洗壶\n- 擦桌子", "- 买茶\n- 洗壶\n- 擦桌子\n")
        check("- 茶\n  - 绿茶⏐\n", "- 红茶", "- 茶\n  - 绿茶\n  - 红茶\n")
        check("要买的：⏐\n", "- 茶\n- 壶", "要买的：\n- 茶\n- 壶\n")
        check("要买的：⏐\n", "1. 茶", "要买的：\n1. 茶\n")
        check("前两件做完了。⏐\n", "3. 擦桌子", "前两件做完了。\n\n3. 擦桌子\n")
        check("> - 山水⏐\n", "- 江水", "> - 山水\n> - 江水\n")
    }

    @Test func 另起一段的隔开() {
        check("今天下雨。⏐\n", "\n于是没出门。", "今天下雨。\n\n于是没出门。\n")
        check("今天下雨。⏐\n", "## 明天", "今天下雨。\n\n## 明天\n")
        check("今天下雨。⏐接着是晴天。\n", "\n于是没出门。", "今天下雨。\n\n于是没出门。\n\n接着是晴天。\n")
        check("今天下雨\n\n⏐\n", "于是没出门。", "今天下雨\n\n于是没出门。\n")
        check("第一段\n\n⏐第二段\n", "中间的。", "第一段\n\n中间的。\n\n第二段\n")
        check("> 山水上。⏐\n", "\n江水中。", "> 山水上。\n>\n> 江水中。\n")
        check("⏐", "头一句。", "头一句。")
    }

    @Test func 代码里照它写的() {
        check("```py\na = 1⏐\n```\n", "\nprint(a)", "```py\na = 1\nprint(a)\n```\n")
        check("```py\na = 1⏐\n```\n", " + 2", "```py\na = 1 + 2\n```\n")
        check("```py\nif a:\n    ⏐\n```\n", "    print(a)\n    b()", "```py\nif a:\n    print(a)\n    b()\n```\n")
        check("```py\nif a:⏐\n```\n", "\n    print(a)", "```py\nif a:\n    print(a)\n```\n")
        check("$$\na+b⏐\n$$\n", "\n=c", "$$\na+b\n=c\n$$\n")
        check("a = 1⏐\n", "\nprint(a)", "a = 1\nprint(a)\n", isPlain: true)
        check("  a: 1\n  ⏐\n", "  b: 2", "  a: 1\n  b: 2\n", isPlain: true)
    }

    @Test func 新字在哪里说得出来() throws {
        let one = try #require(Draft("Hot.\n").continued(at: 4, with: "Then pour."))
        #expect(one == Continued(text: " Then pour.", words: 1..<11))
    }
}
