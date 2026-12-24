import Foundation
import Testing
@testable import MarkioLibrary

/// 没存进去的字、断了的来源，都要接得回来。
@Suite struct KeepingTests {
    private static let origin = Place.Origin.webdav(address: FakeDAV.address, user: "小陈")

    // MARK: 没存进去的

    @Test func 没存进去的下次打开还在() async throws {
        let desk = try await Desk(["茶.md": "春茶\n"])
        let opened = try await desk.library.open(desk.card("茶.md").id)
        try await desk.library.setReadOnly(true, place: desk.place)
        await #expect(throws: Trouble.self) { try await desk.library.save(opened.card.id, text: "春茶一两\n", from: opened.version) }
        try await desk.library.rescue(Rescue(opened.card, text: "春茶一两\n", base: opened.text, version: opened.version))

        // 换一次打开应用也还在。
        let again = try Library(home: desk.home.url, device: "书房", secrets: Secrets())
        #expect(await again.rescues.map(\.name) == ["茶"])
        let next = try await again.open(opened.card.id)
        #expect(next.text == "春茶\n")
        #expect(next.rescue?.text == "春茶一两\n" && next.rescue?.base == "春茶\n" && next.rescue?.version == opened.version)

        // 没写成之前一直留着，写成了才清掉。
        #expect(await again.rescues.count == 1)
        try await again.setReadOnly(false, place: desk.place)
        guard case .written = try await again.save(opened.card.id, text: "春茶一两\n", from: opened.version) else { throw Trouble(.other, "没存进去") }
        #expect(await again.rescues.isEmpty)
        #expect(try await again.open(opened.card.id).rescue == nil)
        #expect(try FileManager.default.contentsOfDirectory(atPath: desk.home.file("drafts").path).isEmpty)
    }

    @Test func 磁盘上后来变过的不算存成() async throws {
        let desk = try await Desk(["茶.md": "春茶\n"])
        let opened = try await desk.library.open(desk.card("茶.md").id)
        try await desk.library.rescue(Rescue(opened.card, text: "春茶一两\n", base: opened.text, version: opened.version))
        try desk.folder.put("秋茶\n", "茶.md")
        guard case .changedOnDisk = try await desk.library.save(opened.card.id, text: "春茶一两\n", from: opened.version) else { throw Trouble(.other, "盖掉了") }
        #expect(await desk.library.rescues.count == 1)
    }

    @Test func 原来那一篇没了就另写一篇() async throws {
        let desk = try await Desk(["读书/茶.md": "春茶\n"])
        let opened = try await desk.library.open(desk.card("读书/茶.md").id)
        let one = Rescue(opened.card, text: "春茶一两\n", base: opened.text, version: opened.version)
        try await desk.library.rescue(one)
        try await desk.library.remove(place: desk.place)
        await #expect(throws: Trouble.self) { try await desk.library.open(one.id) }
        let own = try await desk.library.addOwn(name: "随手记")
        let card = try await desk.library.rebuild(one, in: own.id)
        #expect(try await desk.library.open(card.id).text == "春茶一两\n" && card.path == "茶.md")
        #expect(await desk.library.rescues.isEmpty)
    }

    // MARK: 换地方、换密码

    @Test func 文件夹挪走了重新指给它() async throws {
        let desk = try await Desk(["茶.md": "春茶\n", "酒.md": "黄酒\n"])
        let id = try await desk.card("茶.md").id
        try await desk.edit("茶.md", "春茶一两\n")
        let moved = Scratch(), other = Scratch()
        for name in ["茶.md", "酒.md"] { try FileManager.default.moveItem(at: desk.folder.file(name), to: moved.file(name)) }
        try other.put("别的", "别的.md")
        #expect(try await desk.library.overlap(desk.place, with: moved.url) == (2, 2))
        #expect(try await desk.library.overlap(desk.place, with: other.url) == (0, 2))

        try await desk.library.relocate(desk.place, to: moved.url)
        try await desk.library.refresh(desk.place)
        #expect(try await desk.card("茶.md").id == id)
        #expect(try await desk.library.history(of: id).map(\.text) == ["春茶\n"])
        try await desk.edit("茶.md", "春茶二两\n")
        #expect(moved.text("茶.md") == "春茶二两\n")
        #expect(await desk.library.places.map(\.id) == [desk.place])
    }

    @Test func 不能换到别的来源里() async throws {
        let desk = try await Desk(["茶.md": "春茶"])
        let other = Scratch()
        try other.put("黄酒", "里面/酒.md")
        _ = try await desk.library.addFolder(other.url, name: "别处")
        await #expect(throws: Trouble.self) { try await desk.library.relocate(desk.place, to: other.file("里面")) }
        #expect(try await desk.library.open(desk.card("茶.md").id).text == "春茶")
    }

    private struct Kit {
        let home = Scratch(), server = FakeDAV(), secrets = Secrets(), library: Library, place: Place.ID

