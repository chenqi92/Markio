import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 对着真的 git 出各种岔子。每一条都说清楚两边最后各剩什么。
extension RealGit { @Suite(.bothFormats) struct GitFaultTests {
    // MARK: 推的时候

    /// 推成了，回音丢了：看一眼分支头是我们的提交，当成推成了，不再推第二遍。
    @Test func 推成了没等到回音() async throws {
        let (server, one, two) = try await five(patience: 8)
        try one.put(["0.md": "改过了", "新.md": "新的"])
        try FileManager.default.removeItem(at: one.disk.file("1.md"))
        server.breaks(["method": "POST", "path": "git-receive-pack", "lose": true])
        try await one.fine()
        #expect(server.count() == 2 && server.pushes == 1)
        let ledger = try one.ledger()
        #expect(try !ledger.isWaiting() && ledger.leaving().isEmpty)
        try await two.fine()
        same(server, one, two)
        #expect(server.all.count == 5 && two.disk.text("0.md") == "改过了")
    }

    /// 回音只来了几个字节：同样说不清，同样看一眼就清楚。
    @Test(arguments: [1, 6, 20]) func 推成了回音断在半截(_ bytes: Int) async throws {
        let (server, one, two) = try await five(patience: 8)
        try one.put(["0.md": "改过了"])
        server.breaks(["method": "POST", "path": "git-receive-pack", "cut": bytes])
        try await one.fine()
        #expect(server.count() == 2)
        try await two.fine()
        same(server, one, two)
    }

    /// 网络层自己悄悄重发了一遍：第二遍肯定被拒，可是分支头就是我们的提交，还是推成了。
    @Test func 同一次推送送到了两遍() async throws {
        let (server, one, two) = try await five()
        struct Twice: Transport {
            let server: FakeGit
            func send(_ request: HTTPRequest) async throws -> HTTPReply {
                if FakeGit.isPush(request) { _ = try await server.send(request) }
                return try await server.send(request)
            }
        }
        try one.put(["0.md": "改过了"])
        try await one.fine(over: Twice(server: server))
        #expect(server.count() == 2 && server.pushes == 2)
        #expect(try !one.ledger().isWaiting())
        try await two.fine()
        same(server, one, two)
    }

