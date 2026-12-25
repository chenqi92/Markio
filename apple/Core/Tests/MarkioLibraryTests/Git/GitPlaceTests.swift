import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 从资料库这一层看 Git 要用的。
struct GitKit {
    let home: Scratch, server: FakeGit, secrets: Secrets, library: Library, place: Place.ID

    static let still = Library.Pace(look: .seconds(3_600), sync: .seconds(3_600), settle: .zero, doze: .zero, pause: .seconds(3_600), gap: .zero)

    init(_ server: FakeGit, over transport: (any Transport)? = nil, pace: Library.Pace = GitKit.still, secret: String = FakeGit.token, address: String? = nil, origin: Place.Git? = nil) async throws {
        (home, secrets, self.server) = (Scratch(), Secrets(), server)
        library = try Library(home: home.url, device: "书房", secrets: secrets, transport: transport ?? server, pace: pace)
        place = try await library.addRemote(name: "笔记", origin: .git(origin ?? .init(address ?? server.address)), secret: secret).id
        try await library.refresh(place)
    }

    private init(_ old: GitKit, _ library: Library) { (home, server, secrets, place, self.library) = (old.home, old.server, old.secrets, old.place, library) }

    /// 关掉再打开。
    func reopened(over transport: (any Transport)? = nil, pace: Library.Pace = GitKit.still) async throws -> GitKit {
        await library.stop()
        return GitKit(self, try Library(home: home.url, device: "书房", secrets: secrets, transport: transport ?? server, pace: pace))
    }