        init(_ files: [String: String], pace: Library.Pace = .init()) async throws {
            for (path, text) in files { server.put(text, path) }
            library = try Library(home: home.url, device: "书房", secrets: secrets, transport: server, pace: pace)
            place = try await library.addRemote(name: "家里", origin: KeepingTests.origin, secret: "密码").id
            try await library.refresh(place)
        }

        func edit(_ path: String, _ text: String) async throws {
            let id = try #require(try await library.docs().first { $0.path == path }?.id)
            _ = try await library.save(id, text: text, from: library.open(id).version)
        }
    }

    @Test func 换了密码不用断开() async throws {
        let set = try await Kit(["茶.md": "春茶\n"])
        let id = try #require(try await set.library.docs().first?.id)
        try await set.edit("茶.md", "春茶一两\n")
        set.secrets.set("旧密码", for: Library.secretName(set.place))
        let library = try Library(home: set.home.url, device: "书房", secrets: set.secrets, transport: set.server)
        await #expect(throws: Trouble.self) { try await library.refresh(set.place) }
        let status = await library.status(of: set.place)
        #expect(status.needsYou() && status.unsent == 1)
        // 试不通的不存。
        await #expect(throws: Trouble.self) { try await library.reconnect(set.place, origin: Self.origin, secret: "还是错的") }
        #expect(set.secrets.all.values.contains("旧密码"))
        try await library.reconnect(set.place, origin: Self.origin, secret: "密码")
        #expect(await !library.status(of: set.place).needsYou())
        try await library.refresh(set.place)
        #expect(set.server.all == ["茶.md": "春茶一两\n"])
        #expect(try await library.docs().map(\.id) == [id])
        #expect(try await library.history(of: id).map(\.text) == ["春茶\n"])
        #expect(await library.status(of: set.place).trouble == nil)
        // 空着就是不改。
        try await library.reconnect(set.place, origin: Self.origin, secret: nil)
    }

    /// 地址换到一处空的：两边重新对，已经有的一篇都不能少。
    @Test func 换到别处不会当成全删了() async throws {
        let set = try await Kit(["茶.md": "春茶\n", "酒.md": "黄酒\n"])
        set.server.manner.prefix = "/dav/新的"
        for path in ["茶.md", "酒.md"] { set.server.delete(path) }
        try await set.library.reconnect(set.place, origin: .webdav(address: URL(string: "https://nas.example/dav/%E6%96%B0%E7%9A%84/")!, user: "小陈"), secret: nil)
        try await set.library.refresh(set.place)
        #expect(set.server.all == ["茶.md": "春茶\n", "酒.md": "黄酒\n"])
        #expect(try await set.library.docs().count == 2)
    }

    @Test func 什么样的事要人来管() {
        var status = PlaceStatus()
        #expect(!status.needsYou())
        let now = Date.now
        for (code, isNew, isOld) in [(Trouble.Code.badCredentials, true, true), (.notFound, true, true), (.noPermission, true, true), (.offline, false, true), (.slow, false, true), (.badServer, false, true), (.other, false, false)] {
            status.trouble = Trouble(code, "")
            status.lastSynced = now - 60
            #expect(status.needsYou(now) == isNew, "\(code)")
            status.lastSynced = now - 90_000
            #expect(status.needsYou(now) == isOld, "\(code)")
        }
        // 从来没连上过。
        (status.trouble, status.lastSynced) = (Trouble(.offline, ""), nil)
        #expect(status.needsYou(now))
    }

    // MARK: 切走、回来

    private static let sleepy = Library.Pace(look: .seconds(3_600), sync: .seconds(3_600), settle: .seconds(3_600), doze: .zero)

    @Test(.timeLimit(.minutes(1))) func 切走之前传完() async throws {
        let set = try await Kit(["茶.md": "春茶\n"], pace: Self.sleepy)
        set.server.forgetRequests()
        await set.library.start()
        // 打开时自己先同步一趟，等它做完再写。
        while await set.library.status(of: set.place).isSyncing || set.server.requests.isEmpty { try await Task.sleep(for: .milliseconds(5)) }
        try await set.edit("茶.md", "春茶一两\n")
        #expect(await set.library.isDirty)
        #expect(set.server.all == ["茶.md": "春茶\n"])
        await set.library.pause()
        await set.library.flush(within: .seconds(20))
        #expect(set.server.all == ["茶.md": "春茶一两\n"])
        #expect(await !set.library.isDirty)
        // 没有要传的就不去问。
        set.server.forgetRequests()
        await set.library.flush(within: .seconds(20))
        #expect(set.server.requests.isEmpty)
        await set.library.stop()
    }

    @Test(.timeLimit(.minutes(1))) func 传不完的到点就放手下次接着传() async throws {
        let set = try await Kit(["茶.md": "春茶\n"], pace: Self.sleepy)
        try await set.edit("茶.md", "春茶一两\n")
        set.server.fail { _ in .lost }
        await set.library.flush(within: .milliseconds(200))
        #expect(await set.library.isDirty)
        set.server.fail(nil)
        await set.library.flush(within: .seconds(20))
        #expect(set.server.all == ["茶.md": "春茶一两\n"])
    }

