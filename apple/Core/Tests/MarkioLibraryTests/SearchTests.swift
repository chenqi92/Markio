import Foundation
import Testing
@testable import MarkioLibrary

@Suite struct SearchTests {
    private func found(_ desk: Desk, _ query: String) async throws -> [String] { try await desk.library.search(query).map(\.card.path) }

    @Test(arguments: ["中", "文", "索", "中文", "检索", "文检索", "中文检索", "Swift", "swift", "SWIFT", "ｓｗｉｆｔ", "sw", "2026", "２０２６", "cafe", "Café", "第3章", "한국"])
    func 一个字两个字大小写全角都找得到(_ query: String) async throws {
        let desk = try await Desk(["甲.md": "说说中文检索。Swift 写的，2026 年的 café，第3章 한국어", "乙.md": "别的 bookmark 2025"])
        let hits = try await desk.library.search(query)
        #expect(hits.map(\.card.path) == ["甲.md"])
        let marked = hits.flatMap { hit in hit.marks.map { (hit.snippet as NSString).substring(with: NSRange($0)) } }
        #expect(!marked.isEmpty && marked.allSatisfy { Fold.same(Fold($0), Fold(query)) }, "标出来的是 \(marked)")
    }

    @Test func 连着的两段不算一个词() async throws {
        let desk = try await Desk(["甲.md": "天气好热\n\n水开了", "乙.md": "热水"])
        #expect(try await found(desk, "热水") == ["乙.md"])
        #expect(try await found(desk, "水热") == [])
    }

    @Test func 几个词都要有而且可以隔得很远() async throws {
        let desk = try await Desk(["甲.md": "春天喝茶\n\n一段\n\n又一段\n\n冬天喝酒", "乙.md": "春天喝茶", "丙.md": "冬天喝酒"])
        #expect(try await found(desk, "春茶 冬酒") == [])
        #expect(try await found(desk, "春天  酒") == ["甲.md"])
        #expect(try await found(desk, "　喝　茶") == found(desk, "喝 茶"))
    }

    @Test func 名字对得上的排在前面() async throws {
        let desk = try await Desk([
            "正文里很多.md": String(repeating: "茶叶很好，茶叶很香。\n\n", count: 60), "茶叶.md": "没有提到", "有标题.md": "# 说茶叶\n\n正文",
            "有别名.md": "---\naliases: [茶叶笔记]\n---\n正文",
        ])
        let paths = try await found(desk, "茶叶")
        #expect(paths.count == 4 && paths.last == "正文里很多.md", "\(paths)")
        let only = try #require(try await desk.library.search("茶叶").first { $0.card.path == "茶叶.md" })
        #expect(only.range == nil && only.marks.isEmpty)
    }

    @Test func 命中的位置对得上原文() async throws {
        let text = "# 标题\n\n😀 前面有表情。\n\n- 买**茶叶**一斤\n"
        let desk = try await Desk(["甲.md": text])
        let hit = try #require(try await desk.library.search("茶叶一").first)
        #expect((hit.snippet as NSString).substring(with: NSRange(try #require(hit.marks.first))) == "茶叶一")
        #expect((text as NSString).substring(with: NSRange(try #require(hit.range))).contains("**茶叶**一斤"))
    }

    @Test func 长段落只截命中的前后() async throws {
        let desk = try await Desk(["甲.md": String(repeating: "一二三四五😀", count: 200) + "目标" + String(repeating: "六七八九十", count: 200)])
        let hit = try #require(try await desk.library.search("目标").first)
        #expect(hit.snippet.count < 200)
        #expect(hit.marks.map { (hit.snippet as NSString).substring(with: NSRange($0)) } == ["目标"])
        #expect(!hit.snippet.contains("\u{fffd}"))
    }

