import Foundation
import Testing
@testable import MarkioLibrary
import MarkioText

/// 文档以外的文字文件，和任何一种文件的改名、扔掉、再来一份。
@Suite struct PaperTests {
    @Test func 打开改存有以前的版本不进书架() async throws {
        let desk = try await Desk(["配置/config.yaml": "port: 80\n", "茶.md": "春茶\n"])
        let opened = try await desk.library.open(path: "配置/config.yaml", in: desk.place)
        #expect(opened.text == "port: 80\n")
        #expect(opened.card.name == "config.yaml" && opened.card.path == "配置/config.yaml" && !opened.card.isDoc && !opened.card.isLoose)
        guard case let .written(version) = try await desk.library.save(opened.card.id, text: "port: 81\n", from: opened.version) else {
            Issue.record("没存进去")
            return
        }
        #expect(desk.folder.text("配置/config.yaml") == "port: 81\n")
        #expect(try await desk.library.history(of: opened.card.id).map(\.text) == ["port: 80\n"])
        try await desk.library.refresh(desk.place)
        let again = try await desk.library.open(path: "配置/config.yaml", in: desk.place)
        #expect(again.card.id == opened.card.id && again.version == version)
        #expect(try await desk.paths() == ["茶.md"])
        #expect(try await desk.library.search("port").isEmpty)
        #expect(try await desk.library.url(of: opened.card.id).standardizedFileURL == desk.folder.file("配置/config.yaml").standardizedFileURL)
        // 关掉应用、目录丢了，都还是同一个。
        for name in ["catalog.sqlite", "catalog.sqlite-wal", "catalog.sqlite-shm"] {
            try? FileManager.default.removeItem(at: desk.home.file(name))
        }
        let next = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        #expect(try await next.open(path: "配置/config.yaml", in: desk.place).card.id == opened.card.id)
        withExtendedLifetime(desk) {}
    }