    @Test(.timeLimit(.minutes(1))) func 回来马上看见别处写的() async throws {
        let set = try await Kit(["茶.md": "春茶\n"], pace: Self.sleepy)
        await set.library.start()
        while await set.library.status(of: set.place).isSyncing { try await Task.sleep(for: .milliseconds(10)) }
        await set.library.pause()
        set.server.put("黄酒\n", "酒.md")
        await set.library.wake()
        while try await set.library.docs().count < 2 { try await Task.sleep(for: .milliseconds(10)) }
        await set.library.stop()
    }

    // MARK: 先后、进度、空文件夹

    @Test func 先看得到字图慢慢来() async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        server.put(Data([1]), "图/a.png", modified: .now)
        server.put(Data("旧的".utf8), "旧.md", modified: .now - 900)
        server.put(Data("新的".utf8), "新.md", modified: .now - 60)
        try await rig.sync()
        #expect(server.requests.filter { $0.method == "GET" && !$0.url.lastPathComponent.hasPrefix(".") }.map { $0.url.lastPathComponent } == ["新.md", "旧.md", "a.png"])
        // 传出去的反过来：别处看到文档的时候，图已经在了。
        server.forgetRequests()
        try rig.put(["又一篇.md": "![](图/b.png)", "图/b.png": "图"])
        try await rig.sync()
        let puts = server.requests.filter { $0.method == "MOVE" || $0.method == "PUT" }.map { $0.headers["Destination"] ?? $0.url.absoluteString }.map { $0.removingPercentEncoding ?? "" }
        #expect(try #require(puts.lastIndex { $0.hasSuffix("b.png") }) < #require(puts.firstIndex { $0.hasSuffix("又一篇.md") }))
    }

    /// 几个大附件取得太久，别的照样取。
    @Test func 大附件取得久不算断网() async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        for at in 0..<5 { server.put("大", "大\(at).zip") }
        server.put("春茶", "茶.md")
        server.put("小", "小.png")
        let report = try await rig.sync(over: Slow(server) { $0.url.pathExtension == "zip" })
        #expect(report.stopped == nil && report.troubles.count == 5)
        #expect(rig.disk.text("茶.md") == "春茶" && rig.disk.text("小.png") == "小")
        // 文档都等很久，那就是真的不行。
        for at in 0..<5 { server.put("字", "字\(at).md") }
        #expect(try await rig.sync(over: Slow(server) { $0.method == "GET" }).stopped?.code == .slow)
    }

    private struct Slow: Transport {
        let inner: FakeDAV, isSlow: @Sendable (HTTPRequest) -> Bool
        init(_ inner: FakeDAV, _ isSlow: @escaping @Sendable (HTTPRequest) -> Bool) { (self.inner, self.isSlow) = (inner, isSlow) }
        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            if isSlow(request) { throw Trouble(.slow, "等了很久") }
            return try await inner.send(request)
        }
    }

    @Test func 做到第几件说得准() async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        try rig.put(["在的.md": "在的"])
        try await rig.sync()
        rig.clock.change { $0 += 60 }
        try await rig.sync()
        for at in 0..<12 { server.put("第 \(at) 篇", "\(at).md") }
        let said = Box([String]())
        let engine = Engine(folder: rig.folder, remote: server.remote(), ledger: try Ledger(rig.books.file("同步.sqlite")), device: "书房", width: 1, now: { [clock = rig.clock] in clock.value }, progress: { done, total in said.change { $0.append("\(done)/\(total)") } })
        _ = try await engine.run()
        engine.ledger.close()
        #expect(said.value.prefix(12) == (1...12).map { "\($0)/12" }[...])
    }

    @Test func 对面删光改名的文件夹不留空壳() async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        for (path, text) in ["旅行/日本/一.md": "一", "旅行/二.md": "二", "茶/三.md": "三", "茶/四.md": "四", "五.md": "五", "六.md": "六", "七.md": "七", "八.md": "八"] { server.put(text, path) }
        try await rig.sync()
        try FileManager.default.createDirectory(at: rig.disk.file("我刚建的"), withIntermediateDirectories: true)
        try rig.disk.put("", "旅行/日本/.DS_Store")
        server.delete("旅行/日本/一.md")
        server.delete("旅行/二.md")
        server.put("二", "远行/二.md")
        server.delete("茶/三.md")
        try await rig.sync(approving: true)
        try await rig.sync()
        let left = try FileManager.default.contentsOfDirectory(atPath: rig.disk.url.path).filter { !$0.hasPrefix(".") }.sorted()
        #expect(left == ["五.md", "六.md", "七.md", "八.md", "茶", "我刚建的", "远行"].sorted())
        #expect(rig.disk.text("茶/四.md") == "四")
    }

    /// 里面看不清的，不能当成空的删掉。
    @Test func 藏着东西的文件夹不删() throws {
        let disk = Scratch()
        try disk.put("藏着", "甲/乙/.私人")
        let folder = Folder(disk.url)
        folder.tidy("甲/乙")
        folder.sweep(folder: "甲")
        #expect(disk.text("甲/乙/.私人") == "藏着")
    }
}
