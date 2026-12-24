import Foundation
import Testing
@testable import MarkioLibrary

@Suite struct FileTreeTests {
    private struct Case: Decodable {
        var name: String
        var files, folders: [String]?
        var modified: [String: Double]?
        var order: FileTree.Order?
        var extras: Bool?
        var tree: [String: [String]]?
        var kinds: [String: FileNode.Kind.RawValue]?
    }

    private func shown(_ nodes: [FileNode]) -> [String] { nodes.map { $0.kind == .folder ? $0.name + "/" : $0.name } }

    /// 不经过磁盘，直接把名单交给目录。
    private func catalog(_ files: [String], _ folders: [String] = [], modified: [String: Double] = [:], at place: Place.ID, in home: Scratch) throws -> Catalog {
        var listing = Folder.Listing()
        listing.items = files.map { Folder.Item(path: $0, size: 1, stamp: "1", modified: Date(timeIntervalSince1970: modified[$0] ?? 0)) }
        var known = Set(folders)
        for var path in files {
            while case let above = Paths.folder(path), !above.isEmpty { (path, _) = (above, known.insert(above)) }
        }
        listing.folders = Array(known)
        let catalog = try Catalog(home.file("目录.sqlite"))
        _ = catalog.settle(listing, in: place)
        return catalog
    }

    @Test func 几端一样的用例() throws {
        for one in try cases("tree.json", "files folders modified order extras tree kinds", as: Case.self) {
            for (name, kind) in one.kinds ?? [:] { #expect(FileNode.Kind(file: name).rawValue == kind, "\(one.name)：\(name)") }
            guard let want = one.tree else { continue }
            let (home, place) = (Scratch(), UUID())
            let tree = try catalog(one.files ?? [], one.folders ?? [], modified: one.modified ?? [:], at: place, in: home).tree(in: place)
            for (folder, names) in want { #expect(shown(tree.children(of: folder, order: one.order ?? .name, showsExtras: one.extras ?? false)) == names, "\(one.name)：\(folder)") }
        }
    }

    /// 约定里 5 万个文件 0.3 秒是发行方式编译的，界限放宽到三倍；平常的方式编译慢得多，只跑五千个。
    @Test func 五万个文件也很快摆出来() throws {
        #if DEBUG
        let (count, limit) = (5_000, Duration.seconds(3))
        #else
        let (count, limit) = (50_000, Duration.milliseconds(900))
        #endif
        let (home, place) = (Scratch(), UUID())
        let files = (0..<count).map { "第\($0 * 100 / count)组/第\($0 * 500 / count)册/第\($0)篇.\($0 % 7 == 0 ? "png" : "md")" }
        let catalog = try Catalog(home.file("目录.sqlite"))
        var listing = Folder.Listing()
        listing.items = files.map { Folder.Item(path: $0, size: 1, stamp: "1", modified: .distantPast) }
        listing.folders = Array(Set(files.map(Paths.folder)).union(files.map { Paths.folder(Paths.folder($0)) }))
        let used = ContinuousClock().measure {
            _ = catalog.settle(listing, in: place)
            let tree = catalog.tree(in: place)
            #expect(tree.children().count == 100)
            #expect(tree.children(of: "第7组").count == 5)
        }
        catalog.look(at: place)
        let again = ContinuousClock().measure {
            #expect(!catalog.settle(listing, in: place).isNew)
            #expect(catalog.tree(in: place).children().first?.name == "第0组")
        }
        listing.items[1].size = 2
        catalog.look(at: place)
        let one = ContinuousClock().measure {
            #expect(catalog.settle(listing, in: place).isNew)
            #expect(catalog.tree(in: place).children().count == 100)
        }
        if ProcessInfo.processInfo.environment["MEASURE"] != nil { print("用时 \(count) 个文件：摆好 \(used)，没变再来一遍 \(again)，变了一个 \(one)") }
        #expect(used < limit && again < limit && one < limit)
    }

    @Test func 打开就有磁盘上的全部() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n", "茶/配置.yaml": "a: 1\n", "水.md": "清\n", ".藏着/一.md": "x"])
        try desk.folder.put(Data([9]), "茶/附件/叶.png")
        try desk.folder.put(Data([9]), "图/叶.png")
        try FileManager.default.createDirectory(at: desk.folder.file("空的"), withIntermediateDirectories: true)
        try await desk.library.refresh(desk.place)
        let tree = try await desk.library.tree(of: desk.place)
        #expect(!tree.isPartial)
        #expect(Set(shown(tree.children())) == ["茶/", "空的/", "水"])
        #expect(Set(shown(tree.children(showsExtras: true))) == ["茶/", "空的/", "图/", "水"])
        #expect(Set(shown(tree.children(of: "茶"))) == ["绿茶", "配置.yaml"])
        #expect(tree.node(at: "茶/绿茶.md")?.doc == (try await desk.card("茶/绿茶.md").id))
        #expect(tree.node(at: "茶/配置.yaml")?.kind == .text && tree.node(at: "茶/配置.yaml")?.size == 5)
        #expect(tree.node(at: ".藏着") == nil)
        #expect(tree.files(under: "茶").map(\.path).sorted() == ["茶/绿茶.md", "茶/配置.yaml", "茶/附件/叶.png"].sorted())
        await #expect(throws: Trouble.self) { try await desk.library.tree(of: UUID()) }
    }

    @Test func 刚打开应用先给记得的再补全() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n", "茶/配置.yaml": "a: 1\n"])
        let again = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        let events = again.events()
        let first = try await again.tree(of: desk.place)
        #expect(first.isPartial)
        #expect(shown(first.children(of: "茶")) == ["绿茶"])
        // 没人叫它看，它自己去看一遍，看完说一声。
        for await event in events where event == .docs(place: desk.place) { if try await !again.tree(of: desk.place).isPartial { break } }
        #expect(try await Set(shown(again.tree(of: desk.place).children(of: "茶"))) == ["绿茶", "配置.yaml"])
    }

