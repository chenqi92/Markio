import Foundation
import Testing
@testable import MarkioLibrary

/// 收藏、最近打开、上次开着什么。
@Suite struct MarksTests {
    private func again(_ desk: Desk) throws -> Library { try Library(home: desk.home.url, device: "书房", secrets: Secrets()) }

    @Test func 收藏跟着改名走() async throws {
        let desk = try await Desk(["茶/绿茶.md": "嫩\n", "茶/云南/普洱.md": "熟\n", "a.csv": "1\n"])
        let events = desk.library.events()
        for path in ["茶/绿茶.md", "茶/云南", "a.csv"] { try await desk.library.setStar(true, path: path, in: desk.place) }
        for await event in events where event == .docs(place: desk.place) { break }
        #expect(await desk.library.stars.map(\.name) == ["绿茶", "云南", "a.csv"])
        #expect(await desk.library.stars.map(\.isFolder) == [false, true, false])
        try await desk.library.setStar(true, path: "a.csv", in: desk.place)
        #expect(await desk.library.stars.count == 3)
        _ = try await desk.library.move(path: "茶/绿茶.md", to: "绿茶.md", in: desk.place)
        try await desk.library.moveFolder("茶", to: "好茶", in: desk.place)
        #expect(await desk.library.stars.map(\.path) == ["绿茶.md", "好茶/云南", "a.csv"])
        // 在别处改了名的文件也跟得上。应用被杀掉也还在。
        try FileManager.default.moveItem(at: desk.folder.file("绿茶.md"), to: desk.folder.file("新茶.md"))
        try await desk.library.refresh(desk.place)
        #expect(await desk.library.stars.map(\.path) == ["新茶.md", "好茶/云南", "a.csv"])
        #expect(try await again(desk).stars.map(\.path) == ["新茶.md", "好茶/云南", "a.csv"])
        try await desk.library.setStar(false, path: "新茶.md", in: desk.place)
        // 扔掉的不列，还原了又在。
        try await desk.library.trash(path: "a.csv", in: desk.place)
        #expect(await desk.library.stars.map(\.path) == ["好茶/云南"])
        try await desk.library.restore(#require(await desk.library.binned().first))
        #expect(await desk.library.stars.map(\.path) == ["好茶/云南", "a.csv"])
        await #expect(throws: Trouble.self) { try await desk.library.setStar(true, path: "没有.md", in: desk.place) }
    }

    @Test func 最近打开的里外都算() async throws {
        let desk = try await Desk(["一.md": "# 标题\n", "二.txt": "2\n", "三.md": "3\n"]), away = Scratch()
        try away.put("外\n", "外.md")
        let one = try await desk.card("一.md").id
        _ = try await desk.library.open(one)
        _ = try await desk.library.open(path: "二.txt", in: desk.place)
        let loose = try await desk.library.open(file: away.file("外.md"))
        // 换掉正开着的那份不算打开。
        _ = try await desk.library.open(one, quietly: true)
        var recents = await desk.library.recents
        #expect(recents.map(\.name) == ["外", "二.txt", "一"] && recents.map(\.place) == [nil, desk.place, desk.place])
        #expect(recents[0].path == away.file("外.md").path(percentEncoded: false))
        _ = try await desk.library.open(one)
        _ = try await desk.library.move(one, to: "茶/甲.md")
        recents = await desk.library.recents
        #expect(recents.map(\.path).prefix(2) == ["茶/甲.md", away.file("外.md").path(percentEncoded: false)] && recents[0].id == one)
        #expect(try await again(desk).recents.map(\.id) == recents.map(\.id))
        #expect(await desk.library.recentFiles == [RecentFile(id: loose.id, name: "外")])
        // 不在了的不列。
        try await desk.library.trash(one)
        #expect(await desk.library.recents.map(\.name) == ["外", "二.txt"])
        await desk.library.forgetRecentFiles()
        #expect(await desk.library.recents.map(\.name) == ["二.txt"])
        await desk.library.forgetRecent(recents[2].id)
        #expect(await desk.library.recents.isEmpty)
    }

    @Test func 最多五十个外面的不把里面的挤掉() async throws {
        let desk = try await Desk(Dictionary(uniqueKeysWithValues: (0..<55).map { ("\($0).md", "\($0)\n") })), away = Scratch()
        try away.put("外\n", "外.md")
        let loose = try await desk.library.open(file: away.file("外.md")).id
        for card in try await desk.library.docs().sorted(by: { $0.path < $1.path }) { _ = try await desk.library.open(card.id) }
        #expect(await desk.library.recents.count == 50)
        #expect(await desk.library.recentFiles.map(\.id) == [loose])
        // 被挤出去的外面的文件，记着的编号还打得开。
        #expect(try await again(desk).open(loose).text == "外\n")
    }

    @Test func 以前记的还读得到() async throws {
        let (home, away) = (Scratch(), Scratch())
        try away.put("外\n", "外.md")
        let id = UUID(), path = away.file("外.md").path(percentEncoded: false)
        try home.put("[{\"id\":\"\(id.uuidString)\",\"name\":\"外\",\"date\":700000000,\"path\":\"\(path)\"}]", "loose.json")
        let library = try Library(home: home.url, device: "书房", secrets: Secrets())
        #expect(await library.recents == [Recent(id: id, place: nil, path: path, name: "外", date: Date(timeIntervalSinceReferenceDate: 700_000_000))])
        #expect(try await library.open(id).text == "外\n")
        #expect(home.text("loose.json") == nil && home.text("recents.json") != nil)
        await library.forgetRecents()
        #expect(try await Library(home: home.url, device: "书房", secrets: Secrets()).recents.isEmpty)
    }

    @Test func 坏了的当没有() async throws {
        let home = Scratch()
        for name in ["recents.json", "stars.json", "session.json"] { try home.put("{不是", name) }
        let library = try Library(home: home.url, device: "书房", secrets: Secrets())
        #expect(await library.recents.isEmpty)
        #expect(await library.stars.isEmpty)
        #expect(await library.lastSession() == nil)
    }

    private func session(_ desk: Desk, _ paths: [String]) async throws -> Session {
        var now = Session()
        for path in paths {
            let opened = try await desk.library.open(path: path, in: desk.place)
            now.tabs.append(.init(doc: opened.card.id, place: desk.place, path: path, view: .source, select: [3..<5], top: 2, folded: [0], isPinned: path == paths[0]))
        }
        now.current = now.tabs.last?.doc
        (now.side.view, now.side.width, now.side.open) = (.search, 312, [.init(place: desk.place, path: "茶")])
        return now
    }

    @Test func 开着什么关了再开还是那样() async throws {
        let desk = try await Desk(["一.md": "1\n", "茶/二.txt": "2\n", "三.md": "3\n"])
        var now = try await session(desk, ["一.md", "茶/二.txt", "三.md"])
        now.closed = [now.tabs[0]]
        await desk.library.remember(now)
        #expect(await desk.library.lastSession() == now)
        // 一秒里写下去，应用被杀掉也不丢。
        for _ in 0..<60 where desk.home.text("session.json") == nil { try await Task.sleep(for: .milliseconds(50)) }
        #expect(try await again(desk).lastSession() == now)
        // 停下来、到后台去的时候不等那一秒。
        now.side.width = 300
        await desk.library.remember(now)
        await desk.library.pause()
        #expect(try await again(desk).lastSession()?.side.width == 300)
        now.side.width = 280
        await desk.library.remember(now)
        await desk.library.stop()
        #expect(try await again(desk).lastSession()?.side.width == 280)
    }

    @Test func 改过名的跟着不在了的去掉() async throws {
        let desk = try await Desk(["一.md": "1\n", "二.txt": "2\n", "三.md": "3\n"])
        let now = try await session(desk, ["一.md", "二.txt", "三.md"])
        await desk.library.remember(now)
        _ = try await desk.library.move(path: "二.txt", to: "茶/乙.txt", in: desk.place)
        try await desk.library.trash(path: "三.md", in: desk.place)
        let last = try #require(await desk.library.lastSession())
        #expect(last.tabs.map(\.path) == ["一.md", "茶/乙.txt"] && last.tabs.map(\.doc) == now.tabs.prefix(2).map(\.doc))
        // 当前那个没了，停在最后一个上。本来就停在书架的还停在书架。
        #expect(last.current == now.tabs[1].doc)
        var shelf = now
        shelf.current = nil
        await desk.library.remember(shelf)
        #expect(await desk.library.lastSession()?.current == nil)
    }

    @Test func 多写了不认识的也读得出来少了的当没有() throws {
        let one = Session.Tab(doc: UUID(), place: nil, path: "a.md")
        var now = Session()
        now.tabs = [one]
        var json = try #require(JSONSerialization.jsonObject(with: JSONEncoder().encode(now)) as? [String: Any])
        json["以后加的"] = 1
        #expect(try JSONDecoder().decode(Session.self, from: JSONSerialization.data(withJSONObject: json)) == now)
        json["tabs"] = nil
        #expect(throws: (any Error).self) { try JSONDecoder().decode(Session.self, from: JSONSerialization.data(withJSONObject: json)) }
    }
}

/// 以前的版本留哪些。
@Suite struct HistoryTests {
    private struct Case: Decodable {
        var name: String
        var now: Double
        var versions: [[Double]]
        var kept: [Double]
    }

