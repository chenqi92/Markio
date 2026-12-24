import Foundation
import Testing
@testable import MarkioLibrary
import MarkioText

extension Library {
    /// 全部取出来。
    func every(_ query: Query, in scope: Scope = .all, only glob: String = "") async throws -> [FileHits] {
        var out = [FileHits]()
        for try await one in try await grep(query, in: scope, only: Glob(glob)) { out.append(one) }
        return out
    }
}

@Suite struct GrepTests {
    private func desk() async throws -> Desk {
        try await Desk([
            "第2节.md": "春茶一两\n春茶二两\n", "第10节.md": "无\n春茶\n", "茶/绿茶.md": "第一行\r\n喝春茶，再喝春茶。\r\n", "茶/1.yaml": "name: 春茶\n",
            "归档/旧.md": "春茶\n", "站点/package.json": "{}", "站点/node_modules/b/README.md": "春茶\n",
        ])
    }

    @Test func 照树里的顺序说得出哪一行哪一个字() async throws {
        let desk = try await desk()
        let all = try await desk.library.every(Query("春茶"), only: "!归档/**")
        #expect(all.map(\.path) == ["茶/1.yaml", "茶/绿茶.md", "第2节.md", "第10节.md"])
        #expect(all[0].hits == [.init(range: 6..<8, line: 1, column: 7, text: "name: 春茶", marks: [6..<8])])
        #expect(all[1].hits.map(\.line) == [2, 2] && all[1].hits.map(\.column) == [2, 7])
        #expect(all[1].hits.map(\.text) == ["喝春茶，再喝春茶。", "喝春茶，再喝春茶。"] && all[1].hits.map(\.marks) == [[1..<3], [6..<8]])
        #expect(all[1].hits.map(\.range) == [6..<8, 11..<13])
        #expect(all[1].doc == (try await desk.card("茶/绿茶.md").id) && all[0].doc == nil)
        #expect(all[2].hits.map(\.line) == [1, 2])
    }

    @Test func 只在说好的地方找() async throws {
        let desk = try await desk()
        func paths(_ scope: Scope, _ glob: String = "") async throws -> [String] { try await desk.library.every(Query("春茶"), in: scope, only: glob).map(\.path).sorted() }
        #expect(try await paths(.folder("茶", in: desk.place)) == ["茶/1.yaml", "茶/绿茶.md"])
        #expect(try await paths(.place(desk.place), "*.yaml") == ["茶/1.yaml"])
        // 依赖和产物平时不找，指明了在那里面才找。
        #expect(try await paths(.folder("站点", in: desk.place)).isEmpty)
        #expect(try await paths(.folder("站点/node_modules", in: desk.place)) == ["站点/node_modules/b/README.md"])
        let away = Scratch()
        try away.put("外面的春茶\n", "外.md")
        let (loose, green) = (try await desk.library.open(file: away.file("外.md")), try await desk.card("茶/绿茶.md"))
        let open = try await desk.library.every(Query("春茶"), in: .docs([loose.id, green.id, loose.id, UUID()]))
        #expect(open.map(\.path) == ["外.md", "茶/绿茶.md"] && open.map(\.doc) == [loose.id, green.id])
        await #expect(throws: Trouble.self) { try await desk.library.every(Query("茶"), in: .place(UUID())) }
        await #expect(throws: Trouble.self) { try await desk.library.every(Query("(", isRegex: true)) }
    }

    @Test func 长的一行只留前后一段() async throws {
        let long = String(repeating: "字", count: 300) + "针" + String(repeating: "𠮷", count: 100)
        let desk = try await Desk(["长.md": "短\n" + long + "\n"])
        let hit = try #require(try await desk.library.every(Query("针")).first?.hits.first)
        #expect(hit.text == "…" + String(repeating: "字", count: 120) + "针" + String(repeating: "𠮷", count: 60) + "…")
        #expect(hit.marks == [121..<122] && hit.column == 301 && hit.line == 2)
        let lines = try #require(try await desk.library.every(Query("短\n字")).first?.hits.first)
        #expect(lines.text == "短" && lines.marks == [0..<1] && lines.range == 0..<3)
    }