    func refresh() async throws { try await library.refresh(place) }
    func status() async -> PlaceStatus { await library.status(of: place) }
    func id(_ path: String) async throws -> DocID { try #require(try await library.docs().first { $0.path == path }?.id, "没有 \(path)") }
    func text(_ path: String) async throws -> String { try await library.open(id(path)).text }

    func edit(_ path: String, _ text: String) async throws {
        let id = try await id(path), version = try await library.open(id).version
        guard case .written = try await library.save(id, text: text, from: version) else { throw Trouble(.other, "没存进去") }
    }

    func create(_ folder: String, _ name: String, _ text: String) async throws { _ = try await library.create(in: place, folder: folder, name: name, text: text) }

    /// 这一处的文件夹里的一个，绕过应用直接动它的时候用。
    func file(_ path: String) async throws -> URL { try #require(await library.folder(of: place)).appending(path: path) }

    /// 家里哪个文件里都没有这几个字。
    func isNowhere(_ hidden: String) -> Bool {
        let names = FileManager.default.enumerator(atPath: home.url.path(percentEncoded: false))?.compactMap { $0 as? String } ?? []
        return names.count > 5 && names.allSatisfy { (try? Data(contentsOf: home.file($0)))?.range(of: Data(hidden.utf8)) == nil }
    }
}

/// 等到它是真的为止，等太久就算没等到。
func until(_ what: Comment = "", _ limit: Duration = .seconds(60), at: SourceLocation = #_sourceLocation, _ isIt: () async throws -> Bool) async throws {
    let start = ContinuousClock.now
    while try await !isIt() {
        guard ContinuousClock.now - start < limit else {
            Issue.record("一直没等到\(what.rawValue)", sourceLocation: at)
            throw Trouble(.slow, "一直没等到")
        }
        try await Task.sleep(for: .milliseconds(15))
    }
}

func trouble(_ work: () async throws -> Void) async -> Trouble? {
    do {
        try await work()
        return nil
    } catch { return error as? Trouble ?? Trouble(.other, "\(error)") }
}

/// 从资料库这一层看 Git：看看仓库、连上、不让写。
extension RealGit { @Suite struct GitPlaceTests {
    @Test(arguments: ["sha1", "sha256"]) func 看看仓库连上写了传回去再打开还在(_ format: String) async throws {
        let server = FakeGit(format)
        server.commit(["日记/一.md": "春茶", "读书/深/二.md": "二", ".github/a.yml": "a"])
        server.commit(["茶/一.md": "茶"], on: "feature/茶")
        let library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: server)
        let seen = try await library.survey(.init(server.address), secret: "T1")
        #expect(seen.branches == ["feature/茶", "main"] && seen.folders == ["日记", "读书", "读书/深"].sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) })
        #expect(seen.origin.address == server.address && seen.origin.branch == "main" && !seen.origin.author.isEmpty)
        // 分支名字里有斜杠，后面还跟着文件夹。
        let other = try await library.survey(.init(server.address, branch: "feature", folder: "茶/茶"), secret: "T1")
        #expect(other.origin.branch == "feature/茶" && other.origin.folder == "茶")
        #expect(await trouble { _ = try await library.survey(.init(server.address), secret: "错的") } == Trouble(.badCredentials, "账号或令牌不对"))
        #expect(await trouble { _ = try await library.survey(.init(server.address, branch: "没有的"), secret: "T1") }?.message == "对面没有“没有的”这条分支")
        #expect(await library.places.isEmpty)

        let kit = try await GitKit(server), place = try #require(await kit.library.places.first)
        // 分支、名字、邮箱都定下来写进名单，以后对面换了默认的分支也不跟着跑。
        guard case let .git(origin) = place.origin else { throw Trouble(.other, "不是仓库") }
        #expect(origin.branch == "main" && origin.folder.isEmpty && !origin.author.isEmpty && origin.mail.hasSuffix("@127.0.0.1"))
        try await kit.edit("日记/一.md", "春茶一两")
        try await kit.create("日记", "二", "黄酒")
        #expect(await kit.library.unsent(kit.place) == 2)
        try await kit.refresh()
        #expect(await kit.library.unsent(kit.place) == 0)
        #expect(server.all["日记/一.md"] == "春茶一两" && server.all["日记/二.md"] == "黄酒")
        let status = await kit.status()
        #expect(status.trouble == nil && status.refused == nil && status.lastSynced != nil && !status.isSyncing)
        #expect(await trouble { _ = try await kit.library.addRemote(name: "又一个", origin: .git(.init(server.address + "/")), secret: "T1") }?.code == .exists)

        let again = try await kit.reopened()
        #expect(await again.library.places.first?.origin == place.origin)
        server.forgetRequests()
        try await again.refresh()
        #expect(server.requests.count == 1)
    }

    /// 默认的那条分支还没有提交，别的有：看得到有哪些可挑，直接连默认的说清楚没有。
    @Test func 默认分支还空着的让人挑一条() async throws {
        let server = FakeGit(), library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: server)
        server.commit(["一.md": "春茶"], on: "dev")
        let seen = try await library.survey(.init(server.address), secret: "T1")
        #expect(seen.branches == ["dev"] && seen.origin.branch == "dev")
        #expect(await trouble { _ = try await library.addRemote(name: "笔记", origin: Place.Origin.git(Place.Git(server.address)), secret: "T1") }?.message == "对面没有“main”这条分支")
        #expect(await library.places.isEmpty)
    }

    /// 真的经过系统的网络那一层，边来边解。
    @Test func 走真的网络也一样() async throws {
        let server = FakeGit(), (home, secrets) = (Scratch(), Secrets())
        server.commit(Dictionary(uniqueKeysWithValues: (0..<30).map { ("\($0 % 3)/\($0).md", words($0..<$0 + 9)) }))
        let library = try Library(home: home.url, device: "书房", secrets: secrets)
        let place = try await library.addRemote(name: "笔记", origin: .git(.init(server.address)), secret: "T1").id
        try await library.refresh(place)
        let folder = try #require(await library.folder(of: place))
        #expect(Scratch.all(in: folder) == server.all)
        try await library.write(noise(200_000), to: "图/大.png", in: place)
        try await library.refresh(place)
        #expect(try server.raw(["show", "main:图/大.png"]) == noise(200_000))
        // 断在半截的，说得出来，也不会一直等。
        server.breaks(["method": "POST", "path": "git-upload-pack", "cut": 30])
        #expect(await trouble { try await library.refresh(place) } != nil)
        try await library.refresh(place)
        #expect(await library.status(of: place).trouble == nil)
        await library.stop()
    }

    @Test func 空仓库也连得上第一次推就有了分支() async throws {
        let server = FakeGit(), kit = try await GitKit(server)
        #expect(server.head() == nil)
        try await kit.create("", "一", "春茶")
        try await kit.refresh()
        #expect(server.count() == 1 && server.all["一.md"] == "春茶")
    }

    /// 真正用的地址不带 `.git`：关掉再打开还接着原来的记录，也不能再加一遍。
    @Test func 不认尾巴的服务器关掉再开删的不会回来() async throws {
        let server = FakeGit(), over = GitDoorTests.Tailless(server: server)
        server.commit(Dictionary(uniqueKeysWithValues: (0..<6).map { ("\($0).md", words($0 * 10..<$0 * 10 + 5)) }))
        var kit = try await GitKit(server, over: over)
        let library = kit.library, twice = await trouble { _ = try await library.addRemote(name: "又一个", origin: Place.Origin.git(Place.Git(server.address)), secret: "T1") }
        #expect(twice?.code == .exists)
        for turn in 0..<2 {
            await kit.library.stop()
            try FileManager.default.removeItem(at: try await kit.file("\(turn + 1).md"))
            let file = try await kit.file("0.md")
            try (String(contentsOf: file, encoding: .utf8) + "\n关着的时候写的 \(turn)\n").write(to: file, atomically: true, encoding: .utf8)
            kit = try await kit.reopened(over: over)
            for _ in 0..<2 { try await kit.refresh() }
        }
        #expect(server.all.keys.sorted() == ["0.md", "3.md", "4.md", "5.md"])
        #expect(server.all["0.md"] == words(0..<5) + "\n关着的时候写的 0\n\n关着的时候写的 1\n")
        #expect(try await kit.library.docs().count == 4)
    }

    /// 对面有、这里不碰的，说得出是哪几个，不算出错。
    @Test func 不碰的在状态里说得出来() async throws {
        let server = FakeGit()
        server.commit([.init(path: "一.md", data: Data("春茶".utf8)), .init(path: "别名.md", data: Data("一.md".utf8), mode: GitEntry.link), .init(path: "子仓库", data: Data(String(repeating: "1", count: 40).utf8), mode: GitEntry.module)])
        let status = try await GitKit(server).status()
        #expect(status.trouble == nil && Set(status.untouched.map(\.path)) == ["别名.md", "子仓库"])
        #expect(status.untouched.first { $0.path == "别名.md" }?.why.contains("链接") == true)
    }

    /// 不会只给目录的服务器，看一眼就要把整个仓库拉下来：不列文件夹，照样连得上。
    @Test func 不会只给目录的服务器不为了看一眼全取下来() async throws {
        let server = FakeGit(), library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: server)
        server.commit(["日记/一.md": "春茶"])
        try server.git("config", "uploadpack.allowFilter", "false")
        var seen = try await library.survey(.init(server.address), secret: "T1")
        #expect(seen.folders == nil && seen.branches == ["main"])
        #expect(!server.requests.contains { FakeGit.said($0).contains("deepen 1") })
        seen.origin.folder = "日记"
        let place = try await library.addRemote(name: "笔记", origin: .git(seen.origin), secret: "T1").id
        try await library.refresh(place)
        #expect(try await library.docs().map(\.path) == ["一.md"])
    }

