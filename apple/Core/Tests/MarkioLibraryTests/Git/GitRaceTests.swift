import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 推没推成说不清、推之前对面又变了：说好的那一版不能记错，记错了同一句话就会出现两遍，或者别处删掉的又回来。
extension RealGit { @Suite(.bothFormats) struct GitRaceTests {
    /// 问了还没答，不能只因为改过一篇、别人补回一篇，就当成答了，把别的都扔掉。
    @Test(arguments: ["清空", "重建", "补回一篇"]) func 清空以后改过一篇也不能不问就删(_ how: String) async throws {
        let (server, one, _) = try await five()
        if how == "重建" { try server.git("update-ref", "-d", "refs/heads/main") } else { server.commit(server.all.mapValues { _ in String?.none }) }
        try one.put(["0.md": "改过了\n\n" + words(0..<7)])
        var here = one.disk.all()
        #expect(try await one.sync().held.count == 5)
        // 还没问清楚，改过的也先不往空仓库里推。
        #expect(server.pushes == 0 && one.disk.all() == here)
        if how == "补回一篇" { server.commit(["1.md": words(10..<17)]) }
        try one.put(["2.md": "问着的时候又改了一篇\n"])
        here["2.md"] = "问着的时候又改了一篇\n"
        for _ in 0..<2 {
            #expect(try await one.sync().held == (how == "补回一篇" ? [0, 2, 3, 4] : [0, 1, 2, 3, 4]).map { "\($0).md" })
            #expect(try one.disk.all() == here && one.folder.trashed().isEmpty)
        }
        try one.engine().putBack(Array(here.keys))
        try await one.fine()
        #expect(server.all == here)
        same(server, one)
    }

    /// 答了是真删的：没改过的进回收站，改过的留下来推上去。
    @Test func 答了是真删的改过的那篇还在() async throws {
        let (server, one, _) = try await five()
        server.commit(server.all.mapValues { _ in String?.none })
        try one.put(["0.md": "改过了"])
        try await one.sync()
        try await one.sync(approving: true)
        try await one.fine()
        #expect(server.all == ["0.md": "改过了"])
        same(server, one)
        #expect(try one.folder.trashed().count == 4)
    }

    private func edited(_ text: String) -> String { text.replacing("第〔3〕段", with: "第〔3〕段，书房改过") }

    /// 对面删了、我改过，要重新传上去；还没传成，对面又放回来了：照原来说好的合，不能一句写两遍。
    @Test(arguments: [true, false]) func 对面删了我改过推的时候又放回来了(_ isCutOff: Bool) async throws {
        let (server, one, _) = try await five()
        let text = words(0..<7), first = once()
        server.commit(["0.md": nil])
        try one.put(["0.md": edited(text)])
        server.fail { [unowned server] request in
            guard FakeGit.isGreeting(request), first() else { return nil }
            // 推之前打招呼的那一下断了，或者正好在这一下之前放回来。
            if isCutOff { return .lost }
            server.commit(["0.md": text])
            return nil
        }
        if isCutOff {
            #expect(try await one.sync().stopped?.code == .offline)
            server.commit(["0.md": text])
        }
        try await one.fine()
        #expect(server.all["0.md"] == edited(text) && server.all.count == 5)
        same(server, one)
    }

    /// 头一次推没有回音；第二次打招呼的时候它才到，`then` 是人这时候又做的。
    private func late(_ server: FakeGit, _ files: [String: String?], _ then: @escaping @Sendable () -> Void) {
        let isFirst = once(), greetings = Box(0)
        server.fail { [unowned server] request in
            if FakeGit.isPush(request), isFirst() { return .lost }
            guard FakeGit.isGreeting(request), greetings.change({ $0 += 1; return $0 }) == 2 else { return nil }
            server.commit(files)
            then()
            return nil
        }
    }