    @Test func 几端一样的用例() throws {
        for one in try cases("history.json", "now versions kept", as: Case.self) {
            let all = one.versions.enumerated().map { History.Kept(at: $1[0], size: Int($1[1]) << 10, id: $0) }
            #expect(History.thin(all, now: one.now).map(\.at).sorted() == one.kept, "\(one.name)")
        }
    }

    @Test func 大文件反复存涨不起来() throws {
        let home = Scratch(), doc = UUID(), start = Date(timeIntervalSinceReferenceDate: 800_000_000)
        let history = try History(home.file("历史.sqlite"))
        // 3 MB 的，每分钟存一次，存了半小时。
        for at in 0..<30 { try history.keep(String(repeating: "茶", count: 1 << 20) + "\(at)", of: doc, date: start + Double(at) * 60) }
        #expect(try history.versions(of: doc).count == 3)
        // 一次改了很多的，不管隔了多久都留。
        try history.keep(String(repeating: "酒", count: 1 << 20), of: doc, date: start + 1_795, always: true)
        #expect(try history.versions(of: doc).first?.text.first == "酒")
        // 小的照旧，两分钟内每次都留。
        for at in 0..<5 { try history.keep("茶 \(at)", of: UUID(uuidString: "00000000-0000-0000-0000-000000000001")!, date: start + Double(at)) }
        #expect(try history.versions(of: UUID(uuidString: "00000000-0000-0000-0000-000000000001")!).count == 5)
    }
}
