import Foundation
import Testing
@testable import MarkioLibrary

/// 从资料库这一层看同步：加来源、存密码、状态、等人确认。
@Suite struct PlaceSyncTests {
    private struct Kit {
        let home = Scratch()
        let server = FakeDAV()
        let secrets = Secrets()
        let library: Library
        let place: Place.ID

        init(_ files: [String: String] = [:]) async throws {
            for (path, text) in files { server.put(text, path) }
            library = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
            place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码").id
            try await library.refresh(place)
        }

        func id(_ path: String) async throws -> DocID { try #require(try await library.docs().first { $0.path == path }?.id) }
    }

    @Test func 连上取下来改了传回去() async throws {
        let set = try await Kit(["日记/一.md": "春茶"])
        let id = try await set.id("日记/一.md")
        let opened = try await set.library.open(id)
        #expect(opened.text == "春茶")
        _ = try await set.library.save(id, text: "春茶一两", from: opened.version)
        _ = try await set.library.create(in: set.place, folder: "日记", name: "二", text: "黄酒")
        _ = try await set.library.attach(Data([1, 2]), name: "图.png", folder: "日记/附件", in: set.place)
        try await set.library.refresh(set.place)
        #expect(set.server.all["日记/一.md"] == "春茶一两")
        #expect(set.server.all["日记/二.md"] == "黄酒")
        #expect(set.server.all.count == 3)
        #expect(set.server.leftovers.isEmpty)
        let status = await set.library.status(of: set.place)
        #expect(status.trouble == nil && status.lastSynced != nil && !status.isSyncing)
    }

    @Test func 对面改了开着的那篇会知道() async throws {
        let set = try await Kit(["一.md": "春茶\n"])
        let id = try await set.id("一.md")
        let old = try await set.library.open(id)
        let events = set.library.events()
        set.server.put("春茶\n黄酒\n", "一.md")
        try await set.library.refresh(set.place)
        for await event in events where event == .incoming(doc: id) { break }
        guard case let .changedOnDisk(text, _) = try await set.library.save(id, text: "春茶\n绿茶\n", from: old.version) else {
            Issue.record("把对面的盖掉了")
            return
        }
        #expect(text == "春茶\n黄酒\n")
        #expect(try await set.library.search("黄酒").count == 1)
        // 被换下来的那一份在历史里。
        #expect(try await set.library.history(of: id).map(\.text) == ["春茶\n"])
    }

    @Test func 应用里删的改名的不用再问() async throws {
        let set = try await Kit(Dictionary(uniqueKeysWithValues: (0..<8).map { ("\($0).md", "第 \($0) 篇") }))
        for at in 0..<6 { try await set.library.trash(set.id("\(at).md")) }
        _ = try await set.library.move(set.id("6.md"), to: "新的/六.md")
        try await set.library.refresh(set.place)
        #expect(await set.library.status(of: set.place).held == [])
        #expect(set.server.all == ["新的/六.md": "第 6 篇", "7.md": "第 7 篇"])
    }

    @Test(arguments: [true, false]) func 对面少了一大批先问人(_ reallyGone: Bool) async throws {
        let files = Dictionary(uniqueKeysWithValues: (0..<8).map { ("\($0).md", "第 \($0) 篇") })
        let set = try await Kit(files)
        for at in 0..<6 { set.server.delete("\(at).md") }
        try await set.library.refresh(set.place)
        #expect(await set.library.status(of: set.place).held.count == 6)
        #expect(try await set.library.docs().count == 8)
        try await set.library.answerHeld(set.place, reallyGone: reallyGone)
        #expect(await set.library.status(of: set.place).held == [])
        #expect(try await set.library.docs().count == (reallyGone ? 2 : 8))
        #expect(set.server.all.count == (reallyGone ? 2 : 8))
        #expect(try await set.library.trashed(in: set.place).count == (reallyGone ? 6 : 0))
    }

    @Test func 登录失效说得清楚也不动文件() async throws {
        let set = try await Kit(["一.md": "春茶"])
        set.server.password = "换了"
        await #expect(throws: Trouble.self) { try await set.library.refresh(set.place) }
        #expect(await set.library.status(of: set.place).trouble == Trouble(.badCredentials, "账号或密码不对"))
        #expect(try await set.library.docs().count == 1)
        set.server.password = "密码"
        try await set.library.refresh(set.place)
        #expect(await set.library.status(of: set.place).trouble == nil)
    }