    /// 头一次推没有回音，其实晚了一会儿才到，把第二次挤掉了。第一次写过什么不能跟着忘掉。
    @Test func 头一次推晚到了第二次被退回() async throws {
        let (server, one, two) = try await five()
        let text = words(0..<7)
        late(server, ["0.md": text + "\n今天喝了茶\n"]) { try? one.put(["0.md": text + "\n今天喝了茶，又喝了酒\n"]) }
        try one.put(["0.md": text + "\n今天喝了茶\n"])
        try await one.fine()
        #expect(server.all["0.md"] == text + "\n今天喝了茶，又喝了酒\n")
        try await two.fine()
        same(server, one, two)
    }

    @Test func 头一次改名晚到了第二次被退回() async throws {
        let (server, one, two) = try await five()
        let text = words(20..<27), new = text.replacing("〔23〕段", with: "〔23〕段，书房改过")
        late(server, ["二.md": text, "2.md": nil]) { try? one.put(["二.md": new]) }
        try one.folder.move("2.md", to: "二.md")
        try await one.fine()
        #expect(server.all["二.md"] == new)
        try await two.fine()
        #expect(server.all.count == 5)
        same(server, one, two)
    }

    /// 删的那一次晚到，人这时候又把它原样放了回来：是新放的，不能再跟着删一遍。
    @Test func 头一次删晚到了人又放回来() async throws {
        let (server, one, two) = try await five()
        late(server, ["1.md": nil]) { try? one.put(["1.md": words(10..<17)]) }
        try FileManager.default.removeItem(at: one.disk.file("1.md"))
        try await one.fine()
        #expect(one.disk.text("1.md") == words(10..<17))
        try await two.fine()
        #expect(server.all["1.md"] == words(10..<17))
        same(server, one, two)
    }

    /// 推没推成说不清，别处接着删了末尾：Git 不会只收一半，短了就是真的删了，不能又添回来。
    @Test(arguments: [("头\n", "头\n\n书房加的\n"), ("", "\n书房加的\n")]) func 没推成的时候别处删了末尾不能又回来(_ cut: String, _ both: String) async throws {
        let (server, one, two) = try await five()
        try one.put(["茶.md": "头\n\n尾\n"])
        try await one.fine()
        try await two.fine()
        try one.put(["茶.md": "头\n\n尾\n\n书房加的\n"])
        let isOut = Box(false)
        server.fail { request in isOut.change { $0 = $0 || FakeGit.isPush(request); return $0 } ? .lost : nil }
        #expect(try await one.sync().stopped?.code == .offline)
        server.fail(nil)
        try two.put(["茶.md": cut])
        for device in [two, one, two] { try await device.fine() }
        same(server, one, two)
        #expect(server.all["茶.md"] == both && server.all.count == 6)
    }

    /// 服务器自己一时写不进去（盘满了、内部出错），不是不让写：这一趟算没推成，好了自己接着推，不用人来点。
    @Test func 服务器自己出岔子不能改成只收() async throws {
        let (server, one, two) = try await five()
        try one.put(["0.md": "改过了"])
        let objects = server.repo.appending(path: "objects").path
        try FileManager.default.setAttributes([.posixPermissions: 0o555], ofItemAtPath: objects)
        defer { try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: objects) }
        let report = try await one.sync()
        #expect(report.refused == nil && report.stopped?.code == .badServer && report.stopped?.message.contains("unpacker error") == true, "\(String(describing: report.stopped))")
        #expect(try server.pushes == 2 && one.disk.text("0.md") == "改过了" && one.ledger().fact("refused") == nil)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: objects)
        try await one.fine()
        try await two.fine()
        same(server, one, two)
        #expect(server.all["0.md"] == "改过了")
    }

    /// 服务器让歇一会儿、不许写：整个请求都没收，后面的不再传，说得出原因，也等久一点再来。
    @Test(arguments: [(429, Trouble.Code.offline), (403, .noPermission)]) func 整个不收的后面的先不传(_ status: Int, _ code: Trouble.Code) async throws {
        let server = FakeGit(), one = Rig(server, most: 100_000)
        for at in 0..<5 { try one.disk.put(noise(30_000, UInt64(at)), "图/\(at).png") }
        server.fail { FakeGit.isPush($0) ? .status(status) : nil }
        let report = try await one.sync()
        #expect(report.stopped?.code == code && server.pushes == 1 && report.refused == nil)
    }

