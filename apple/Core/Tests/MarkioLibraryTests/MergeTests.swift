import MarkioText
import Testing

@Suite("三方合并") struct MergeTests {
    private func merged(_ base: String?, _ mine: String, _ theirs: String) -> String? {
        if case let .merged(text) = Merge.text(base: base, mine: mine, theirs: theirs) { text } else { nil }
    }

    @Test func 只有一边改过就用那一边() {
        #expect(merged("a\nb\n", "a\nB\n", "a\nb\n") == "a\nB\n")
        #expect(merged("a\nb\n", "a\nb\n", "a\n") == "a\n")
        #expect(merged("", "", "") == "")
        #expect(merged("a", "", "a") == "")
    }

    @Test func 文末单独的回车后面不会多出换行() {
        let base = "甲\n乙\n丙\n丁\n戊"
        #expect(merged(base, "甲改\n乙\n丙\n丁\n戊", base + "\r") == "甲改\n乙\n丙\n丁\n戊\r")
        #expect(merged(base, base + "\r", "甲改\n乙\n丙\n丁\n戊") == "甲改\n乙\n丙\n丁\n戊\r")
    }

    @Test func 改在不同地方都留下() {
        #expect(merged("一\n\n二\n\n三\n", "一改\n\n二\n\n三\n", "一\n\n二\n\n三改\n") == "一改\n\n二\n\n三改\n")
        #expect(merged("- [ ] 买茶\n- [ ] 换水\n- [ ] 记账\n", "- [x] 买茶\n- [ ] 换水\n- [ ] 记账\n", "- [ ] 买茶\n- [x] 换水\n- [ ] 记账\n")
            == "- [x] 买茶\n- [x] 换水\n- [ ] 记账\n")
    }

    @Test func 在同一处各自添加都留下() {
        #expect(merged("a\n", "a\n本地\n", "a\n对方\n") == "a\n对方\n本地\n")
        #expect(merged("a\n", "a\n同\n本地\n", "a\n同\n") == "a\n同\n本地\n")
        #expect(merged("a\n", "a\n本地", "a\n对方") == "a\n对方\n本地", "末行没有换行也不能连成一行")
        #expect(merged("a", "a\n本地", "a\n对方") == "a\n对方\n本地")
        #expect(merged("a\n", "a\n同", "a\n同\n对方\n") == "a\n同\n对方")
        #expect(merged("", "本地\n", "对方\n") == "对方\n本地\n")
    }

    @Test func 只差一个字的两行都留下() {
        #expect(merged("头\n", "头\n第〔1〕段\n", "头\n第〔9〕段\n") == "头\n第〔9〕段\n第〔1〕段\n")
        #expect(merged("头\n", "头\n第〔1〕段\n", "头\n第〔12〕段\n") == "头\n第〔12〕段\n第〔1〕段\n")
        #expect(merged("第〔1〕段\n", "第〔2〕段\n", "第〔3〕段\n") == nil, "同一处换成不同的，不能拼成别的数")
        #expect(merged("第〔1〕段\n", "第〔12〕段\n", "第〔13〕段\n") == nil)
    }

    @Test func 一边删一边改留下改过的() {
        #expect(merged("a\nb\nc\n", "a\nc\n", "a\nB\nc\n") == "a\nB\nc\n")
        #expect(merged("a\nb\nc\nd\n", "a\n", "a\nb\nC\nd\n") == "a\nb\nC\nd\n")
        #expect(merged("a\nb\nc\nd\n", "a\nd\n", "a\nb\n新\nc\nd\n") == "a\nb\n新\nc\nd\n", "插在删掉的段落中间也不丢")
    }

    @Test func 一边插在前面一边改这行() {
        #expect(merged("a\nb\n", "a\nB\n", "a\n新\nb\n") == "a\n新\nB\n")
        #expect(merged("a\nb\n", "a\n新\nb\n", "a\nB\n") == "a\n新\nB\n")
        #expect(merged("a\nb\n", "a\nB\n", "a\nb\n新\n") == "a\nB\n新\n")
        #expect(merged("a\nb\n", "新\na\nb\n", "b\n") == "新\nb\n")
    }

    @Test func 同一行改了不同的词逐词合() {
        #expect(merged("先烧水。再洗杯。最后投茶。\n", "先烧水到九十度。再洗杯。最后投茶。\n", "先烧水。再洗杯。最后投三克茶。\n")
            == "先烧水到九十度。再洗杯。最后投三克茶。\n")
        #expect(merged("the quick brown fox\n", "the slow brown fox\n", "the quick brown dog\n") == "the slow brown dog\n")
    }

    @Test func 同一处改得不一样合不上() {
        #expect(merged("头\n茶很好\n尾\n", "头\n茶很香\n尾\n", "头\n茶很苦\n尾\n加\n") == nil)
        #expect(merged("今天\n", "今天喝茶\n", "今天修灯\n") == nil, "接在同一个地方，先后说不清")
        #expect(merged("今天天气很好\n", "昨天下了雨\n", "今天心情很好\n") == nil, "改掉一大半的不逐词拼")
    }

    @Test func 换行符跟着改过的那一边() {
        #expect(merged("a\r\nb\r\nc\r\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n") == "A\nb\nC\n")
        #expect(merged("a\nb\nc\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n") == "A\r\nb\r\nC\r\n")
    }

    @Test func 属性里同一个键加了两遍就不硬合() {
        let base = "---\ntitle: 茶\n---\n正文\n", mine = "---\ntitle: 茶\ntags: [泡法]\n---\n正文\n"
        #expect(merged(base, mine, "---\ntitle: 茶\ntags: [产地]\n---\n正文\n") == nil)
        #expect(merged(base, mine, "---\ntitle: 茶\nslug: tea\n---\n正文\n") == "---\ntitle: 茶\nslug: tea\ntags: [泡法]\n---\n正文\n")
        #expect(merged("正文\n", "---\ntitle: 茶\n---\n正文\n", "---\nslug: tea\n---\n正文\n") == "---\nslug: tea\ntitle: 茶\n---\n正文\n")
    }

    @Test func 各自新建的过半相同才合() throws {
        let template = "# 12 月 22 日\n\n## 今天\n\n## 想到的\n\n"
        let phone = template.replacing("## 今天\n", with: "## 今天\n- 取快递\n")
        let mac = template.replacing("## 想到的\n", with: "## 想到的\n- 封面换成线装\n")
        let both = try #require(merged(nil, phone, mac))
        #expect(both.contains("- 取快递\n") && both.contains("- 封面换成线装\n"))
        #expect(both.ranges(of: "## 今天").count == 1)
        #expect(merged(nil, "# 茶\n水温\n", "# 茶\n产地\n") == nil, "正好一半不算过半")
        #expect(merged(nil, "# 茶\n水温\n", "# 路由\n旁路由\n") == nil)
        #expect(merged(nil, "", "写了\n") == "写了\n" && merged(nil, "写了\n", "\n") == "写了\n")
    }

    @Test func 很长的一篇也合得快() throws {
        let base = (0..<20_000).map { "第 \($0) 行，随便写点什么" }
        var (mine, theirs) = (base, base)
        for i in stride(from: 0, to: 20_000, by: 40) { mine[i] += "，自己改的" }
        for i in stride(from: 20, to: 20_000, by: 40) { theirs[i] += "，对方改的" }
        let clock = ContinuousClock()
        var text: String?
        let time = clock.measure {
            text = merged(base.joined(separator: "\n"), mine.joined(separator: "\n"), theirs.joined(separator: "\n"))
        }
        #expect(text?.ranges(of: "自己改的").count == 500 && text?.ranges(of: "对方改的").count == 500)
        #expect(time < .seconds(3))
    }
}
