import Foundation

/// Git 仓库里的一条分支。自己说第 2 版协议，不靠本机装的 git。
///
/// 文件的版本就是它的编号，编号又是内容的散列：内容一样不用取就知道，改过没有也不用猜。写、删、改名先放进篮子，
/// 一趟做完再合成一个提交推过去（`submit`）。
final class GitRemote: Batching, Browsing, @unchecked Sendable {
    /// 打过招呼以后知道的：真正用的地址，和对面会什么。
    struct Home: Codable, Equatable, Sendable {
        var address: String
        var format: GitFormat
        var canFilter: Bool
        var tellsUnborn: Bool
        /// 不加密的地址，要过密码。记下来，下次不用先碰一次壁。
        var asksKey = false

        var talents: GitTalents { GitTalents(format: format, canFilter: canFilter, tellsUnborn: tellsUnborn) }
    }

    static let pull = "git-upload-pack", send = "git-receive-pack"

    /// 账本里的名字。
    private enum Fact { static let home = "git-home", commit = "git-commit", root = "git-root", pointers = "git-pointers", rules = "git-ignore", marks = "git-attributes" }

    let key: Key
    let transport: any Transport
    let now: @Sendable () -> Date
    /// 单个文件最多这么大。
    let largest: Int
    /// 全部目录加起来最多这么大，它们都要放进内存。平常的仓库几万个文件也就几 MB。
    let folders: Int
    /// 地址看不懂的，先记着，一用就说。
    private let isOdd: Bool
    /// 一趟只有一个人在走，这几样由它一个人改；取文件的几个只看。
    var origin: Place.Git
    private(set) var ledger: Ledger?
    var home: Home?
    var sight = GitSight(.sha1)
    /// 上面那个样子是真看过的，不是还没看。
    private var isSeen = false
    /// 去过加密的那一边了，以后只走那边。
    private var isSafe = false
    /// 不加密的那一边要过密码。没要过的不给。
    private var asksKey = false
    private var rules = Ignoring()
    private(set) var marks = GitMarks()

    // 几个人一起动的。
    let lock = NSRecursiveLock()
    /// 认出来是大文件的条子，内容不在仓库里。
    var pointers: Set<String> = []
    /// 有新认出来的，还没记下。
    var hasPointers = false
    let haul = GitHaul()
    var basket: [Exact: Staged] = [:]
    /// 篮子里的内容，压好了放在磁盘上。哪一份在哪一段。
    var goods: Spool?
    var places: [String: Range<Int>] = [:]
    var held = 0
    /// 推上去以后就是这样。
    var next: GitSight?

    init(_ origin: Place.Git, _ key: Key, _ transport: any Transport, largest: Int = GitRemote.largest, folders: Int = 64 << 20, now: @escaping @Sendable () -> Date = { .now }) {
        (self.key, self.transport, self.largest, self.folders, self.now, self.origin) = (key, transport, largest, folders, now, origin)
        let known = GitAddress(origin.address)
        isOdd = known == nil
        guard let read = known else { return }
        self.origin.address = read.address
        // 地址里写着文件夹的，另外没填才算。
        if origin.branch.isEmpty { (self.origin.branch, self.origin.folder) = (read.branch, origin.folder.isEmpty ? read.folder : origin.folder) }
        if origin.user.isEmpty { self.origin.user = read.user }
        // 令牌填错了格子的，不能跟着账号写进名单和提交里，谁都看得见。
        if GitAddress.isToken(self.origin.user) { self.origin.user = "" }
        if GitAddress.isToken(origin.author) { self.origin.author = "" }
        self.origin.folder = self.origin.folder.split(separator: "/").joined(separator: "/")
        // 这几家都有加密的门，写成不加密的多半是随手抄来的。
        if Services.of(self.origin) != nil { self.origin.address = Self.safe(read.address) }
    }

    var branch: String { GitWire.branches + origin.branch }

    /// 同一个仓库，从加密的门进去。
    private static func safe(_ address: String) -> String {
        guard address.hasPrefix("http://"), var parts = URLComponents(string: address) else { return address }
        (parts.scheme, parts.port) = ("https", nil)
        return parts.string ?? address
    }

    /// 不带账号：换个人登录，仓库还是那个仓库。末尾的 `.git` 也不算：有的地方不认它，认错了会把账本清掉。
    var identity: String {
        var address = origin.address
        if address.lowercased().hasSuffix(".git") { address.removeLast(4) }
        return "git|\(address)|\(origin.branch)|\(origin.folder)"
    }