    @Test func 不是文字的不找没下载的说一声() async throws {
        let desk = try await Desk(["a.md": "春茶\n", ".b.txt.icloud": "", "说明": "春茶\n"])
        try desk.folder.put(Data([0]) + Data("春茶".utf8), "c.bin")
        try desk.folder.put(Data("春茶".utf8), "d.png")
        try desk.folder.put(Data([0x61, 0xFF, 0x62]), "e.txt")
        try await desk.library.refresh(desk.place)
        let all = try await desk.library.every(Query("春茶"))
        #expect(all.filter { !$0.hits.isEmpty }.map(\.path).sorted() == ["a.md", "说明"])
        #expect(all.filter { $0.skipped != nil }.map(\.path) == ["b.txt", "e.txt"])
        #expect(all.first { $0.path == "b.txt" }?.skipped == "还没下载到这台设备上")
    }

    @Test func 账号块里的不给看() async throws {
        let desk = try await Desk(["a.md": "春茶\n\n```server\npassword: 春茶\n```\n\n春茶\n"])
        #expect(try await desk.library.every(Query("春茶")).first?.hits.map(\.line) == [1, 7])
    }

    @Test func 取一点找一点停下来接着找() async throws {
        let desk = try await Desk(Dictionary(uniqueKeysWithValues: (0..<400).map { ("\($0).md", "春茶 \($0)\n") }))
        var stream = try await desk.library.grep(Query("春茶")).makeAsyncIterator()
        for at in 0..<100 { #expect(try await stream.next()?.path == "\(at).md") }
        // 停着的时候变了的，接着找看得到。
        try desk.folder.put("没有了\n", "399.md")
        var rest = 0
        while try await stream.next() != nil { rest += 1 }
        #expect(rest == 299)
    }

    @Test func 随时停得下来() async throws {
        let desk = try await Desk()
        // 这一个找完要好几秒。
        try desk.folder.put(String(repeating: "a", count: 200_000), "a.txt")
        try await desk.library.refresh(desk.place)
        let work = Task { try await desk.library.every(Query("(a+)+b", isRegex: true)) }
        try await Task.sleep(for: .milliseconds(100))
        let used = await ContinuousClock().measure {
            work.cancel()
            _ = try? await work.value
        }
        #expect(used < .seconds(3))
    }

    @Test func 刚打开应用名单不全也找得全() async throws {
        let desk = try await desk()
        let again = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        #expect(try await again.every(Query("春茶")).count == 5)
    }

    /// 约定是发行方式编译、一万个文件 50 MB 一秒，界限放宽到三倍。平常只跑五百个。
    @Test func 一万个文件很快找完() async throws {
        #if DEBUG
        let (count, limit) = (500, Duration.seconds(3))
        #else
        let (count, limit) = (10_000, Duration.seconds(3))
        #endif
        let folder = Scratch(), home = Scratch()
        let line = "春夏秋冬风花雪月，山水云雨 tea and wine，书画琴棋诗歌日记周报会议项目计划总结。\n"
        let body = String(repeating: line, count: 5_000 / line.utf8.count)
        for at in 0..<count { try folder.put("# 第 \(at) 篇\n" + body + (at % 100 == 0 ? "Needle 针\n" : ""), "\(at % 50)/第\(at)篇.md") }
        let library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere())
        let place = try await library.addFolder(folder.url, name: nil).id
        try await library.refresh(place)
        for query in [Query("needle"), Query("针", isCaseSensitive: true), Query("needle", isWholeWord: true), Query("n[e]+dle", isRegex: true), Query("茶")] {
            // 约定只管照字面找。正则是系统的，慢一些，另给一倍。
            let limit = query.isRegex ? limit * 2 : limit
            var best = Duration.seconds(100), found = 0
            // 别的测试同时在抢处理器，取最快的一次。
            for _ in 0..<3 where best > limit / 3 {
                let start = ContinuousClock.now
                found = try await library.every(query).count
                best = min(best, ContinuousClock.now - start)
            }
            if ProcessInfo.processInfo.environment["MEASURE"] != nil { print("用时 \(count) 个文件找“\(query.words)”：\(best)，\(found) 个文件") }
            #expect(found == (query.words == "茶" ? 0 : count / 100) && best < limit, "\(query.words)")
        }
    }
}

