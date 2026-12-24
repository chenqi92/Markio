import Foundation
import Testing
@testable import MarkioLibrary

/// 一个小资料库从头用到尾：找、顺着链接走、改名、勾待办、扔掉再放回来。每一步都看磁盘上的字节。
struct CorpusTests {
    static let files: [String: String] = [
        "首页.md": "# 首页\n\n[[项目/周报#决定]]\n\n[行动](项目/周报.md#决定)\n\n- [ ] 整理书单 #工作/本周\n",
        "项目/周报.md": """
            ---
            aliases: [春季复盘]
            ---
            # 周报

            ## 决定

            𠮷 e\u{301} 会议：**松针航线**，保留两个空格\u{20}\u{20}
            下一行

            | 项目 | 状态 |
            | --- | --- |
            | 样稿 | 草拟 |

            ```swift
            let id = 7 // [[项目/周报]]
            ```

            """,
        "归档/周报.md": "# 周报\n\n## 决定\n\n去年版本 #归档\n",
        "项目/只读样本.md": "# 保护区\n\n```server\nname: 虚构示例\npassword: FICTIONALHIDDEN7391\n```\n",
        ".隐藏/周报.md": "松针航线\n",
        "node_modules/示例.md": "松针航线\n",
    ]

    private func start() async throws -> (Library, Place.ID, Scratch) {
        let folder = Scratch()
        for (path, text) in Self.files { try folder.put(text, path) }
        let library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: Nowhere())
        let place = try await library.addFolder(folder.url, name: nil).id
        try await library.refresh(place)
        return (library, place, folder)
    }

    private func grepped(_ library: Library, _ words: String) async throws -> [String] {
        var out: [String] = []
        for try await one in try await library.grep(.init(words)) where !one.hits.isEmpty { out.append(one.path) }
        return out
    }

    @Test func 找得准不该看见的看不见() async throws {
        let (library, _, folder) = try await start()
        for words in ["松针航线", "春季复盘", "松", "松针", "航线 会议"] { #expect(try await library.search(words).map(\.card.path) == ["项目/周报.md"], "\(words)") }
        #expect(try await grepped(library, "松针航线") == ["项目/周报.md"])
        #expect(try await library.search("FICTIONALHIDDEN7391").isEmpty)
        #expect(try await grepped(library, "FICTIONALHIDDEN7391").isEmpty)
        for card in try await library.docs() { #expect(!card.excerpt.contains("FICTIONAL")) }
        // 看了一圈，一个字节都没动。
        for (path, text) in Self.files { #expect(folder.text(path) == text, "\(path)") }
    }

    @Test func 改了名两种链接都跟着走别的不动() async throws {
        let (library, place, folder) = try await start(), docs = try await library.docs()
        let home = try #require(docs.first { $0.path == "首页.md" }), report = try #require(docs.first { $0.path == "项目/周报.md" })
        for target in ["项目/周报", "项目/周报.md"] { #expect(try await library.follow(target, from: home.id).map(\.id) == [report.id]) }
        #expect(try await library.move(report.id, to: "项目/春季周报.md") == 1)
        let now = try #require(folder.text("首页.md"))
        #expect(now == "# 首页\n\n[[项目/春季周报#决定]]\n\n[行动](项目/春季周报.md#决定)\n\n- [ ] 整理书单 #工作/本周\n")
        for target in ["项目/春季周报", "项目/春季周报.md"] { #expect(try await library.follow(target, from: home.id).map(\.id) == [report.id]) }
        // 代码里写的不是链接，留着原样；同名的另一篇一个字节都不变。
        #expect(folder.text("项目/春季周报.md") == Self.files["项目/周报.md"])
        #expect(folder.text("归档/周报.md") == Self.files["归档/周报.md"])
        #expect(folder.text("项目/周报.md") == nil)
        // 从反向链接回到首页，落在写着它的那两处。
        try await library.refresh(place)
        let back = try await library.backlinks(to: report.id), text = now as NSString
        #expect(back.map(\.card.path) == ["首页.md", "首页.md"])
        for one in back { #expect(text.substring(with: NSRange(try #require(one.range))).contains("春季周报")) }
        let archive = try #require(try await library.docs().first { $0.path == "归档/周报.md" })
        #expect(try await library.backlinks(to: archive.id).isEmpty)
    }

    @Test func 勾一条只动一个字节扔了还能放回来() async throws {
        let (library, place, folder) = try await start()
        let todo = try #require(try await library.todos().first)
        #expect(try await library.todos().count == 1)
        let opened = try await library.open(todo.card.id), text = NSMutableString(string: opened.text)
        #expect(text.substring(with: NSRange(location: todo.mark, length: 1)) == " ")
        text.replaceCharacters(in: NSRange(location: todo.mark, length: 1), with: "x")
        _ = try await library.save(todo.card.id, text: text as String, from: opened.version)
        let (old, new) = (Array(Self.files["首页.md"]!.utf8), Array(try #require(folder.text("首页.md")).utf8))
        #expect(old.count == new.count && zip(old, new).filter { $0 != $1 }.map(\.1) == [UInt8(ascii: "x")])
        #expect(try await library.todos().isEmpty)
        let report = try #require(try await library.docs().first { $0.path == "项目/周报.md" })
        try await library.trash(report.id)
        #expect(folder.text("项目/周报.md") == nil)
        #expect(try await library.search("松针航线").isEmpty)
        try await library.restore(try #require(await library.binned().first))
        try await library.refresh(place)
        #expect(folder.text("项目/周报.md") == Self.files["项目/周报.md"])
        #expect(try await library.search("松针航线").map(\.card.path) == ["项目/周报.md"])
    }

    /// 多少条都到得了，勾掉最后一条，别的都还在。
    @Test(arguments: [199, 200, 201]) func 待办有多少列多少(_ count: Int) async throws {
        let folder = Scratch(), library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: Nowhere())
        try folder.put("# 一篇里很多\n\n" + (0..<count / 2).map { "- [ ] 甲\($0)\n" }.joined(), "甲.md")
        for at in 0..<count - count / 2 { try folder.put("- [ ] 乙\(at)\n- [x] 做完的\(at)\n", "乙/\(at).md") }
        let place = try await library.addFolder(folder.url, name: nil).id
        try await library.refresh(place)
        let all = try await library.todos()
        #expect(all.count == count && Set(all.map(\.id)).count == count)
        #expect(Set(all.map(\.text)) == Set((0..<count / 2).map { "甲\($0)" } + (0..<count - count / 2).map { "乙\($0)" }))
        let last = try #require(all.last), opened = try await library.open(last.card.id), text = NSMutableString(string: opened.text)
        text.replaceCharacters(in: NSRange(location: last.mark, length: 1), with: "x")
        _ = try await library.save(last.card.id, text: text as String, from: opened.version)
        #expect(Set(try await library.todos().map(\.text)) == Set(all.map(\.text)).subtracting([last.text]))
    }
}