    @Test func 应用里动过的马上在树里() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n"])
        let (library, place) = (desk.library, desk.place)
        func names(_ folder: String) async throws -> [String] { shown(try await library.tree(of: place).children(of: folder, showsExtras: true)).sorted() }
        let new = try await library.create(in: place, folder: "茶/新", name: "白茶", text: "白\n")
        _ = try await library.attach(Data([1]), name: "叶.png", folder: "茶/附件", in: place)
        #expect(try await names("茶") == ["新/", "绿茶", "附件/"].sorted())
        #expect(try await library.tree(of: place).node(at: "茶/新/白茶.md")?.doc == new.id)
        _ = try await library.move(new.id, to: "茶/白茶.md")
        #expect(try await names("茶") == ["新/", "白茶", "绿茶", "附件/"].sorted())
        try await library.trash(new.id)
        try await library.trash(path: "茶/附件/叶.png", in: place)
        #expect(try await names("茶") == ["新/", "绿茶", "附件/"].sorted())
        // 再看一遍磁盘，还是这个样子。
        try await library.refresh(place)
        #expect(try await names("茶") == ["新/", "绿茶", "附件/"].sorted())
    }

    @Test func 依赖和产物在树里不在书架() async throws {
        let desk = try await Desk(["站点/package.json": "{}", "站点/说明.md": "一", "站点/node_modules/b/README.md": "依赖"])
        let tree = try await desk.library.tree(of: desk.place)
        #expect(tree.node(at: "站点/node_modules/b/README.md")?.kind == .doc)
        #expect(tree.node(at: "站点/node_modules/b/README.md")?.doc == nil)
        #expect(try await desk.paths() == ["站点/说明.md"])
        // 照样打得开，打开了也不进书架。
        let opened = try await desk.library.open(path: "站点/node_modules/b/README.md", in: desk.place)
        #expect(opened.text == "依赖" && opened.card.isDoc)
        try await desk.library.refresh(desk.place)
        #expect(try await desk.paths() == ["站点/说明.md"])
        #expect(try await desk.library.search("依赖").isEmpty)
    }
}

/// 哪一层的文件夹都一样管。
@Suite struct FolderMoveTests {
    private func folders(_ desk: Desk, _ path: String) -> Bool { Folder(desk.folder.url).isFolder(path) }

