import Foundation
import Testing
@testable import MarkioLibrary

/// 一个来源、一处资料库，用完就删。
struct Desk {
    let home = Scratch()
    let folder = Scratch()
    let library: Library
    let place: Place.ID

    init(_ files: [String: String] = [:]) async throws {
        for (path, text) in files { try folder.put(text, path) }
        library = try Library(home: home.url, device: "书房", secrets: Secrets())
        place = try await library.addFolder(folder.url, name: "资料").id
        try await library.refresh(place)
    }

    func card(_ path: String) async throws -> DocCard {
        try #require(try await library.docs().first { $0.path == path }, "没有 \(path)")
    }

    func paths() async throws -> [String] { try await library.docs().map(\.path).sorted() }

    /// 打开、改、存，像编辑器那样。
    func edit(_ path: String, _ text: String) async throws {
        let id = try await card(path).id
        let version = try await library.open(id).version
        guard case .written = try await library.save(id, text: text, from: version) else { throw Trouble(.other, "没存进去") }
    }
}

@Test func 拿第一句当题目的开头不说两遍() {
    let card = { (name: String, excerpt: String) in DocCard(id: UUID(), place: UUID(), path: "记.md", name: name, excerpt: excerpt, modified: .now).lead }
    #expect(card("买点番茄回来", "买点番茄回来。晚上做牛腩") == "晚上做牛腩")
    #expect(card("第一天到新都桥", "第一天到新都桥") == "")
    #expect(card("茶经", "茶者，南方之嘉木也") == "茶者，南方之嘉木也")
}

@Suite struct LibraryTests {
    @Test func 新建打开改存() async throws {
        let desk = try await Desk()
        let card = try await desk.library.create(in: desk.place, folder: "日记", name: "十二月", text: "# 冬至\n\n吃饺子。\n")
        #expect(card.path == "日记/十二月.md")
        #expect(card.name == "冬至")
        #expect(card.excerpt == "吃饺子。")
        let opened = try await desk.library.open(card.id)
        #expect(opened.text == "# 冬至\n\n吃饺子。\n")
        guard case let .written(version) = try await desk.library.save(card.id, text: "# 冬至\n\n吃汤圆。\n", from: opened.version) else {
            Issue.record("没存进去")
            return
        }
        #expect(desk.folder.text("日记/十二月.md") == "# 冬至\n\n吃汤圆。\n")
        #expect(try await desk.library.open(card.id).version == version)
        #expect(try await desk.library.card(card.id).excerpt == "吃汤圆。")
        #expect(try await desk.library.card(card.id).opened != nil)
        #expect(try await desk.library.history(of: card.id).map(\.text) == ["# 冬至\n\n吃饺子。\n"])
    }

    @Test func 直接打开的文件不留痕迹() async throws {
        let (home, away) = (Scratch(), Scratch())
        try away.put("# 说明\n\n![图](图.png)\n", "说明.md")
        try away.put(Data([1, 2]), "图.png")
        let library = try Library(home: home.url, device: "书房", secrets: Secrets())
        let card = try await library.open(file: away.file("说明.md"))
        #expect(card.name == "说明")
        #expect(try await library.docs().isEmpty)
        let opened = try await library.open(card.id)
        guard case let .written(version) = try await library.save(card.id, text: "# 说明\n\n改过\n", from: opened.version) else {
            Issue.record("没存进去")
            return
        }
        #expect(away.text("说明.md") == "# 说明\n\n改过\n")
        #expect(try await library.history(of: card.id).map(\.text) == [opened.text])
        #expect(try await library.locate("图.png", from: card.id) == "图.png")
        #expect(try await library.read("图.png", in: card.place) == Data([1, 2]))
        #expect(try FileManager.default.contentsOfDirectory(atPath: away.url.path).sorted() == ["图.png", "说明.md"])
        // 别的软件改过，不盖掉。
        try away.put("别处写的\n", "说明.md")
        #expect(try await library.save(card.id, text: "我写的\n", from: version) == .changedOnDisk(text: "别处写的\n", version: Folder.version(Data("别处写的\n".utf8))))
        // 再打开还是同一篇，以前的版本还在。关掉应用也记得。
        #expect(try await library.open(file: away.file("说明.md")).id == card.id)
        let again = try Library(home: home.url, device: "书房", secrets: Secrets())
        #expect(await again.recentFiles == [RecentFile(id: card.id, name: "说明")])
        #expect(try await again.open(card.id).text == "别处写的\n")
        #expect(await again.find(away.file("说明.md")) == nil)
    }

