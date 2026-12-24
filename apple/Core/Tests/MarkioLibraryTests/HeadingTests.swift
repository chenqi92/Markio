import Foundation
import MarkioText
import Testing
@testable import MarkioLibrary

/// 标题换了说法，指着它的链接一起换：先看，再改，能撤销，别人改过的不盖。
struct HeadingTests {
    private func start(_ files: [String: String]) async throws -> (Library, Scratch, [String: DocID], Place.ID) {
        let folder = Scratch(), library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: Nowhere())
        for (path, text) in files { try folder.put(text, path) }
        let place = try await library.addFolder(folder.url, name: nil).id
        try await library.refresh(place)
        return (library, folder, Dictionary(uniqueKeysWithValues: try await library.docs().map { ($0.path, $0.id) }), place)
    }

    private static let files = [
        "茶.md": "# 茶\n\n## 水温\n\n见 [[#水温]]\n",
        "笔记.md": "甲\n[[茶#水温]] [乙](茶.md#水温)\n",
        "旧/茶.md": "# 茶\n\n## 水温\n\n[[#水温]]\n",
        "别的.md": "[[茶#茶]] `[[茶#水温]]`\n",
    ]

    @Test func 先看再改一次撤销() async throws {
        let (library, folder, ids, _) = try await start(Self.files), tea = try #require(ids["茶.md"])
        let plan = try await library.retitling(tea, heading: 1, to: "冲泡的水温")
        #expect(plan.files.map(\.path) == ["茶.md", "笔记.md"] && plan.links == 3 && plan.left.isEmpty)
        #expect(plan.files[0].lines.map(\.isHeading) == [true, false])
        #expect(plan.files[1].lines.map(\.hit.line) == [2, 2] && plan.files[1].lines.map(\.new) == ["冲泡的水温", "冲泡的水温"])
        // 只是看，一个字节都没动。
        for (path, text) in Self.files { #expect(folder.text(path) == text) }
        let report = await library.retitle(plan)
        #expect(report.changed.map(\.path) == ["茶.md", "笔记.md"] && report.skipped.isEmpty && report.count == 4)
        #expect(folder.text("茶.md") == "# 茶\n\n## 冲泡的水温\n\n见 [[#冲泡的水温]]\n")
        #expect(folder.text("笔记.md") == "甲\n[[茶#冲泡的水温]] [乙](茶.md#冲泡的水温)\n")
        #expect(folder.text("旧/茶.md") == Self.files["旧/茶.md"] && folder.text("别的.md") == Self.files["别的.md"])
        let back = await library.undo(report)
        #expect(back.skipped.isEmpty)
        for (path, text) in Self.files { #expect(folder.text(path) == text, "\(path)") }
        _ = await library.undo(back)
        #expect(folder.text("笔记.md") == "甲\n[[茶#冲泡的水温]] [乙](茶.md#冲泡的水温)\n")
    }

    /// 在正文里直接改了标题，存好以后再来问。
    @Test func 已经改好的标题也问得到() async throws {
        let (library, folder, ids, _) = try await start(Self.files), tea = try #require(ids["茶.md"])
        let opened = try await library.open(tea), before = analyze(opened.text).headings
        _ = try await library.save(tea, text: opened.text.replacingOccurrences(of: "## 水温", with: "## 热水"), from: opened.version)
        let plan = try await library.retitling(tea, was: before)
        #expect(plan.links == 3 && !plan.files.flatMap(\.lines).contains(where: \.isHeading))
        _ = await library.retitle(plan, leaving: [plan.files[1].lines[1].id])
        #expect(folder.text("笔记.md") == "甲\n[[茶#热水]] [乙](茶.md#水温)\n")
        // 改了两个标题，或者删了一个，认不出谁是谁。
        let now = try await library.open(tea)
        _ = try await library.save(tea, text: "# 茶叶\n\n## 冷水\n", from: now.version)
        #expect(try await library.retitling(tea, was: analyze(now.text).headings).files.isEmpty)
    }

    @Test func 看过以后又变了的不动() async throws {
        let (library, folder, ids, _) = try await start(Self.files), tea = try #require(ids["茶.md"])
        var plan = try await library.retitling(tea, heading: 1, to: "热水")
        try folder.put("别人写的\n[[茶#水温]]\n", "笔记.md")
        var report = await library.retitle(plan)
        #expect(report.changed.map(\.path) == ["茶.md"] && report.skipped.map(\.path) == ["笔记.md"])
        #expect(folder.text("笔记.md") == "别人写的\n[[茶#水温]]\n")
        // 标题在的那一篇变了，别的也一处都不动。
        _ = await library.undo(report)
        plan = try await library.retitling(tea, heading: 1, to: "热水")
        try folder.put("# 茶\n\n别人写的\n\n## 水温\n", "茶.md")
        report = await library.retitle(plan)
        #expect(report.changed.isEmpty && report.skipped.map(\.path) == ["茶.md"])
        #expect(folder.text("笔记.md") == "别人写的\n[[茶#水温]]\n")
        // 撤销的时候，后来又改过的留着。
        plan = try await library.retitling(tea, heading: 1, to: "热水")
        report = await library.retitle(plan)
        try folder.put("后来写的 [[茶#热水]]\n", "笔记.md")
        let back = await library.undo(report)
        #expect(back.skipped.map(\.path) == ["笔记.md"] && folder.text("笔记.md") == "后来写的 [[茶#热水]]\n")
    }

    @Test func 编码和换行都照旧() async throws {
        let (library, folder, ids, place) = try await start(["茶.md": "# 水温\n"]), tea = try #require(ids["茶.md"])
        let old = "甲\r\n[[茶#水温]]\n乙", new = "甲\r\n[[茶#热水]]\n乙"
        for (at, encoding) in [TextCodec.Encoding.utf8, .utf8BOM, .utf16LE, .utf16BE, .gb18030].enumerated() { try folder.put(TextCodec.encode(old, as: encoding), "\(at).md") }
        try await library.refresh(place)
        let report = await library.retitle(try await library.retitling(tea, heading: 0, to: "热水"))
        #expect(report.changed.count == 6 && report.skipped.isEmpty)
        for (at, encoding) in [TextCodec.Encoding.utf8, .utf8BOM, .utf16LE, .utf16BE, .gb18030].enumerated() {
            #expect(try Data(contentsOf: folder.file("\(at).md")) == TextCodec.encode(new, as: encoding), "\(encoding)")
        }
    }

    @Test func 只看不改的不给改() async throws {
        let (library, folder, ids, place) = try await start(Self.files), tea = try #require(ids["茶.md"])
        try await library.setReadOnly(true, place: place)
        await #expect(throws: Trouble.self) { try await library.retitling(tea, heading: 1, to: "热水") }
        #expect(folder.text("茶.md") == Self.files["茶.md"])
    }
}
