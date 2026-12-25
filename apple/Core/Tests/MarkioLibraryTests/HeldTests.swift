import Foundation
@testable import MarkioLibrary
import Testing

/// 一大批不见了，问了没答不能当成答了。Git 的在 `GitRaceTests` 里。
@Suite struct HeldTests {
    private func five(_ kind: String) async throws -> Rig {
        let rig = Rig(kind == "WebDAV" ? FakeDAV() : FakeS3() as any FakeServer)
        try rig.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\($0).md", words($0 * 10..<$0 * 10 + 7)) }))
        try await rig.sync()
        // 刚写的过一会儿才算有把握。
        rig.clock.change { $0 += 60 }
        try await rig.sync()
        return rig
    }

    private func put(_ rig: Rig, _ text: String?, _ path: String) {
        if let dav = rig.server as? FakeDAV { text.map { dav.put($0, path) } ?? dav.delete(path) }
        if let s3 = rig.server as? FakeS3 { text.map { s3.put($0, path) } ?? s3.delete(path) }
    }

    /// 中间改过一篇、别人补回来一篇，都不算答过：那几篇一直不动。
    @Test(arguments: ["WebDAV", "S3"], [(false, true), (false, false), (true, true), (true, false)])
    func 对面全没了问到人答为止(_ kind: String, _ how: (restores: Bool, isGone: Bool)) async throws {
        let rig = try await five(kind)
        for path in rig.server.all.keys { put(rig, nil, path) }
        var here = rig.disk.all()
        #expect(try await rig.sync().held.count == 5)
        here["0.md"] = "问着的时候改了一篇\n"
        try rig.put(["0.md": "问着的时候改了一篇\n"])
        if how.restores { put(rig, here["1.md"], "1.md") }
        let want = (how.restores ? [0, 2, 3, 4] : [0, 1, 2, 3, 4]).map { "\($0).md" }
        for _ in 0..<3 {
            #expect(try await rig.sync().held == want)
            #expect(try rig.disk.all() == here && rig.folder.trashed().isEmpty)
            // 改过的也先不往对面放。
            #expect(rig.server.all.count == (how.restores ? 1 : 0))
        }
        // 问着的时候新写的不受牵连。
        here["新的.md"] = "新的\n"
        try rig.put(["新的.md": "新的\n"])
        let report = try await rig.sync()
        #expect(report.held.count == want.count && rig.server.all["新的.md"] == "新的\n")

        let engine = try rig.engine()
        try how.isGone ? engine.approve(report.held) : engine.putBack(report.held)
        try await rig.sync()
        #expect(try await rig.sync().held.isEmpty)
        // 说是真删的：没改过的进回收站，改过的留下来传上去。
        if how.isGone { for path in want.dropFirst() { here[path] = nil } }
        #expect(rig.disk.all() == here && rig.server.all == here)
        #expect(try rig.folder.trashed().count == (how.isGone ? want.count - 1 : 0))
    }

    /// 反过来，本地一下全没了：又写了一篇同名的，别的还是要问。
    @Test(arguments: ["WebDAV", "S3"]) func 本地全没了问到人答为止(_ kind: String) async throws {
        let rig = try await five(kind), there = rig.server.all
        for path in there.keys { try FileManager.default.removeItem(at: rig.disk.file(path)) }
        #expect(try await rig.sync().held.count == 5)
        try rig.put(["0.md": there["0.md"] ?? ""])
        for _ in 0..<2 {
            #expect(try await rig.sync().held == ["1.md", "2.md", "3.md", "4.md"])
            #expect(rig.server.all == there)
        }
        try rig.engine().putBack(["1.md", "2.md", "3.md", "4.md"])
        #expect(try await rig.sync().held.isEmpty)
        #expect(rig.disk.all() == there)
    }

    /// 都放回来了，就没什么可问的。以后再少一两篇，照平常的删。
    @Test func 都放回来了就不问了() async throws {
        let rig = try await five("WebDAV"), here = rig.disk.all()
        for path in here.keys { put(rig, nil, path) }
        try await rig.sync()
        for (path, text) in here { put(rig, text, path) }
        #expect(try await rig.sync().held.isEmpty)
        put(rig, nil, "0.md")
        #expect(try await rig.sync().held.isEmpty)
        #expect(rig.disk.all().count == 4)
    }