    @Test func 文档从路径打开还是那一篇() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n"])
        #expect(try await desk.library.open(path: "茶/绿茶.md", in: desk.place).card.id == (try await desk.card("茶/绿茶.md").id))
        // 刚冒出来还没看到的也行。
        try desk.folder.put("白\n", "茶/白茶.md")
        let new = try await desk.library.open(path: "茶/白茶.md", in: desk.place)
        #expect(new.text == "白\n" && new.card.isDoc)
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("茶/白茶.md").id == new.card.id)
        await #expect(throws: Trouble(.notFound, "“红茶.md”不在了")) { try await desk.library.open(path: "茶/红茶.md", in: desk.place) }
    }

    @Test func 不是文字的和太大的不硬开() async throws {
        let desk = try await Desk()
        try desk.folder.put(Data([0, 1, 2, 3]), "一.bin")
        try desk.folder.put(Data([0x61, 0xFF, 0x62]), "二.txt")
        try desk.folder.put(Data(), "三.log")
        let big = try FileHandle(forWritingTo: desk.folder.file("三.log"))
        try big.truncate(atOffset: UInt64(History.most) + 1)
        try big.close()
        await #expect(throws: Trouble(.unreadable, "“一.bin”不是文字文件")) { try await desk.library.open(path: "一.bin", in: desk.place) }
        await #expect(throws: Trouble(.unreadable, "“二.txt”认不出是什么编码，硬打开会写坏")) { try await desk.library.open(path: "二.txt", in: desk.place) }
        await #expect(throws: Trouble(.tooLarge, "这个文件太大，用别的软件打开")) { try await desk.library.open(path: "三.log", in: desk.place) }
        await #expect(throws: Trouble(.tooLarge, "这个文件太大，用别的软件打开")) { try await desk.library.open(file: desk.folder.file("三.log")) }
    }

    @Test func 别处改过不盖掉还会说一声() async throws {
        let desk = try await Desk(["a.txt": "一\n"])
        let opened = try await desk.library.open(path: "a.txt", in: desk.place)
        let events = desk.library.events()
        try desk.folder.put("别处写的\n", "a.txt")
        try await desk.library.refresh(desk.place)
        for await event in events where event == .incoming(doc: opened.card.id) { break }
        #expect(try await desk.library.save(opened.card.id, text: "我写的\n", from: opened.version) == .changedOnDisk(text: "别处写的\n", version: Folder.version(Data("别处写的\n".utf8))))
        #expect(desk.folder.text("a.txt") == "别处写的\n")
    }

    @Test func 底稿留得住() async throws {
        let desk = try await Desk(["a.txt": "一\n"])
        let opened = try await desk.library.open(path: "a.txt", in: desk.place)
        let one = Rescue(opened.card, text: "没存进去的\n", base: opened.text, version: opened.version)
        try await desk.library.rescue(one)
        let again = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        #expect(try await again.open(path: "a.txt", in: desk.place).rescue?.text == "没存进去的\n")
        // 原来那个没了，另写一份还是文字文件。
        #expect(try await again.rebuild(one, in: desk.place).path == "a 2.txt")
        #expect(desk.folder.text("a 2.txt") == "没存进去的\n")
    }

    @Test func 正写着的被删了再写回来扔掉的不写回来() async throws {
        let desk = try await Desk(["a.txt": "一\n", "b.txt": "二\n"])
        let (a, b) = (try await desk.library.open(path: "a.txt", in: desk.place), try await desk.library.open(path: "b.txt", in: desk.place))
        try FileManager.default.removeItem(at: desk.folder.file("a.txt"))
        guard case .written = try await desk.library.save(a.card.id, text: "一改\n", from: a.version) else { throw Trouble(.other, "没存进去") }
        #expect(desk.folder.text("a.txt") == "一改\n")
        #expect(try await desk.library.open(path: "a.txt", in: desk.place).card.id == a.card.id)
        try await desk.library.trash(b.card.id)
        guard case .written = try await desk.library.save(b.card.id, text: "二改\n", from: b.version) else { throw Trouble(.other, "没存进去") }
        #expect(desk.folder.text("b.txt") == nil)
        #expect(await desk.library.binned().filter { $0.path == "b.txt" }.count == 2)
    }

    @Test func 改名挪走引用跟着变历史还在() async throws {
        let desk = try await Desk(["茶/数据.csv": "a,b\n", "茶/绿茶.md": "[表](数据.csv)、![](图/叶.png)\n", "水.md": "[表](茶/数据.csv)\n"])
        try desk.folder.put(Data([1]), "茶/图/叶.png")
        try await desk.library.refresh(desk.place)
        let opened = try await desk.library.open(path: "茶/数据.csv", in: desk.place)
        _ = try await desk.library.save(opened.card.id, text: "a,c\n", from: opened.version)
        #expect(try await desk.library.move(path: "茶/数据.csv", to: "表/价格.csv", in: desk.place) == ("表/价格.csv", 2))
        #expect(desk.folder.text("茶/绿茶.md") == "[表](../表/价格.csv)、![](图/叶.png)\n")
        #expect(desk.folder.text("水.md") == "[表](表/价格.csv)\n")
        let again = try await desk.library.open(path: "表/价格.csv", in: desk.place)
        #expect(again.card.id == opened.card.id && again.text == "a,c\n")
        #expect(try await desk.library.history(of: opened.card.id).map(\.text) == ["a,b\n"])
        // 没有编号的图片也一样。名字里不能用的字照样换掉，扩展名写什么是什么。
        let picture = try await desk.library.move(path: "茶/图/叶.png", to: "茶/图/嫩?叶.png", in: desk.place)
        #expect(picture.links == 1 && !picture.path.contains("?") && desk.folder.text(picture.path) != nil && desk.folder.text("茶/图/叶.png") == nil)
        await #expect(throws: Trouble.self) { try await desk.library.move(path: picture.path, to: "表/价格.csv", in: desk.place) }
        await #expect(throws: Trouble.self) { try await desk.library.move(path: "没有.png", to: "有.png", in: desk.place) }
    }

    @Test func 改成文档就进书架编号不变() async throws {
        let desk = try await Desk(["记.txt": "# 茶\n\n春茶\n"])
        let opened = try await desk.library.open(path: "记.txt", in: desk.place)
        _ = try await desk.library.save(opened.card.id, text: "# 茶\n\n绿茶\n", from: opened.version)
        _ = try await desk.library.move(path: "记.txt", to: "记.md", in: desk.place)
        #expect(try await desk.card("记.md").id == opened.card.id)
        #expect(try await desk.library.search("绿茶").count == 1)
        #expect(try await desk.library.history(of: opened.card.id).count == 1)
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("记.md").id == opened.card.id)
    }

    @Test func 在别处改了名也还是它() async throws {
        let desk = try await Desk(["a.txt": "一\n"])
        let opened = try await desk.library.open(path: "a.txt", in: desk.place)
        try FileManager.default.moveItem(at: desk.folder.file("a.txt"), to: desk.folder.file("b.txt"))
        try await desk.library.refresh(desk.place)
        #expect(try await desk.library.open(path: "b.txt", in: desk.place).card.id == opened.card.id)
        #expect(try await desk.library.open(opened.card.id).card.path == "b.txt")
        // 改成了文档，进书架的也还是它。
        try FileManager.default.moveItem(at: desk.folder.file("b.txt"), to: desk.folder.file("b.md"))
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("b.md").id == opened.card.id)
    }

    @Test func 再来一份() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n", "a.tar.gz": "z"])
        #expect(try await desk.library.duplicate(path: "茶/绿茶.md", in: desk.place) == "茶/绿茶 2.md")
        #expect(try await desk.library.duplicate(path: "茶/绿茶.md", in: desk.place) == "茶/绿茶 3.md")
        let copy = try await desk.library.duplicate(path: "a.tar.gz", in: desk.place)
        #expect(desk.folder.text(copy) == "z" && desk.folder.text("茶/绿茶 3.md") == "嫩\n")
        #expect(Set(try await desk.library.docs().map(\.id)).count == 3)
        #expect(try await desk.library.tree(of: desk.place).node(at: copy)?.kind == .other)
    }

    @Test func 扔掉的附件还原得回来() async throws {
        let desk = try await Desk(["a.csv": "1\n"])
        let opened = try await desk.library.open(path: "a.csv", in: desk.place)
        try await desk.library.trash(path: "a.csv", in: desk.place)
        #expect(desk.folder.text("a.csv") == nil)
        try await desk.library.restore(#require(await desk.library.binned().first))
        #expect(try await desk.library.open(path: "a.csv", in: desk.place).card.id == opened.card.id)
        await #expect(throws: Trouble.self) { try await desk.library.trash(path: "没有.csv", in: desk.place) }
    }
}

