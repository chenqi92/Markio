import Foundation
import Testing
@testable import MarkioLibrary
@testable import MarkioText

@Suite struct 第四节点资料库测试 {
    private func scratchDir() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appending(path: "markio-n4-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    @Test func 目录库升级覆盖旧库与断在中间与升级两次() throws {
        let dir = try scratchDir()
        defer { try? FileManager.default.removeItem(at: dir) }

        // 1. 旧第 1 版 catalog.sqlite：只有旧的 12 列，写有一篇文档和一篇文字文件
        let v1File = dir.appending(path: "v1/catalog.sqlite")
        let docId = UUID()
        let placeId = UUID()
        do {
            let legacy = try Database.precious(v1File, layout: 1, schema: """
            CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                               aliases TEXT, modified REAL, opened REAL, gone REAL)
            """)
            try legacy.run(
                "INSERT INTO docs VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                docId, placeId, "茶/龙井.md", "12-100", "h1", "龙井茶", "春茶明前", 42, "西湖龙井", 1000.0, 1200.0, String?.none
            )
            legacy.close()
        }

        // 用新版 Catalog 打开旧库 -> 自动升级到第 2 版，旧数据一字不丢
        do {
            let upgraded = try Catalog(v1File)
            let card = try #require(upgraded.card(docId))
            #expect(card.name == "龙井茶")
            #expect(card.words == 42)
            #expect(card.order == nil)
            #expect(card.isPinned == false)
            #expect(card.color == nil)
        }

        // 2. 升级两次：已经升到第 2 版的库再次打开（且再次执行迁移函数）无错且数据完整
        do {
            let reopened = try Catalog(v1File)
            let card = try #require(reopened.card(docId))
            #expect(card.name == "龙井茶")
            #expect(card.path == "茶/龙井.md")
        }

        // 3. 断在升级中间：`docs` 已经加上了前两列（`sort_order`、`pinned`），但 `user_version` 仍停留在 1
        let halfFile = dir.appending(path: "half/catalog.sqlite")
        do {
            let partial = try Database.precious(halfFile, layout: 1, schema: """
            CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                               aliases TEXT, modified REAL, opened REAL, gone REAL,
                               sort_order INTEGER, pinned INTEGER NOT NULL DEFAULT 0)
            """)
            try partial.run(
                "INSERT INTO docs VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                docId, placeId, "茶/岩茶.md", "20-200", "h2", "岩茶", "武夷水仙", 88, "", 2000.0, Double?.none, Double?.none, 30, 1
            )
            partial.close()
        }
        do {
            let recovered = try Catalog(halfFile)
            let card = try #require(recovered.card(docId))
            #expect(card.name == "岩茶")
            #expect(card.order == 30)
            #expect(card.isPinned == true)
            #expect(card.color == nil)
        }
    }

    @Test func 章节号排序与置顶与隔10最小重排() {
        let place = UUID()
        func makeCard(_ name: String, path: String, order: Int? = nil, pinned: Bool = false) -> DocCard {
            DocCard(id: UUID(), place: place, path: path, name: name, excerpt: "", modified: .now, order: order, isPinned: pinned)
        }
        let c1 = makeCard("第二章 水", path: "书/第二章 水.md")
        let c2 = makeCard("第十章 火", path: "书/第十章 火.md")
        let c3 = makeCard("第九章 木", path: "书/第九章 木.md")
        let pin = makeCard("序言", path: "书/序言.md", pinned: true)

        let byName = ChapterOrder.sort([c2, c1, c3, pin], mode: .name)
        #expect(byName.map(\.name) == ["序言", "第二章 水", "第九章 木", "第十章 火"])

        // 已有 10、20、30，把 30 拖到 10 和 20 中间 -> 只改被拖动那一篇为 15，10 和 20 不动！
        let a = makeCard("甲", path: "甲.md", order: 10)
        let b = makeCard("乙", path: "乙.md", order: 20)
        let c = makeCard("丙", path: "丙.md", order: 30)
        let updates = ChapterOrder.minimalOrderUpdates(current: [a, b, c], movedId: c.id, toIndex: 1)
        #expect(updates.count == 1)
        #expect(updates.first?.id == c.id)
        #expect(updates.first?.order == 15)
    }