    @Test func 连不上的不加进来() async throws {
        let (home, server, secrets) = (Scratch(), FakeDAV(), Secrets())
        let library = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
        let origin = Place.Origin.webdav(address: FakeDAV.address, user: "小陈")
        await #expect(throws: Trouble(.badCredentials, "账号或密码不对")) { try await library.addRemote(name: "家里", origin: origin, secret: "错的") }
        #expect(await library.places.isEmpty)
        #expect(secrets.all.isEmpty)
        _ = try await library.addRemote(name: "家里", origin: origin, secret: "密码")
        await #expect(throws: Trouble.self) { try await library.addRemote(name: "又一个", origin: origin, secret: "密码") }
        #expect(await library.places.count == 1)
    }

    @Test func 密码只在密码库里() async throws {
        let (home, server, secrets) = (Scratch(), FakeDAV(), Secrets())
        server.password = "qiaokeli2026"
        let library = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
        let place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "qiaokeli2026")
        _ = try await library.create(in: place.id, folder: "", name: "一", text: "春茶")
        try await library.refresh(place.id)
        server.password = "换了"
        do { try await library.refresh(place.id) } catch { #expect(!"\(error)".contains("qiaokeli")) }
        #expect(secrets.all.values.contains("qiaokeli2026"))
        let names = FileManager.default.enumerator(atPath: home.url.path(percentEncoded: false))?.compactMap { $0 as? String } ?? []
        #expect(names.count > 5)
        for name in names { #expect((try? Data(contentsOf: home.file(name)))?.range(of: Data("qiaokeli".utf8)) == nil, "\(name)") }
        try await library.remove(place: place.id)
        #expect(secrets.all.isEmpty)
    }

    @Test func 断开再连上没传出去的字还在() async throws {
        let set = try await Kit(["一.md": "春茶"])
        let id = try await set.id("一.md")
        _ = try await set.library.save(id, text: "春茶一两", from: set.library.open(id).version)
        try await set.library.remove(place: set.place)
        #expect(set.server.all == ["一.md": "春茶"])
        let again = try await set.library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码")
        try await set.library.refresh(again.id)
        #expect(set.server.all == ["一.md": "春茶一两"])
        #expect(try await set.id("一.md") == id)
    }

    @Test func 只看不改的只取不传() async throws {
        let set = try await Kit(["一.md": "春茶"])
        try await set.library.setReadOnly(true, place: set.place)
        set.server.forgetRequests()
        set.server.put("秋茶", "一.md")
        try await set.library.refresh(set.place)
        #expect(try await set.library.open(set.id("一.md")).text == "秋茶")
        #expect(set.server.requests.allSatisfy { ["GET", "PROPFIND", "HEAD"].contains($0.method) })
    }

    @Test(.timeLimit(.minutes(1))) func 开着的时候写完自己会传() async throws {
        let (home, server) = (Scratch(), FakeDAV())
        let library = try Library(
            home: home.url, device: "书房", secrets: Secrets(), transport: server,
            pace: .init(look: .milliseconds(100), sync: .milliseconds(200), settle: .milliseconds(20)))
        let place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码")
        await library.start()
        _ = try await library.create(in: place.id, folder: "", name: "一", text: "春茶")
        while server.all["一.md"] != "春茶" { try await Task.sleep(for: .milliseconds(10)) }
        server.put("黄酒", "二.md")
        while try await library.docs().count < 2 { try await Task.sleep(for: .milliseconds(10)) }
        await library.stop()
    }

    @Test(.timeLimit(.minutes(1))) func 挡不住同时写的服务器写完会自己回头看() async throws {
        let home = Scratch(), server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false))
        let library = try Library(
            home: home.url, device: "书房", secrets: Secrets(), transport: server,
            pace: .init(look: .seconds(3_600), sync: .seconds(3_600), settle: .milliseconds(20), recheck: .milliseconds(200)))
        let place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码")
        // 停了再开也一样。
        for name in ["一", "二"] {
            await library.start()
            _ = try await library.create(in: place.id, folder: "", name: name, text: name)
            while server.all["\(name).md"] != name { try await Task.sleep(for: .milliseconds(10)) }
            // 正好被没看见的人盖掉了，谁也没再动过。
            server.put("别人的\(name)", "\(name).md")
            while server.all["\(name).md"]?.contains("\n") != true { try await Task.sleep(for: .milliseconds(10)) }
            let all = server.all["\(name).md"]!
            #expect(all.contains("别人的") && all.split(separator: "\n").contains { $0 == name })
            await library.stop()
        }
    }
}