/// 文字文件怎么同步：平常当附件，判断改没改过看的是内容。
@Suite struct PaperSyncTests {
    private struct Kit {
        let home = Scratch()
        let server = FakeDAV()
        let library: Library
        let place: Place.ID

        init(_ files: [String: String]) async throws {
            for (path, text) in files { server.put(text, path) }
            library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: server)
            place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码").id
            try await library.refresh(place)
        }
    }

    @Test func 改过的传出去改名也跟着() async throws {
        let set = try await Kit(["config.yaml": "port: 80\n", "茶.md": "[配置](config.yaml)\n"])
        let opened = try await set.library.open(path: "config.yaml", in: set.place)
        guard case let .written(version) = try await set.library.save(opened.card.id, text: "port: 81\n", from: opened.version) else { throw Trouble(.other, "没存进去") }
        #expect(await set.library.isDirty)
        try await set.library.refresh(set.place)
        #expect(set.server.all["config.yaml"] == "port: 81\n")
        // 传完接着存，一个字节一样长的也传得出去。
        _ = try await set.library.save(opened.card.id, text: "port: 82\n", from: version)
        _ = try await set.library.move(path: "config.yaml", to: "配置/主.yaml", in: set.place)
        try await set.library.refresh(set.place)
        #expect(set.server.all == ["配置/主.yaml": "port: 82\n", "茶.md": "[配置](配置/主.yaml)\n"])
        #expect(await set.library.status(of: set.place).trouble == nil)
        #expect(await set.library.unsent(set.place) == 0)
    }

    @Test func 没改过的不来回传() async throws {
        let set = try await Kit(["config.yaml": "port: 80\n"])
        let opened = try await set.library.open(path: "config.yaml", in: set.place)
        #expect(try await set.library.save(opened.card.id, text: "port: 80\n", from: opened.version) == .written(version: opened.version))
        set.server.forgetRequests()
        try await set.library.refresh(set.place)
        #expect(!set.server.requests.contains { ["PUT", "GET", "DELETE", "MOVE"].contains($0.method) })
    }

    @Test func 对面改了会知道旧的留着() async throws {
        let set = try await Kit(["config.yaml": "port: 80\n"])
        let opened = try await set.library.open(path: "config.yaml", in: set.place)
        let events = set.library.events()
        set.server.put("port: 90\n", "config.yaml")
        try await set.library.refresh(set.place)
        for await event in events where event == .incoming(doc: opened.card.id) { break }
        #expect(try await set.library.open(opened.card.id).text == "port: 90\n")
        #expect(try await set.library.history(of: opened.card.id).map(\.text) == ["port: 80\n"])
    }

    @Test func 两边都改了留两份() async throws {
        let set = try await Kit(["config.yaml": "port: 80\n"])
        let opened = try await set.library.open(path: "config.yaml", in: set.place)
        _ = try await set.library.save(opened.card.id, text: "port: 81\n", from: opened.version)
        set.server.put("port: 90\n", "config.yaml")
        try await set.library.refresh(set.place)
        try await set.library.refresh(set.place)
        #expect(set.server.all.values.sorted() == ["port: 81\n", "port: 90\n"])
        let files = try await set.library.tree(of: set.place).files()
        #expect(files.count == 2 && files.allSatisfy { $0.kind == .text })
        let copy = try #require(files.first { $0.path != "config.yaml" })
        #expect(try await set.library.open(path: copy.path, in: set.place).card.original == opened.card.id)
    }

    @Test func 里面一层整个改名扔掉不用问() async throws {
        var files = Dictionary(uniqueKeysWithValues: (0..<12).map { ("茶/云南/\($0).md", "第 \($0) 篇\n") })
        files["茶/云南/表.csv"] = "a\n"
        let set = try await PaperSyncTests.Kit(files)
        try await set.library.moveFolder("茶/云南", to: "茶/滇", in: set.place)
        try await set.library.refresh(set.place)
        #expect(set.server.all.keys.sorted() == files.keys.map { $0.replacingOccurrences(of: "云南", with: "滇") }.sorted())
        #expect(await set.library.status(of: set.place).held.isEmpty)
        try await set.library.trashFolder("茶/滇", in: set.place)
        try await set.library.refresh(set.place)
        #expect(set.server.all.isEmpty)
        #expect(await set.library.status(of: set.place).held.isEmpty)
    }
}