    @Test func 嵌入最多套三层且遇环即停() {
        let docs: [String: String] = [
            "甲.md": "开头\n![[乙#一节]]",
            "乙.md": "# 一节\n乙的话 ![[丙]]\n# 二节\n不该带进来",
            "丙.md": "丙的话 ![[丁]]",
            "丁.md": "第四层不展开 ![[甲]]",
            "环.md": "自己 ![[环]]",
        ]
        let catalog = Links.Catalog(Array(docs.keys))
        let embeds = EmbedResolver.resolveEmbeds(in: docs["甲.md"]!, fromPath: "甲.md", catalog: catalog) { docs[$0] }
        #expect(embeds.count == 1)
        let first = embeds.values.first!
        #expect(first.path == "乙.md")
        #expect(first.body.contains("乙的话"))
        #expect(!first.body.contains("不该带进来"))
        #expect(first.nested.count == 1) // 第二层：丙
        #expect(first.nested[0].path == "丙.md")
        #expect(first.nested[0].nested.count == 1) // 第三层：丁
        #expect(first.nested[0].nested[0].path == "丁.md")
        #expect(first.nested[0].nested[0].nested.isEmpty) // 第四层截止

        let selfLoop = EmbedResolver.resolveEmbeds(in: docs["环.md"]!, fromPath: "环.md", catalog: catalog) { docs[$0] }
        #expect(selfLoop.isEmpty)
    }

    @Test func 附件盘点包含嵌入与HTML与正在写的草稿() {
        let nodes = [
            FileNode("记.md", .doc),
            FileNode("附件/一.png", .picture, size: 120),
            FileNode("附件/二.png", .picture, size: 240),
            FileNode("附件/三.png", .picture, size: 360),
            FileNode("附件/孤儿.pdf", .other, size: 500),
        ]
        let saved: [String: String] = [
            "记.md": "![[附件/一.png]]\n<img src=\"附件/二.png\">",
        ]
        // `三.png` 只在还没落盘的编辑器草稿里引用，不能算成“没用到”！
        let drafts: [String: String] = [
            "记.md": "![[附件/一.png]]\n<img src=\"附件/二.png\">\n![](附件/三.png)",
        ]
        let usages = AttachmentAudit.scan(files: nodes, docTexts: saved, openDrafts: drafts)
        let unused = usages.filter(\.isUnused).map(\.path)
        #expect(unused == ["附件/孤儿.pdf"])
    }

    @Test func 字数统计与公众号内联样式拷贝() {
        let stats = TextStats.of("春茶 2026，好喝！\n\n第二段 Swift 语言。")
        #expect(stats.words == 11)
        #expect(stats.paragraphs == 2)
        #expect(stats.punctuation >= 3)
        #expect(stats.readingMinutes == 1)

        let wechat = CopyFormat.render(.wechat, markdown: "## 春茶\n\n喝茶有益。")
        #expect(wechat.contains("<h2 style=\""))
        #expect(wechat.contains("<p style=\""))
        #expect(!wechat.lowercased().contains("purple"))
    }

    @Test func 跨来源搬移先写好核对再把原件进回收站() async throws {
        let desk = try await Desk(["茶.md": "![茶](附件/茶.png)\n正文"])
        let dir = try scratchDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let dstDir = dir.appending(path: "dst")
        try FileManager.default.createDirectory(at: dstDir, withIntermediateDirectories: true)
        try desk.folder.put(Data([0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]), "附件/茶.png")

        let lib = desk.library
        let p1 = desk.place
        let p2 = try await lib.addFolder(dstDir, name: "第二处")
        try await lib.refresh(p1)
        try await lib.refresh(p2.id)

        let doc = try #require(try await lib.docs(in: p1).first)
        let moved = try await lib.moveAcrossPlaces(doc.id, to: p2.id, folder: "文集")
        #expect(moved.place == p2.id)
        #expect(moved.path == "文集/茶.md")
        #expect(FileManager.default.fileExists(atPath: dstDir.appending(path: "文集/茶.md").path))
        #expect(FileManager.default.fileExists(atPath: dstDir.appending(path: "文集/附件/茶.png").path))
        // 原来源里的已进入回收站，不在原处了
        #expect(desk.folder.text("茶.md") == nil)
        let binned = await lib.binned()
        #expect(binned.contains { $0.place == p1 && $0.path == "茶.md" })
    }
}