    @Test func 账号块搜不到也不在摘要里() async throws {
        let secret = "```server\nname: 家里的机器\nhost: nas.example\nuser: chen\npassword: qiaokeli2026\n```"
        let desk = try await Desk(["机器.md": "# 机器\n\n\(secret)\n\n别的话\n"])
        for word in ["qiaokeli2026", "nas", "chen", "家里"] { #expect(try await found(desk, word) == [], "\(word)") }
        #expect(try await found(desk, "别的话") == ["机器.md"])
        #expect(try await desk.card("机器.md").excerpt == "别的话")
        // 索引和目录的文件里也没有。
        for name in ["index.sqlite", "index.sqlite-wal", "catalog.sqlite", "catalog.sqlite-wal"] {
            let bytes = (try? Data(contentsOf: desk.home.file(name))) ?? Data()
            #expect(bytes.range(of: Data("qiaokeli".utf8)) == nil, "\(name)")
        }
    }

    @Test func 改了删了马上跟着变() async throws {
        let desk = try await Desk(["甲.md": "春茶"])
        try await desk.edit("甲.md", "秋茶")
        #expect(try await found(desk, "春") == [])
        #expect(try await found(desk, "秋") == ["甲.md"])
        try await desk.library.trash(desk.card("甲.md").id)
        #expect(try await found(desk, "秋") == [])
        try await desk.library.restore("甲.md", in: desk.place)
        #expect(try await found(desk, "秋") == ["甲.md"])
        try desk.folder.put("冬茶", "甲.md")
        try await desk.library.refresh(desk.place)
        #expect(try await found(desk, "冬") == ["甲.md"])
    }

    @Test func 反向链接看真的指到谁() async throws {
        let desk = try await Desk([
            "周报.md": "", "周报总结.md": "", "旧/周报.md": "", "甲.md": "见[[周报]]", "乙.md": "见[[周报总结]]", "旧/丙.md": "见[[周报]]",
            "丁.md": "见 [那篇](旧/周报.md) 和 [[旧/周报]]", "戊.md": "周报两个字",
        ])
        func links(_ path: String) async throws -> [String] { try await desk.library.backlinks(to: desk.card(path).id).map(\.card.path).sorted() }
        #expect(try await links("周报.md") == ["甲.md"])
        #expect(try await links("旧/周报.md") == ["丁.md", "丁.md", "旧/丙.md"].sorted())
        #expect(try await links("周报总结.md") == ["乙.md"])
        let hit = try #require(try await desk.library.backlinks(to: desk.card("周报总结.md").id).first)
        #expect(hit.snippet == "见周报总结" && hit.marks == [1..<5] && hit.range == 1..<9, "\(hit)")
    }

    @Test func 标签算上一级的() async throws {
        let desk = try await Desk(["甲.md": "#工作/周报 今天", "乙.md": "#工作 和 #Swift", "丙.md": "#工作室 #swift", "丁.md": "#工作/周报 #工作/会议"])
        let counts = Dictionary(uniqueKeysWithValues: try await desk.library.tags().map { ($0.name.lowercased(), $0.count) })
        #expect(counts == ["工作": 3, "工作/周报": 2, "工作/会议": 1, "工作室": 1, "swift": 2])
        #expect(Set(try await desk.library.docs(tagged: "工作").map(\.path)) == ["甲.md", "乙.md", "丁.md"])
        #expect(Set(try await desk.library.docs(tagged: "#SWIFT").map(\.path)) == ["乙.md", "丙.md"])
    }

    @Test func 待办从索引里来() async throws {
        let text = "😀\n\n- [ ] 买茶\n- [x] 买酒\n- [ ] 泡茶\n"
        let desk = try await Desk(["甲.md": text])
        let todos = try await desk.library.todos()
        #expect(todos.map(\.text) == ["买茶", "泡茶"])
        #expect(todos.allSatisfy { (text as NSString).substring(with: NSRange(location: $0.mark - 1, length: 3)) == "[ ]" })
        #expect(try await desk.library.todos(limit: 1).count == 1)
    }

    @Test func 索引坏了自己重建不影响读写() async throws {
        let desk = try await Desk(["甲.md": "春茶", "乙.md": "黄酒"])
        #expect(try await found(desk, "春茶") == ["甲.md"])
        let size = try Data(contentsOf: desk.home.file("index.sqlite")).count
        for name in ["index.sqlite", "index.sqlite-wal"] {
            guard let handle = try? FileHandle(forWritingTo: desk.home.file(name)) else { continue }
            try handle.write(contentsOf: Data(repeating: 0x5a, count: max(size, 200_000)))
            try handle.close()
        }
        try await desk.edit("甲.md", "秋茶")
        #expect(desk.folder.text("甲.md") == "秋茶")
        #expect(try await desk.library.docs().count == 2)
        _ = try? await desk.library.search("茶")
        try await desk.library.refresh(desk.place)
        #expect(try await found(desk, "秋茶") == ["甲.md"])
        #expect(try await found(desk, "黄酒") == ["乙.md"])
        #expect(try await found(desk, "春茶") == [])
        // 坏着的时候关掉，下次打开也一样。
        try desk.home.put(Data(repeating: 0x5a, count: 200_000), "index.sqlite")
        let again = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        try await again.refresh(desk.place)
        #expect(try await again.search("秋茶").map(\.card.path) == ["甲.md"])
    }

    @Test func 索引文件换成别的东西也打得开() async throws {
        let home = Scratch(), folder = Scratch()
        try folder.put("春茶", "甲.md")
        try home.put("这不是数据库", "index.sqlite")
        let library = try Library(home: home.url, device: "书房", secrets: Secrets())
        let place = try await library.addFolder(folder.url, name: nil)
        try await library.refresh(place.id)
        #expect(try await library.search("春").count == 1)
    }
}