    @Test func 来源里的文件认得是哪一篇() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n"])
        let id = try await desk.card("茶/绿茶.md").id
        #expect(await desk.library.find(desk.folder.file("茶/绿茶.md")) == id)
        try desk.folder.put("新来的\n", "茶/白茶.md")
        #expect(await desk.library.find(desk.folder.file("茶/白茶.md")) != nil)
    }

    @Test func 文集改名里外的链接都还对() async throws {
        let desk = try await Desk([
            "茶/绿茶.md": "看 [白茶](白茶.md)、[[白茶]]、[[茶/白茶]]、[水](../水.md)\n\n![](附件/叶.png)\n", "茶/白茶.md": "白\n",
            "水.md": "[绿](茶/绿茶.md)、[[绿茶]]、![](茶/附件/叶.png)\n",
        ])
        try desk.folder.put(Data([9]), "茶/附件/叶.png")
        try await desk.library.refresh(desk.place)
        let id = try await desk.card("茶/绿茶.md").id
        try await desk.library.renameFolder("茶", to: "好茶", in: desk.place)
        #expect(try await desk.paths() == ["好茶/白茶.md", "好茶/绿茶.md", "水.md"].sorted())
        #expect(try await desk.card("好茶/绿茶.md").id == id)
        #expect(desk.folder.text("好茶/绿茶.md") == "看 [白茶](白茶.md)、[[白茶]]、[[好茶/白茶]]、[水](../水.md)\n\n![](附件/叶.png)\n")
        #expect(desk.folder.text("水.md") == "[绿](好茶/绿茶.md)、[[绿茶]]、![](好茶/附件/叶.png)\n")
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("好茶/绿茶.md").id == id)
        await #expect(throws: Trouble.self) { try await desk.library.makeFolder("好茶", in: desk.place) }
    }

    @Test func 文集整个删掉还能还原() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n", "水.md": "清\n"])
        try desk.folder.put(Data([9]), "茶/附件/叶.png")
        try await desk.library.refresh(desk.place)
        try await desk.library.trashFolder("茶", in: desk.place)
        #expect(try await desk.paths() == ["水.md"])
        #expect(!FileManager.default.fileExists(atPath: desk.folder.file("茶").path))
        for one in await desk.library.binned() { try await desk.library.restore(one) }
        #expect(desk.folder.all().keys.sorted() == ["水.md", "茶/绿茶.md", "茶/附件/叶.png"].sorted())
    }

    @Test func 空的文集也在() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n"])
        #expect(try await desk.library.makeFolder("旅行", in: desk.place) == "旅行")
        #expect(await desk.library.emptyFolders(in: desk.place) == ["旅行"])
        _ = try await desk.library.create(in: desk.place, folder: "旅行", name: "京都", text: "寺")
        #expect(await desk.library.emptyFolders(in: desk.place).isEmpty)
    }

    @Test func 撞名自动编号() async throws {
        let desk = try await Desk()
        for _ in 0..<3 { _ = try await desk.library.create(in: desk.place, folder: "", name: "未命名", text: "") }
        #expect(Set(try await desk.paths()) == ["未命名 2.md", "未命名 3.md", "未命名.md"])
        #expect(Set(try await desk.library.docs().map(\.id)).count == 3)
    }

    @Test func 没起名字的离开时收拾好() async throws {
        let desk = try await Desk(["买菜.md": "旧的"])
        func write(_ text: String) async throws -> DocID {
            let card = try await desk.library.create(in: desk.place, folder: "", name: "未命名", text: "")
            if !text.isEmpty { try await desk.edit(card.path, text) }
            try await desk.library.tidy(card.id)
            return card.id
        }
        _ = try await write("")
        #expect(try await desk.paths() == ["买菜.md"])
        #expect(try await desk.library.trashed(in: desk.place).isEmpty)
        let id = try await write("\n买菜\n记得带袋子。")
        #expect(try await desk.library.card(id).path == "买菜 2.md")
        _ = try await write("# 冬至：吃/什么\n\n饺子")
        _ = try await write("- 先温杯。再投茶")
        _ = try await write("```\nlet a = 1\n```")
        #expect(Set(try await desk.paths()) == ["买菜.md", "买菜 2.md", "冬至：吃 什么.md", "先温杯.md", "未命名.md"])

        // 起过名字的不动；写过又清空的也留着。
        let own = try await desk.card("先温杯.md").id
        try await desk.edit("先温杯.md", "")
        try await desk.library.tidy(own)
        try await desk.edit("未命名.md", " \n")
        try await desk.library.tidy(try await desk.card("未命名.md").id)
        #expect(try await desk.paths().count == 5)
    }

    @Test func 磁盘上已经变了就不盖() async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        let id = try await desk.card("茶.md").id
        let version = try await desk.library.open(id).version
        try desk.folder.put("别处写的", "茶.md")
        let result = try await desk.library.save(id, text: "我写的", from: version)
        #expect(result == .changedOnDisk(text: "别处写的", version: Folder.version(Data("别处写的".utf8))))
        #expect(desk.folder.text("茶.md") == "别处写的")
    }

    @Test func 原来是什么编码还是什么编码() async throws {
        let desk = try await Desk()
        let old = Data([0xff, 0xfe]) + "春茶\r\n".data(using: .utf16LittleEndian)!
        try desk.folder.put(old, "茶.md")
        try await desk.library.refresh(desk.place)
        try await desk.edit("茶.md", "秋茶\r\n")
        #expect(try Data(contentsOf: desk.folder.file("茶.md")) == Data([0xff, 0xfe]) + "秋茶\r\n".data(using: .utf16LittleEndian)!)
        #expect(try await desk.library.search("秋茶").count == 1)
    }

    @Test func 开着的时候被别处改了名还存得回去() async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        let id = try await desk.card("茶.md").id
        let version = try await desk.library.open(id).version
        try FileManager.default.moveItem(at: desk.folder.file("茶.md"), to: desk.folder.file("春天的茶.md"))
        guard case .written = try await desk.library.save(id, text: "春茶一两", from: version) else { Issue.record("没存进去"); return }
        #expect(desk.folder.all() == ["春天的茶.md": "春茶一两"])
        #expect(try await desk.library.card(id).path == "春天的茶.md")
    }

    @Test func 开着的时候被别处删了就重新写一份() async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        let id = try await desk.card("茶.md").id
        let version = try await desk.library.open(id).version
        try FileManager.default.removeItem(at: desk.folder.file("茶.md"))
        try await desk.library.refresh(desk.place)
        #expect(try await desk.paths() == [])
        guard case .written = try await desk.library.save(id, text: "春茶一两", from: version) else { Issue.record("没存进去"); return }
        #expect(desk.folder.text("茶.md") == "春茶一两")
        #expect(try await desk.library.card(id).path == "茶.md")
    }

    @Test func 刚扔掉的还有几个字没存就跟进回收站() async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        let id = try await desk.card("茶.md").id
        let version = try await desk.library.open(id).version
        try await desk.library.trash(id)
        _ = try await desk.library.save(id, text: "春茶一两", from: version)
        #expect(desk.folder.all() == [:])
        #expect(try await desk.library.trashed(in: desk.place).count == 2)
    }

    @Test func 外面改名挪地方还是同一篇() async throws {
        let desk = try await Desk(["茶.md": "春茶", "酒.md": "黄酒"])
        let (tea, wine) = (try await desk.card("茶.md").id, try await desk.card("酒.md").id)
        try FileManager.default.createDirectory(at: desk.folder.file("喝的"), withIntermediateDirectories: true)
        try FileManager.default.moveItem(at: desk.folder.file("茶.md"), to: desk.folder.file("喝的/绿茶.md"))
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("喝的/绿茶.md").id == tea)
        #expect(try await desk.card("酒.md").id == wine)
        // 先不见了，过一会儿才在别处出现。
        try FileManager.default.moveItem(at: desk.folder.file("酒.md"), to: desk.home.file("酒.md"))
        try await desk.library.refresh(desk.place)
        #expect(try await desk.paths() == ["喝的/绿茶.md"])
        try FileManager.default.moveItem(at: desk.home.file("酒.md"), to: desk.folder.file("喝的/黄酒.md"))
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("喝的/黄酒.md").id == wine)
    }

    @Test func 重新打开应用还是那些编号() async throws {
        let desk = try await Desk(["茶.md": "春茶", "喝的/酒.md": "黄酒"])
        let before = try await desk.library.docs()
        let again = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        #expect(try await again.docs() == before)
        #expect(await again.places.map(\.name) == ["资料"])
        // 目录整个丢了，从位置算出来的还是一样。
        for name in ["catalog.sqlite", "catalog.sqlite-wal", "catalog.sqlite-shm", "index.sqlite"] { try? FileManager.default.removeItem(at: desk.home.file(name)) }
        let fresh = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        try await fresh.refresh(desk.place)
        #expect(Set(try await fresh.docs().map(\.id)) == Set(before.map(\.id)))
    }

    @Test func 改名时别处的链接跟着改() async throws {
        let desk = try await Desk([
            "笔记/茶.md": "看[目录](../目录.md)", "目录.md": "[[茶]]和[茶](笔记/茶.md)，还有[[茶叶]]", "茶叶.md": "不相干", "酒.md": "[[茶|喝这个]]",
        ])
        let id = try await desk.card("笔记/茶.md").id
        #expect(try await desk.library.move(id, to: "喝的/春天/绿茶.md") == 2)
        #expect(try await desk.card("喝的/春天/绿茶.md").id == id)
        let text = desk.folder.text("目录.md") ?? ""
        #expect(text.contains("[茶](喝的/春天/绿茶.md)，还有[[茶叶]]") && !text.contains("[[茶]]"))
        #expect(desk.folder.text("喝的/春天/绿茶.md") == "看[目录](../../目录.md)")
        #expect(desk.folder.text("酒.md")?.contains("绿茶|喝这个]]") == true)
        #expect(Set(try await desk.library.backlinks(to: id).map(\.card.path)) == ["目录.md", "酒.md"])
        #expect(try await desk.library.follow("绿茶", from: desk.card("酒.md").id).map(\.id) == [id])
    }

    @Test func 改名撞上别的就不动() async throws {
        let desk = try await Desk(["茶.md": "春茶", "酒.md": "黄酒"])
        let id = try await desk.card("茶.md").id
        await #expect(throws: Trouble.self) { try await desk.library.move(id, to: "酒.md") }
        #expect(desk.folder.all() == ["茶.md": "春茶", "酒.md": "黄酒"])
        #expect(try await desk.library.move(id, to: "茶.md") == 0)
        _ = try await desk.library.move(id, to: "喝的/x*y?.md")
        #expect(try await desk.library.card(id).path == "喝的/x y.md")
    }

    @Test func 回收站还原回来还是原来那一篇() async throws {
        let desk = try await Desk(["喝的/茶.md": "春茶"])
        let id = try await desk.card("喝的/茶.md").id
        try await desk.library.trash(id)
        #expect(try await desk.paths() == [])
        await #expect(throws: Trouble.self) { try await desk.library.card(id) }
        #expect(try await desk.library.trashed(in: desk.place).map(\.path) == ["喝的/茶.md"])
        try await desk.library.restore("喝的/茶.md", in: desk.place)
        #expect(try await desk.card("喝的/茶.md").id == id)
        try await desk.edit("喝的/茶.md", "春茶一两")
        #expect(desk.folder.text("喝的/茶.md") == "春茶一两")
    }

    /// 同一个位置扔过两次，挑哪一次就还哪一次。
    @Test func 回收站里挑一个放回去剩下的清空() async throws {
        let desk = try await Desk(["茶.md": "春茶", "图/杯.png": "杯"])
        for text in ["春茶", "# 秋茶二两"] {
            if text != "春茶" { _ = try await desk.library.create(in: desk.place, folder: "", name: "茶", text: text) }
            try await desk.library.trash(desk.card("茶.md").id)
        }
        try Folder(desk.folder.url).trash("图/杯.png", date: .now - 60)
        let all = await desk.library.binned()
        #expect(all.map(\.name) == ["秋茶二两", "茶", "杯.png"])
        #expect(all.map(\.folder) == ["", "", "图"])
        try await desk.library.restore(all[1])
        #expect(desk.folder.text("茶.md") == "春茶")
        #expect(await desk.library.binned() == [all[0], all[2]])
        await #expect(throws: Trouble.self) { try await desk.library.restore(all[1]) }

        try await desk.library.setReadOnly(true, place: desk.place)
        #expect(await desk.library.binned().isEmpty)
        try await desk.library.emptyBin()
        try await desk.library.setReadOnly(false, place: desk.place)
        #expect(await desk.library.binned().count == 2)
        try await desk.library.emptyBin()
        #expect(await desk.library.binned().isEmpty)
        #expect(desk.folder.all() == ["茶.md": "春茶"])
        try await desk.library.emptyBin()
    }

    @Test(arguments: [true, false]) func 合不上的两份选一份(_ keepCopy: Bool) async throws {
        let name = Library.clashName(for: "喝的/茶.md", device: "书房")
        let desk = try await Desk(["喝的/茶.md": "对面的", "喝的/\(name).md": "这边的"])
        let copy = try await desk.card("喝的/\(name).md"), original = try await desk.card("喝的/茶.md")
        #expect(copy.original == original.id)
        #expect(original.original == nil)
        try await desk.library.settle(copy: copy.id, keepCopy: keepCopy)
        #expect(desk.folder.all() == ["喝的/茶.md": keepCopy ? "这边的" : "对面的"])
        #expect(try await desk.library.docs().map(\.id) == [original.id])
        #expect(try await desk.library.trashed(in: desk.place).count == 1)
    }

    @Test func 只看不改的不让写() async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        let id = try await desk.card("茶.md").id
        try await desk.library.setReadOnly(true, place: desk.place)
        let version = try await desk.library.open(id).version
        await #expect(throws: Trouble.self) { try await desk.library.save(id, text: "改", from: version) }
        await #expect(throws: Trouble.self) { try await desk.library.trash(id) }
        await #expect(throws: Trouble.self) { try await desk.library.move(id, to: "酒.md") }
        await #expect(throws: Trouble.self) { try await desk.library.create(in: desk.place, folder: "", name: "新", text: "") }
        #expect(desk.folder.all() == ["茶.md": "春茶"])
        try await desk.library.setReadOnly(false, place: desk.place)
        try await desk.edit("茶.md", "秋茶")
    }

    @Test func 附件放进去读出来() async throws {
        let desk = try await Desk(["笔记/茶.md": "![](附件/图.png)"])
        let id = try await desk.card("笔记/茶.md").id
        let bytes = Data([0, 1, 2, 255])
        #expect(try await desk.library.attach(bytes, name: "图.png", folder: "笔记/附件", in: desk.place) == "笔记/附件/图.png")
        #expect(try await desk.library.attach(bytes, name: "图.png", folder: "笔记/附件", in: desk.place) == "笔记/附件/图 2.png")
        #expect(try await desk.library.locate("附件/图.png", from: id) == "笔记/附件/图.png")
        #expect(try await desk.library.locate("图 2.png", from: id) == "笔记/附件/图 2.png")
        #expect(try await desk.library.locate("没有.png", from: id) == nil)
        try await desk.library.write(Data([9]), to: "笔记/附件/图.png", in: desk.place)
        #expect(try await desk.library.read("笔记/附件/图.png", in: desk.place) == Data([9]))
        #expect(try await desk.paths() == ["笔记/茶.md"])
        await #expect(throws: Trouble.self) { try await desk.library.read("../外面.txt", in: desk.place) }
        await #expect(throws: Trouble.self) { try await desk.library.write(bytes, to: ".markio/x", in: desk.place) }
    }

    @Test func 断开以后文件都在再连上接着用() async throws {
        let home = Scratch()
        let library = try Library(home: home.url, device: "书房", secrets: Secrets())
        let place = try await library.addOwn(name: "随手记")
        let card = try await library.create(in: place.id, folder: "", name: "茶", text: "春茶")
        let folder = try #require(await library.folder(of: place.id))
        try await library.remove(place: place.id)
        #expect(await library.places.isEmpty)
        #expect(try await library.docs().isEmpty)
        #expect(try await library.search("春茶").isEmpty)
        #expect(FileManager.default.fileExists(atPath: folder.appending(path: "茶.md").path(percentEncoded: false)))
        let again = try await library.addOwn(name: "随手记")
        try await library.refresh(again.id)
        #expect(try await library.docs().map(\.id) == [card.id])
    }

    @Test func 来源名单坏了从文件夹找回来() async throws {
        let (home, files) = (Scratch(), Scratch())
        let first = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets())
        let place = try await first.addOwn(name: "随手记")
        _ = try await first.create(in: place.id, folder: "", name: "茶", text: "春茶")
        try files.put("不是应用建的", "用户自己的/甲.md")
        try home.put("{坏了", "places.json")
        let second = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets())
        #expect(await second.places.map(\.id) == [place.id])
        #expect(await second.places.map(\.name) == ["随手记"])
        #expect(try await second.docs().map(\.path) == ["茶.md"])
    }

    @Test func 自己建的来源就在看得见的地方() async throws {
        let (home, files) = (Scratch(), Scratch())
        try files.put("用户自己放的", "随手记/别动.md")
        let library = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets())
        func folder(_ name: String) async throws -> String? { try await library.folder(of: library.addOwn(name: name).id)?.lastPathComponent }
        #expect(try await folder("随手记") == "随手记 2")
        #expect(try await folder("随手记") == "随手记 3")
        #expect(try await folder("工作/2026: v1.2?") == "工作 2026 v1.2")
        #expect(try await folder("工作/2026: v1.2?") == "工作 2026 v1.2 2")
        #expect(try await folder("..") == "资料")
        #expect(await library.places.map(\.name) == ["随手记", "随手记", "工作/2026: v1.2?", "工作/2026: v1.2?", ".."])
        #expect(files.text("随手记/别动.md") == "用户自己放的")
    }

    @Test func 整个挪到别处再打开什么都在() async throws {
        let (old, new, server, secrets) = (Scratch(), Scratch(), FakeDAV(), Secrets())
        server.put("黄酒", "酒.md")
        func library(_ base: Scratch) throws -> Library {
            try Library(home: base.file("库"), files: base.file("文稿"), device: "书房", secrets: secrets, transport: server)
        }
        var first: Library? = try library(old)
        let own = try #require(try await first?.addOwn(name: "随手记")).id
        let far = try #require(try await first?.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码")).id
        let tea = try #require(try await first?.create(in: own, folder: "喝的", name: "茶", text: "春茶"))
        if let opened = try await first?.open(tea.id) { _ = try await first?.save(tea.id, text: "秋茶", from: opened.version) }
        let bin = try #require(try await first?.create(in: own, folder: "", name: "扔", text: "不要了"))
        try await first?.trash(bin.id)
        for place in [own, far] { try await first?.refresh(place) }
        let (places, docs) = (await first?.places, try await first?.docs())
        await first?.stop()
        first = nil

        // 名单里没有记下挪之前的位置。
        let names = FileManager.default.enumerator(atPath: old.url.path(percentEncoded: false))?.compactMap { $0 as? String } ?? []
        #expect(names.contains("库/places.json"))
        for name in names { #expect((try? Data(contentsOf: old.file(name)))?.range(of: Data(old.url.lastPathComponent.utf8)) == nil, "\(name)") }
        for name in ["库", "文稿"] { try FileManager.default.moveItem(at: old.file(name), to: new.file(name)) }

        let second = try library(new)
        #expect(await second.places == places)
        #expect(try await second.docs() == docs)
        #expect(try await second.search("秋茶").map(\.card.id) == [tea.id])
        #expect(try await second.open(tea.id).text == "秋茶")
        #expect(try await second.history(of: tea.id).map(\.text) == ["春茶"])
        #expect(try await second.trashed(in: own).map(\.path) == ["扔.md"])
        #expect(await second.folder(of: own)?.path(percentEncoded: false).hasPrefix(new.url.path(percentEncoded: false)) == true)
        // 同步也接得上：没有把谁当成新的，也没有谁被当成删了。
        for place in [own, far] { try await second.refresh(place) }
        #expect(try await second.docs().map(\.id) == docs?.map(\.id))
        #expect(server.all == ["酒.md": "黄酒"])
        #expect(new.text("文稿/随手记/喝的/茶.md") == "秋茶")
        #expect(!FileManager.default.fileExists(atPath: old.file("文稿").path(percentEncoded: false)))
    }

    @Test func 自己建的文件夹在外面改了名还认得() async throws {
        let (home, files) = (Scratch(), Scratch())
        let library = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets())
        let place = try await library.addOwn(name: "随手记").id
        let card = try await library.create(in: place, folder: "", name: "茶", text: "春茶")
        let version = try await library.open(card.id).version
        // 开着的时候改。
        try FileManager.default.moveItem(at: files.file("随手记"), to: files.file("喝的"))
        guard case .written = try await library.save(card.id, text: "春茶一两", from: version) else { Issue.record("没存进去"); return }
        #expect(files.text("喝的/茶.md") == "春茶一两")
        #expect(FileManager.default.fileExists(atPath: files.file("随手记").path(percentEncoded: false)) == false)
        try FileManager.default.moveItem(at: files.file("喝的"), to: files.file("茶酒"))
        #expect(try await library.open(card.id).text == "春茶一两")
        // 关着的时候改。
        try FileManager.default.moveItem(at: files.file("茶酒"), to: files.file("别的"))
        let again = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets())
        try await again.refresh(place)
        #expect(try await again.docs().map(\.id) == [card.id])
    }

    @Test(arguments: ["catalog.sqlite", "history.sqlite"]) func 记账的坏了照样能写而且会换新的(_ name: String) async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        try await desk.edit("茶.md", "夏茶")
        let id = try await desk.card("茶.md").id
        for name in [name + "-wal", name + "-shm"] { try? FileManager.default.removeItem(at: desk.home.file(name)) }
        try desk.home.put(Data(repeating: 0x5a, count: 100_000), name)
        let library = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        try await library.refresh(desk.place)
        #expect(try await library.docs().map(\.id) == [id])
        for text in ["秋茶", "冬茶"] { _ = try await library.save(id, text: text, from: library.open(id).version) }
        #expect(desk.folder.text("茶.md") == "冬茶")
        #expect(try await library.history(of: id).first?.text == "秋茶")
        // 坏的那份挪到一边，没有扔。
        #expect(try FileManager.default.contentsOfDirectory(atPath: desk.home.url.path(percentEncoded: false)).contains { $0.hasPrefix(name + ".坏的") })
    }

    @Test(.timeLimit(.minutes(1))) func 用完就能放手() async throws {
        let home = Scratch()
        var library: Library? = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere(), pace: .init(look: .milliseconds(10)))
        _ = try await library?.addOwn(name: "随手记")
        await library?.start()
        let events = try #require(library?.events())
        weak let ghost = library
        library = nil
        // 没人用了，听的人也就听完了。
        for await _ in events {}
        #expect(ghost == nil)
    }

    @Test func 同一个文件夹不加两次() async throws {
        let desk = try await Desk(["里面/茶.md": "春茶"])
        await #expect(throws: Trouble.self) { try await desk.library.addFolder(desk.folder.url, name: nil) }
        await #expect(throws: Trouble.self) { try await desk.library.addFolder(desk.folder.file("里面"), name: nil) }
        await #expect(throws: Trouble.self) { try await desk.library.addFolder(desk.home.file("没有"), name: nil) }
        #expect(await desk.library.places.count == 1)
    }

    @Test(.timeLimit(.minutes(1))) func 看着文件夹外面一变就知道() async throws {
        let (home, folder) = (Scratch(), Scratch())
        try folder.put("春茶", "茶.md")
        let library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: Nowhere(), pace: .init(look: .milliseconds(50)))
        let place = try await library.addFolder(folder.url, name: nil)
        let (first, second) = (library.events(), library.events())
        await library.start()
        // 看完名字先说一次，读完内容再说一次。
        for await event in first where event == .docs(place: place.id) { if try await !library.docs().isEmpty { break } }
        let id = try #require(try await library.docs().first?.id)
        try folder.put("春茶一两", "茶.md")
        for await event in second where event == .incoming(doc: id) { break }
        #expect(try await library.open(id).text == "春茶一两")
        await library.stop()
    }
}

struct Nowhere: Transport {
    func send(_: HTTPRequest) async throws -> HTTPReply { throw Trouble(.offline, "没有连上网络") }
}
