import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 挪地方、抄一份：挪到仓库不收的地方不是删除，对面已经有的内容不用再传。
extension RealGit { @Suite struct GitMoveTests {
    /// 草稿不要、大图要放进大文件、有一处是别的仓库。里面几篇，两台都有。
    private func picky() async throws -> (server: FakeGit, one: Rig, two: Rig) {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        server.commit([".gitignore": "草稿/\n", ".gitattributes": "大/*.psd filter=lfs\n", "日记.md": words(1..<10), "画.psd": "原图", "别的.md": "别的", "三.md": "三"])
        server.commit([.init(path: "子仓库", data: Data(String(repeating: "1", count: 40).utf8), mode: GitEntry.module)])
        try await one.fine()
        try await two.fine()
        return (server, one, two)
    }

    /// 挪走又接着写，新的还在等停笔：旧的也先留着，两样一起过去，别处不会看见它没了一阵子。
    @Test(arguments: ["读书/日记.md", "读书/换了名字.md"]) func 挪走还在写的旧的也先不删(_ now: String) async throws {
        let (server, one, _) = try await picky()
        try one.move("日记.md", now)
        try one.put([now: "写在前面\n\n" + words(1..<10)])
        one.clock.change { $0 = .now }
        server.forgetRequests()
        #expect(try await one.sync(pause: 600).isWaiting)
        #expect(server.pushes == 0 && server.all["日记.md"] == words(1..<10))
        try await one.fine()
        #expect(server.pushes == 1 && server.all["日记.md"] == nil)
        same(server, one)
    }