@Suite struct ReplaceTests {
    @Test func 换掉留旧的能撤销() async throws {
        let files = ["一.md": "春茶、春茶\n", "二.txt": "春茶\r\n", "三.md": "黄酒\n"]
        let desk = try await Desk(files)
        let one = try await desk.library.open(desk.card("一.md").id), events = desk.library.events()
        let found = try await desk.library.every(Query("春茶"))
        let report = await desk.library.replace(found, for: Query("春茶"), with: "绿茶（新）")
        #expect(report.count == 3 && report.skipped.isEmpty && report.changed.map(\.path).sorted() == ["一.md", "二.txt"].sorted())
        #expect(desk.folder.all() == ["一.md": "绿茶（新）、绿茶（新）\n", "二.txt": "绿茶（新）\r\n", "三.md": "黄酒\n"])
        for await event in events where event == .incoming(doc: one.card.id) { break }
        #expect(try await desk.library.search("绿茶").count == 1)
        for file in report.changed { #expect(try await desk.library.history(of: #require(file.doc)).map(\.text) == [files[file.path]]) }
        let back = await desk.library.undo(report)
        #expect(back.count == 3 && desk.folder.all() == files)
        // 撤销也能撤销，就是重做。
        #expect(await desk.library.undo(back).count == 3)
        #expect(desk.folder.text("二.txt") == "绿茶（新）\r\n")
    }

    @Test func 正则里的组() async throws {
        let desk = try await Desk(["a.txt": "2026-12-23, 2027-01-02\n"])
        let query = Query(#"(\d+)-(\d+)-(\d+)"#, isRegex: true), found = try await desk.library.every(query)
        #expect(found[0].hits.map { $0.replaced(for: query, with: "$3/$2") } == ["23/12", "02/01"])
        let report = await desk.library.replace(found, for: query, with: "$3/$2\\t$1")
        #expect(desk.folder.text("a.txt") == "23/12\t2026, 02/01\t2027\n")
        _ = await desk.library.undo(report)
        #expect(desk.folder.text("a.txt") == "2026-12-23, 2027-01-02\n")
    }

    @Test func 去掉的不换后来改过的跳过() async throws {
        let desk = try await Desk(["a.md": "茶 茶 茶\n", "b.md": "茶\n", "c.md": "茶\n", "d.md": "茶\n"])
        var found = try await desk.library.every(Query("茶"))
        found[0].hits.remove(at: 1)
        try desk.folder.put("前面多了字 茶\n", "b.md")
        try desk.folder.put("茶，后面多了字\n", "c.md")
        try FileManager.default.removeItem(at: desk.folder.file("d.md"))
        let report = await desk.library.replace(found, for: Query("茶"), with: "酒")
        #expect(report.changed.map(\.path) == ["a.md", "c.md"] && report.count == 3)
        #expect(report.skipped.map(\.path) == ["b.md", "d.md"] && report.skipped.first?.why == "后来又改过")
        #expect(desk.folder.all() == ["a.md": "酒 茶 酒\n", "b.md": "前面多了字 茶\n", "c.md": "酒，后面多了字\n"])
        // 撤销以前又改过的那一个不动它。
        try await desk.edit("c.md", "又写了\n")
        let back = await desk.library.undo(report)
        #expect(back.changed.map(\.path) == ["a.md"] && back.skipped.map(\.path) == ["c.md"] && back.skipped.first?.why == "后来又改过")
        #expect(desk.folder.text("a.md") == "茶 茶 茶\n" && desk.folder.text("c.md") == "又写了\n")
    }

    @Test func 不能动的说为什么() async throws {
        let desk = try await Desk(["a.md": "茶\n", "b.txt": "茶\n"])
        try desk.folder.put(Data([0xB2, 0xE8, 0xD2, 0xB6, 0xC4, 0xE3, 0xBA, 0xC3]), "旧.txt")
        try await desk.library.refresh(desk.place)
        let found = try await desk.library.every(Query("茶"))
        #expect(found.count == 3)
        let opened = try await desk.library.open(path: "b.txt", in: desk.place)
        try await desk.library.rescue(Rescue(opened.card, text: "没存进去\n", base: opened.text, version: opened.version))
        // 老编码里放不下的字，不悄悄换编码。
        let report = await desk.library.replace(found, for: Query("茶"), with: "\u{E5E5}")
        #expect(report.changed.map(\.path) == ["a.md"] && report.skipped.first { $0.path == "b.txt" }?.why == "还有没存进去的字")
        #expect(report.skipped.first { $0.path == "旧.txt" }?.why.contains("GB18030") == true)
        try await desk.library.setReadOnly(true, place: desk.place)
        let locked = await desk.library.undo(report)
        #expect(locked.changed.isEmpty && locked.skipped.first?.why == "“资料”设成了只看不改")
    }

    @Test func 改过名以后还撤销得了() async throws {
        let desk = try await Desk(["a.md": "茶\n"])
        let report = await desk.library.replace(try await desk.library.every(Query("茶")), for: Query("茶"), with: "酒")
        _ = try await desk.library.move(path: "a.md", to: "b.md", in: desk.place)
        #expect(await desk.library.undo(report).changed.map(\.path) == ["b.md"])
        #expect(desk.folder.text("b.md") == "茶\n")
    }

    @Test func 直接打开的文件也能换() async throws {
        let desk = try await Desk(), away = Scratch()
        try away.put("茶\n", "外.txt")
        let card = try await desk.library.open(file: away.file("外.txt")), opened = try await desk.library.open(card.id)
        let report = await desk.library.replace(try await desk.library.every(Query("茶"), in: .docs([card.id])), for: Query("茶"), with: "酒")
        #expect(away.text("外.txt") == "酒\n" && report.count == 1)
        #expect(try await desk.library.history(of: card.id).map(\.text) == [opened.text])
        _ = await desk.library.undo(report)
        #expect(away.text("外.txt") == "茶\n")
    }
}

@Suite struct RetagTests {
    private struct Case: Decodable {
        var name, old, new: String
        var text, out: String?
        var isInvalid: Bool?
    }

    @Test func 几端一样的用例() throws {
        for one in try cases("retag.json", "old new text out isInvalid", as: Case.self) {
            if one.isInvalid == true {
                #expect(throws: Trouble.self, "\(one.name)") { try Retag(one.old, to: one.new) }
                continue
            }
            let text = one.text ?? "", edits = try Retag(one.old, to: one.new).edits(in: text)
            #expect(try Edits.apply(edits, to: text) == one.out ?? text, "\(one.name)")
        }
    }

    @Test func 全库一起改还能撤销() async throws {
        let files = ["a.md": "#项目 #项目/甲\n", "b.md": "---\ntags: [项目]\n---\n", "c.md": "`#项目`\n", "d.md": "#茶\n"]
        let desk = try await Desk(files)
        let report = try await desk.library.rename(tag: "项目", to: "工程")
        #expect(report.count == 3 && report.changed.map(\.path).sorted() == ["a.md", "b.md"] && report.skipped.isEmpty)
        #expect(desk.folder.text("a.md") == "#工程 #工程/甲\n" && desk.folder.text("b.md") == "---\ntags: [工程]\n---\n" && desk.folder.text("c.md") == files["c.md"])
        #expect(Set(try await desk.library.tags().map(\.name)) == ["工程", "工程/甲", "茶"])
        #expect(await desk.library.undo(report).count == 3)
        #expect(desk.folder.all() == files)
        await #expect(throws: Trouble.self) { try await desk.library.rename(tag: "项目", to: "两 个") }
    }
}