    /// 问着的时候，本地有一篇这一趟读不出来：没看清楚不算答过，它还在问题里。
    @Test func 问着的时候本地有一篇读不出来() async throws {
        let (server, one, _) = try await five()
        server.commit(server.all.mapValues { _ in String?.none })
        let asked = try await one.sync().held
        #expect(asked.count == 5)
        for mode in [0, 0o644] as [mode_t] {
            chmod(one.disk.file("0.md").path(percentEncoded: false), mode)
            #expect(try await one.sync().held == asked)
        }
        #expect(try one.folder.trashed().isEmpty)
    }

    /// 删的那一笔根本没送到，人又放回来接着写：对面还是说好的那一版，照它合，一句不能写两遍。
    @Test(arguments: [true, false], [true, false]) func 没删成又放回来接着写(_ isGreeting: Bool, _ isEdited: Bool) async throws {
        let (server, one, two) = try await five()
        try FileManager.default.removeItem(at: one.disk.file("1.md"))
        server.fail { (isGreeting ? FakeGit.isGreeting($0) : FakeGit.isPush($0)) ? .lost : nil }
        #expect(try await one.sync().stopped != nil)
        server.fail(nil)
        let text = isEdited ? words(10..<17).replacing("第〔13〕段", with: "第〔13〕段，放回来又改过") : words(10..<17), both = text.replacing("第〔15〕段", with: "第〔15〕段，手机改过")
        try one.put(["1.md": text])
        try await one.fine()
        #expect(server.all["1.md"] == text)
        // 删的那一笔也清掉了：以后别处改，照平常的合。
        try await two.fine()
        try two.put(["1.md": both])
        try await two.fine()
        try await one.fine()
        #expect(one.disk.text("1.md") == both)
        same(server, one, two)
    }

    // MARK: 推成了没听到

    /// 推成了，回音没听到，网一直断到下一次。离开应用的那一刻常常这样。
    private func lose(_ server: FakeGit, _ device: Rig, _ fault: Fault = .replyLost) async throws {
        let isOut = Box(false)
        server.fail { request in
            if isOut.value { return .lost }
            guard FakeGit.isPush(request) else { return nil }
            isOut.change { $0 = true }
            return fault
        }
        #expect(try await device.sync().stopped?.code == .offline)
        server.fail(nil)
    }

    /// 别处接着同一句往下写：是一句，不是两句。这台又接着写的也不能乱。
    @Test(arguments: ["", "\n\n书房后来又写的\n"]) func 推成了没听到别处接着写同一句(_ more: String) async throws {
        let (server, one, two) = try await five(), text = words(0..<7)
        try one.put(["0.md": text + "\n今天喝了"])
        try await lose(server, one)
        try await two.fine()
        try two.put(["0.md": text + "\n今天喝了茶"])
        try await two.fine()
        if !more.isEmpty { try one.put(["0.md": text + "\n今天喝了" + more]) }
        try await one.fine()
        #expect(server.all["0.md"] == text + "\n今天喝了茶" + more)
        try await two.fine()
        same(server, one, two)
    }

    /// 改了名，别处在新名字上改了一行：旧的那一行不能又回来。
    @Test func 改名推成了没听到别处改了一行() async throws {
        let (server, one, two) = try await five(), text = words(0..<7).replacing("第〔3〕段", with: "第〔3〕段，手机改过")
        try one.folder.move("0.md", to: "零.md")
        try await lose(server, one)
        try await two.fine()
        try two.put(["零.md": text])
        try await two.fine()
        try await one.fine()
        #expect(server.all["零.md"] == text && server.all["0.md"] == nil)
        try await two.fine()
        same(server, one, two)
    }

