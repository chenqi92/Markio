import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 什么时候推、什么时候不推：停笔才推，离开就推，推不动的不一直敲门。
extension RealGit { @Suite struct GitTimingTests {
    typealias Moments = Box<[ContinuousClock.Instant]>

    private func pace(sync: Duration = .seconds(3_600), pause: Duration = .seconds(3_600), gap: Duration = .zero, recheck: Duration = .seconds(3_600)) -> Library.Pace {
        .init(look: .seconds(3_600), sync: sync, settle: .zero, recheck: recheck, doze: .zero, pause: pause, gap: gap)
    }

    /// 别的都给了自己的节奏，应用里用的是这几个数。
    @Test func 说好的停笔三十秒隔十五秒() {
        let pace = Library.Pace()
        #expect(pace.pause == .seconds(30) && pace.gap == .seconds(15) && pace.sync == .seconds(60))
    }

    /// 打开着的，自己会看、会推。推的时刻都记下来。
    private func awake(_ pace: Library.Pace, _ server: FakeGit = FakeGit()) async throws -> (GitKit, Moments) {
        server.commit(["一.md": "春茶", "二.md": "黄酒"])
        let kit = try await GitKit(server, pace: pace), pushed = Moments([])
        server.fail { request in
            if FakeGit.isPush(request) { pushed.change { $0.append(.now) } }
            return nil
        }
        await kit.library.start()
        try await until("同步过一趟") { let status = await kit.status(); return status.lastSynced != nil && !status.isSyncing }
        try await kit.refresh()
        server.forgetRequests()
        return (kit, pushed)
    }

    @Test func 停笔才推一直写就一直等一次推完() async throws {
        let pause = Duration.seconds(3), (kit, pushed) = try await awake(pace(pause: pause))
        let start = ContinuousClock.now
        var (last, longest) = (start, Duration.zero)
        for turn in 0..<14 {
            try await kit.edit(turn % 2 == 0 ? "一.md" : "二.md", "写到第 \(turn) 遍")
            (last, longest) = (.now, max(longest, .now - last))
            try await Task.sleep(for: .milliseconds(250))
        }
        // 机器忙到两笔之间就隔了这么久的，说明不了什么。
        try #require(longest < pause && last - start > pause)
        #expect(pushed.value.isEmpty)
        try await until("推上去") { kit.server.all["二.md"] == "写到第 13 遍" }
        #expect(kit.server.all["一.md"] == "写到第 12 遍")
        // 数到最后一笔之后才推，而且只推了一次。
        #expect(pushed.value.count == 1 && pushed.value[0] - last >= pause - .milliseconds(50))
        #expect(kit.server.count() == 2)
        await kit.library.stop()
    }

    /// 正写着的时候，别人的照样进来，自己的不出去。
    @Test func 还没停笔的时候只收() async throws {
        let (kit, pushed) = try await awake(pace(sync: .milliseconds(100)))
        try await kit.edit("一.md", "春茶一两")
        kit.server.commit(["二.md": "黄酒二两"])
        try await until("别人的进来") { try await kit.text("二.md") == "黄酒二两" }
        kit.server.forgetRequests()
        try await until("又看过几趟") { kit.server.requests.count > 3 }
        #expect(pushed.value.isEmpty)
        #expect(await kit.library.unsent(kit.place) == 1)
        // 界面上看的是这个：先放着的不能说已经同步了。
        #expect(await kit.status().unsent == 1)
        #expect(await kit.library.isDirty)
        // 关掉再打开，没推的接着推，不用再写一笔。
        let again = try await kit.reopened(pace: pace(sync: .milliseconds(100), pause: .milliseconds(300)))
        await again.library.start()
        try await until("接着推") { kit.server.all["一.md"] == "春茶一两" }
        await again.library.stop()
    }