    /// 没等到回音，接着网也断了：两边都不动，记着打算写过什么。网好了认出来是自己写的，不留副本。
    @Test(arguments: [true, false]) func 没等到回音网也断了(_ isWritten: Bool) async throws {
        let (server, one, two) = try await five()
        try one.put(["0.md": "改过了\n\n" + (one.disk.text("0.md") ?? ""), "新.md": "新的一篇\n"])
        let isOut = Box(false)
        server.fail { request in
            if isOut.value { return .lost }
            guard FakeGit.isPush(request) else { return nil }
            isOut.change { $0 = true }
            return isWritten ? .replyLost : .lost
        }
        #expect(try await one.sync().stopped?.code == .offline)
        #expect(server.count() == (isWritten ? 2 : 1))
        // 这会儿人又接着写，另一台也在同一篇上写了。
        try one.put(["0.md": (one.disk.text("0.md") ?? "") + "\n书房接着写的\n"])
        server.fail(nil)
        try await two.fine()
        try two.put(["0.md": "手机写在最前面\n\n" + (two.disk.text("0.md") ?? "")])
        for device in [two, one, two, one] { try await device.fine() }
        same(server, one, two)
        #expect(server.all.count == 6)
        // 三处写的都在，原来的也在，没有哪一句写了两遍。
        for said in ["手机写在最前面", "改过了", words(0..<7), "书房接着写的"] { #expect(server.all["0.md"]?.components(separatedBy: said).count == 2, "\(said)") }
    }

    /// 根本没送到、只送到一半：对面还是老样子，当成没写成，马上再推一次。
    @Test(arguments: [true, false]) func 推的那一下没送到(_ isHalf: Bool) async throws {
        let (server, one, two) = try await five()
        try one.put(["0.md": "改过了"])
        let first = once()
        server.fail { FakeGit.isPush($0) && first() ? (isHalf ? .cut : .lost) : nil }
        try await one.fine()
        #expect(server.count() == 2 && server.pushes == 2)
        try await two.fine()
        same(server, one, two)
    }

    /// 推的前一刻别人先推了：不强推，看过别人的再推，两个人写的都在。
    @Test(arguments: [true, false]) func 推的前一刻别人先推了(_ isSame: Bool) async throws {
        let (server, one, _) = try await five()
        try one.put(["0.md": words(0..<7) + "\n书房写的\n"])
        let first = once()
        // 在打过招呼以后插进去，靠对面核对旧编号才挡得住。
        server.fail { [unowned server] request in
            if FakeGit.isPush(request), first() { server.commit([isSame ? "0.md" : "别的.md": isSame ? "别人写的\n\n" + words(0..<7) : "别人的"]) }
            return nil
        }
        try await one.fine()
        #expect(server.count() == 3 && server.pushes == 2)
        same(server, one)
        #expect(server.all["0.md"] == (isSame ? "别人写的\n\n" : "") + words(0..<7) + "\n书房写的\n")
        #expect(server.all.count == (isSame ? 5 : 6))
    }

    /// 受保护的分支：看两眼还是不行，就只收不发，把服务器的原话说出来。本地写的、删的都原样留着，别人的照样进来。
    @Test(arguments: ["update", "pre-receive"]) func 不让写的分支改成只收(_ hook: String) async throws {
        let (server, one, two) = try await five()
        try server.hook(hook, "echo 'GH006: Protected branch update failed.' >&2\nexit 1")
        try one.put(["0.md": words(0..<7) + "\n书房写的\n", "新.md": "新的一篇"])
        try FileManager.default.removeItem(at: one.disk.file("1.md"))
        try one.folder.move("2.md", to: "二.md")
        var report = try await one.sync()
        #expect(report.refused?.contains("hook declined") == true && report.refused?.contains("GH006: Protected branch update failed.") == true && report.stopped == nil)
        #expect(server.pushes == 2 && server.count() == 1)

        // 以后只收：别人推的进来，自己的不再去推，删的、改名的也没有被补回来。
        try server.hook(hook, nil)
        server.commit(["别人的.md": "别人写的", "0.md": "别人写在前面\n\n" + words(0..<7)])
        server.forgetRequests()
        report = try await one.sync()
        #expect(report.refused?.contains("hook declined") == true && server.pushes == 0)
        #expect(one.disk.all() == [
            "0.md": "别人写在前面\n\n" + words(0..<7) + "\n书房写的\n", "二.md": words(20..<27), "3.md": words(30..<37), "4.md": words(40..<47), "新.md": "新的一篇", "别人的.md": "别人写的",
        ])
        // 人点了再试，攒着的一次全推上去。
        try Engine.forgive(one.ledger())
        try await one.fine()
        try await two.fine()
        same(server, one, two)
        #expect(server.count() == 3 && server.all.count == 6)
    }

    /// 正好撞上别人在写：对面说锁着，多等几次就好，不能当成不让写。
    @Test func 分支正锁着等一等再推() async throws {
        let (server, one, two) = try await five()
        let lock = server.repo.appending(path: "refs/heads/main.lock"), turns = Box(0)
        try Data().write(to: lock)
        try one.put(["0.md": "改过了"])
        server.fail { request in
            if FakeGit.isPush(request), turns.change({ $0 += 1; return $0 }) == 3 { try? FileManager.default.removeItem(at: lock) }
            return nil
        }
        try await one.fine()
        #expect(server.pushes == 3 && server.count() == 2 && one.rests.value == [1, 2])
        try await two.fine()
        same(server, one, two)
    }

    /// 有权限看、没权限写：说出来，本地的都在，对面没动。
    @Test func 令牌只能看不能写() async throws {
        let (server, one, _) = try await five()
        let before = server.head()
        try one.put(["0.md": "改过了"])
        server.fail { $0.url.absoluteString.contains("git-receive-pack") ? .status(403) : nil }
        let report = try await one.sync()
        #expect(report.refused == nil && report.stopped?.code == .noPermission)
        #expect(server.head() == before && one.disk.text("0.md") == "改过了")
        server.fail(nil)
        try await one.fine()
        #expect(server.all["0.md"] == "改过了")
    }

    // MARK: 看的时候