/// 编码和换行。
@Suite struct CodingTests {
    private let gb = Data([0xC4, 0xE3, 0xBA, 0xC3, 0x0D, 0x0A, 0xB2, 0xE8, 0xD2, 0xB6, 0x0D, 0x0A])

    @Test func 原来是什么存回去还是什么() async throws {
        let desk = try await Desk()
        try desk.folder.put(gb, "旧.txt")
        try desk.folder.put("一\r\n二\n三\r四", "混.txt")
        let old = try await desk.library.open(path: "旧.txt", in: desk.place)
        #expect(old.text == "你好\r\n茶叶\r\n" && old.coding == Coding(.gb18030, .crlf))
        _ = try await desk.library.save(old.card.id, text: "好\r\n茶叶\r\n", from: old.version)
        #expect(try Data(contentsOf: desk.folder.file("旧.txt")) == gb.dropFirst(2))
        let mixed = try await desk.library.open(path: "混.txt", in: desk.place)
        #expect(mixed.coding == Coding(.utf8, .mixed))
        _ = try await desk.library.save(mixed.card.id, text: mixed.text + "五\r\n", from: mixed.version, coding: mixed.coding)
        #expect(desk.folder.text("混.txt") == "一\r\n二\n三\r四五\r\n")
    }

    @Test func 改存成别的编码和换行() async throws {
        let desk = try await Desk(["a.txt": "你好\n茶\n"])
        var opened = try await desk.library.open(path: "a.txt", in: desk.place)
        for (coding, bytes) in [
            (Coding(.utf8BOM, .crlf), Data([0xEF, 0xBB, 0xBF]) + Data("你好\r\n茶\r\n".utf8)),
            (Coding(.utf16LE, .lf), Data([0xFF, 0xFE, 0x60, 0x4F, 0x7D, 0x59, 0x0A, 0, 0x36, 0x83, 0x0A, 0])),
            (Coding(.gb18030, .crlf), Data([0xC4, 0xE3, 0xBA, 0xC3, 0x0D, 0x0A, 0xB2, 0xE8, 0x0D, 0x0A])),
            (Coding(.utf8, .lf), Data("你好\n茶\n".utf8)),
        ] {
            guard case .written = try await desk.library.save(opened.card.id, text: opened.text, from: opened.version, coding: coding) else { throw Trouble(.other, "没存进去") }
            #expect(try Data(contentsOf: desk.folder.file("a.txt")) == bytes, "\(coding)")
            opened = try await desk.library.open(opened.card.id)
            #expect(opened.coding == coding && Coding(.utf8, .lf).unify(opened.text) == "你好\n茶\n")
        }
    }