    @Test func 离开这一篇切到后台点了同步都马上推() async throws {
        let (kit, pushed) = try await awake(pace()), id = try await kit.id("一.md")
        // 没写过的，离开也不去敲门。
        await kit.library.depart(id)
        await kit.library.flush(within: .seconds(5))
        #expect(kit.server.requests.isEmpty)

        try await kit.edit("一.md", "离开这一篇")
        await kit.library.depart(id)
        try await until("推上去") { kit.server.all["一.md"] == "离开这一篇" }
        try await until("歇下来") { await !kit.status().isSyncing }
        try await kit.edit("一.md", "切到后台")
        await kit.library.pause()
        await kit.library.flush(within: .seconds(10))
        #expect(kit.server.all["一.md"] == "切到后台")
        try await kit.edit("一.md", "去用别的软件")
        await kit.library.wake()
        await kit.library.stepBack()
        try await until("推上去") { kit.server.all["一.md"] == "去用别的软件" }
        try await until("歇下来") { await !kit.status().isSyncing }
        try await kit.edit("一.md", "点了同步")
        try await kit.refresh()
        #expect(kit.server.all["一.md"] == "点了同步" && pushed.value.count == 4)
        #expect(await !kit.library.isDirty)
        await kit.library.stop()
    }

    /// 系统只给一小会儿：没推完就到点了，不等，也不丢，回来接着推。
    @Test func 到点没推完下次接着来() async throws {
        let (kit, _) = try await awake(pace()), gate = SignInTests.Gate(), server = kit.server
        let over = Meddler(server: server) { if FakeGit.isPush($0) { await gate.wait() } }
        let again = try await kit.reopened(over: over)
        await again.library.start()
        try await again.edit("一.md", "切走之前写的")
        let start = ContinuousClock.now
        await again.library.flush(within: .milliseconds(400))
        #expect(ContinuousClock.now - start < .seconds(3) && server.all["一.md"] == "春茶")
        #expect(await again.library.isDirty)
        // 应用这时候被系统收走了。再打开，还在的字接着推，一个副本都没有。
        await again.library.stop()
        gate.open()
        let last = try await again.reopened()
        try await last.refresh()
        #expect(server.all == ["一.md": "切走之前写的", "二.md": "黄酒"])
        #expect(try await last.library.docs().count == 2)
    }

    /// 别的程序写的也一样：正写着的不推半句话，停下来才推一次。
    @Test func 别的程序正写着的也等停笔() async throws {
        let pause = Duration.seconds(3), (kit, pushed) = try await awake(pace(sync: .milliseconds(100), pause: pause)), file = try await kit.file("一.md")
        var (last, longest) = (ContinuousClock.now, Duration.zero)
        for turn in 0..<14 {
            try "写到第 \(turn) 遍".write(to: file, atomically: true, encoding: .utf8)
            (last, longest) = (.now, max(longest, .now - last))
            try await Task.sleep(for: .milliseconds(250))
        }
        try #require(longest < pause)
        #expect(pushed.value.isEmpty)
        try await until("推上去") { kit.server.all["一.md"] == "写到第 13 遍" }
        #expect(pushed.value.count == 1 && pushed.value[0] - last >= pause - .milliseconds(50))
        // 时间写在以后的，等不到停笔，不能一直不推。
        try "时间不对的".write(to: file, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.modificationDate: Date.now + 3_600], ofItemAtPath: file.path)
        try await until("时间不对的也推") { kit.server.all["一.md"] == "时间不对的" }
        await kit.library.stop()
    }

    @Test func 点了同步别的程序刚写的也马上推() async throws {
        let (kit, pushed) = try await awake(pace())
        try "刚写的".write(to: try await kit.file("一.md"), atomically: true, encoding: .utf8)
        try await kit.refresh()
        #expect(kit.server.all["一.md"] == "刚写的" && pushed.value.count == 1)
        await kit.library.stop()
    }

    /// 太大的记住不再传；人点了现在同步，再试一次。
    @Test func 太大的点了同步再试一次() async throws {
        let (kit, _) = try await awake(pace(sync: .milliseconds(50))), isSmall = Box(true), pushes = Box(0)
        kit.server.fail { request in
            guard FakeGit.isPush(request) else { return nil }
            pushes.change { $0 += 1 }
            return isSmall.value ? .status(413) : nil
        }
        try "大".write(to: try await kit.file("大.bin"), atomically: true, encoding: .utf8)
        try await kit.refresh()
        #expect(await kit.status().trouble?.message.contains("太大") == true)
        try await Task.sleep(for: .milliseconds(500))
        #expect(pushes.value == 1)
        isSmall.change { $0 = false }
        try await kit.refresh()
        #expect(pushes.value == 2 && kit.server.all["大.bin"] == "大")
        #expect(await kit.status().trouble == nil)
        await kit.library.stop()
    }