    /// 补全了的。
    var whole: Place.Git {
        var out = origin
        let host = GitAddress(origin.address)?.host ?? "localhost"
        if out.author.isEmpty { out.author = !out.user.isEmpty ? out.user : URL(string: out.address)?.path().split(separator: "/").first.map { $0.removingPercentEncoding ?? String($0) } ?? "Markio" }
        if out.mail.isEmpty { out.mail = "\(out.author)@\(host)" }
        return out
    }

    var settled: Place.Origin? { .git(whole) }

    var head: String? { sight.commit }

    // MARK: 说话

    /// 是不是说好的那一处。端口不同的可能是别人的；从不加密的升到加密的，还算是它。
    private func isOwn(_ url: URL) -> Bool { URL(string: origin.address).map { GitAddress.isSame($0, url) } ?? false }

    private static func place(_ url: URL) -> String { "\(url.scheme ?? "")://\(url.host() ?? "")\(url.port.map { ":\($0)" } ?? "")" }

    /// 带上凭据送出去。不认就换一次令牌再问一次。跳转不跟，由叫的人看。
    func speak(_ request: HTTPRequest, _ take: (@Sendable (Data) throws -> Void)? = nil) async throws -> HTTPReply {
        guard isOwn(request.url) else {
            // 搬到别处去了：公开的照样看得到，密码一次都不带。
            let there = try await give(request, "", take)
            guard [401, 403, 404].contains(there.status) else { return there }
            throw Trouble(.badCredentials, "这个仓库搬到了 \(Self.place(request.url))，密码没有带过去。请直接填那个地址")
        }
        let isSecret = request.url.scheme == "https"
        // 登录换来的只给它自己那一家，也只走加密的门。
        if let service = key.serviceID, !isSecret || Services.of(origin)?.id != service { throw Trouble(.badCredentials, "换了地方，要重新登录") }
        let secret = try await key.ready()
        var reply = try await give(request, isSecret || asksKey ? secret : "", take)
        guard reply.status == 401 else { return reply }
        if !isSecret, !asksKey, !secret.isEmpty, reply.headers["www-authenticate"]?.range(of: "basic", options: .caseInsensitive) != nil {
            asksKey = true
            if home != nil {
                home?.asksKey = true
                try remember(home)
            }
            reply = try await give(request, secret, take)
        }
        if reply.status == 401, let fresh = try await key.again(secret) { reply = try await give(request, fresh, take) }
        guard reply.status != 401 else { throw key.rejected }
        return reply
    }

    private func give(_ request: HTTPRequest, _ secret: String, _ take: (@Sendable (Data) throws -> Void)?) async throws -> HTTPReply {
        var request = request
        request.headers["Accept-Encoding"] = "identity"
        // 打招呼、看分支、报错的网页都没有几句话。
        request.most = 16 << 20
        if !secret.isEmpty {
            let who = GitAddress.user(for: request.url.host() ?? "", origin.user, isGrant: key.isGrant)
            request.headers["Authorization"] = "Basic " + Data("\(who):\(secret)".utf8).base64EncodedString()
        }
        guard let take else { return try await transport.send(request) }
        return try await transport.pour(request, take)
    }

    static func failure(_ reply: HTTPReply, _ doing: String) -> Trouble {
        switch reply.status {
        case 403:
            let words = said(reply)
            return Trouble(.noPermission, words.isEmpty ? "服务器不许，看看令牌有没有这个仓库的权限" : "服务器不许：\(words)")
        case 404, 410: return Trouble(.notFound, "找不到这个仓库，也可能是没有权限看")
        default:
            let error = reply.refusal(doing)
            return (error as? Refused)?.trouble ?? error as? Trouble ?? Trouble(.badServer, doing)
        }
    }

    /// 回的是一两句话的，拿来给人看。网页不要。
    private static func said(_ reply: HTTPReply) -> String {
        guard reply.headers["content-type"]?.lowercased().hasPrefix("text/plain") == true, reply.body.count < 2_000 else { return "" }
        return GitWire.plain(String(decoding: reply.body, as: UTF8.self))
    }

