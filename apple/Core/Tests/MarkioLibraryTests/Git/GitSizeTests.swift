import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 多、大、深：一次传多少、传不过去怎么办、别让几个坏文件拖住别的。
extension RealGit { @Suite struct GitSizeTests {
    // MARK: 推

    @Test func 一次攒不下的分几个提交中间隔够时间() async throws {
        // 应用里是 32 MB。这里按比例缩小，不然没优化的散列要算好几分钟。
        let server = FakeGit(), device = Rig(server, gap: 15, most: 320 << 10)
        #expect(try Rig(server).engine().pushing.limit == 32 << 20)
        for at in 0..<5 { try device.disk.put(noise(90 << 10, UInt64(at)), "图/\(at).png") }
        try device.put(["一.md": "![](图/0.png)"])
        try await device.fine()
        #expect(server.count() == 2 && server.names.count == 6)
        // 图在前面那个提交里，提到它们的那一篇在后面。
        #expect(try !server.git("ls-tree", "-r", "--name-only", "main~1").contains("一.md"))
        #expect(device.rests.value == [15])
        server.check()
        let two = Rig(server, name: "手机", width: 4)
        try await two.fine()
        for name in server.names { #expect(try Data(contentsOf: two.disk.file(name)) == Data(contentsOf: device.disk.file(name))) }
    }

    @Test(.bothFormats) func 挡在前面的收不了那么大就分小一点() async throws {
        let server = FakeGit(), device = Rig(server), refused = Box(0)
        for at in 0..<8 { try device.disk.put(noise(6_000, UInt64(at)), "\(at).bin") }
        // 前面的代理只收得下几千个字节。
        server.fail { request in
            guard FakeGit.isPush(request), request.body?.count ?? 0 > 20_000 else { return nil }
            refused.change { $0 += 1 }
            return .status(413)
        }
        try await device.fine()
        #expect(refused.value > 0 && server.count() > 1 && server.names.count == 8, "退回 \(refused.value) 次，\(server.count()) 个提交")
        // 连一个文件都收不下的，说出来，不一直推。
        server.fail { FakeGit.isPush($0) ? .status(413) : nil }
        try device.put(["大.bin": "大"])
        server.forgetRequests()
        #expect(try await device.sync().troubles["大.bin"]?.contains("太大") == true)
        #expect(server.pushes == 1 && device.disk.text("大.bin") == "大")
    }

    /// 有两个文件不管怎么传都太大：记住它们，别的照推，也别每一趟都重传一遍。
    @Test(.bothFormats, arguments: [1, 4]) func 有两个太大的也不能连累别的(_ width: Int) async throws {
        let server = FakeGit(), device = Rig(server, gap: 15, width: width), both: Set = ["图/0.bin", "图/1.bin"]
        for at in 0..<2 { try device.disk.put(noise(40_000, UInt64(at)), "图/\(at).bin") }
        try device.put(Dictionary(uniqueKeysWithValues: (0..<20).map { ("\($0).md", "第 \($0) 篇，水温八十五度") }))
        server.fail { FakeGit.isPush($0) && $0.body?.count ?? 0 > 20_000 ? .status(413) : nil }
        var report = try await device.sync()
        #expect(report.stopped == nil && Set(report.troubles.keys) == both && server.all.count == 20)
        #expect(server.count() <= 3 && device.rests.value.count <= 2 && server.pushes <= 7, "\(server.count()) 个提交，歇了 \(device.rests.value.count) 次，推了 \(server.pushes) 次")
        // 没变过的不再传，还是说得出来。
        server.forgetRequests()
        report = try await device.sync()
        #expect(server.pushes == 0 && Set(report.troubles.keys) == both && report.troubles.values.allSatisfy { $0.contains("太大") })
        // 写别的也不把它们带上。
        try device.put(["0.md": "改过了"])
        try await device.sync()
        #expect(server.pushes == 1 && server.all["0.md"] == "改过了")
        // 改小了的，当成新的再试。
        try device.disk.put(noise(9_000), "图/0.bin")
        report = try await device.sync()
        #expect(Set(report.troubles.keys) == ["图/1.bin"] && server.names.contains("图/0.bin"))
        // 人点了再试，服务器也肯收了。
        server.fail(nil)
        try Engine.forgive(device.ledger())
        try await device.fine()
        #expect(server.names.count == 22)
    }

    /// 收不了大的，减到传得过去就行；后面的不能一直一个字节一个字节地传。
    @Test(.bothFormats) func 分小了以后还会变回来() async throws {
        let server = FakeGit(), device = Rig(server, gap: 15)
        try device.disk.put(noise(40_000), "图/大.bin")
        for at in 0..<60 { try device.disk.put(noise(1_000, UInt64(at + 1)), "图/\(at).bin") }
        server.fail { FakeGit.isPush($0) && $0.body?.count ?? 0 > 20_000 ? .status(413) : nil }
        let report = try await device.sync()
        #expect(Set(report.troubles.keys) == ["图/大.bin"] && server.names.count == 60)
        #expect(server.count() <= 12, "\(server.count()) 个提交")
    }

    /// 钟往回拨了两个小时，不能真等两个小时。
    @Test func 钟拨回去了也不会等个没完() async throws {
        let server = FakeGit(), device = Rig(server, gap: 15), engine = try device.engine()
        for turn in 0..<3 {
            try device.put(["一.md": "第 \(turn) 遍"])
            fine(try await engine.run())
            device.clock.change { $0 += turn == 0 ? -7_200 : 7_200 }
        }
        #expect(server.count() == 3 && device.rests.value.allSatisfy { 0...15 ~= $0 })
    }

    /// 上传到一半老是断：下回少传一点，字先走，一个传不完的大文件不能让后面写的都到不了。
    @Test(.bothFormats) func 传不完的大文件不挡着字() async throws {
        let server = FakeGit(), one = Rig(server, width: 4)
        try one.put(["茶.md": "春茶"])
        try await one.fine()
        try one.disk.put(noise(300_000), "录像/大.mp4")
        try one.put(["茶.md": "春茶一两", "酒.md": "黄酒"])
        server.fail { FakeGit.isPush($0) && $0.body?.count ?? 0 > 100_000 ? .lost : nil }
        for _ in 0..<2 { try await one.sync() }
        #expect(server.all["茶.md"] == "春茶一两" && server.all["酒.md"] == "黄酒")
        server.fail(nil)
        try await one.fine()
        #expect(server.names.contains("录像/大.mp4"))
    }

    /// 传得过去多少，关掉再打开也记得，不用每次从头试。顺了再慢慢加回来。
    @Test(.bothFormats) func 一传多就断的分小了慢慢到() async throws {
        let server = FakeGit(), one = Rig(server, width: 4), cut = Box(0)
        try one.put(["茶.md": "春茶"])
        try await one.fine()
        for at in 0..<12 { try one.disk.put(noise(60_000, UInt64(at)), "图/\(at).png") }
        server.fail { request in
            guard FakeGit.isPush(request), request.body?.count ?? 0 > 150_000 else { return nil }
            cut.change { $0 += 1 }
            return .lost
        }
        for _ in 0..<6 { try await one.sync() }
        #expect(server.names.count == 13 && cut.value <= 4, "到了 \(server.names.count)，断了 \(cut.value) 次")
        server.fail(nil)
        for at in 0..<60 { try one.disk.put(noise(80_000, UInt64(at + 100)), "图/又\(at).png") }
        let before = server.count()
        try await one.fine()
        #expect(server.names.count == 73 && server.count() - before < 30, "\(server.count() - before) 个提交")
    }

    /// 大文件传到一半应用被杀掉：下次打开字先走，不然每次只开一小会儿的手机上，后面写的永远到不了。
    @Test(.bothFormats) func 传着大文件被杀掉下次字先走() async throws {
        let server = FakeGit(), one = Rig(server, width: 4), sizes = Box([Int]())
        try one.put(["茶.md": "春茶"])
        try await one.fine()
        try one.disk.put(noise(300_000), "录像/大.mp4")
        try one.put(["茶.md": "春茶一两"])
        // 看分支、打招呼，第三个就是推。
        #expect(try await one.killed(after: 2))
        #expect(server.count() == 1)
        server.fail { request in
            if FakeGit.isPush(request) { sizes.change { $0.append(request.body?.count ?? 0) } }
            return nil
        }
        try await one.fine()
        #expect(sizes.value.count == 2 && sizes.value[0] < 10_000 && sizes.value[1] > 200_000, "\(sizes.value)")
        same(server, one)
    }

    /// 压着几个大文件的时候，别的事不用等：并发用的那几个线程不能都占着。
    @Test func 压着大文件的时候别的事不用等() async throws {
        let server = FakeGit(), one = Rig(server)
        try one.put(["茶.md": "春茶"])
        try await one.fine()
        let remote = server.link(), data = (0..<4).map { noise(3 << 20, UInt64($0) + 5) }
        _ = try await remote.probe(writing: false)
        _ = try await remote.list()
        let isOver = Box(false), late = Box(Duration.zero), turns = Box(0)
        let ticker = Task.detached(priority: .high) {
            while !isOver.value {
                let start = ContinuousClock.now
                try? await Task.sleep(for: .milliseconds(1))
                late.change { $0 = max($0, .now - start) }
                turns.change { $0 += 1 }
            }
        }
        let start = ContinuousClock.now
        await withTaskGroup(of: Void.self) { group in for at in 0..<4 { group.addTask { _ = try? await remote.write(data[at], to: "图/\(at).png", over: nil, RemoteTraits()) } } }
        isOver.change { $0 = true }
        await ticker.value
        let whole = ContinuousClock.now - start
        // 机器忙的时候谁都慢，所以拿总共用的时间来比。
        #expect(late.value < max(.milliseconds(200), whole / 4), "一共 \(whole)，最久等了 \(late.value)，醒了 \(turns.value) 次")
        #expect(remote.load == 4 * 3 << 20 && (0..<4).allSatisfy { remote.weight("图/\($0).png") == 3 << 20 })
    }

    // MARK: 取

    /// 对面的图一直取不下来，自己写的字照样推过去。
    @Test(.bothFormats, arguments: [true, false]) func 对面的取不下来字照样推(_ isPicture: Bool) async throws {
        let server = FakeGit(), one = Rig(server, width: 4)
        server.commit(["茶.md": "春茶"])
        try await one.fine()
        // 图，或者一下子来了很多篇。
        server.commit(isPicture ? (0..<6).map { .init(path: "图/\($0).png", data: noise(60_000, UInt64($0))) } : (0..<60).map { .init(path: "新/\($0).md", data: noise(2_000, UInt64($0))) })
        try one.put(["茶.md": "春茶一两"])
        let narrow = Meddler(server: server, change: { $1.body.count > 30_000 ? try { throw Trouble(.offline, "断了") }() : $1 })
        try await one.sync(over: narrow)
        #expect(server.all["茶.md"] == "春茶一两")
    }

    /// 反过来，推不上去也不耽误对面的进来。
    @Test(.bothFormats, arguments: [403, 500]) func 推不上去图照样取得下来(_ status: Int) async throws {
        let (server, one, _) = try await five()
        server.commit([.init(path: "图/a.png", data: noise(60_000)), .init(path: "新的.md", data: Data("新的".utf8))])
        try one.put(["0.md": "改过了"])
        server.fail { FakeGit.isPush($0) ? .status(status) : nil }
        let report = try await one.sync()
        #expect(report.stopped != nil && one.disk.text("新的.md") == "新的" && one.folder.item("图/a.png") != nil)
    }

    /// 取来了写不进这台设备（盘满了、没有权限）：不能一分钟把同样的几十兆取一遍。隔久一点再试，人点了马上试。
    @Test func 写不进来的不一遍一遍地取() async throws {
        let server = FakeGit(), one = Rig(server, width: 4), got = Box(0)
        server.commit(["茶.md": "春茶", "录像/说明.md": "说明"])
        try await one.fine()
        server.commit((0..<3).map { .init(path: "录像/\($0).mp4", data: noise(400_000, UInt64($0))) })
        let folder = one.disk.file("录像").path(percentEncoded: false)
        chmod(folder, 0o555)
        defer { chmod(folder, 0o755) }
        let engine = try one.engine(server.link(over: Meddler(server: server, change: { _, reply in got.change { $0 += reply.body.count }; return reply })))
        #expect(try await engine.run().troubles.count == 3)
        let first = got.value
        for _ in 0..<2 { #expect(try await engine.run().troubles.count == 3) }
        #expect(got.value - first < 50_000, "又取了 \((got.value - first) >> 10) KB")
        // 换了内容的是另一回事，马上取。
        server.commit([.init(path: "录像/0.mp4", data: noise(100_000, 9))])
        #expect(try await engine.run().troubles.count == 3 && got.value - first > 50_000)
        // 过够久了再试，这回写得进去。
        chmod(folder, 0o755)
        one.clock.change { $0 += 7_200 }
        fine(try await engine.run())
        #expect(server.names.count == 5 && one.folder.item("录像/2.mp4") != nil)
        engine.ledger.close()
    }

    /// 回应一大就断的那种网：文字先到，图慢慢来，断了一批不用全部重来，已经到了的也不再要。
    @Test func 图太多老是断也一趟比一趟多() async throws {
        let server = FakeGit(), writer = Rig(server), reader = Rig(server, name: "手机")
        for at in 0..<3 { try writer.put(["\(at).md": "第 \(at) 篇 ![](图/\(at).png)"]) }
        for at in 0..<6 { try writer.disk.put(noise(600 << 10, UInt64(at)), "图/\(at).png") }
        try await writer.fine()
        let landed = Box(Set<String>()), twice = Box([String]())
        let over = Meddler(server: server) { request in
            let body = FakeGit.said(request)
            if !body.contains("deepen 1") { twice.change { [landed] in $0 += landed.value.filter { body.contains("want \($0)") } } }
        } change: { $1.body.count > 1 << 20 ? try { throw Trouble(.offline, "断了") }() : $1 }
        // 应用一直开着，同一个连接一趟一趟地来。
        let remote = server.link(over: over)
        var turns = 0
        while turns < 6, reader.folder.item("图/5.png") == nil || server.names.contains(where: { reader.folder.item($0) == nil }) {
            turns += 1
            _ = try? await reader.sync(remote)
            if turns == 1 { for at in 0..<3 { #expect(reader.disk.text("\(at).md") == "第 \(at) 篇 ![](图/\(at).png)") } }
            landed.change { $0 = Set(server.tree().filter { reader.folder.item($0.key.text) != nil }.map(\.value.id)) }
        }
        #expect(server.names.allSatisfy { reader.folder.item($0) != nil } && twice.value.isEmpty, "\(turns) 趟")
    }

    /// 一批太大要拆的，用到哪一半才取哪一半，不一下子都取来。
    @Test func 拆开的用到才取() async throws {
        let server = FakeGit(), device = Rig(server), brought = Box(0)
        try device.put(Dictionary(uniqueKeysWithValues: (0..<8).map { ("\($0).md", "第 \($0) 篇") }))
        try await device.fine()
        let over = Meddler(server: server) { request in
            let count = FakeGit.said(request).components(separatedBy: "want ").count - 1
            guard count > 0, !FakeGit.isList(request) else { return }
            if count > 2 { throw Trouble(.tooLarge, "太大") }
            brought.change { $0 += 1 }
        }
        let remote = server.link(over: over)
        _ = try await remote.probe(writing: false)
        let files = try await remote.list().files.sorted { $0.path < $1.path }
        remote.expect(files)
        for (at, file) in files.enumerated() {
            #expect(try await remote.read(file.path, listed: file.version).0 == Data("第 \(at) 篇".utf8))
            #expect(brought.value <= at / 2 + 1, "才用到第 \(at + 1) 篇，已经取了 \(brought.value) 次")
        }
    }

    // MARK: 目录

    private func tree(_ server: FakeGit, _ lines: String) throws -> String {
        String(decoding: try server.raw(["mktree"], input: Data(lines.utf8)), as: UTF8.self).trimmingCharacters(in: .newlines)
    }

    /// 同一个文件夹套着放很多遍，几棵小树就能说出一百万个文件。
    @Test(.timeLimit(.minutes(1))) func 多得放不下的说出来不去硬列() async throws {
        let server = FakeGit()
        let id = server.commit(["a.md": "一"])
        var top = try server.git("rev-parse", "\(id)^{tree}")
        for _ in 0..<6 { top = try tree(server, (0..<10).map { "040000 tree \(top)\t\($0)\n" }.joined()) }
        try server.git("update-ref", "refs/heads/main", server.git("commit-tree", top, "-m", "很多"))
        let remote = server.link()
        // 挑文件夹的时候只是不列，还连得上，好挑里面的一个文件夹。
        let seen = try await remote.survey()
        #expect(seen.folders == nil && seen.branches == ["main"])
        _ = try await remote.probe(writing: false)
        await #expect(throws: Trouble(.tooLarge, "这个仓库里的文件太多")) { try await remote.list() }
    }

    /// 只有几棵树，每一棵都大得很：用不着的也别先放进内存再说。
    @Test(arguments: ["用不着的", "一层里放满"]) func 目录太大的先算算再放进内存(_ how: String) async throws {
        let format = GitFormat.sha1
        let flat = GitTree.write((0..<40_000).map { GitEntry(GitEntry.plain, "\($0).md", format.id(.blob, Data())) }), root = how == "用不着的" ? GitTree.write([]) : flat
        let commit = Data("tree \(format.id(.tree, root))\nauthor a <a> 0 +0000\ncommitter a <a> 0 +0000\n\nx\n".utf8), id = format.id(.commit, commit)
        let out = try Spool(), others = how == "用不着的" ? (0..<3).map { Data([UInt8($0)]) + Data(count: 500_000) } : []
        var pack = try GitPacking(2 + others.count, format, into: out)
        try pack.add(.commit, commit)
        for tree in [root] + others { try pack.add(.tree, tree) }
        try pack.finish()
        let bytes = Data(try out.mapped())
        var body = Data(), hello = Data(), refs = Data()
        body.line("packfile")
        for start in stride(from: 0, to: bytes.count, by: 65_000) { body.pack(Data([1]) + bytes[start..<min(bytes.count, start + 65_000)]) }
        body.put(.end)
        for line in ["version 2", "ls-refs=unborn", "fetch=shallow filter", "object-format=sha1"] { hello.line(line) }
        hello.put(.end)
        for line in ["\(id) HEAD symref-target:refs/heads/main", "\(id) refs/heads/main"] { refs.line(line) }
        refs.put(.end)
        let line = GitDoorTests.Plain { [hello, refs, body] request in
            HTTPReply(status: 200, headers: [:], body: request.method == "GET" ? hello : FakeGit.isRefs(request) ? refs : body)
        }
        let books = Scratch(), ledger = try Ledger(books.file("同步.sqlite")), remote = GitRemote(.init("https://git.example.com/a", branch: "main"), Key("x", SignIn(transport: line)), line, folders: 1 << 20)
        #expect(try await remote.survey().folders == nil)
        try remote.use(ledger)
        await #expect(throws: Trouble(.tooLarge, "这个仓库里的文件太多")) { try await remote.list() }
        // 没有记下来，不然每次打开都要先读进来。
        #expect(try ledger.trees().isEmpty)
        // 平常的大小，几万个文件也列得出来。
        if how == "一层里放满" { #expect(try await GitRemote(.init("https://git.example.com/a", branch: "main"), Key("x", SignIn(transport: line)), line).list().files.count == 40_000) }
    }

    @Test func 套得太深的不碰别的照常() async throws {
        let server = FakeGit(), device = Rig(server)
        server.commit(["茶.md": "春茶"])
        let deep = try server.git("rev-parse", "main:茶.md")
        var inside = try tree(server, "100644 blob \(deep)\ta.md\n")
        for _ in 0..<150 { inside = try tree(server, "040000 tree \(inside)\td\n") }
        let top = try tree(server, "100644 blob \(deep)\t茶.md\n040000 tree \(inside)\t深\n")
        try server.git("update-ref", "refs/heads/main", server.git("commit-tree", top, "-p", "main", "-m", "很深"))
        let report = try await device.fine()
        #expect(report.untouched.count == 1 && report.untouched.first?.why.contains("太深") == true)
        #expect(device.disk.all() == ["茶.md": "春茶"])
        try device.put(["茶.md": "秋茶"])
        try await device.fine()
        #expect(try server.git("rev-parse", "main:深/" + String(repeating: "d/", count: 150) + "a.md") == deep && server.git("show", "main:茶.md") == "秋茶")
    }

    // MARK: 落盘

    private func many() async throws -> FakeGit {
        let server = FakeGit(), writer = Rig(server, width: 4)
        try writer.put(Dictionary(uniqueKeysWithValues: (0..<400).map { ("第 \($0 % 8) 夹/\($0).md", "第 \($0) 篇") }))
        try await writer.fine()
        return server
    }

    /// 真的磁盘上落一次盘要好几毫秒，几百篇不能一篇落一次。
    @Test func 取几百篇只落几次盘() async throws {
        let server = try await many(), reader = Rig(server, name: "手机", width: 4), engine = try reader.engine()
        fine(try await engine.run())
        #expect(engine.ledger.commits < 40, "落了 \(engine.ledger.commits) 次")
        #expect(try engine.ledger.bases().count == 400)
        #expect(reader.disk.all() == server.all)
    }

    /// 别处改了几百篇、删了几百篇，也一样。
    @Test func 改的删的也只落几次盘() async throws {
        let server = try await many(), reader = Rig(server, name: "手机", width: 4), engine = try reader.engine()
        fine(try await engine.run())
        server.commit(Dictionary(uniqueKeysWithValues: (0..<400).map { ("第 \($0 % 8) 夹/\($0).md", String?.some("第 \($0) 篇，改过")) }))
        var before = engine.ledger.commits
        fine(try await engine.run())
        #expect(engine.ledger.commits - before < 40, "改了四百篇，落了 \(engine.ledger.commits - before) 次")
        server.commit(Dictionary(uniqueKeysWithValues: (0..<400).map { ("第 \($0 % 8) 夹/\($0).md", String?.none) } + [("留下的.md", "留下的")]))
        try engine.approve(await engine.run().held)
        before = engine.ledger.commits
        fine(try await engine.run())
        #expect(engine.ledger.commits - before < 40, "删了四百篇，落了 \(engine.ledger.commits - before) 次")
        #expect(reader.disk.all() == server.all && server.names.count == 1)
        engine.ledger.close()
    }

    /// 在应用里挪一夹，几千篇也是一眨眼：记账的时候资料库什么都做不了。
    @Test func 挪几千篇记得快() throws {
        func time(_ many: Int) throws -> TimeInterval {
            let books = Scratch(), ledger = try Ledger(books.file("同步.sqlite"))
            try ledger.together { for at in 0..<many { try ledger.agree(.init(path: "旧/\(at).md", there: "旧/\(at).md", hash: "h\(at)", version: .init(tag: "t\(at)", size: 1, isSettled: true)), text: nil) } }
            let start = ContinuousClock.now
            try ledger.move((0..<many).map { ("旧/\($0).md", "新/\($0).md") })
            return (ContinuousClock.now - start).seconds
        }
        // 多八倍的篇数，不能多六十四倍的时间。各量三次取快的，机器忙也不怕。
        let small = try (0..<3).map { _ in try time(1_000) }.min() ?? 0, large = try (0..<3).map { _ in try time(8_000) }.min() ?? 0
        #expect(large < small * 24, "一千篇 \(Int(small * 1_000)) 毫秒，八千篇 \(Int(large * 1_000)) 毫秒")
    }

    /// 中间断了，到了的也算数。
    @Test func 取到一半停下的都记下了() async throws {
        let server = try await many(), reader = Rig(server, name: "手机"), turn = Box<Task<Void, any Error>?>(nil)
        let engine = Engine(folder: reader.folder, remote: server.link(), ledger: try reader.ledger(), device: "手机", progress: { [turn] done, _ in if done == 300 { turn.value?.cancel() } })
        let task = Task {
            while turn.value == nil { await Task.yield() }
            _ = try await engine.run()
        }
        turn.change { $0 = task }
        await #expect(throws: CancellationError.self) { try await task.value }
        let here = reader.disk.all()
        #expect(300..<400 ~= here.count)
        #expect(try Set(engine.ledger.bases().keys) == Set(here.keys))
        // 接着来的，到了的不再要。
        server.forgetRequests()
        try await reader.fine()
        #expect(reader.disk.all() == server.all && server.blobs == 1)
    }
}}
#endif