    /// 目录大得放不下的，等多久都一样：不一趟一趟地重新拉，人点了才再试。
    @Test func 放不下的不一直重来() async throws {
        let server = FakeGit(), fetched = Box(0), isHuge = Box(false)
        server.commit(["一.md": "春茶"])
        let over = Meddler(server: server) { request in
            guard isHuge.value, FakeGit.said(request).contains("deepen 1") else { return }
            fetched.change { $0 += 1 }
            throw Trouble(.tooLarge, "这个仓库里的文件太多")
        }
        let kit = try await GitKit(server, over: over, pace: pace(sync: .milliseconds(50)))
        isHuge.change { $0 = true }
        server.commit(["二.md": "黄酒"])
        await kit.library.start()
        try await until("说太大") { await kit.status().trouble?.code == .tooLarge }
        try await until("歇下来") { await !kit.status().isSyncing }
        let before = fetched.value
        try await kit.edit("一.md", "又写了")
        await kit.library.flush(within: .seconds(5))
        try await Task.sleep(for: .milliseconds(600))
        #expect(fetched.value == before)
        #expect(await trouble { try await kit.refresh() }?.message == "这个仓库里的文件太多")
        #expect(fetched.value == before + 1)
        isHuge.change { $0 = false }
        try await kit.refresh()
        #expect(server.all["一.md"] == "又写了")
        #expect(try await kit.library.docs().count == 2)
        await kit.library.stop()
    }