    /// 打招呼。只在这一步跟着跳转，离开了说好的那一处就不带密码。
    func greet(_ service: String, _ address: String) async throws -> (address: String, body: Data) {
        guard var url = URL(string: "\(address)\(GitAddress.tail)?service=\(service)") else { throw Self.odd }
        for _ in 0..<5 {
            let reply = try await speak(HTTPRequest(method: "GET", url: url, headers: ["Git-Protocol": "version=2"]))
            if reply.isDone { return (url.absoluteString.components(separatedBy: GitAddress.tail)[0], reply.body) }
            guard [301, 302, 303, 307, 308].contains(reply.status), let to = reply.headers["location"].flatMap({ URL(string: $0, relativeTo: url)?.absoluteURL }) else {
                throw Self.failure(reply, "连接仓库")
            }
            guard GitAddress.hop(url, to).follows else {
                // 没登录就被带去登录页的。
                guard to.path(percentEncoded: true).hasSuffix(GitAddress.tail) else { throw Trouble(.notFound, "找不到这个仓库，也可能是没有权限看") }
                throw Trouble(.badServer, "这个仓库搬到了 \(Self.place(to))，没有跟过去。请直接填那个地址")
            }
            url = to
        }
        throw Trouble(.badServer, "服务器让来回转个不停")
    }

    private static let odd = Trouble(.badServer, "仓库的地址看不懂，要写全，像 https://github.com/名字/仓库")

    private func discover() async throws -> Home {
        if isOdd { throw Self.odd }
        // 去过加密的那边，就不再从不加密的门进：密码会明着送出去。
        let start = isSafe ? Self.safe(origin.address) : origin.address
        let found: (address: String, body: Data)
        do { found = try await greet(Self.pull, start) } catch let trouble as Trouble where trouble.code == .notFound && start.lowercased().hasSuffix(".git") {
            // 有的地方不认这个尾巴。只记在“真正用的地址”里，来源的地址不变。
            do { found = try await greet(Self.pull, String(start.dropLast(4))) } catch is Trouble { throw trouble }
        }
        if isGuarded(found.address) { isSafe = true }
        // 还没连上的，名单里直接记加密的那个。
        if isSafe, ledger == nil { origin.address = Self.safe(origin.address) }
        let talents = try GitWire.greeting(found.body)
        let new = Home(address: found.address, format: talents.format, canFilter: talents.canFilter, tellsUnborn: talents.tellsUnborn, asksKey: asksKey && !isSafe)
        home = new
        try remember(new)
        return new
    }

    /// 说好的那一处有加密的门。搬到别处去了的不算。
    private func isGuarded(_ address: String) -> Bool { address.hasPrefix("https:") && URL(string: address).map(isOwn) == true }

    private func remember(_ home: Home?) throws {
        try ledger?.setFact(Fact.home, home.map { String(decoding: try JSONEncoder().encode($0), as: UTF8.self) })
    }

    private func asking(_ body: Data, _ at: Home) throws -> HTTPRequest {
        guard let url = URL(string: "\(at.address)/\(Self.pull)") else { throw Self.odd }
        return HTTPRequest(method: "POST", url: url, headers: [
            "Content-Type": "application/x-\(Self.pull)-request", "Accept": "application/x-\(Self.pull)-result", "Git-Protocol": "version=2",
        ], body: body)
    }

    /// 要一包东西，边来边解。
    func fetch(_ body: Data, most: Int = GitPack.most, _ elsewhere: @escaping GitPack.Elsewhere = { _ in nil }) async throws -> GitPack {
        guard let home else { throw Self.odd }
        let taking = try GitWire.Taking(home.format, most: most)
        let reply = try await speak(try asking(body, home)) { try taking.add($0) }
        guard reply.isDone else { throw Self.failure(reply, "取仓库里的东西") }
        return try await Aside.run { try taking.finish(elsewhere) }
    }

    /// 有哪些分支。记着的地址不好使了，重新打一次招呼。`branch` 空着的是全部。
    private func refs(_ branch: String?) async throws -> GitRefs {
        if let home {
            do { return try await refs(branch, home) } catch let trouble as Trouble where trouble.code == .badServer || trouble.code == .notFound {}
        }
        return try await refs(branch, try await discover())
    }

    private func refs(_ branch: String?, _ at: Home) async throws -> GitRefs {
        let reply = try await speak(try asking(GitWire.askRefs(at.talents, branch), at))
        guard reply.isDone else { throw Self.failure(reply, "看仓库") }
        return try GitWire.readRefs(reply.body, at.format)
    }

    // MARK: 连上

