import Foundation
import Testing
@testable import MarkioText

/// 标题换说法、带走几篇：随便凑的文档也不能指错、不能丢字。
struct FollowTests {
    private static let words = ["水温", "总结", "C# 入门", "Water & Heat", "总 结", "a|b", "[表] 一", "𠮷 e\u{301}", "`码` 与 *重*", "100%", "说明: 一", "1. 起", "!?", "总结-1", "x_y", "（全角）"]

    private static func page(_ dice: inout Dice, _ count: Int) -> String {
        (0..<count).map { _ in String(repeating: "#", count: dice.roll(1...3)) + " " + words[dice.roll(0...words.count - 1)] + "\n\n一段\n\n" }.joined()
    }

    /// 改了一个标题，原来指得到的链接还指着原来那个标题；写不进去的在 `left` 里，别的字一个不变。
    @Test func 标题怎么改都指得准() throws {
        var dice = Dice(20_261_223), moved = 0
        for round in 0..<400 {
            let before = Self.page(&dice, dice.roll(1...6)), was = analyze(before).headings
            if was.isEmpty { continue }
            let at = dice.roll(0...was.count - 1), name = Self.words[dice.roll(0...Self.words.count - 1)]
            guard let edits = try? Edits.setHeading(at, to: name, in: before), !edits.isEmpty else { continue }
            let after = try Edits.apply(edits, to: before), now = analyze(after).headings
            guard let job = Reheading("茶.md", from: was, to: now, in: Links.Catalog(["茶.md", "记.md"])) else { continue }
            var parts: [String] = []
            for heading in was {
                let text = heading.text.replacingOccurrences(of: "|", with: "").replacingOccurrences(of: "[", with: "").replacingOccurrences(of: "]", with: "")
                parts += ["[[茶#\(text)]]", "[[茶#\(heading.anchor)|看]]", "[甲](茶.md#\(heading.anchor))", "![[茶#\(text)]]", "字"]
            }
            let text = parts.joined(separator: dice.roll(0...1) == 0 ? " " : "\r\n"), links = analyze(text).links
            let change = job.change(text, at: "记.md"), out = try Edits.apply(change.edits, to: text), fresh = analyze(out).links
            #expect(links.count == fresh.count, "第 \(round) 轮")
            for (old, new) in zip(links, fresh) {
                guard let anchor = old.anchor, let goal = Links.heading(anchor, in: was) else {
                    #expect(new.anchor == old.anchor, "第 \(round) 轮")
                    continue
                }
                if Links.heading(new.anchor ?? "", in: now) == goal { moved += new.anchor == old.anchor ? 0 : 1; continue }
                #expect(change.left.contains(old.range), "第 \(round) 轮：\(old) 变成 \(new)\n\(before)\n→ \(name)")
            }
        }
        #expect(moved > 1000)
    }

    /// 抄出去的每一篇里，带上了的都按相对路径指得到，没带上的都说了；去掉链接以后剩下的字和原来一样。
    @Test func 带走以后每个链接都找得到() throws {
        var dice = Dice(1223)
        let names = ["甲", "乙 二", "丙#三", "丁(四)", "a%20b", "戊:五", "𠮷"], folders = ["", "一/", "一/深 处/", "二/"]
        for round in 0..<150 {
            var files: [String: String?] = [:]
            for name in names { files[folders[dice.roll(0...3)] + name + ".md"] = .some("") ; files[folders[dice.roll(0...3)] + name + ".png"] = .some(nil) }
            let all = files.keys.sorted(), docs = all.filter { $0.hasSuffix(".md") }, catalog = Links.Catalog(all)
            for doc in docs {
                var text = "# 头\n\n"
                for _ in 0..<dice.roll(1...5) {
                    let goal = all[dice.roll(0...all.count - 1)], name = Links.name(of: goal)
                    switch dice.roll(0...4) {
                    case 0: text += "[[\(name.replacingOccurrences(of: "#", with: "%23"))]] 字 "
                    case 1: text += "![[\(name.replacingOccurrences(of: "#", with: "%23"))|说 *明*]]\n"
                    case 2: text += "![图](\(Links.destination(to: goal, from: doc))) "
                    case 3: text += "[去](\(Links.destination(to: goal, from: doc))#头)\n\n"
                    default: text += "[[没有的]] `[[\(name)]]` "
                    }
                }
                files[doc] = .some(text)
            }
            let chosen = docs.filter { _ in dice.roll(0...1) == 0 }
            if chosen.isEmpty { continue }
            let job = Handoff(chosen, withLinked: dice.roll(0...1) == 0, in: catalog) { files[$0] ?? nil }, goals = Set(job.copies.map(\.to))
            #expect(goals.count == job.copies.count && Set(goals.map(Links.key)).count == goals.count, "第 \(round) 轮")
            for copy in job.copies where copy.isDoc {
                let out = job.text(of: copy.from), units = Array(out.utf16), missed = Set(job.left.filter { $0.path == copy.from }.map(\.link))
                #expect(analyze(out).links.count == analyze(files[copy.from]!!).links.count, "第 \(round) 轮")
                for link in analyze(out).links where !link.isExternal {
                    let goal = Links.join(Links.folder(of: copy.to), Target.decode(link.target))
                    let isThere = goal.map(goals.contains) ?? false, isTold = missed.contains(String(decoding: units[link.range], as: UTF16.self))
                    #expect(isThere || isTold, "第 \(round) 轮：\(copy.to) \(link)\n\(files[copy.from]!!)\n→\n\(out)")
                }
            }
        }
    }

    @Test func 给出去的那一份没有账号() {
        let text = "甲\n\n```server\npassword: NOPE1\n```\n\n乙\n\n> ```server\n> password: NOPE2\n> ```\n\n丙\n"
        let out = Secrets.strip(text)
        #expect(out.count == 2 && !out.text.contains("NOPE") && !out.text.contains("password"))
        for word in ["甲", "乙", "丙"] { #expect(out.text.contains(word)) }
        #expect(Secrets.strip("甲\r\n") == ("甲\r\n", 0))
        #expect(!Secrets.strip("甲\n\n```server\npassword: NOPE3\n").text.contains("NOPE"))
    }
}