    static let steps = ["refs", "fetch", "greet", "push"].flatMap { step in [0, 404, 409, 412, 429, 500, 503].map { (step, $0) } }

    /// 每一步、每一种不对的回应：两边一个字节都不动，好了以后照常同步完。SHA-256 的每一步只挑一种，一共三十二回。
    @Test(arguments: steps) func 哪一步说不行两边都不动(_ step: String, _ status: Int) async throws {
        if GitFormats.now == "sha256", ["refs": 409, "fetch": 412, "greet": 429, "push": 503][step] != status { return }
        let (server, one, two) = try await five()
        try two.put(["4.md": "手机改的"])
        try await two.fine()
        try one.put(["0.md": "书房改的"])
        try FileManager.default.removeItem(at: one.disk.file("1.md"))
        var here = one.disk.all()
        let there = server.head()
        server.forgetRequests()
        // 0 是给一份登录页，状态还是 200。
        server.fail { request in
            let isIt = switch step {
            case "refs": FakeGit.isRefs(request)
            case "fetch": FakeGit.isFetch(request)
            case "greet": request.method == "GET"
            default: FakeGit.isPush(request)
            }
            return isIt ? status == 0 ? .login : .status(status) : nil
        }
        let report = try? await one.sync()
        #expect(report.map { $0.stopped != nil || !$0.troubles.isEmpty } ?? true)
        #expect(server.head() == there && report?.refused == nil)
        // 目录看清楚了的，对面改的那一篇可以先进来；自己的两处一样都不少。
        here["4.md"] = one.disk.text("4.md")
        #expect(one.disk.all() == here)
        // 推不过去的说得出原因，也不会一趟里推个没完。
        if step == "push", status >= 500 { #expect(report?.stopped?.code == .badServer && server.pushes == 2) }
        server.fail(nil)
        try await one.fine()
        try await two.fine()
        same(server, one, two)
        #expect(server.all == ["0.md": "书房改的", "2.md": words(20..<27), "3.md": words(30..<37), "4.md": "手机改的"])
    }

    /// 目录断在哪一个字节都不算列全：不删、不推，下次从上回的地方接着来。
    @Test func 目录没列全的时候不删() async throws {
        let (server, one, _) = try await five()
        server.commit(["0.md": nil, "1.md": nil, "别的.md": "别人的"])
        let here = one.disk.all()
        for bytes in [1, 40, 90, 120] {
            for skip in [0, 1] {
                server.breaks(["method": "POST", "path": "git-upload-pack", "cut": bytes, "skip": skip])
                await #expect(throws: (any Error).self) { try await one.sync() }
                #expect(one.disk.all() == here)
            }
        }
        for fault in [Fault.halfList, .emptyList] {
            server.fail { FakeGit.isList($0) ? fault : nil }
            // 说自己什么都没有的，最多是问人，不会删。
            if let report = try? await one.sync() { #expect(report.held.count == 5) }
            #expect(one.disk.all() == here)
        }
        server.fail(nil)
        // 问过还没答的，真少了的那两篇也等人说了才删。
        #expect(try await one.sync(approving: true).held == ["0.md", "1.md"])
        try await one.sync()
        same(server, one)
        #expect(try Set(one.folder.trashed().map(\.path)) == ["0.md", "1.md"])
    }

    /// 要文件内容的时候断了：没取到的下次再取，本地没有半截的文件。
    @Test func 取内容的时候断了() async throws {
        let (server, one, _) = try await five()
        server.commit(Dictionary(uniqueKeysWithValues: (0..<8).map { ("新\($0).md", words($0..<$0 + 40)) }))
        server.breaks(["method": "POST", "path": "git-upload-pack", "cut": 700, "skip": 2])
        _ = try? await one.sync()
        for (path, text) in one.disk.all() { #expect(server.all[path] == text) }
        try await one.fine()
        same(server, one)
    }

    /// 对面清理过，上次那个提交已经没有了：从头要一遍目录，一样对得上。
    @Test func 对面忘了上次那个提交() async throws {
        let (server, one, two) = try await five()
        try server.git("update-ref", "refs/heads/main", server.git("commit-tree", "main^{tree}", "-m", "历史压成一个"))
        try server.git("reflog", "expire", "--expire=now", "--all")
        try server.git("-c", "gc.auto=1", "gc", "--prune=now", "-q")
        try one.put(["0.md": "改过了"])
        try await one.fine()
        try await two.fine()
        same(server, one, two)
        #expect(server.count() == 2)
    }

    // MARK: 对面被人动过

    /// 别人强推回了旧的：照对面的来，被退掉的那些字在“以前的版本”和回收站里，还没推的本地改动并进去。
    @Test func 别人强推回了旧的() async throws {
        let (server, one, two) = try await five()
        let old = try #require(server.head())
        try one.put(["0.md": "推过又被人退掉的", "新.md": "推过又被人退掉的新的一篇"])
        try await one.fine()
        try await two.fine()
        try server.git("update-ref", "refs/heads/main", old)
        try one.put(["1.md": words(10..<17) + "\n还没推的\n"])
        one.kept.change { $0 = [] }
        try await one.fine()
        #expect(one.kept.value == ["推过又被人退掉的"])
        #expect(try one.folder.trashed().map(\.path) == ["新.md"])
        try await two.fine()
        same(server, one, two)
        #expect(server.all["0.md"] == words(0..<7) && server.all["1.md"] == words(10..<17) + "\n还没推的\n")
        // 是接着旧的往下推，没有把别人退掉的又推回来。
        #expect(try server.git("rev-parse", "main~1") == old)
    }

    /// 对面被清空、整个仓库删了重建：一篇都不删，也不悄悄全推上去，先问人。说不是的，从本地补回去。
    @Test(arguments: ["清空", "重建"], [true, false]) func 对面清空了先问人(_ how: String, _ isGone: Bool) async throws {
        let (server, one, _) = try await five()
        let here = one.disk.all()
        if how == "清空" { server.commit(here.mapValues { _ in String?.none }) } else { try server.git("update-ref", "-d", "refs/heads/main") }
        let report = try await one.sync()
        #expect(report.held.count == 5 && one.disk.all() == here && server.pushes == 0)
        let engine = try one.engine()
        try isGone ? engine.approve(report.held) : engine.putBack(report.held)
        try await one.fine()
        #expect(server.all == (isGone ? [:] : here) && one.disk.all() == server.all)
        #expect(try one.folder.trashed().count == (isGone ? 5 : 0))
    }

    // MARK: 真的被杀掉

    /// 头一次取，字都落了盘、图还在路上的时候被杀掉。人接着改、改名、删：都还是照原来那一版比，一句不多，删的不回来。
    @Test func 头一次取图的时候被杀掉() async throws {
        let server = FakeGit(), one = Rig(server)
        server.commit((0..<20).map { .init(path: "\($0).md", data: Data(words($0 * 10..<$0 * 10 + 5).utf8)) } + (0..<5).map { .init(path: "图/\($0).png", data: noise(50_000, UInt64($0))) })
        // 打招呼、碰壁、看分支、要目录、取字，再下一个就是图。
        var turn = 3
        while turn < 12, one.disk.all().count < 20 {
            for path in one.disk.all().keys { try FileManager.default.removeItem(at: one.disk.file(path)) }
            Database.delete(one.books.file("同步.sqlite"))
            #expect(try await one.killed(after: turn))
            turn += 1
        }
        #expect(one.disk.all().count == 20)
        let ledger = try one.ledger()
        #expect(try ledger.bases().count == 20)
        ledger.close()
        let first = words(10..<15).replacing("第〔12〕段", with: "第〔12〕段，手机上改的")
        try one.put(["1.md": first, "2.md": words(20..<22)])
        try one.folder.move("3.md", to: "换了名字.md")
        try FileManager.default.removeItem(at: one.disk.file("4.md"))
        for _ in 0..<2 { try await one.fine() }
        #expect(server.all["1.md"] == first && server.all["2.md"] == words(20..<22) && server.all["换了名字.md"] == words(30..<35))
        #expect(!server.names.contains("3.md") && !server.names.contains("4.md") && server.names.count == 24)
        same(server, one)
    }

    /// 对面改了名，这边改过还没推的跟着过去了，接着去取别的时候被杀掉：不能当成两边各写了一篇。
    @Test func 对面改了名本地改过的那会儿被杀掉() async throws {
        let (server, one, _) = try await five(), edited = words(0..<7).replacing("第〔3〕段", with: "第〔3〕段，手机改过")
        server.commit(["0.md": nil, "换了名字.md": words(0..<7), "新的.md": "新的一篇\n"])
        try one.put(["0.md": edited])
        var turn = 1
        while turn < 8, one.disk.text("换了名字.md") == nil {
            _ = try await one.killed(after: turn)
            turn += 1
        }
        #expect(one.disk.text("换了名字.md") == edited && one.disk.text("新的.md") == nil)
        for _ in 0..<2 { try await one.fine() }
        #expect(server.all["换了名字.md"] == edited)
        same(server, one)
    }

    /// 只是这条分支没了，别的还在：说出来，两边都不动。
    @Test func 这条分支没了() async throws {
        let (server, one, _) = try await five()
        let here = one.disk.all()
        try server.git("branch", "dev", "main")
        try server.git("update-ref", "-d", "refs/heads/main")
        await #expect(throws: Trouble(.notFound, "对面没有“main”这条分支")) { try await one.sync() }
        #expect(one.disk.all() == here && server.head() == nil)
    }
}}
#endif

/// 地址和跳转，对面是测试里写死的几句话，哪里都能跑。
@Suite(.serialized) struct GitDoorTests {
    /// 照着写好的答，来过什么都记下。
    struct Plain: Transport {
        let seen = Box<[HTTPRequest]>([])
        let answer: @Sendable (HTTPRequest) -> HTTPReply
        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            seen.change { $0.append(request) }
            return answer(request)
        }
    }

    private func trouble(_ line: Plain, _ address: String = "https://git.example.com/chen/notes") async -> Trouble {
        do {
            _ = try await GitRemote(Place.Git(address), Key("秘密的令牌", SignIn(transport: line)), line).probe(writing: true)
            return Trouble(.other, "居然连上了")
        } catch { return error as? Trouble ?? Trouble(.other, "\(error)") }
    }

    private static func has(_ request: HTTPRequest) -> Bool { request.headers["Authorization"] != nil }

    @Test(arguments: [
        ("http://git.example.com/chen/notes.git/info/refs?service=git-upload-pack", "http://git.example.com", Trouble.Code.badServer), ("/users/sign_in", "权限", .notFound),
        ("https://other.example.com/users/sign_in", "权限", .notFound),
    ]) func 退到不加密的转去登录页的都不跟(_ to: String, _ say: String, _ code: Trouble.Code) async {
        let line = Plain { _ in HTTPReply(status: 302, headers: ["location": to]) }, trouble = await trouble(line)
        #expect(trouble.message.contains(say) && trouble.code == code)
        #expect(line.seen.value.allSatisfy { $0.url.scheme == "https" && $0.url.host() == "git.example.com" })
    }

    /// 搬到了别的主机、别的端口：跟过去看一眼，密码一次都不带；那边要密码的，说清楚搬到了哪里。
    @Test(arguments: [("https://other.example.com", 401), ("https://other.example.com", 404), ("https://git.example.com:8443", 401)]) func 搬到别处的跟过去不带密码(_ there: String, _ status: Int) async {
        let line = Plain { request in
            guard request.url.host() == "git.example.com", request.url.port == nil else { return HTTPReply(status: status, headers: ["www-authenticate": "Basic realm=\"git\""]) }
            return HTTPReply(status: 301, headers: ["location": "\(there)\(request.url.path())?\(request.url.query() ?? "")"])
        }
        #expect(await trouble(line) == Trouble(.badCredentials, "这个仓库搬到了 \(there)，密码没有带过去。请直接填那个地址"))
        #expect(line.seen.value.map(Self.has) == [true, false])
    }

    @Test(arguments: [
        ("001e# service=git-upload-pack\n000000355201a1216ae040f0437c574723a3feaf25b5201a HEAD\0ok\n0000", "太旧"), ("<html>欢迎</html>", "不是 Git 仓库"), ("", "太旧"),
        ("000eversion 2\n0019object-format=sha512\n0000", "sha512"),
    ]) func 不是认得的仓库说清楚(_ body: String, _ say: String) async {
        let trouble = await trouble(Plain { _ in HTTPReply(status: 200, headers: [:], body: Data(body.utf8)) })
        #expect(trouble.message.contains(say), "\(trouble)")
    }

    @Test func 地址看不懂的一连就说() async {
        #expect(await trouble(Plain { _ in HTTPReply(status: 500, headers: [:]) }, "随便写的").message.contains("看不懂"))
        #expect(await trouble(Plain { _ in HTTPReply(status: 401, headers: [:]) }) == Trouble(.badCredentials, "账号或令牌不对"))
    }

    /// 地址换个写法还是那个仓库。
    @Test func 认是不是同一处不看末尾那一截() {
        let line = Plain { _ in HTTPReply(status: 500, headers: [:]) }
        func identity(_ repo: Place.Git) -> String { GitRemote(repo, Key("", SignIn(transport: line)), line).identity }
        let one = identity(.init("https://Git.Example.com/chen/notes", branch: "main"))
        for text in ["https://git.example.com/chen/notes.git", "git@git.example.com:chen/notes.git", "https://小陈:密码@git.example.com:443/chen/notes/", "https://git.example.com/chen/notes?tab=1"] { #expect(identity(.init(text, branch: "main", user: "别人")) == one, "\(text)") }
        for other in [Place.Git("https://git.example.com/chen/notes", branch: "dev"), .init("https://git.example.com/chen/notes", branch: "main", folder: "日记"), .init("https://git.example.com:8443/chen/notes", branch: "main")] { #expect(identity(other) != one) }
        // 几家固定的只走加密的门。
        #expect(identity(.init("http://github.com/chen/notes", branch: "main")) == identity(.init("https://github.com/chen/notes", branch: "main")))
        #expect(GitAddress("https://dev.azure.com/a/b/_git/notes")?.address == "https://dev.azure.com/a/b/_git/notes")
    }

    #if os(Linux)
    /// 仓库改过名，还在同一台主机上：跟过去，以后直接用新的，令牌照给。
    @Test(.enabled(if: FakeHost.isHere, FakeHost.missing)) func 同一台主机里搬了家跟过去() async throws {
        let server = FakeGit(as: { var own = $0; own.address = own.address.replacing("notes.git", with: "old.git"); return own }), device = Rig(server), turned = Box(0)
        server.commit(["一.md": "一"])
        struct Moved: Transport {
            let server: FakeGit, turned: Box<Int>
            func send(_ request: HTTPRequest) async throws -> HTTPReply {
                guard request.url.path().contains("/old.git/") else { return try await server.send(request) }
                turned.change { $0 += 1 }
                return HTTPReply(status: 301, headers: ["location": request.url.absoluteString.replacing("/old.git/", with: "/notes.git/")])
            }
        }
        let over = Moved(server: server, turned: turned)
        try await device.fine(over: over)
        #expect(device.disk.text("一.md") == "一" && turned.value > 0)
        turned.change { $0 = 0 }
        try await device.fine(over: over)
        #expect(turned.value == 0)
    }

    /// 公开的仓库搬了家，照样看得到，以后直接去那边，密码还是不带。
    @Test(.enabled(if: FakeHost.isHere, FakeHost.missing)) func 公开的仓库搬到别处照样看得到() async throws {
        let server = FakeGit(as: { var own = $0; own.address = "https://git.example.com/chen/notes.git"; return own }), device = Rig(server)
        server.commit(["一.md": "春茶"])
        struct Away: Transport {
            let server: FakeGit, seen = Box<[(host: String, hasKey: Bool)]>([])
            func send(_ request: HTTPRequest) async throws -> HTTPReply {
                let host = request.url.host() ?? ""
                seen.change { $0.append((host, request.headers["Authorization"] != nil)) }
                guard host != "git.example.com" else { return HTTPReply(status: 301, headers: ["location": request.url.absoluteString.replacing("https://git.example.com/chen", with: "https://other.example.com")]) }
                var own = request
                own.url = URL(string: request.url.absoluteString.replacing("https://other.example.com/notes.git", with: server.address))!
                own.headers["Authorization"] = "Basic " + Data("x:T1".utf8).base64EncodedString()
                return try await server.send(own)
            }
        }
        let over = Away(server: server)
        try await device.fine(over: over)
        #expect(device.disk.text("一.md") == "春茶")
        #expect(over.seen.value.allSatisfy { $0.host == "git.example.com" || !$0.hasKey })
        over.seen.change { $0 = [] }
        try await device.fine(over: over)
        #expect(over.seen.value.map(\.host) == ["other.example.com"])
    }

    /// 不认 `.git` 这个尾巴的服务器。
    struct Tailless: Transport {
        let server: FakeGit
        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            let url = request.url.absoluteString
            if url.contains("/notes.git/") { return HTTPReply(status: 404, headers: [:]) }
            var own = request
            own.url = URL(string: url.replacing("/notes/", with: "/notes.git/"))!
            return try await server.send(own)
        }
    }

    /// 真正用的地址不带尾巴，仓库还是那个仓库：记录不能因为这个一遍遍作废。
    @Test(.enabled(if: FakeHost.isHere, FakeHost.missing)) func 不认尾巴的服务器也一直是同一个仓库() async throws {
        let server = FakeGit(), over = Tailless(server: server), remote = server.link(over: over), before = remote.identity
        _ = try await remote.probe(writing: true)
        #expect(remote.identity == before && remote.settled?.remote(secret: "T1", transport: over)?.identity == before)

        let device = Rig(server)
        try device.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\($0).md", words($0 * 10..<$0 * 10 + 7)) }))
        try await device.fine(over: over)
        for turn in 0..<2 {
            // 对面加一句，这边改一句、删一篇。
            server.commit(["0.md": "别处加的 \(turn)\n\n\(server.all["0.md"] ?? "")"])
            try device.put(["0.md": (device.disk.text("0.md") ?? "") + "\n书房加的 \(turn)\n"])
            try FileManager.default.removeItem(at: device.disk.file("\(turn + 1).md"))
            for _ in 0..<2 { try await device.fine(over: over) }
        }
        #expect(server.all.keys.sorted() == ["0.md", "3.md", "4.md"])
        #expect(server.all["0.md"] == "别处加的 1\n\n别处加的 0\n\n\(words(0..<7))\n书房加的 0\n\n书房加的 1\n")
        same(server, device)
    }

    /// 不加密的门让转到加密的，加密的那边才问密码。
    struct Upgrading: Transport {
        let server: FakeGit
        let seen = Box<[(scheme: String, hasKey: Bool)]>([]), broken = Box<@Sendable (HTTPRequest) -> Int?>({ _ in nil })
        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            let hasKey = request.headers["Authorization"] != nil, url = request.url.absoluteString
            seen.change { $0.append((request.url.scheme ?? "", hasKey)) }
            if request.url.scheme == "http" { return HTTPReply(status: 301, headers: ["location": url.replacing("http://", with: "https://")]) }
            if let status = broken.value(request) { return HTTPReply(status: status, headers: [:]) }
            if !hasKey { return HTTPReply(status: 401, headers: ["www-authenticate": "Basic realm=\"git\""]) }
            var own = request
            own.url = URL(string: url.replacing("https://git.example.com/notes.git", with: server.address))!
            return try await server.send(own)
        }
    }

    /// 转到加密的以后再也不退回去：令牌一次都不能明着送。
    @Test(.enabled(if: FakeHost.isHere, FakeHost.missing)) func 转到加密的以后令牌不再走不加密的() async throws {
        let server = FakeGit(as: { var own = $0; own.address = "http://git.example.com/notes.git"; return own }), over = Upgrading(server: server), device = Rig(server)
        server.commit(["一.md": "春茶"])
        try await device.fine(over: over)
        // 再打开的时候服务器坏了一下，要重新打招呼。
        let first = once()
        over.broken.change { $0 = { FakeGit.isRefs($0) && first() ? 502 : nil } }
        try device.put(["二.md": "黄酒"])
        try await device.fine(over: over)
        #expect(!first() && server.all["二.md"] == "黄酒")
        // 还没连上的，名单里直接记加密的那个地址。试多少次都一样。
        let remote = server.link(over: over)
        for _ in 0..<3 { _ = try await remote.probe(writing: true) }
        #expect(remote.whole.address == "https://git.example.com/notes.git")
        #expect(!over.seen.value.contains { $0.scheme == "http" && $0.hasKey })
    }
    #endif
}
