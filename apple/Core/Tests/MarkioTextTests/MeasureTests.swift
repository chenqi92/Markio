import Foundation
import Testing
@testable import MarkioText

/// 打一个字要多久。平时不跑，要看数时：`MEASURE=1 swift test -c release -Xswiftc -enable-testing --filter 耗时`。
@Test(.enabled(if: ProcessInfo.processInfo.environment["MEASURE"] != nil)) func 耗时() {
    let page = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。能控制的只有三样：[水质](水质.md)、水温、时间。茶之为饮，发乎神农氏，闻于鲁周公。[[茶经]]里说 #读书/唐代 的水，==山水上==。\n\n- 绿茶\n- 白茶，九十度\n  - [ ] 买\n\n> 引用一句，`代码`\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n"
    func report(_ name: String, _ text: String, _ times: Int = 200) {
        let clock = ContinuousClock()
        var draft: Draft!
        let opened = clock.measure { draft = Draft(text); _ = draft.paint(since: 0, select: 0..<0) }
        let whole = clock.measure { _ = analyze(text) }
        var line = "\(name) \(text.count) 字：打开 \(ms(opened))，analyze \(ms(whole))"
        for (place, ratio) in [("头", 0.02), ("中", 0.5), ("尾", 0.98)] {
            var at = Int(Double(draft.text.utf16.count) * ratio), ticket = draft.paint(since: 0, select: at..<at).ticket
            var spent: [Duration] = [], back: [Duration] = []
            for _ in 0..<times {
                spent.append(clock.measure {
                    draft.edit(at..<at, with: "字")
                    let paint = draft.paint(since: ticket, select: at + 1..<at + 1)
                    ticket = paint.ticket
                })
                at += 1
                back.append(clock.measure { _ = draft.text })
            }
            spent.sort()
            back.sort()
            line += "\n    \(place)：中位 \(ms(spent[times / 2]))，最慢 \(ms(spent[times - 1]))；取整篇文字 \(ms(back[times / 2]))"
        }
        print(line)
    }
    for times in [1, 60, 580] { report("常见的一篇", String(repeating: page, count: times)) }
    let plain = "茶之为饮，发乎神农氏，闻于鲁周公。齐有晏婴，汉有扬雄、司马相如，吴有韦曜。"
    report("一段到底", String(repeating: plain, count: 97_000 / plain.count), 50)
    report("一个大列表", String(repeating: "- 茶之为饮，**发乎**神农氏\n", count: 97_000 / 17), 50)
    report("一段代码", "```\n" + String(repeating: "let a = 1\n", count: 9_700) + "```\n", 50)
    report("一个大引用", String(repeating: "> 茶之为饮，发乎神农氏\n>\n", count: 97_000 / 16), 50)
    report("一个大表格", "| a | b |\n|---|---|\n" + String(repeating: "| 茶之为饮 | 发乎神农氏 |\n", count: 97_000 / 17), 50)
    report("正文一行一段", String(repeating: plain + "\n\n", count: 97_000 / plain.count), 200)
}

private func ms(_ time: Duration) -> String { String(format: "%.2f ms", Double(time.components.attoseconds) / 1e15 + Double(time.components.seconds) * 1000) }