    @Test func 两次推送隔够时间() async throws {
        let gap = Duration.milliseconds(900), (kit, pushed) = try await awake(pace(gap: gap))
        for turn in 0..<3 {
            try await kit.edit("一.md", "第 \(turn) 遍")
            try await kit.refresh()
        }
        #expect(kit.server.all["一.md"] == "第 2 遍" && pushed.value.count == 3)
        for (one, two) in zip(pushed.value, pushed.value.dropFirst()) { #expect(two - one >= gap - .milliseconds(100), "只隔了 \(two - one)") }
        await kit.library.stop()
    }

    /// 正推着、正等着隔够时间，人又写了：不能当成已经传过。
    @Test(arguments: [0, 700]) func 推的那会儿又写了一笔(_ gap: Int) async throws {
        let (kit, _) = try await awake(pace(pause: .milliseconds(300), gap: .milliseconds(gap))), server = kit.server
        if gap > 0 {
            try await kit.edit("二.md", "先推一次")
            try await kit.refresh()
        }
        try await kit.edit("一.md", "第一笔")
        let first = once(), writing = Box<Task<Void, any Error>?>(nil), isIn = SignInTests.Gate()
        if gap == 0 {
            server.fail { request in
                if FakeGit.isPush(request), first() {
                    writing.change { $0 = Task { try await kit.edit("一.md", "第一笔，又一笔"); isIn.open() } }
                    Thread.sleep(forTimeInterval: 0.1)
                }
                return nil
            }
        }
        let turn = Task { try await kit.refresh() }
        if gap > 0 {
            try await Task.sleep(for: .milliseconds(200))
            try await kit.edit("一.md", "第一笔，又一笔")
        }
        try await turn.value
        try await writing.value?.value
        try await until("第二笔也推上去") { server.all["一.md"] == "第一笔，又一笔" }
        #expect(try await kit.text("一.md") == "第一笔，又一笔")
        #expect(try await kit.library.docs().count == 2)
        await kit.library.stop()
    }

    /// 写完还没推的那一阵，状态里说得出还有没传的。推上去了才算完。
    @Test func 先放着的状态里说得出来() async throws {
        let server = FakeGit()
        server.commit(["一.md": "春茶", "二.md": "黄酒"])
        let kit = try await GitKit(server, pace: pace())
        try await kit.edit("一.md", "春茶一两")
        #expect(await kit.status().unsent == 1)
        try await kit.library.refresh(kit.place, byHand: false)
        #expect(await kit.status().unsent == 1)
        try await kit.refresh()
        #expect(await kit.status().unsent == 0 && server.all["一.md"] == "春茶一两")
        // 删了一篇，本地没有哪个文件比仓库里的新，也还是有没传的。
        try await kit.library.trash(kit.id("二.md"))
        try await kit.library.refresh(kit.place, byHand: false)
        #expect(await kit.status().unsent > 0)
        try await kit.refresh()
        #expect(await kit.status().unsent == 0 && !server.names.contains("二.md"))
        await kit.library.stop()
    }

    /// 对面有张大图，网又慢：锁屏以前写的那句先走，不等图。那一趟还没开始、正取到一半，都一样。
    @Test(arguments: [false, true]) func 切到后台不等对面的图(_ isUnderway: Bool) async throws {
        let server = FakeGit(), gate = SignInTests.Gate(), isTaking = Box(false)
        server.commit(["一.md": "春茶"])
        let slow = Meddler(server: server) { if FakeGit.isBlobs($0) { isTaking.change { $0 = true }; await gate.wait() } }
        let kit = try await GitKit(server, pace: pace()).reopened(over: slow, pace: pace())
        server.commit([.init(path: "图/大.png", data: noise(60_000))])
        let turn = isUnderway ? Task { try await kit.library.refresh(kit.place, byHand: false) } : nil
        if isUnderway { try await until("正取着") { isTaking.value } }
        try await kit.edit("一.md", "锁屏以前写的")
        let start = ContinuousClock.now
        await kit.library.flush(within: .seconds(20))
        #expect(server.all["一.md"] == "锁屏以前写的")
        // 推完就走，图还没取完也不等：退出应用的人正看着。
        #expect(ContinuousClock.now - start < .seconds(15))
        gate.open()
        // 让了路的那一趟不算没成，等着它的人等到的是后面那一趟。
        if let turn { #expect(await trouble { try await turn.value } == nil) }
        try await kit.refresh()
        #expect(server.names.count == 2)
        #expect(try await kit.file("图/大.png").checkResourceIsReachable())
        #expect(await kit.status().trouble == nil)
        await kit.library.stop()
    }

    /// 只是离开了这一篇，应用还开着：手上那几张取完就先推，不用等几十张都取完，也不白扔取到一半的。
    @Test func 离开一篇的时候不等所有的图() async throws {
        let server = FakeGit(), here = Box(0), asked = Box(0)
        server.commit(["一.md": "春茶"])
        let slow = Meddler(server: server) { if FakeGit.isBlobs($0) { asked.change { $0 += 1 }; try await Task.sleep(for: .milliseconds(150)) } }
        let kit = try await GitKit(server, pace: pace()).reopened(over: slow, pace: pace()), folder = try #require(await kit.library.folder(of: kit.place))
        await kit.library.start()
        try await until("歇下来") { let status = await kit.status(); return status.lastSynced != nil && !status.isSyncing }
        // 头一次不知道有多大，只敢要几张。
        server.commit((0..<24).map { .init(path: "图/\($0).png", data: noise(300_000, UInt64($0))) })
        server.fail { request in
            if FakeGit.isPush(request) { here.change { $0 = $0 == 0 ? Folder(folder).names(in: "图").count : $0 } }
            return nil
        }
        asked.change { $0 = 0 }
        let turn = Task { try await kit.library.refresh(kit.place, byHand: false) }
        try await until("取着了") { asked.value > 0 }
        try await kit.edit("一.md", "离开以前写的")
        await kit.library.depart(try await kit.id("一.md"))
        try await until("推上去") { server.all["一.md"] == "离开以前写的" }
        #expect(here.value < 24, "推的时候已经有 \(here.value) 张")
        #expect(await trouble { try await turn.value } == nil)
        try await until("图也都到了") { Folder(folder).names(in: "图").count == 24 }
        await kit.library.stop()
    }

    /// 传不过去的大图不跟着每次停笔再传一遍，字照样走。人点了现在同步，马上再试。
    @Test func 传不过去的图不是每次停笔都重传() async throws {
        let (kit, _) = try await awake(pace(pause: .milliseconds(100))), server = kit.server, sent = Box(0), isOut = Box(true)
        server.fail { request in
            guard isOut.value, FakeGit.isPush(request), let size = request.body?.count, size > 100_000 else { return nil }
            sent.change { $0 += size }
            return .lost
        }
        try noise(300_000).write(to: try await kit.file("大.png"))
        try? await kit.refresh()
        for turn in 0..<5 {
            try await kit.edit("一.md", "第 \(turn) 遍")
            for _ in 0..<200 where server.all["一.md"] != "第 \(turn) 遍" { try await Task.sleep(for: .milliseconds(25)) }
            try await until("歇下来") { await !kit.status().isSyncing }
        }
        #expect(server.all["一.md"] == "第 4 遍")
        // 压过以后是四分之三，一趟里最多试两遍。
        #expect(sent.value < 300_000 * 3, "传了 \(sent.value >> 10) KB")
        #expect(await kit.status().unsent > 0)
        isOut.change { $0 = false }
        try await kit.refresh()
        #expect(server.names.contains("大.png"))
        #expect(await kit.status().unsent == 0)
        await kit.library.stop()
    }

    /// 放不下的，系统叫醒、关掉再打开都不再拉一遍，还说得出原因。
    @Test func 放不下的叫醒重开都不再拉() async throws {
        let server = FakeGit(), fetched = Box(0), isHuge = Box(false)
        server.commit(["一.md": "春茶"])
        let over = Meddler(server: server) { request in
            guard isHuge.value, FakeGit.said(request).contains("deepen 1") else { return }
            fetched.change { $0 += 1 }
            throw Trouble(.tooLarge, "这个仓库里的文件太多")
        }
        var kit = try await GitKit(server, over: over, pace: pace())
        isHuge.change { $0 = true }
        server.commit(["二.md": "黄酒"])
        _ = await trouble { try await kit.refresh() }
        let before = fetched.value
        for _ in 0..<3 { try? await kit.library.refresh(kit.place, byHand: false) }
        #expect(fetched.value == before)
        for turn in 0..<3 {
            kit = try await kit.reopened(over: over, pace: pace())
            // 有的是系统叫醒的，没有打开界面。
            if turn == 0 { try? await kit.library.refresh(kit.place, byHand: false) } else { await kit.library.start() }
            try await kit.edit("一.md", "第 \(turn) 遍")
            await kit.library.flush(within: .seconds(5))
            try await Task.sleep(for: .milliseconds(300))
        }
        #expect(fetched.value == before, "又重开三次多要了 \(fetched.value - before) 次")
        #expect(await kit.status().trouble == Trouble(.tooLarge, "这个仓库里的文件太多"))
        #expect(await kit.status().unsent > 0)
        isHuge.change { $0 = false }
        try await kit.refresh()
        #expect(try await kit.library.docs().count == 2 && server.all["一.md"] == "第 2 遍")
        #expect(await kit.status().trouble == nil)
        await kit.library.stop()
    }

    /// 没等到回音，接着又不让写了：那一笔永远说不清，也不能因为它一直回头去看。
    @Test func 不让写了以后不一直敲门() async throws {
        let server = FakeGit(), first = once()
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server, pace: pace(recheck: .milliseconds(100)))
        try server.hook("update", "echo no >&2\nexit 1")
        server.fail { FakeGit.isPush($0) && first() ? .lost : nil }
        try await kit.create("", "新的", "新的一篇")
        try? await kit.refresh()
        #expect(await kit.status().refused != nil)
        await kit.library.start()
        try await Task.sleep(for: .milliseconds(700))
        server.forgetRequests()
        try await Task.sleep(for: .milliseconds(1_000))
        #expect(server.requests.isEmpty, "没人动，问了 \(server.requests.count) 次")
        await kit.library.stop()
    }
}}
#endif
