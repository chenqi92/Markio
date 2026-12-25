import Foundation
@testable import MarkioLibrary
import Testing

/// 几端共用的同步用例，`sync/cases/` 里的每一个文件、每一条都跑。
@Suite struct SyncCaseTests {
    static let home = URL(filePath: #filePath).appending(path: "../../../../../../sync").standardizedFileURL
    /// 一个文件归谁跑。名单照磁盘上的来：多出来一个没有人跑的，这一条就不过。
    private static let runners: [String: @Sendable (Part) throws -> Void] = [
        "dropbox.json": { try DriveCases.run($0, isOne: false) },
        "git.json": git,
        "ignore.json": ignore,
        "login.json": login,
        "names.json": DriveCases.names,
        "onedrive.json": { try DriveCases.run($0, isOne: true) },
        "pair.json": PairAndReadOnlyCases.pair,
        "pause.json": DriveCases.pause,
        "push.json": push,
        "readonly.json": PairAndReadOnlyCases.readonly,
        "scenes.json": SceneTests.check,
        "sharepoint.json": { try DriveCases.run($0, isOne: true) },
    ]
    private static var files: [String] { ((try? FileManager.default.contentsOfDirectory(atPath: home.appending(path: "cases").path)) ?? []).filter { $0.hasSuffix(".json") }.sorted() }

    @Test func 每个文件都有人跑() {
        #expect(Set(Self.files) == Set(Self.runners.keys))
    }

    @Test(arguments: runners.keys.sorted()) func 共用的用例(_ file: String) throws {
        let run = try #require(Self.runners[file])
        try run(try Part.read("cases/\(file)"))
    }

    @Test func 名单和共用的那一份一字不差() throws {
        let data = try Data(contentsOf: Self.home.appending(path: "services.json"))
        #expect(Data(serviceList.utf8) == data, "登记过编号以后要把 sync/services.json 抄进 ServiceList.swift")
        let page = try Part.read("services.json")
        try page.known("about services")
        for (one, part) in zip(Services.all, try page.each("services", "id name app authorize device token scope extra redirects register")) {
            #expect(try one.id == part.text("id") && one.token == part.text("token") && one.scope == part.text("scope") && one.register.absoluteString == part.text("register"))
            #expect(one.authorize == part.maybe("authorize") && one.device == part.maybe("device"))
            if part.has("redirects") { try part.part("redirects").known("apple android windows") }
            // 总有一种办法能登录，都走加密的，网页登录的在苹果上回得来。
            #expect(one.authorize != nil && one.back("编号") != nil || one.device != nil)
            #expect([one.authorize, one.device, one.token].compactMap(\.self).allSatisfy { $0.hasPrefix("https://") })
        }
        #expect(Services.all.map(\.id) == ["onedrive", "dropbox", "github", "gitlab", "baidu", "alipan"])
        #expect(Services.find("dropbox")?.back("abc") == "db-abc://oauth")
        #expect(Services.of(Place.Git("https://github.com/chen/notes.git"))?.id == "github" && Services.of(Place.Git("https://git.example.com/chen/notes.git")) == nil)
        // 少了的字段要报错。
        #expect(throws: DecodingError.self) { try JSONDecoder().decode(Services.Page.self, from: Data(#"{"services":[{"id":"a","name":"","app":"","scope":"","register":"https://a"}]}"#.utf8)) }
    }

    // MARK: 不同步的

    private static func ignore(_ file: Part) throws {
        try file.known("about paths cases")
        let paths = try file.texts("paths")
        for one in try file.each("cases", "name rules out") {
            let rules = Ignoring(try one.text("rules")), name = try one.text("name")
            #expect(try Set(one.texts("out")) == Set(paths.filter(rules.holds)), "\(name)")
        }
        // 用例里没有的几种写法。
        for (rule, path, isOut) in [("a[[:digit:]].md", "a1.md", true), ("a[[:digit:]].md", "ab.md", false), ("a[!]b]c", "a]c", false), ("a[]b]c", "a]c", true), ("[a", "a", false), ("a\\", "a\\", true),
                                    ("茶?", "茶", false), ("a.md\r", "a.md", true), ("*\n!*/\n!*.md", "深/一.md", false), ("/", "a", false), ("a[9-1]", "a5", false)] {
            #expect(Ignoring(rule).holds(path) == isOut, "\(rule) \(path)")
        }
    }

    // MARK: 登录

    /// 规矩是仓库里来的，谁能推谁就能写：几个星号凑在一起，不能一比就是几分钟。
    @Test func 星号再多也比得快() {
        for (rule, path) in [("*a*a*a*a*a*b", String(repeating: "a", count: 60) + ".md"), ("a/**/a/**/a/**/a/**/b", Array(repeating: "a", count: 40).joined(separator: "/")), ("**/*a*a*a*b/**/*a*a*b", Array(repeating: String(repeating: "a", count: 30), count: 20).joined(separator: "/"))] {
            let rules = Ignoring(rule), start = ContinuousClock.now
            #expect(!rules.holds(path))
            #expect(ContinuousClock.now - start < .milliseconds(500), "\(rule)")
        }
    }

    #if os(Linux)
    /// 随手拼的规矩和名字，和真的 git 说的一样。
    @Test(.enabled(if: FakeHost.isHere, FakeHost.missing)) func 随手拼的规矩和真的git说的一样() throws {
        let work = Scratch(), paths = ["a", "b", "ab", "aab", "ba", "a/b", "a/a/b", "b/a/ab", "a/b/a/b", "茶", "a茶", "茶/a", "a*", "a/ab/b"]
        func git(_ words: [String], _ input: String = "") throws -> String {
            let (process, feed, output) = (Process(), Pipe(), Pipe())
            (process.executableURL, process.arguments) = (URL(filePath: "/usr/bin/git"), ["-C", work.url.path, "-c", "core.quotePath=false"] + words)
            process.environment = FakeHost.environment.merging(["GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null"]) { $1 }
            (process.standardInput, process.standardOutput, process.standardError) = (feed, output, FileHandle.nullDevice)
            let ended = DispatchSemaphore(value: 0)
            process.terminationHandler = { _ in ended.signal() }
            try process.run()
            try feed.fileHandleForWriting.write(contentsOf: Data(input.utf8))
            try feed.fileHandleForWriting.close()
            let out = output.fileHandleForReading.readDataToEndOfFile()
            ended.wait()
            return String(decoding: out, as: UTF8.self)
        }
        _ = try git(["init", "-q"])
        var dice = Dice(11), hits = 0
        let signs = ["a", "b", "/", "*", "**", "?", "[ab]", "[!a]", "**/", "/**", "茶", "*"]
        func rule() -> String {
            while true {
                let one = (0..<dice.roll(1..<6)).map { _ in signs.randomElement(using: &dice)! }.joined()
                // 连着两道斜杠、两个星号贴着别的字，没有人这样写，git 自己的说法也前后不一。
                if !one.contains("//"), one.split(separator: "/").allSatisfy({ !$0.contains("**") || $0 == "**" }) { return (dice.percent(15) ? "!" : "") + one }
            }
        }
        for _ in 0..<250 {
            let rules = (0..<dice.roll(1..<4)).map { _ in rule() }.joined(separator: "\n") + "\n"
            try work.put(rules, ".gitignore")
            let out = try Set(git(["check-ignore", "--no-index", "--stdin"], paths.joined(separator: "\n") + "\n").split(separator: "\n").map(String.init)), own = Ignoring(rules)
            hits += out.count
            #expect(Set(paths.filter(own.holds)) == out, "\(rules.debugDescription)")
        }
        #expect(hits > 500)
    }
    #endif

    private static func table(_ form: String) -> [String: String] {
        Dictionary(uniqueKeysWithValues: form.split(separator: "&").map { part in
            let pair = part.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false).map { String($0).removingPercentEncoding ?? "" }
            return (pair[0], pair[1])
        })
    }