    /// 看仓库的时候别的照常用。
    @Test func 看仓库不耽误别的() async throws {
        let server = FakeGit(), gate = SignInTests.Gate()
        server.commit(["日记/一.md": "春茶"])
        let over = Meddler(server: server) { if FakeGit.said($0).contains("deepen 1") { await gate.wait() } }
        let library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: over)
        let looking = Task { try await library.survey(.init(server.address), secret: "T1") }
        try await until("去要目录") { server.requests.count > 1 }
        _ = try await library.docs()
        gate.open()
        #expect(try await looking.value.folders == ["日记"])
    }

    /// 写在地址里的密码不进名单。
    @Test func 地址里的密码不留() async throws {
        let server = FakeGit(), hidden = SignInTests.hidden
        let kit = try await GitKit(server, address: server.address.replacing("://", with: "://chen:\(hidden)@"))
        guard case let .git(origin)? = await kit.library.places.first?.origin else { throw Trouble(.other, "不是仓库") }
        #expect(origin.user == "chen" && origin.address == server.address)
        await kit.library.stop()
        #expect(kit.isNowhere(hidden))
    }

    /// 换到另一个空仓库：当成头一次连，全推过去，一篇都不删。换回来也一样。
    @Test func 换到空仓库不删本地的() async throws {
        let server = FakeGit(), other = FakeGit("sha256")
        server.commit(Dictionary(uniqueKeysWithValues: (0..<20).map { ("\($0).md", "第 \($0) 篇") }))
        let kit = try await GitKit(server)
        try await kit.library.reconnect(kit.place, origin: .git(.init(other.address)), secret: nil)
        try await kit.refresh()
        #expect(await kit.status().held.isEmpty)
        #expect(try await kit.library.docs().count == 20 && other.all == server.all)
        try await kit.edit("3.md", "在新的仓库里改过")
        try await kit.refresh()
        try await kit.library.reconnect(kit.place, origin: .git(.init(server.address)), secret: nil)
        try await kit.refresh()
        #expect(try await kit.library.docs().count { !$0.path.contains("（") } == 20)
        let all = server.all.values.joined()
        #expect(all.contains("在新的仓库里改过") && all.contains("第 3 篇"))
        // 对面没有的分支、连不上的地址，还是老样子。
        #expect(await trouble { try await kit.library.reconnect(kit.place, origin: .git(.init(other.address, branch: "没有的")), secret: nil) } != nil)
        guard case let .git(origin)? = await kit.library.places.first?.origin else { throw Trouble(.other, "不是仓库") }
        #expect(origin.branch == "main" && origin.address == server.address)
    }

    // MARK: 不让写

    @Test func 不让写的说出原话只收点了再试接着推() async throws {
        let server = FakeGit()
        server.commit(["一.md": "春茶"])
        var kit = try await GitKit(server)
        try server.hook("update", "echo '这条分支受保护' >&2\nexit 1")
        try await kit.create("", "二", "黄酒")
        try await kit.refresh()
        var status = await kit.status()
        #expect(status.trouble?.code == .noPermission && status.trouble?.message.hasPrefix("服务器不让写，改成只收了：") == true && status.refused?.contains("这条分支受保护") == true && status.unsent == 1)
        // 以后照收，不再去推；重新打开应用也一样。
        kit = try await kit.reopened()
        server.commit(["三.md": "别人写的"])
        server.forgetRequests()
        try await kit.refresh()
        #expect(try await kit.library.docs().count == 3 && server.pushes == 0)
        #expect(await kit.status().refused?.contains("这条分支受保护") == true)
        // 还是不让，再说一遍；让了就推上去。
        try await kit.library.retry(kit.place)
        #expect(await kit.status().refused != nil)
        try server.hook("update", nil)
        try await kit.library.retry(kit.place)
        status = await kit.status()
        #expect(status.refused == nil && status.trouble == nil && server.all["二.md"] == "黄酒")
    }

    @Test func 人设成只看的只取不传() async throws {
        let server = FakeGit()
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server)
        try await kit.library.setReadOnly(true, place: kit.place)
        server.commit(["一.md": "秋茶"])
        server.forgetRequests()
        try await kit.refresh()
        #expect(try await kit.text("一.md") == "秋茶")
        #expect(!server.requests.contains { $0.url.absoluteString.contains("receive-pack") })
    }

    // MARK: 应用里挪

    /// 应用里把一整夹挪进不要的文件夹：里面的链接跟着改了，内容和原来不一样，也还是那几篇，一篇都不能从仓库里没了。
    @Test(arguments: [true, false]) func 应用里挪一夹到不要的地方仓库里还在(_ isStarted: Bool) async throws {
        let server = FakeGit()
        var files = [".gitignore": "草稿/\n", "首页.md": "[零](日记/0.md)\n"]
        for at in 0..<6 { files["日记/\(at).md"] = "\(words(at * 10..<at * 10 + 5))\n[回首页](../首页.md) [下一篇](\((at + 1) % 6).md)\n" }
        server.commit(files)
        let kit = try await GitKit(server)
        try await kit.create("草稿", "一直在的", "从来不推")
        try await kit.refresh()
        if isStarted { await kit.library.start() }
        try await kit.library.moveFolder("日记", to: "草稿/深/日记", in: kit.place)
        try await kit.refresh()
        let status = await kit.status()
        #expect(status.trouble == nil && status.held.isEmpty, "\(String(describing: status.trouble))")
        #expect(server.names == ([".gitignore", "首页.md"] + (0..<6).map { "草稿/深/日记/\($0).md" }).sorted())
        #expect(server.all["草稿/深/日记/0.md"]?.contains("[回首页](../../../首页.md)") == true && server.all["首页.md"]?.contains("草稿/深/日记/0.md") == true)
        #expect(server.count() == 2)
        // 再挪一次、改一个字，照常。
        try await kit.library.moveFolder("草稿/深/日记", to: "草稿/日记", in: kit.place)
        try await kit.edit("草稿/日记/3.md", "改过了")
        try await kit.refresh()
        #expect(server.all["草稿/日记/3.md"] == "改过了" && server.all.count == 7)
        // 应用里真的删，就是删。
        try await kit.library.trashFolder("草稿/日记", in: kit.place)
        try await kit.refresh()
        #expect(server.all.keys.sorted() == ["首页.md"])
        await kit.library.stop()
    }

    /// 没同步之前挪了好几次，从最早的那里算起；挪回来的就是没挪过。
    @Test func 接连挪几次认得出原来那一篇() async throws {
        let server = FakeGit()
        server.commit([".gitignore": "草稿/\n", "首页.md": "首页\n", "一.md": "[首页](首页.md)\n", "二.md": "[首页](首页.md)\n\n二\n"])
        let kit = try await GitKit(server)
        for (from, to) in [("一.md", "读书/一.md"), ("读书/一.md", "草稿/深/一.md"), ("二.md", "草稿/二.md"), ("草稿/二.md", "二.md")] { _ = try await kit.library.move(kit.id(from), to: to) }
        try await kit.refresh()
        #expect(await kit.status().trouble == nil)
        #expect(server.names == [".gitignore", "二.md", "草稿/深/一.md", "首页.md"].sorted())
        #expect(server.all["草稿/深/一.md"]?.contains("../../首页.md") == true)
    }

    private static let own = "只写给自己看的\n"

    /// 草稿不要，`日记.md` 带着指到外面的链接，挪的时候会跟着改。
    private func drafts(_ link: String = "", _ more: [String: String] = [:]) async throws -> (FakeGit, GitKit) {
        let server = FakeGit()
        server.commit(more.merging([".gitignore": "草稿/\n", "日记.md": words(0..<6) + link, "别的.md": "别的", "三.md": "三"]) { $1 })
        return (server, try await GitKit(server))
    }

    /// 挪的时候那里已经有一篇草稿，没挪成：什么都没发生过，后来删了、挪去别处，都不能把那篇草稿推上去。
    @Test(arguments: [false, true]) func 没挪成的草稿不推上去(_ isAgain: Bool) async throws {
        let (server, kit) = try await drafts("\n[别的](别的.md)\n")
        try await kit.create("草稿", "日记", Self.own)
        try await kit.refresh()
        let id = try await kit.id("日记.md")
        #expect(await trouble { _ = try await kit.library.move(id, to: "草稿/日记.md") }?.code == .exists)
        if isAgain { _ = try await kit.library.move(id, to: "归档/日记.md") } else { try await kit.library.trash(id) }
        for _ in 0..<2 { try await kit.refresh() }
        #expect(!server.all.values.contains(Self.own), "\(server.names)")
        #expect(server.names.contains("归档/日记.md") == isAgain && !server.names.contains("日记.md"))
        await kit.library.stop()
    }

    @Test func 整夹没挪成的草稿也不推上去() async throws {
        let (server, kit) = try await drafts("", ["日记/一.md": words(10..<16)])
        try await kit.create("草稿/日记", "一", Self.own)
        try await kit.refresh()
        #expect(await trouble { _ = try await kit.library.moveFolder("日记", to: "草稿/日记", in: kit.place) } != nil)
        try await kit.library.trashFolder("日记", in: kit.place)
        for _ in 0..<2 { try await kit.refresh() }
        #expect(!server.all.values.contains(Self.own) && !server.names.contains("日记/一.md"), "\(server.names)")
        await kit.library.stop()
    }

    /// 挪过去又删了的，那个位置上再写的是另一篇。不管是怎么删的。
    @Test(arguments: ["扔一篇", "扔一夹", "别的软件删的"]) func 挪过去又没了再写的是另一篇(_ how: String) async throws {
        let (server, kit) = try await drafts()
        _ = try await kit.library.move(kit.id("日记.md"), to: "草稿/日记.md")
        switch how {
        case "扔一篇": try await kit.library.trash(kit.id("草稿/日记.md"))
        case "扔一夹": try await kit.library.trashFolder("草稿", in: kit.place)
        default:
            try FileManager.default.removeItem(at: try await kit.file("草稿/日记.md"))
            try await kit.refresh()
        }
        try await kit.create("草稿", "日记", Self.own)
        for _ in 0..<2 { try await kit.refresh() }
        #expect(!server.all.values.contains(Self.own) && !server.names.contains("日记.md"), "\(server.names)")
        await kit.library.stop()
    }

    /// 一直空着的“未命名”是收拾掉的，不是扔掉的，也一样。
    @Test func 收拾掉的空篇那里再写的是另一篇() async throws {
        let (server, kit) = try await drafts("", ["未命名.md": "\n"])
        _ = try await kit.library.move(kit.id("未命名.md"), to: "草稿/未命名.md")
        try await kit.library.tidy(kit.id("草稿/未命名.md"))
        try await kit.create("草稿", "未命名", Self.own)
        for _ in 0..<2 { try await kit.refresh() }
        #expect(!server.all.values.contains(Self.own) && !server.names.contains("未命名.md"), "\(server.names)")
        await kit.library.stop()
    }

    @Test func 接连挪走两篇只有头一篇是仓库里的() async throws {
        let (server, kit) = try await drafts()
        _ = try await kit.library.move(kit.id("日记.md"), to: "草稿/旧日记.md")
        try await kit.create("", "日记", Self.own)
        _ = try await kit.library.move(kit.id("日记.md"), to: "草稿/新日记.md")
        for _ in 0..<2 { try await kit.refresh() }
        #expect(server.all["草稿/旧日记.md"] == words(0..<6) && !server.all.values.contains(Self.own), "\(server.names)")
        await kit.library.stop()
    }

    /// 挪进不要的地方，老地方马上又写了一篇新的：两篇都在，原来那一篇不能被新的悄悄盖掉。
    @Test(arguments: ["", "\n[别的](别的.md)\n"]) func 挪走以后老地方又写了一篇两篇都在(_ link: String) async throws {
        let (server, kit) = try await drafts(link), two = Rig(server, name: "手机")
        try await two.fine()
        _ = try await kit.library.move(kit.id("日记.md"), to: "草稿/日记.md")
        try await kit.create("", "日记", "新的一天\n")
        for _ in 0..<2 { try await kit.refresh() }
        #expect(server.all["日记.md"] == "新的一天\n" && server.all["草稿/日记.md"]?.hasPrefix(words(0..<6)) == true, "\(server.names)")
        try await two.fine()
        same(server, two)
        // 记着的那一笔用过就没了，以后各是各的。
        try await kit.library.trash(kit.id("日记.md"))
        for _ in 0..<2 { try await kit.refresh() }
        #expect(!server.names.contains("日记.md") && server.names.contains("草稿/日记.md"))
        await kit.library.stop()
    }

    /// 挪去的地方根本推不上去，老地方又写了一篇：一直说得出来，不能悄悄没了。
    @Test func 挪到推不上去的地方老地方又写了说得出来() async throws {
        let (server, kit) = try await drafts("", [".gitattributes": "大/** filter=lfs\n"])
        _ = try await kit.library.move(kit.id("日记.md"), to: "大/日记.md")
        try await kit.create("", "日记", "新的一天\n")
        for _ in 0..<2 {
            try await kit.refresh()
            #expect(await kit.status().trouble?.message.contains("LFS") == true)
        }
        #expect(server.all["日记.md"] == "新的一天\n" && !server.names.contains("大/日记.md"))
        await kit.library.stop()
    }

    /// 应用里挪不成、删不成的，不算人说过不要了：以后对面一下全没了，照样要问。
    @Test(arguments: ["没挪成", "挪走又挪回来", "没删成"]) func 没做成的不算答应过删(_ how: String) async throws {
        let (server, kit) = try await drafts("", Dictionary(uniqueKeysWithValues: (0..<8).map { ("日记/\($0).md", words($0 * 10..<$0 * 10 + 5)) }))
        switch how {
        case "没挪成":
            try await kit.create("归档/日记", "0", "已经有的")
            #expect(await trouble { _ = try await kit.library.moveFolder("日记", to: "归档/日记", in: kit.place) } != nil)
        case "挪走又挪回来":
            for (from, to) in [("日记", "归档/日记"), ("归档/日记", "日记")] { _ = try await kit.library.moveFolder(from, to: to, in: kit.place) }
        default:
            // 回收站那里正好有个文件挡着。
            try "挡着".write(to: try await kit.file(".markio"), atomically: true, encoding: .utf8)
            #expect(await trouble { try await kit.library.trashFolder("日记", in: kit.place) } != nil)
        }
        server.commit(Dictionary(uniqueKeysWithValues: (0..<8).map { ("日记/\($0).md", String?.none) }))
        try await kit.refresh()
        #expect(await kit.status().held.count == 8)
        #expect(try await kit.library.docs().count { $0.path.hasPrefix("日记/") } == 8)
        await kit.library.stop()
    }

    /// 别处一下删了一批，里面有写明不要的：人说没有删，那几篇也要放回仓库里，不能只留在这台设备上。
    @Test func 说没有删的草稿也放回去() async throws {
        let texts = Dictionary(uniqueKeysWithValues: (0..<6).map { ("草稿/\($0).md", words($0 * 10..<$0 * 10 + 5)) }), (server, kit) = try await drafts("", texts)
        #expect(try await kit.library.docs().count == 9)
        try await kit.create("草稿", "从来不推", Self.own)
        try await kit.refresh()
        server.commit(texts.mapValues { _ in String?.none })
        try await kit.refresh()
        #expect(await kit.status().held.count == 6)
        // 头一次没推成，下次还记得。
        let first = once()
        server.fail { FakeGit.isGreeting($0) && first() ? .lost : nil }
        try? await kit.library.answerHeld(kit.place, reallyGone: false)
        try await kit.refresh()
        #expect(texts.allSatisfy { server.all[$0.key] == $0.value } && !server.all.values.contains(Self.own), "\(server.names)")
        #expect(await kit.status().held.isEmpty)
        // 放回去以后再删，就是删。
        try await kit.library.trash(kit.id("草稿/0.md"))
        try await kit.refresh()
        try await kit.create("草稿", "0", Self.own)
        for _ in 0..<2 { try await kit.refresh() }
        #expect(!server.names.contains("草稿/0.md"))
        await kit.library.stop()
    }

    /// 有的写法把令牌放在账号那一格。它不是账号：不能写进名单，更不能当成写的人推上去，谁都看得见。
    @Test(arguments: ["ghp_\(SignInTests.hidden)@", "ghp_\(SignInTests.hidden):x-oauth-basic@", "ghp_\(SignInTests.hidden):@", "0123456789abcdef0123456789abcdef01234567@"])
    func 令牌写在账号那一格也不留(_ front: String) async throws {
        let server = FakeGit(), typed = server.address.replacing("http://", with: "http://" + front), key = String(front.prefix { !":@".contains($0) })
        server.commit(["一.md": "春茶"])
        let read = try #require(GitAddress(typed))
        #expect(read.token == key && read.user.isEmpty)
        // 粘在地址里的、填在账号那一格里的都一样。
        for origin in [Place.Git(typed), Place.Git(server.address, user: key)] {
            let kit = try await GitKit(server, origin: origin)
            try await kit.create("", "二", "黄酒")
            try await kit.refresh()
            #expect(try server.names.contains("二.md") && !server.git("log", "-1", "--format=%an %ae %cn %ce", "main").contains(key))
            await kit.library.stop()
            #expect(kit.isNowhere(key))
            server.commit(["二.md": nil])
        }
    }
}}
#endif