    /// 关掉再打开，问着的还问着。
    @Test func 关掉再打开还在问() async throws {
        let (home, server, secrets) = (Scratch(), FakeDAV(), Secrets())
        for at in 0..<5 { server.put("第 \(at) 篇", "\(at).md") }
        let library = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
        let place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码").id
        try await library.refresh(place)
        for at in 0..<5 { server.delete("\(at).md") }
        try await library.refresh(place)
        #expect(await library.status(of: place).held.count == 5)
        await library.stop()
        // 这中间对面放回来一篇，别的还是没有。
        server.put("第 0 篇", "0.md")
        let again = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
        try await again.refresh(place)
        #expect(await again.status(of: place).held.count == 4)
        try await again.answerHeld(place, reallyGone: false)
        #expect(await again.status(of: place).held.isEmpty)
        #expect(server.all.count == 5)
    }

    /// 问着的时候有一夹这一趟列不出来：没看清楚不算答过，后来放回来一篇，别的还在问。
    @Test func 问着的时候有一夹看不清() async throws {
        let dav = FakeDAV(), rig = Rig(dav)
        for at in 0..<8 { dav.put("日记第 \(at) 篇", "日记/\(at).md") }
        for at in 0..<4 { dav.put("别的第 \(at) 篇", "\(at).md") }
        try await rig.sync()
        for at in 0..<5 { dav.delete("日记/\(at).md") }
        let asked = try await rig.sync().held
        #expect(asked.count == 5)
        dav.fail { $0.method == "PROPFIND" && $0.url.path(percentEncoded: false).contains("日记") ? .status(500) : nil }
        #expect(try await rig.sync().held == asked)
        dav.fail(nil)
        dav.put("日记第 0 篇", "日记/0.md")
        #expect(try await rig.sync().held == Array(asked.dropFirst()))
        #expect(try rig.folder.trashed().isEmpty)
        // 答了就照办，不会一直问。
        try rig.engine().approve(Array(asked.dropFirst()))
        #expect(try await rig.sync().held.isEmpty)
        #expect(try rig.folder.trashed().count == 4)
    }

    /// 挡不住同时写的服务器上，刚写过去就全没了：人看过才答的，说是真的删了就照办，不能又传一遍。
    @Test func 刚写过去就清空了答了真是删的() async throws {
        let dav = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false)), rig = Rig(dav)
        try rig.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\($0).md", words($0 * 10..<$0 * 10 + 7)) }))
        try await rig.sync()
        for at in 0..<5 { dav.delete("\(at).md") }
        #expect(try await rig.sync(approving: true).held.count == 5)
        // 答完又改过的那一篇，还是要留下。
        try rig.put(["4.md": "答完又写的\n"])
        for _ in 0..<2 { try await rig.sync() }
        #expect(dav.all == ["4.md": "答完又写的\n"] && rig.disk.all() == dav.all)
        #expect(try rig.folder.trashed().count == 4)
    }

    /// 等人答的时候不一直回头去看。
    @Test func 问着的时候不一直敲门() async throws {
        let (home, server) = (Scratch(), FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false)))
        let library = try Library(home: home.url, device: "书房", secrets: Secrets(), transport: server, pace: .init(look: .seconds(3_600), sync: .seconds(3_600), settle: .zero, recheck: .milliseconds(100), doze: .zero))
        let place = try await library.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码").id
        for at in 0..<5 { _ = try await library.create(in: place, folder: "", name: "\(at)", text: "第 \(at) 篇") }
        try await library.refresh(place)
        let names = server.all.keys
        #expect(names.count == 5)
        for name in names { server.delete(name) }
        try await library.refresh(place)
        #expect(await library.status(of: place).held.count == 5)
        await library.start()
        try await Task.sleep(for: .milliseconds(700))
        server.forgetRequests()
        try await Task.sleep(for: .milliseconds(1_000))
        #expect(server.requests.isEmpty, "没人动，问了 \(server.requests.count) 次")
        try await library.answerHeld(place, reallyGone: true)
        #expect(server.all.isEmpty)
        #expect(try await library.docs().isEmpty)
        await library.stop()
    }
}