    /// 早就在仓库里的，挪到了写明不要的文件夹里：还是那一篇，跟着改名，以后照常同步。
    @Test(arguments: [true, false]) func 挪进不要的文件夹不能从仓库里删掉(_ isHeldFirst: Bool) async throws {
        let (server, one, two) = try await picky()
        try one.put(["草稿/一直在的.md": "从来不推"])
        try await one.fine()
        try one.move("日记.md", "草稿/日记.md")
        // 正写着别的，先只收一趟，也不能把它忘了。
        if isHeldFirst { #expect(try await one.sync(isHolding: true).isWaiting) }
        try await one.fine()
        try await two.fine()
        #expect(server.all["日记.md"] == nil && server.all["草稿/日记.md"] == words(1..<10))
        #expect(try two.disk.all() == server.all && two.folder.trashed().isEmpty)
        try two.put(["草稿/日记.md": "手机改的\n\n" + words(1..<10)])
        try await two.fine()
        try await one.fine()
        #expect(one.disk.text("草稿/日记.md") == "手机改的\n\n" + words(1..<10))
        #expect(!server.names.contains("草稿/一直在的.md"))
        server.check()
    }

    /// 挪过去又改过：说不准是不是要推，新的不推，对面原来的也不删，说出来。人把它删了，才是真的删。
    @Test func 挪进去又改过的先不删对面的() async throws {
        let (server, one, two) = try await picky()
        try one.move("日记.md", "草稿/日记.md")
        try one.put(["草稿/日记.md": words(1..<10) + "又写了一句\n"])
        for _ in 0..<2 {
            #expect(try await one.sync().troubles["日记.md"]?.contains("草稿/日记.md") == true)
            #expect(server.all["日记.md"] == words(1..<10) && server.all["草稿/日记.md"] == nil)
        }
        try await two.fine()
        #expect(two.disk.text("日记.md") == words(1..<10))
        try FileManager.default.removeItem(at: one.disk.file("草稿/日记.md"))
        try await one.fine()
        try await two.fine()
        #expect(server.all["日记.md"] == nil)
        same(server, one, two)
    }

    /// 不要的文件夹里一直有一份一样的，那不是挪过去的：删就是删，不要的也不能因此推上去。
    @Test func 早就在那里的不算挪过去的() async throws {
        let (server, one, two) = try await picky()
        try one.put(["草稿/日记.md": words(1..<10)])
        try await one.fine()
        try FileManager.default.removeItem(at: one.disk.file("日记.md"))
        try await one.fine()
        try await two.fine()
        #expect(!server.names.contains { $0.hasSuffix("日记.md") })
        #expect(try two.folder.trashed().map(\.path) == ["日记.md"])
        #expect(one.disk.text("草稿/日记.md") == words(1..<10))
    }

    /// 新的地方根本推不上去（别的仓库里、要放进大文件的）：对面原来那份留着，说出来。
    @Test(arguments: [("日记.md", "子仓库/日记.md", false), ("日记.md", "子仓库/换了名字.md", false), ("画.psd", "大/画.psd", true)])
    func 挪到推不上去的地方对面原来的留着(_ old: String, _ now: String, _ isEdited: Bool) async throws {
        let (server, one, two) = try await picky()
        let text = server.all[old]
        try one.move(old, now)
        if isEdited { try one.put([now: "改过的图"]) }
        for _ in 0..<2 {
            let report = try await one.sync()
            #expect(report.troubles[now] != nil && report.troubles[old]?.contains(now) == true)
            #expect(server.all[old] == text)
        }
        try await two.fine()
        #expect(two.disk.text(old) == text)
        // 挪回来就没事了。
        try one.move(now, old)
        try await one.fine()
        try await two.fine()
        same(server, one, two)
    }

    /// 留着的那份，不能因为别处新写了一篇同名的就删了：光名字一样，不等于挪到了那里。
    @Test func 别处新写一篇同名的留着的还留着() async throws {
        let (server, one, two) = try await picky()
        try one.move("日记.md", "草稿/日记.md")
        try one.put(["草稿/日记.md": "写在前面\n\n" + words(1..<10)])
        #expect(try await one.sync().troubles["日记.md"] != nil)
        try one.put(["读书/日记.md": "完全是另一篇"])
        try await one.sync()
        #expect(server.all["日记.md"] == words(1..<10) && server.all["读书/日记.md"] == "完全是另一篇")
        try await two.fine()
        #expect(two.disk.text("日记.md") == words(1..<10))
    }

    /// 不要的文件夹里原来就有一篇草稿，挪过去把它盖掉了：位置不新，内容是新的，也认得出。
    @Test func 挪过去盖掉原来的草稿也认得出() async throws {
        let (server, one, two) = try await picky()
        try one.put(["草稿/旧的.md": "从来没有推过"])
        try await one.fine()
        try FileManager.default.removeItem(at: one.disk.file("草稿/旧的.md"))
        try one.move("日记.md", "草稿/旧的.md")
        try await one.fine()
        #expect(server.all["日记.md"] == nil && server.all["草稿/旧的.md"] == words(1..<10))
        try await two.fine()
        same(server, one, two)
    }

    /// 对面已经有一样的，抄多少份都不用再传；这台上有一样的，也不用再取。
    @Test(arguments: ["sha1", "sha256"]) func 抄一份挪一夹都不再传一遍内容(_ format: String) async throws {
        let server = FakeGit(format), one = Rig(server), two = Rig(server, name: "手机")
        // 两个一模一样的，挪的时候认不出谁是谁。
        for name in ["图/a.png", "图/b.png"] { try one.disk.put(noise(300 << 10), name) }
        try one.put(["一.md": "![](图/a.png)"])
        try await one.fine()
        try await two.fine()
        func turn(_ what: String) async throws {
            server.forgetRequests()
            try await one.fine()
            let sent = server.requests.filter(FakeGit.isPush).reduce(0) { $0 + ($1.body?.count ?? 0) }
            #expect(sent < 100_000, "\(what)：发了 \(sent) 个字节")
            server.forgetRequests()
            try await two.fine()
            #expect(server.blobs == 0, "\(what)：又取了 \(server.blobs) 次")
            same(server, one, two)
        }
        try one.disk.put(noise(300 << 10), "归档/a.png")
        try await turn("抄一份")
        try FileManager.default.moveItem(at: one.disk.file("图"), to: one.disk.file("挪过的图"))
        try await turn("挪一夹")
        #expect(server.names == ["一.md", "归档/a.png", "挪过的图/a.png", "挪过的图/b.png"].sorted())
    }

    /// 在应用外面挪走、换了名字、又接着写：三样一起也认得出，原来那份先不删，说出来。
    @Test func 挪出去又换名又改过的先不删() async throws {
        let (server, one, two) = try await picky()
        try one.move("日记.md", "草稿/日记 旧.md")
        try one.put(["草稿/日记 旧.md": words(1..<10) + "\n又写了一句\n"])
        for _ in 0..<2 {
            #expect(try await one.sync().troubles["日记.md"]?.contains("草稿/日记 旧.md") == true)
            #expect(server.all["日记.md"] == words(1..<10))
        }
        try await two.fine()
        #expect(two.disk.text("日记.md") == words(1..<10))
        #expect(!server.names.contains { $0.hasPrefix("草稿/") })
    }

    /// 真的删了一篇，又写了一篇不相干的草稿：删就是删。
    @Test func 删一篇又写一篇不相干的草稿照删() async throws {
        let (server, one, _) = try await picky()
        try FileManager.default.removeItem(at: one.disk.file("日记.md"))
        try one.put(["草稿/完全另一篇.md": words(50..<58)])
        try await one.fine()
        #expect(!server.names.contains("日记.md"))
    }

    /// 挪过去的那一份这会儿读不出来：在不在、推没推都不知道，原来那份先不删。读得出来了再一起过去。
    @Test(arguments: ["锁着/0.md", "锁着/换了名字.md"]) func 挪到读不了的地方先不删(_ now: String) async throws {
        let (server, one, two) = try await five()
        try one.move("0.md", now)
        chmod(one.disk.file(now).path(percentEncoded: false), 0)
        for _ in 0..<2 {
            #expect(try await one.sync().troubles["0.md"]?.contains(now) == true)
            #expect(server.all["0.md"] == words(0..<7))
        }
        try await two.fine()
        #expect(two.disk.text("0.md") == words(0..<7))
        chmod(one.disk.file(now).path(percentEncoded: false), 0o644)
        try await one.fine()
        try await two.fine()
        #expect(server.all["0.md"] == nil && server.all[now] == words(0..<7))
        same(server, one, two)
    }

    /// 早就在那里、一直读不出来的，和后来删的哪一篇都没有关系。
    @Test func 一直读不出来的不挡着别的删() async throws {
        let (server, one, _) = try await five()
        try one.put(["锁着/0.md": words(0..<7)])
        chmod(one.disk.file("锁着/0.md").path(percentEncoded: false), 0)
        try await one.fine()
        try FileManager.default.removeItem(at: one.disk.file("0.md"))
        try await one.fine()
        #expect(!server.names.contains("0.md"))
        chmod(one.disk.file("锁着/0.md").path(percentEncoded: false), 0o644)
    }

    @Test func 应用里挪进的那一夹读不出来的先不删() async throws {
        let (server, one, _) = try await five()
        try one.move("0.md", "锁着/0.md")
        let ledger = try one.ledger()
        try ledger.move([("0.md", "锁着/0.md")])
        ledger.close()
        chmod(one.disk.file("锁着").path(percentEncoded: false), 0)
        defer { chmod(one.disk.file("锁着").path(percentEncoded: false), 0o755) }
        for _ in 0..<2 {
            #expect(try await one.sync().troubles["0.md"]?.contains("锁着/0.md") == true)
            #expect(server.all["0.md"] == words(0..<7))
        }
        chmod(one.disk.file("锁着").path(percentEncoded: false), 0o755)
        try await one.fine()
        same(server, one)
    }

    /// 写明不要、早就在仓库里的，别处把它删了，这边正好改过：照规矩不再推回去，可是要说出来，也不能算传完了。
    @Test func 别处删了的草稿我改过的要说出来() async throws {
        let (server, one, two) = try await picky()
        server.commit(["草稿/早就在的.md": words(20..<26), "普通.md": words(30..<36)])
        try await one.fine()
        try await two.fine()
        for path in ["草稿/早就在的.md", "普通.md"] {
            try FileManager.default.removeItem(at: two.disk.file(path))
            try one.put([path: (one.disk.text(path) ?? "") + "\n书房又写了\n"])
        }
        try await two.fine()
        for _ in 0..<2 {
            #expect(try await one.sync().troubles["草稿/早就在的.md"]?.contains("对面删了") == true)
            #expect(server.all["普通.md"] != nil && server.all["草稿/早就在的.md"] == nil)
        }
        let ledger = try one.ledger()
        #expect(try Engine.unsent(one.folder, ledger) == 1)
        ledger.close()
        try FileManager.default.removeItem(at: one.disk.file("草稿/早就在的.md"))
        try await one.fine()
    }

    /// 一个文件换成了同名的文件夹，那一篇放在里面：在同一个提交里换过去，不会自己挡着自己。
    @Test(arguments: [false, true]) func 文件换成同名的文件夹(_ isEdited: Bool) async throws {
        let (server, one, two) = try await five()
        let text = words(0..<7) + (isEdited ? "\n又写了\n" : "")
        try FileManager.default.removeItem(at: one.disk.file("0.md"))
        try one.put(["0.md/0.md": text])
        // 正写着的、只收的时候先都不动。
        #expect(try await one.sync(isHolding: true).isWaiting)
        #expect(server.count() == 1 && server.all["0.md"] == words(0..<7))
        try await one.fine()
        #expect(server.count() == 2 && server.all["0.md/0.md"] == text && server.all["0.md"] == nil)
        for _ in 0..<2 { try await two.sync() }
        same(server, one, two)
    }

    /// 一张图挪到的那个名字，别处正好也放了一张别的，那一张又取不下来：原来那份先留着，不能两头都没有。
    @Test func 挪到别处也用了的名字原来的先不删() async throws {
        let (server, one, _) = try await five()
        try one.disk.put(noise(3_000), "图/a.png")
        try await one.fine()
        server.commit([.init(path: "图/b.png", data: noise(3_000, 2))])
        try one.move("图/a.png", "图/b.png")
        let narrow = Meddler(server: server, before: { if FakeGit.isBlobs($0) { throw Trouble(.offline, "断了") } })
        try await one.sync(over: narrow)
        #expect(server.names.contains("图/a.png"))
        for _ in 0..<2 { try await one.sync() }
        try await one.fine()
        #expect(!server.names.contains("图/a.png") && server.names.count == 7, "\(server.names)")
        #expect(server.tree().values.contains { $0.id == GitFormat.sha1.id(.blob, noise(3_000)) })
        same(server, one)
    }
}}
#endif