    /// 改过一篇，别处给它换了名字：只有一篇，不能旧名字上又冒出来一份。
    @Test func 推成了没听到别处换了名字() async throws {
        let (server, one, two) = try await five(), text = words(0..<7) + "\n书房加的\n"
        try one.put(["0.md": text])
        try await lose(server, one)
        try await two.fine()
        try two.folder.move("0.md", to: "零.md")
        try await two.fine()
        try await one.fine()
        #expect(server.all["零.md"] == text && server.all["0.md"] == nil)
        try await two.fine()
        same(server, one, two)
    }

    /// 不是文字的合不了，更要说得准：别处换成了新的，这边没再动过，就用新的，不多出一份副本。
    @Test func 图推成了没听到别处换了新的不留副本() async throws {
        let (server, one, two) = try await five()
        try one.put(["图.bin": "第一版\0"])
        try await one.fine()
        try await two.fine()
        try one.put(["图.bin": "第二版\0"])
        try await lose(server, one)
        try await two.fine()
        try two.put(["图.bin": "第三版\0"])
        try await two.fine()
        try await one.fine()
        #expect(server.all.count == 6 && server.all["图.bin"] == "第三版\0")
        same(server, one, two)
    }

    /// 删了，别处在同一个名字上另写了一篇：留着别处的。再来的时候又断在哪一步，结果都一样。
    @Test func 推成了没听到再来时又被杀掉() async throws {
        for step in 0..<6 {
            let (server, one, two) = try await five(), text = words(0..<7)
            try one.put(["0.md": text + "\n今天喝了"])
            try FileManager.default.removeItem(at: one.disk.file("1.md"))
            try await lose(server, one)
            try await two.fine()
            try two.put(["0.md": text + "\n今天喝了茶", "1.md": "手机上另写的一篇"])
            try await two.fine()
            try await one.killed(after: step)
            for _ in 0..<2 { try await one.fine() }
            #expect(server.all["0.md"] == text + "\n今天喝了茶" && server.all["1.md"] == "手机上另写的一篇", "第 \(step) 步")
            try await two.fine()
            same(server, one, two)
        }
    }

    /// 服务器没收，回音也丢了，可是那个提交还留在它的仓库里：光问“有没有”会以为推成了，后写的就被当成别人删的。
    @Test func 没收下却留在对面的不算推成() async throws {
        let (server, one, two) = try await five(), text = words(0..<7)
        try one.put(["0.md": text + "\n书房加的\n"])
        try server.hook("update", "exit 1")
        try await lose(server, one)
        let all = try server.git("cat-file", "--batch-check", "--batch-all-objects").split(separator: "\n").count { $0.contains(" commit ") }
        #expect(all == 2 && server.count() == 1)
        try server.hook("update", nil)
        try await two.fine()
        try two.put(["0.md": "手机写的\n\n" + text])
        try await two.fine()
        try await one.fine()
        #expect(server.all["0.md"] == "手机写的\n\n" + text + "\n书房加的\n")
        try await two.fine()
        same(server, one, two)
    }

    /// 新写的一篇推成了没听到，接着挪进了不要的文件夹：仓库里那一篇跟着过去，不能删了就没了。
    @Test(arguments: [true, false]) func 推成了没听到再挪进不要的仓库里还在(_ isInApp: Bool) async throws {
        let (server, one, two) = try await five(), text = words(50..<57)
        server.commit([".gitignore": "草稿/\n"])
        try await one.fine()
        try one.put(["新的.md": text])
        try await lose(server, one)
        try one.move("新的.md", "草稿/新的.md")
        if isInApp {
            // 在应用里挪的，里面的链接会跟着改。
            let ledger = try one.ledger()
            try ledger.move([("新的.md", "草稿/新的.md")])
            ledger.close()
            try one.put(["草稿/新的.md": text + "\n[首页](../0.md)\n"])
        }
        // 头一次又没连上。
        server.fail { FakeGit.isGreeting($0) ? .lost : nil }
        _ = try? await one.sync()
        server.fail(nil)
        try await one.fine()
        #expect(server.all["草稿/新的.md"]?.hasPrefix(text) == true && server.all["新的.md"] == nil, "\(server.names)")
        try await two.fine()
        same(server, one, two)
    }
}}
#endif