    func probe(writing: Bool) async throws -> RemoteTraits {
        home = nil
        let refs = try await refs(nil)
        try settle(refs)
        _ = try refs.tip(origin.branch)
        // 看一眼让不让写。真写要多出一个提交，不试。
        if writing, let home { _ = try await greet(Self.send, home.address) }
        return RemoteTraits(guardsWrites: true, guardsRemoval: true, canMove: true, guardsNewMove: true, guardsMove: true, tellsTag: true)
    }

    /// 定下是哪条分支、哪个文件夹。
    private func settle(_ refs: GitRefs) throws {
        if origin.branch.isEmpty { return origin.branch = refs.usual }
        if refs.has(origin.branch) || refs.branches.isEmpty { return }
        // 从网址里抄来的，分支名字里可能也有斜杠。
        var (name, rest) = (origin.branch, origin.folder.split(separator: "/").map(String.init)[...])
        while let more = rest.popFirst() {
            name += "/" + more
            if refs.has(name) { return (origin.branch, origin.folder) = (name, rest.joined(separator: "/")) }
        }
        throw GitRefs.missing(origin.branch)
    }

    /// 有哪些分支、哪些文件夹可以挑。
    func survey() async throws -> GitRepo {
        home = nil
        let refs = try await refs(nil)
        // 默认的那一条还没有提交，别的有：先看一条有东西的，好让人挑。
        if origin.branch.isEmpty, !refs.has(refs.usual), let first = refs.names.first { origin.branch = first }
        try settle(refs)
        return GitRepo(origin: whole, branches: refs.names, folders: try await folders(try refs.tip(origin.branch)))
    }

    // MARK: 一层一层点着挑

    func folders() async throws -> [CloudFolder] {
        home = nil
        let refs = try await refs(nil)
        try settle(refs)
        guard let tip = try refs.tip(origin.branch) else { return [] }
        guard home?.canFilter == true else {
            throw Trouble(.other, "这台服务器不会只给目录，仓库里的文件夹要自己写")
        }
        sight = try await see(tip)
        let start: String? = if origin.folder.isEmpty {
            sight.root
        } else if let found = sight.find(origin.folder), found.isFolder {
            found.id
        } else {
            throw Trouble(.notFound, "仓库里没有“\(origin.folder)”这个文件夹")
        }
        guard let start, let entries = try sight.entries(start) else { return [] }
        return entries
            .compactMap { entry -> String? in
                guard entry.isFolder, entry.odd == nil, (try? Paths.check(entry.name)) != nil else { return nil }
                return entry.name
            }
            .sorted(by: Paths.precedes)
            .map(cloudFolder)
    }

    /// 仓库里没有空文件夹，推上第一个文件时才真的有。
    func makeFolder(_ name: String) async throws -> CloudFolder {
        if name.isEmpty || name.contains("/") || (try? Paths.check(name)) == nil {
            throw Trouble(.invalidName, name.isEmpty ? "要有个名字" : "“\(name)”不能当文件夹的名字")
        }
        if (try await folders()).contains(where: { Paths.same($0.name, name) }) {
            throw Trouble(.exists, "已经有“\(name)”了")
        }
        return cloudFolder(name)
    }

    private func cloudFolder(_ name: String) -> CloudFolder {
        var next = whole
        next.folder = Paths.join(origin.folder, name)
        return CloudFolder(name: name, origin: .git(next))
    }

    /// 有哪些文件夹。说不上来的是空值：不会只给目录的，看一眼就要把整个仓库取下来；太大的列不完。都不耽误连上。
    private func folders(_ tip: String?) async throws -> [String]? {
        if home?.canFilter != true, tip != nil { return nil }
        do {
            sight = try await see(tip)
            var folders = [String]()
            try walk(sight.root) { path, entry, why in if entry.isFolder, why == nil { folders.append(path) } }
            return folders.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
        } catch let trouble as Trouble where trouble.code == .tooLarge { return nil }
    }

    // MARK: 目录

    func use(_ ledger: Ledger) throws {
        if self.ledger === ledger { return }
        self.ledger = ledger
        home = try ledger.fact(Fact.home).flatMap { try? JSONDecoder().decode(Home.self, from: Data($0.utf8)) }
        if let home {
            if isGuarded(home.address) { isSafe = true }
            if home.asksKey, !isSafe { asksKey = true }
        }
        lock.withLock { pointers = Set(((try? ledger.fact(Fact.pointers)) ?? nil)?.split(separator: "\n").map(String.init) ?? []) }
        guard let home else { return }
        (rules, marks) = (Ignoring(try Self.rest(ledger, Fact.rules)), GitMarks(try Self.rest(ledger, Fact.marks)))
        let commit = try ledger.fact(Fact.commit)
        sight = GitSight(home.format, commit: commit, root: try ledger.fact(Fact.root), trees: try ledger.trees())
        // 缺了一棵的，当成没看过，重新要一遍。
        if commit != nil, let whole = try? sight.trimmed() { (sight, isSeen) = (whole, true) } else { sight = GitSight(home.format) }
    }