    @Test func 存不下的字说得出是哪个() async throws {
        let desk = try await Desk()
        // 这个字 GB18030 里没有。
        let text = "茶\n第二行\u{E5E5}\n"
        try desk.folder.put(gb, "旧.txt")
        let old = try await desk.library.open(path: "旧.txt", in: desk.place)
        do {
            _ = try await desk.library.save(old.card.id, text: text, from: old.version, coding: Coding(.gb18030, .crlf))
            Issue.record("存进去了")
        } catch let trouble as Trouble {
            #expect(trouble.code == .unencodable && trouble.message.contains("第 2 行的“\u{E5E5}”") && trouble.message.contains("GB18030"))
        }
        #expect(try Data(contentsOf: desk.folder.file("旧.txt")) == gb)
    }

    @Test func 认错了的换一种重新读() async throws {
        let desk = try await Desk()
        // 没有标记的 UTF-16，自己认不出来。
        let bare = Data([0x36, 0x83])
        try desk.folder.put(bare, "短.txt")
        await #expect(throws: Trouble.self) { try await desk.library.open(path: "短.txt", in: desk.place) }
        let opened = try await desk.library.open(path: "短.txt", in: desk.place, as: .utf16LE)
        #expect(opened.text == "茶" && opened.coding == Coding(.utf16LE, .lf))
        // 照它读的，存回去也照它，补上标记以后自己就认得了。
        #expect(try await desk.library.open(opened.card.id).text == "茶")
        _ = try await desk.library.save(opened.card.id, text: "茶茶", from: opened.version)
        #expect(try Data(contentsOf: desk.folder.file("短.txt")) == Data([0xFF, 0xFE]) + bare + bare)
        #expect(try await desk.library.open(opened.card.id).text == "茶茶")
        // 生僻字太少，自己认不出是 GB18030 的，存过以后也还照它读。
        let rare = Data([0x81, 0x40])
        try desk.folder.put(rare, "僻.txt")
        await #expect(throws: Trouble.self) { try await desk.library.open(path: "僻.txt", in: desk.place) }
        let odd = try await desk.library.open(path: "僻.txt", in: desk.place, as: .gb18030)
        #expect(odd.text == "丂")
        _ = try await desk.library.save(odd.card.id, text: "丂丂", from: odd.version)
        #expect(try await desk.library.open(odd.card.id).text == "丂丂")
        #expect(try Data(contentsOf: desk.folder.file("僻.txt")) == rare + rare)
        // 照这种编码读不通的不硬来。
        await #expect(throws: Trouble.self) { try await desk.library.reopen(opened.card.id, as: .utf8) }
        try desk.folder.put("ab", "c.txt")
        let ascii = try await desk.library.open(path: "c.txt", in: desk.place)
        #expect(try await desk.library.reopen(ascii.card.id, as: .utf16LE).text == "扡")
        #expect(try await desk.library.reopen(ascii.card.id, as: .utf8).text == "ab")
    }

    @Test func 换行只在人选了才统一() {
        #expect(Coding(.utf8, .lf).unify("一\r\n二\r三\n四") == "一\n二\n三\n四")
        #expect(Coding(.utf8, .crlf).unify("一\r\n二\r三\n\n四\r") == "一\r\n二\r\n三\r\n\r\n四\r\n")
        #expect(Coding(.utf8, .mixed).unify("一\r\n二\r三\n四") == "一\r\n二\r三\n四")
        #expect(Coding(.utf8, .lf).unify("一\n") == "一\n")
    }

    @Test func 直接打开的也一样() async throws {
        let (home, away) = (Scratch(), Scratch())
        try away.put(gb, "旧.txt")
        let library = try Library(home: home.url, device: "书房", secrets: Secrets())
        let card = try await library.open(file: away.file("旧.txt")), opened = try await library.open(card.id)
        #expect(opened.coding == Coding(.gb18030, .crlf))
        _ = try await library.save(card.id, text: opened.text, from: opened.version, coding: Coding(.utf8, .lf))
        #expect(away.text("旧.txt") == "你好\n茶叶\n")
    }
}