    @Test func 哪一层都能新建() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n"])
        #expect(try await desk.library.makeFolder(path: "茶/云南/古树", in: desk.place) == "茶/云南/古树")
        #expect(folders(desk, "茶/云南/古树"))
        #expect(try await desk.library.tree(of: desk.place).children(of: "茶/云南").map(\.name) == ["古树"])
        // 已经有的、只差大小写的，都算撞名。
        await #expect(throws: Trouble.self) { try await desk.library.makeFolder(path: "茶/云南", in: desk.place) }
        _ = try await desk.library.makeFolder(path: "茶/Tea", in: desk.place)
        await #expect(throws: Trouble(.exists, "已经有一个叫“tea”的了")) { try await desk.library.makeFolder(path: "茶/tea", in: desk.place) }
        await #expect(throws: Trouble.self) { try await desk.library.makeFolder(path: "茶/绿茶.md", in: desk.place) }
        await #expect(throws: Trouble.self) { try await desk.library.makeFolder(path: "../外面", in: desk.place) }
    }

    @Test func 里面一层改名编号历史链接都还在() async throws {
        let desk = try await Desk([
            "茶/云南/普洱.md": "见 [滇红](滇红.md)、[水](../../水.md)\n", "茶/云南/滇红.md": "红\n", "茶/云南/表.csv": "a,b\n",
            "水.md": "[普](茶/云南/普洱.md)、[表](茶/云南/表.csv)、[[普洱]]\n",
        ])
        let id = try await desk.card("茶/云南/普洱.md").id, table = try await desk.library.open(path: "茶/云南/表.csv", in: desk.place)
        try await desk.edit("茶/云南/普洱.md", "见 [滇红](滇红.md)、[水](../../水.md)。\n")
        _ = try await desk.library.save(table.card.id, text: "a,c\n", from: table.version)
        #expect(try await desk.library.moveFolder("茶/云南", to: "茶/滇", in: desk.place) == "茶/滇")
        #expect(desk.folder.text("水.md") == "[普](茶/滇/普洱.md)、[表](茶/滇/表.csv)、[[普洱]]\n")
        #expect(desk.folder.text("茶/滇/普洱.md") == "见 [滇红](滇红.md)、[水](../../水.md)。\n")
        for _ in 0..<2 {
            #expect(try await desk.card("茶/滇/普洱.md").id == id)
            #expect(try await desk.library.history(of: id).count == 1)
            let again = try await desk.library.open(path: "茶/滇/表.csv", in: desk.place)
            #expect(again.card.id == table.card.id && again.text == "a,c\n")
            #expect(try await desk.library.history(of: table.card.id).map(\.text) == ["a,b\n"])
            #expect(try await desk.library.tree(of: desk.place).node(at: "茶/云南") == nil)
            try await desk.library.refresh(desk.place)
        }
    }

    @Test func 挪到别的文件夹里面相对的链接也对() async throws {
        let desk = try await Desk([
            "茶/云南/普洱.md": "见 [滇红](滇红.md)、[水](../../水.md)、[绿](../绿茶.md)\n", "茶/云南/滇红.md": "红\n", "茶/绿茶.md": "[普](云南/普洱.md)\n", "水.md": "清\n",
            "酒/黄酒.md": "甜\n",
        ])
        try await desk.library.moveFolder("茶/云南", to: "酒/各地/云南", in: desk.place)
        #expect(desk.folder.text("酒/各地/云南/普洱.md") == "见 [滇红](滇红.md)、[水](../../../水.md)、[绿](../../../茶/绿茶.md)\n")
        #expect(desk.folder.text("茶/绿茶.md") == "[普](../酒/各地/云南/普洱.md)\n")
        // 挪到最外层。
        try await desk.library.moveFolder("酒/各地/云南", to: "云南", in: desk.place)
        #expect(desk.folder.text("云南/普洱.md") == "见 [滇红](滇红.md)、[水](../水.md)、[绿](../茶/绿茶.md)\n")
        #expect(desk.folder.text("茶/绿茶.md") == "[普](../云南/普洱.md)\n")
    }

    @Test func 不能挪进自己里面也不能盖掉别人() async throws {
        let desk = try await Desk(["茶/云南/普洱.md": "熟\n", "茶/安徽/祁红.md": "香\n"])
        for goal in ["茶/云南/里面", "茶/云南/云南/深"] {
            await #expect(throws: Trouble(.invalidName, "不能把“云南”放进它自己里面")) { try await desk.library.moveFolder("茶/云南", to: goal, in: desk.place) }
        }
        await #expect(throws: Trouble(.exists, "已经有一个叫“安徽”的了")) { try await desk.library.moveFolder("茶/云南", to: "茶/安徽", in: desk.place) }
        await #expect(throws: Trouble.self) { try await desk.library.moveFolder("茶/没有", to: "茶/有", in: desk.place) }
        // 那里只有个空文件夹的，正好用它。
        _ = try await desk.library.makeFolder(path: "茶/空", in: desk.place)
        try await desk.library.moveFolder("茶/安徽", to: "茶/空", in: desk.place)
        try await desk.library.moveFolder("茶/空", to: "茶/安徽", in: desk.place)
        // 名字开头一样的不是里面。
        try await desk.library.moveFolder("茶/云南", to: "茶/云南茶", in: desk.place)
        #expect(desk.folder.all() == ["茶/云南茶/普洱.md": "熟\n", "茶/安徽/祁红.md": "香\n"])
    }

    @Test func 只改大小写也行() async throws {
        let desk = try await Desk(["茶/tea/a.md": "一\n", "b.md": "[a](茶/tea/a.md)\n"])
        let id = try await desk.card("茶/tea/a.md").id
        try await desk.library.moveFolder("茶/tea", to: "茶/Tea", in: desk.place)
        #expect(desk.folder.all() == ["茶/Tea/a.md": "一\n", "b.md": "[a](茶/Tea/a.md)\n"])
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("茶/Tea/a.md").id == id)
    }

    @Test func 只看不改的动不了() async throws {
        let desk = try await Desk(["茶/云南/普洱.md": "熟\n"])
        try await desk.library.setReadOnly(true, place: desk.place)
        let readOnly = { (work: @Sendable () async throws -> Void) async in
            do { try await work() } catch let trouble as Trouble { return trouble.code == .readOnly } catch {}
            return false
        }
        #expect(await readOnly { _ = try await desk.library.makeFolder(path: "茶/新", in: desk.place) })
        #expect(await readOnly { try await desk.library.moveFolder("茶/云南", to: "云南", in: desk.place) })
        #expect(await readOnly { try await desk.library.trashFolder("茶/云南", in: desk.place) })
        #expect(await readOnly { _ = try await desk.library.duplicate(path: "茶/云南/普洱.md", in: desk.place) })
        #expect(desk.folder.all() == ["茶/云南/普洱.md": "熟\n"])
    }

    @Test func 里面一层扔掉都能还原() async throws {
        let desk = try await Desk(["茶/云南/普洱.md": "熟\n", "茶/云南/表.csv": "a\n", "茶/绿茶.md": "嫩\n"])
        try desk.folder.put(Data([9]), "茶/云南/附件/叶.png")
        _ = try await desk.library.makeFolder(path: "茶/云南/空", in: desk.place)
        try await desk.library.refresh(desk.place)
        let id = try await desk.card("茶/云南/普洱.md").id
        try await desk.library.trashFolder("茶/云南", in: desk.place)
        #expect(try await desk.paths() == ["茶/绿茶.md"])
        #expect(!folders(desk, "茶/云南") && folders(desk, "茶"))
        #expect(try await desk.library.tree(of: desk.place).children(of: "茶", showsExtras: true).map(\.name) == ["绿茶"])
        for one in await desk.library.binned() { try await desk.library.restore(one) }
        #expect(desk.folder.all().keys.sorted() == ["茶/云南/普洱.md", "茶/云南/表.csv", "茶/云南/附件/叶.png", "茶/绿茶.md"].sorted())
        #expect(try await desk.card("茶/云南/普洱.md").id == id)
    }

    @Test func 藏着东西的文件夹不替人删() async throws {
        let desk = try await Desk(["茶/云南/普洱.md": "熟\n", "茶/云南/.git/config": "别动\n"])
        await #expect(throws: Trouble.self) { try await desk.library.trashFolder("茶/云南", in: desk.place) }
        #expect(desk.folder.text("茶/云南/.git/config") == "别动\n")
        #expect(try await desk.paths().isEmpty)
        #expect(try await desk.library.tree(of: desk.place).node(at: "茶/云南")?.kind == .folder)
    }
}