    /// 记着的规矩，第一行是它的编号，后面是原文。
    private static func rest(_ ledger: Ledger, _ fact: String) throws -> String {
        guard let text = try ledger.fact(fact), let end = text.utf8.firstIndex(of: 10) else { return "" }
        return String(text[text.utf8.index(after: end)...])
    }

    /// 不用连网也知道哪些是不推的。不是 Git 的都不算。
    static func ignoring(_ ledger: Ledger) throws -> (String) -> Bool {
        let rules = Ignoring(try rest(ledger, Fact.rules))
        guard !rules.isEmpty, let own = try ledger.fact("identity")?.split(separator: "|", maxSplits: 3, omittingEmptySubsequences: false), own.count == 4 else { return { _ in false } }
        return { rules.holds(Paths.join(String(own[3]), $0.precomposedStringWithCanonicalMapping)) }
    }

    func list() async throws -> RemoteListing {
        drop()
        haul.clear()
        // 几百个条子一起记，不认出一个就落一次盘。
        let new = lock.withLock { () -> String? in
            defer { hasPointers = false }
            return hasPointers ? pointers.joined(separator: "\n") : nil
        }
        if let new { try ledger?.setFact(Fact.pointers, new) }
        let commit = try await tip()
        if !isSeen || commit != sight.commit || sight.format != home?.format {
            sight = try await see(commit)
            isSeen = true
            try remember(sight)
        }
        try await learn()
        return try listed()
    }

    /// 这条分支现在在哪个提交上。一个提交都没有的是空的。
    func tip() async throws -> String? {
        let own = try await refs(origin.branch)
        if own.has(origin.branch) { return try own.tip(origin.branch) }
        // 只问这一条的没有，再问全部：是整个仓库都空着，还是只有这条分支没了？
        return try await refs(nil).tip(origin.branch)
    }

    private func see(_ commit: String?) async throws -> GitSight {
        guard let home else { throw Self.odd }
        guard let commit else { return GitSight(home.format) }
        if let have = sight.commit, sight.format == home.format {
            // 对面可能已经没有上次那个提交了，那就从头要一遍。
            do { if let next = try await see(commit, have) { return next } } catch let trouble as Trouble where trouble.code == .badServer {}
        }
        guard let next = try await see(commit, nil) else { throw Trouble(.badServer, "服务器给的目录不全") }
        return next
    }

    /// 取这个提交的目录。拼不齐的是空的。
    private func see(_ commit: String, _ have: String?) async throws -> GitSight? {
        guard let talents = home?.talents else { throw Self.odd }
        var trees = have == nil ? [:] : sight.trees
        let known = trees
        let pack = try await fetch(GitWire.askFetch(talents, [commit], have: have, onlyFolders: talents.canFilter)) { id in known[id].map { (.tree, $0) } }
        guard pack.kind(of: commit) == .commit, let about = try pack.data(commit) else { return nil }
        // 目录是要放进内存的，用不着的也可能混在里面，先算算有多大。
        let new = pack.kinds.filter { $0.value == .tree }.keys, tooMany = Trouble(.tooLarge, "这个仓库里的文件太多")
        guard new.reduce(0, { $0 + (pack.size(of: $1) ?? 0) }) <= folders else { throw tooMany }
        for id in new { trees[id] = try pack.data(id) }
        guard let sight = try GitSight(talents.format, commit: commit, root: GitCommit.tree(of: about), trees: trees).trimmed() else { return nil }
        // 一趟只多一点的，加起来也有个头。
        guard sight.trees.values.reduce(0, { $0 + $1.count }) <= folders else { throw tooMany }
        // 对面不会只给目录，跟着来的文件这一趟留着用。
        haul.keep(pack)
        return sight
    }