    private static func fault(_ work: () throws -> Any?) -> String {
        do {
            _ = try work()
            return "没有报错"
        } catch let trouble as Trouble {
            return [.badCredentials: "login", .badServer: "badServer", .cancelled: "cancelled", .slow: "expired"][trouble.code] ?? trouble.code.rawValue
        } catch { return "\(error)" }
    }

    private static func service(_ part: Part) throws -> Service {
        try part.known("authorize scope extra")
        let extra = try part.part("extra").table()
        let page: [String: Any] = ["id": "a", "name": "A", "app": "", "token": "https://a.example/token", "register": "https://a.example", "scope": try part.text("scope"), "authorize": try part.text("authorize"), "extra": extra]
        return try JSONDecoder().decode(Service.self, from: JSONSerialization.data(withJSONObject: page))
    }

    private static func shape(_ part: Part) throws -> Grant.Shape {
        try part.known("access refresh until")
        return Grant.Shape(service: "a", app: "APP", access: try part.text("access"), refresh: part.maybe("refresh"), until: part.has("until") ? try part.number("until") : nil)
    }

    private static func login(_ file: Part) throws {
        try file.known("about challenge authorize returns exchange tokens renew device git addresses messages")
        for one in try file.each("challenge", "verifier out") { #expect(try Tokens.challenge(one.text("verifier")) == one.text("out")) }

        let asked = try file.part("authorize")
        try asked.known("service redirect verifier state query")
        let service = try service(asked.part("service")), back = try asked.text("redirect"), verifier = try asked.text("verifier"), state = try asked.text("state")
        let page = (Tokens.page(service, "APP", back: back, verifier: verifier, state: state)?.absoluteString ?? "").split(separator: "?").map(String.init)
        #expect(try page[0] == service.authorize && table(page[1]) == asked.part("query").table())

        for one in try file.each("returns", "name url out error") {
            let url = try one.text("url")
            // 不是我们发起的，不认。
            if one.maybe("error") == nil || one.maybe("error") == "stranger" { #expect(try Tokens.code(url, back: back, state: state) == one.maybe("out"), "\(url)") } else {
                #expect(fault { try Tokens.code(url, back: back, state: state) } == one.maybe("error"), "\(url)")
            }
        }
        try file.part("exchange").known("form")
        #expect(try table(Tokens.exchange("APP", code: "C1", back: back, verifier: verifier)) == file.part("exchange").part("form").table())

        for one in try file.each("tokens", "name before body at out error") {
            let before = one.has("before") ? Grant(try shape(one.part("before"))) : nil
            let got = { try Tokens.read(Data(one.text("body").utf8), at: one.number("at"), "a", "APP", before: before) }
            if let error = one.maybe("error") { #expect(fault(got) == error) } else {
                let grant = try got()
                #expect(try grant.inside == shape(one.part("out")))
                // 存进去、读回来是一样的。
                #expect(Grant(secret: grant.secret) == grant && !"\(grant)\(String(reflecting: grant))".contains(grant.inside.access))
            }
        }
        for one in try file.each("renew", "name until at out") { #expect(try Tokens.isDue(one.has("until") ? one.number("until") : nil, at: one.number("at")) == one.flag("out")) }
        for one in try file.each("device", "body interval out next") {
            let got = { try Tokens.pause(Data(one.text("body").utf8), one.number("interval")) }
            if ["wait", "done"].contains(try one.text("out")) { #expect(try got() == (one.has("next") ? one.number("next") : nil)) } else { #expect(try fault(got) == one.text("out")) }
        }
        for one in try file.each("git", "host user token oauth out") {
            #expect(try "\(GitAddress.user(for: one.text("host"), one.text("user"), isGrant: one.flag("oauth"))):\(one.text("token"))" == one.text("out"))
        }
        for one in try file.each("addresses", "text out branch folder user token") {
            let text = try one.text("text"), got = GitAddress(text)
            #expect(got?.address == one.maybe("out"), "\(text)")
            #expect([got?.branch, got?.folder, got?.user, got?.token].map { $0 ?? "" } == ["branch", "folder", "user", "token"].map { one.maybe($0) ?? "" }, "\(text)")
        }
        for one in try file.each("messages", "put new gone out") { #expect(try GitMessage.of(put: one.texts("put"), new: one.texts("new"), gone: one.texts("gone")) == one.text("out")) }
    }

    // MARK: 推不上去、列得不寻常、被转走

    private static func push(_ file: Part) throws {
        try file.known("about refusals refs hops")
        for one in try file.each("refusals", "say aside out") {
            let verdict = GitVerdict(isTaken: false, say: try one.text("say"), aside: try one.text("aside"))
            #expect(try (verdict.isRace ? "race" : verdict.isPolicy ? "policy" : "later") == one.text("out"), "\(verdict.words)")
        }
        for one in try file.each("refs", "name branch bytes out") {
            let bytes = try one.bytes("bytes"), branch = try one.text("branch"), name = try one.text("name")
            guard one.maybe("out") != "cut" else {
                #expect(fault { try GitWire.readRefs(bytes, .sha1) } == "badServer", "\(name)")
                continue
            }
            let refs = try GitWire.readRefs(bytes, .sha1), own = branch.isEmpty ? refs.usual : branch
            switch one.maybe("out") {
            case "empty": #expect(try refs.tip(own) == nil, "\(name)")
            case "missing": #expect(throws: GitRefs.missing(own), "\(name)") { try refs.tip(own) }
            default:
                try one.part("out").known("head branch")
                #expect(try refs.tip(own) == one.part("out").text("head") && own == one.part("out").text("branch"), "\(name)")
            }
        }
        for one in try file.each("hops", "from to out key") {
            let from = try #require(URL(string: try one.text("from"))), to = try #require(URL(string: try one.text("to")))
            let hop = GitAddress.hop(from, to)
            #expect(try hop.follows == (one.text("out") == "follow") && hop.keepsKey == one.flag("key"), "\(from) \(to)")
        }
    }

    // MARK: Git

    private static func git(_ file: Part) throws {
        try file.known("about packets repos reports pointers")
        for one in try file.each("packets", "name bytes out error") {
            let bytes = try one.bytes("bytes")
            if one.has("error") { #expect(throws: Trouble.self) { try Packets.read(bytes) }; continue }
            let got = try Packets.read(bytes).map { packet -> String in
                switch packet {
                case let .mark(mark): "\(mark.rawValue)"
                case let .data(data): String(decoding: data, as: UTF8.self)
                }
            }
            #expect(try got == one.list("out").map { "\($0)" })
        }
        for one in try file.each("reports", "name bytes out say") {
            let got = GitWire.readPushed(try one.bytes("bytes"), "refs/heads/main")
            #expect(try got.isTaken.map { $0 ? "ok" : "rejected" } ?? "unknown" == one.text("out") && got.say == one.maybe("say") ?? "")
        }
        for one in try file.each("pointers", "text size") { #expect(try GitPointer.size(Data(one.text("text").utf8)) == (one.has("size") ? one.number("size") : nil)) }
        var formats = [String]()
        for repo in try file.each("repos", "format advert refs fetches error commit") {
            formats.append(try repo.text("format"))
            try Self.repo(repo)
        }
        #expect(formats.sorted() == ["sha1", "sha256"])
    }

    private static func repo(_ repo: Part) throws {
        let talents = try GitWire.greeting(repo.bytes("advert")), format = talents.format
        #expect(try format.rawValue == repo.text("format") && talents.canFilter && talents.tellsUnborn)
        // 从推拉用的那个地址来的，前面会多一段。
        var longer = Data()
        longer.line("# service=git-upload-pack")
        longer.put(.end)
        #expect(try GitWire.greeting(longer + repo.bytes("advert")) == talents)

        let about = try repo.part("refs")
        try about.known("bytes head out")
        let refs = try GitWire.readRefs(about.bytes("bytes"), format)
        #expect(try refs.head == about.text("head") && !refs.isUnborn && Dictionary(uniqueKeysWithValues: refs.branches.map { ($0.text, $1) }) == about.part("out").table())
        #expect(throws: Trouble.self) { try GitWire.readRefs(about.bytes("bytes").dropLast(4), format) }

        let error = try repo.part("error")
        try error.known("bytes say")
        #expect { try GitWire.readFetch(error.bytes("bytes"), format) } throws: { ($0 as? Trouble)?.message.hasSuffix((try? error.text("say")) ?? "？") == true }

        var known: [String: Data] = [:], kinds: [String: GitKind] = [:], last = GitSight(format)
        for one in try repo.each("fetches", "name request want have noFiles bytes commit shallow tree files blob") {
            let ask = GitWire.askFetch(talents, [try one.text("want")], have: one.maybe("have"), isWhole: !one.has("blob"), onlyFolders: one.has("noFiles"))
            // 样本里那一条说了 thin-pack，我们不说，别的一字不差。
            #expect(try String(decoding: one.bytes("request"), as: UTF8.self).replacing("000ethin-pack\n", with: "") == String(decoding: ask, as: UTF8.self))
            let body = try one.bytes("bytes"), elsewhere: GitPack.Elsewhere = { [known, kinds] id in known[id].map { (kinds[id] ?? .blob, $0) } }
            if one.has("have") { #expect(throws: Trouble.self) { try GitWire.readFetch(body, format) } }
            let pack = try GitWire.readFetch(body, format, elsewhere)
            for (id, kind) in pack.kinds { #expect(try format.id(kind, pack.data(id) ?? Data()) == id) }
            // 一个字节一个字节地来也一样。
            let slow = try GitWire.Taking(format)
            for unit in body { try slow.add(Data([unit])) }
            #expect(try slow.finish(elsewhere).kinds == pack.kinds)
            // 断在哪里、哪一个字节坏了，都不能当成好的。
            for cut in stride(from: 0, to: body.count, by: 397) { #expect(throws: Trouble.self) { try GitWire.readFetch(body.prefix(cut), format, elsewhere) } }
            for at in stride(from: 40, to: body.count - 4, by: 311) {
                var broken = body
                broken[broken.startIndex + at] ^= 0x10
                if let odd = try? GitWire.readFetch(broken, format, elsewhere) { #expect(odd.kinds == pack.kinds, "第 \(at) 个字节坏了没看出来") }
            }
            if one.has("blob") {
                #expect(try pack.data(one.text("want")) == one.bytes("blob") && pack.kinds.count == 1)
                continue
            }
            for id in pack.kinds.keys { (known[id], kinds[id]) = (try pack.data(id), pack.kind(of: id)) }
            let commit = try one.text("commit"), trees = known.filter { kinds[$0.key] == .tree }
            last = GitSight(format, commit: commit, root: try GitCommit.tree(of: known[commit] ?? Data()), trees: trees)
            #expect(try last.trimmed() != nil)
            #expect(try flat(last) == one.part("tree").lists())
            for (path, data) in one.has("files") ? try one.part("files").table() : [:] { #expect(known[last.find(path)?.id ?? ""] == Data(base64Encoded: data)) }
            #expect(pack.kinds.values.contains(.blob) == !one.has("noFiles"))
            for (id, data) in trees { #expect(try format.id(.tree, GitTree.write(GitTree.read(data, format))) == id) }
        }

        let made = try repo.part("commit")
        try made.known("on put gone author when zone message tree root id")
        var changes: [Exact: GitSight.Change] = [:]
        for (path, data) in try made.part("put").table() { changes[Exact(path)] = .init(id: format.id(.blob, Data(base64Encoded: data) ?? Data()), mode: last.find(path)?.mode ?? GitEntry.plain) }
        for path in try made.texts("gone") { changes[Exact(path)] = .init(id: nil) }
        #expect(try last.commit == made.text("on"))
        let (root, fresh) = try last.with(changes)
        #expect(try root == made.text("root"))
        #expect(try flat(GitSight(format, root: root, trees: last.trees.merging(fresh) { $1 })) == made.part("tree").lists())
        let who = try made.text("author").split(separator: "<"), hours = Int(try made.text("zone").prefix(3)) ?? 0
        let commit = GitCommit(
            tree: root, parent: last.commit, name: who[0].trimmingCharacters(in: .whitespaces), mail: String(who[1].dropLast()), date: Date(timeIntervalSince1970: try made.real("when")), gap: hours * 3_600,
            message: try made.text("message"))
        #expect(try format.id(.commit, commit.bytes) == made.text("id"))
    }

    private static func flat(_ sight: GitSight) throws -> [String: [String]] {
        var all = [String: [String]]()
        func walk(_ id: String, _ folder: String) throws {
            for entry in try sight.entries(id) ?? [] { if entry.isFolder { try walk(entry.id, folder + entry.name + "/") } else { all[folder + entry.name] = [entry.mode, entry.id] } }
        }
        try walk(sight.root ?? "", "")
        return all
    }
}

/// 用例里的一格。取错了名字、有不认识的字段都要报错，不能装作没事。
struct Part: @unchecked Sendable {
    struct Odd: Error, CustomStringConvertible { var description: String }

    let all: [String: Any]

    static func read(_ file: String) throws -> Part {
        guard let all = try JSONSerialization.jsonObject(with: Data(contentsOf: SyncCaseTests.home.appending(path: file))) as? [String: Any] else { throw Odd(description: file) }
        return Part(all: all)
    }

    private func get<T>(_ name: String, _: T.Type) throws -> T {
        guard let one = all[name] as? T else { throw Odd(description: "\(name) 不对：\(all.keys.sorted())") }
        return one
    }

    func known(_ names: String) throws {
        let odd = Set(all.keys).subtracting(names.split(separator: " ").map(String.init))
        if !odd.isEmpty { throw Odd(description: "不认识的字段：\(odd.sorted())") }
    }

    /// 写着 null 的当成没有。
    func has(_ name: String) -> Bool { all[name].map { !($0 is NSNull) } ?? false }
    func maybe(_ name: String) -> String? { all[name] as? String }
    func text(_ name: String) throws -> String { try get(name, String.self) }
    func number(_ name: String) throws -> Int { try get(name, Int.self) }
    func real(_ name: String) throws -> Double {
        if let int = all[name] as? Int { return Double(int) }
        if let double = all[name] as? Double { return double }
        guard let num = all[name] as? NSNumber, !CloudJSON.isBool(num) else {
            throw Odd(description: "\(name) 不是数：\(all.keys.sorted())")
        }
        return num.doubleValue
    }
    func flag(_ name: String) throws -> Bool { try get(name, Bool.self) }
    func texts(_ name: String) throws -> [String] { try get(name, [String].self) }
    func list(_ name: String) throws -> [Any] { try get(name, [Any].self) }
    func part(_ name: String) throws -> Part { Part(all: try get(name, [String: Any].self)) }
    func bytes(_ name: String) throws -> Data {
        guard let data = try Data(base64Encoded: text(name)) else { throw Odd(description: "\(name) 不是 base64") }
        return data
    }

    func each(_ name: String, _ names: String) throws -> [Part] {
        let list = try get(name, [[String: Any]].self).map(Part.init)
        if list.isEmpty { throw Odd(description: "\(name) 是空的") }
        for one in list { try one.known(names) }
        return list
    }

    func table() throws -> [String: String] {
        guard let table = all as? [String: String] else { throw Odd(description: "不全是文字") }
        return table
    }

    func lists() throws -> [String: [String]] {
        guard let table = all as? [String: [String]] else { throw Odd(description: "不全是几个字一组的") }
        return table
    }
}
