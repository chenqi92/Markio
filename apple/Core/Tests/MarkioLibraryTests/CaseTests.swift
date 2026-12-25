import Foundation
import Testing
@testable import MarkioLibrary

/// Mac 的磁盘多半不分大小写。分大小写的机器上造不出这些情形，跳过。
private let isBlind = Folder(Scratch.shared.url).isCaseBlind

private extension Scratch {
    static let shared = Scratch()

    func rename(_ old: String, _ new: String) throws {
        guard rename_(file(old), file(new)) == 0 else { throw CocoaError(.fileWriteUnknown) }
    }

    private func rename_(_ old: URL, _ new: URL) -> Int32 { Foundation.rename(old.path(percentEncoded: false), new.path(percentEncoded: false)) }
}

@Suite(.enabled(if: isBlind))
struct CaseTests {
    @Test func 只改大小写的名字对面跟着改() async throws {
        let rig = Rig.dav()
        try rig.put(["Tea.md": "春茶", "酒.md": "黄酒"])
        try await rig.sync()
        try rig.disk.rename("Tea.md", "tea.md")
        try await rig.sync()
        #expect(rig.disk.all() == rig.server.all)
        #expect(rig.server.all.keys.contains("tea.md"))
        // 改名又改字的也一样。
        try rig.disk.rename("tea.md", "TEA.md")
        try rig.disk.put("秋茶", "TEA.md")
        let report = try await rig.sync()
        #expect(report.troubles.isEmpty)
        #expect(rig.disk.all() == rig.server.all)
        #expect(rig.server.all == ["TEA.md": "秋茶", "酒.md": "黄酒"])
    }

    /// 对面的两个文件夹落进同一个里。不能把对面的改名，不然两台电脑会改个没完。
    @Test func 文件夹只差大小写的按对面的认() async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        server.put("春茶", "Notes/茶.md")
        try await rig.sync()
        // 另一台电脑上叫 notes，里面又多了一篇。
        server.put("黄酒", "notes/酒.md")
        try rig.put(["Notes/酒.md": "黄酒"])
        try await rig.sync()
        let before = server.requests.count
        try rig.put(["Notes/酒.md": "黄酒一两"])
        rig.clock.change { $0 += 60 }
        try await rig.sync()
        let report = try await rig.sync()
        #expect(!report.didWork)
        #expect(server.all == ["Notes/茶.md": "春茶", "notes/酒.md": "黄酒一两"])
        #expect(!server.requests.dropFirst(before).contains { $0.method == "DELETE" || $0.method == "MOVE" && !$0.url.path().contains(".markio-tmp") })
    }

    @Test(arguments: [true, false]) func 对面两个只差大小写的放不下的那个说出来(_ isKnown: Bool) async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        server.put("春茶", "tea.md")
        if isKnown {
            // 以前同步过 tea.md，后来本地让 Tea.md 占了那个位置，对面又改过 tea.md。
            try await rig.sync()
            try rig.disk.rename("tea.md", "Tea.md")
            try rig.disk.put("黄酒", "Tea.md")
            server.put("秋茶", "tea.md")
        } else {
            server.put("黄酒", "Tea.md")
        }
        let first = try await rig.sync()
        if isKnown {
            // 说好的只有这一篇，它在本地没了就是全没了：多写了一篇不算答过，人答了才往下走。
            #expect(first.held == ["tea.md"])
            #expect(try await rig.sync(approving: true).held == ["tea.md"])
        }
        try await rig.sync()
        let before = server.requests.count
        let report = try await rig.sync()
        // 说得清楚，也不会一趟一趟地重来。
        #expect(report.troubles.count == 1)
        #expect(report.troubles.first?.value.contains("只差大小写") == true)
        #expect(server.requests.count - before < 6)
        #expect(server.all.count == 2)
        #expect(rig.disk.all().count == 1)
    }

    @Test func 列表里也只剩新名字还是原来那一篇() async throws {
        let (disk, home, place) = (Scratch(), Scratch(), UUID())
        let catalog = try Catalog(home.file("catalog.sqlite")), index = Index(home.file("index.sqlite"))
        let survey = Survey(place: place, folder: Folder(disk.url), catalog: catalog, index: index) {}
        try disk.put("春茶", "Tea.md")
        try disk.put("黄酒", "Notes/酒.md")
        _ = try await survey.run()
        let before = Dictionary(uniqueKeysWithValues: catalog.rows(in: place).values.map { ($0.hash, $0.id) })
        try disk.rename("Tea.md", "tea.md")
        try disk.rename("Notes", "notes")
        _ = try await survey.run()
        let rows = catalog.rows(in: place)
        #expect(Set(rows.keys) == ["notes/酒.md", "tea.md"])
        #expect(Dictionary(uniqueKeysWithValues: rows.values.map { ($0.hash, $0.id) }) == before)
    }
}