    func landed(_ ids: Set<String>, since: String?) async throws -> Set<String>? {
        guard let tip = sight.commit else { return [] }
        // 接在同一个后面的，最多成了一个。
        if ids.contains(tip) { return [tip] }
        guard let talents = home?.talents, talents.canFilter else { return nil }
        // 光问对面有没有它不算数：没收下的也常常留在那里，要看在不在这条分支的历史里。
        do {
            let pack = try await fetch(GitWire.askHistory(talents, tip, since: since), most: 16 << 20)
            return ids.filter { pack.kind(of: $0) == .commit }
        } catch let trouble as Trouble where !trouble.isAway && trouble.code != .badCredentials { return nil }
    }

    func remember(_ sight: GitSight) throws {
        guard let ledger else { return }
        try ledger.together {
            try ledger.setTrees(sight.trees)
            try ledger.setFact(Fact.commit, sight.commit)
            try ledger.setFact(Fact.root, sight.root)
        }
    }

    /// 最外面那两份规矩变了就重新取。
    private func learn() async throws {
        for (name, fact) in [(".gitignore", Fact.rules), (".gitattributes", Fact.marks)] {
            let entry = sight.find(name), id = entry?.isFile == true ? entry?.id : nil
            if id == (try ledger?.fact(fact))?.split(separator: "\n", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init) { continue }
            let text = String(decoding: try await id.asyncMap(blob) ?? Data(), as: UTF8.self)
            if fact == Fact.rules { rules = Ignoring(text) } else { marks = GitMarks(text) }
            try ledger?.setFact(fact, id.map { "\($0)\n\(text)" })
        }
    }

    /// 最多列这么多项、这么多层。同一棵小树套着放，几 KB 就说得出上亿个文件。
    private static let mostEntries = 200_000, mostLevels = 100

    /// 一级一级往下看，看到一项叫一次。不碰的说明原因，也不往里走。
    private func walk(_ start: String?, _ found: (String, GitEntry, String?) throws -> Void) throws {
        var count = 0
        func go(_ id: String, _ folder: String, _ level: Int) throws {
            try Task.checkCancellation()
            for entry in try sight.entries(id) ?? [] {
                count += 1
                if count > Self.mostEntries { throw Trouble(.tooLarge, "这个仓库里的文件太多") }
                if Skipped.hides(entry.name) { continue }
                let why = entry.odd != nil ? "名字不是 UTF-8，没有动它" : (try? Paths.check(entry.name)) == nil || entry.name.contains("/") ? "“\(GitWire.plain(entry.name))”这个名字放不进文件夹"
                    : entry.isFolder && level == Self.mostLevels ? "套得太深，没有动它" : nil
                let path = Paths.join(folder, entry.name)
                try found(path, entry, why)
                if entry.isFolder, why == nil { try go(entry.id, path, level + 1) }
            }
        }
        if let start { try go(start, "", 1) }
    }

    private func listed() throws -> RemoteListing {
        var out = RemoteListing(), start = sight.root
        if !origin.folder.isEmpty {
            let entry = sight.find(origin.folder)
            if let entry, !entry.isFolder { throw Trouble(.notFound, "仓库里的“\(origin.folder)”不是文件夹") }
            start = entry?.id
        }
        let pointers = lock.withLock { self.pointers }
        try walk(start) { path, entry, why in
            let why = why ?? (entry.isFolder ? nil : entry.mode == GitEntry.link ? "对面是一个链接，没有动它" : !entry.isFile ? "对面是另一个仓库，没有动它"
                : pointers.contains(entry.id) ? "对面放在 Git LFS 里，没有动它" : nil)
            if let why {
                // 看不懂的名字，几个可能写出来一样。
                var (name, at) = (path, 2)
                while out.unseen[name] != nil { (name, at) = ("\(path) \(at)", at + 1) }
                out.unseen[name] = why
            } else if entry.isFile { out.files.append(RemoteFile(path: path, version: RemoteVersion(tag: entry.id, isSettled: true))) }
        }
        return out
    }

    func tag(of data: Data) -> String { sight.format.id(.blob, data) }

    /// 要写进仓库里的位置。
    func full(_ path: String) -> String { Paths.join(origin.folder, path) }

    func ignores(_ path: String) -> Bool { rules.holds(full(path)) }

    func look(_ path: String) async throws -> RemoteVersion? {
        guard let entry = sight.find(full(path)), entry.isFile else { return nil }
        return RemoteVersion(tag: entry.id, isSettled: true)
    }
}

private extension Optional {
    func asyncMap<T>(_ work: (Wrapped) async throws -> T) async throws -> T? {
        if let self { try await work(self) } else { nil }
    }
}
