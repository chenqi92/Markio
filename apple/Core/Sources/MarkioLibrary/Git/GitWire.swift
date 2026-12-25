import Foundation

/// 对面会什么。
struct GitTalents: Equatable, Sendable {
    var format: GitFormat
    /// 能不能只要目录，不要里面的文件。
    var canFilter: Bool
    /// 一个提交都没有的仓库，也说得出默认分支叫什么。
    var tellsUnborn: Bool
}

/// 仓库里有哪些分支，各在哪个提交上。
struct GitRefs: Sendable {
    /// 默认的那一条，`refs/heads/` 开头。对面没说是空的。
    var head: String?
    /// 默认的那一条还没有提交。
    var isUnborn = false
    /// 名字都带着 `refs/heads/`。
    var branches: [Exact: String] = [:]

    var names: [String] { branches.keys.map { String($0.text.dropFirst(GitWire.branches.count)) }.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) } }

    func has(_ branch: String) -> Bool { branches[Exact(GitWire.branches + branch)] != nil }

    /// 没说要哪一条的时候看哪一条。
    var usual: String {
        if let head, head.hasPrefix(GitWire.branches) { return String(head.dropFirst(GitWire.branches.count)) }
        return ["main", "master"].first(where: has) ?? names.first ?? "main"
    }

    /// 这条分支在哪个提交上，一个提交都没有的仓库是空的。
    ///
    /// 别的分支还在、只有它没了的要报错：绝不能当成文件都删了，HEAD 还指着它也不算数。
    func tip(_ branch: String) throws -> String? {
        if let tip = branches[Exact(GitWire.branches + branch)] { return tip }
        if branches.isEmpty { return nil }
        throw Self.missing(branch)
    }

    static func missing(_ branch: String) -> Trouble { Trouble(.notFound, "对面没有“\(branch)”这条分支") }
}

/// 推过去以后对面怎么说。
struct GitVerdict: Sendable {
    /// 收了没有。空的是没说完，成没成都有可能。
    var isTaken: Bool?
    /// 没收的原话。
    var say = ""
    /// 服务器顺带说的，常常比那一句明白。
    var aside = ""
    /// 别人先写了，和让不让写没有关系。
    var isMoved = false
    /// 说不清成没成的，是出了什么岔子。
    var why: Trouble?
    /// 回头想看一眼也看不到，多半是网断了，接着做什么都是白等。
    var isDeaf = false

    /// 几个人同时写的时候才会说的话。多等几次，不急着当成不让写。
    var isRace: Bool { Self.has(say, ["lock", "fetch first", "non-fast-forward", "stale", "already exists", "atomic", "failed to update ref"]) }

    /// 明说了是不让写。盘满了、内部出错这些过一会儿自己会好，不能就此改成只收，等人来点。钩子自己连不上里面的服务，也会说成是它拒收的。
    var isPolicy: Bool {
        Self.has(say, ["declin", "protected", "violat", "permission", "permitted", "not allowed", "denied", "deny", "prohibit", "forbid", "refus", "checked out", "read-only", "read only"])
            && !Self.has(say, ["unpack", "internal server error", "internal error"])
            && !Self.has(aside, ["internal error", "internal server error", "internal api", "unreachable", "unavailable", "timed out", "timeout", "try again"])
    }

    private static func has(_ text: String, _ words: [String]) -> Bool {
        let text = text.lowercased()
        return words.contains { text.contains($0) }
    }

    /// 给人看的一句。
    var words: String { [say, aside].filter { !$0.isEmpty }.joined(separator: "；") }
}

/// 跟 git 服务器说话的几样：要什么怎么写，回的怎么读。只管字节，不碰网络。
enum GitWire {
    static let branches = "refs/heads/"

    // MARK: 会什么

    /// 头一次打招呼的回应。只会老协议的说清楚。
    static func greeting(_ body: Data) throws -> GitTalents {
        let lines = try welcomed(body)
        guard lines.first == "version 2" else { throw Trouble(.badServer, "这台 Git 服务器太旧，不会第 2 版协议") }
        func told(_ name: String) -> String? { lines.first { $0.hasPrefix(name + "=") }.map { String($0.dropFirst(name.count + 1)) } }
        let format = told("object-format") ?? "sha1"
        guard let known = GitFormat(rawValue: format) else { throw Trouble(.badServer, "没见过的仓库格式“\(plain(format))”") }
        return GitTalents(format: known, canFilter: told("fetch")?.split(separator: " ").contains("filter") == true, tellsUnborn: told("ls-refs")?.contains("unborn") == true)
    }

    /// 打招呼时说的几行。有的在前面多一段“# service=…”，跳过去。
    private static func welcomed(_ body: Data) throws -> [String] { Array(try lines(body).drop { $0.hasPrefix("# service=") }) }

    /// 有内容的那几行。对面说不行的，就在这里报出来。
    private static func lines(_ body: Data) throws -> [String] {
        let (all, isWhole) = Packets.scan(body)
        guard isWhole else {
            let isLike = body.count >= 4 && body.prefix(4).allSatisfy { 48...57 ~= $0 || 97...102 ~= $0 }
            throw Trouble(.badServer, isLike ? "服务器的回应不完整" : "这个地址不是 Git 仓库")
        }
        return try all.compactMap { packet in
            guard let line = packet.line else { return nil }
            if line.hasPrefix("ERR ") { throw said(String(line.dropFirst(4))) }
            return line
        }
    }

    private static let saying = "服务器说："

    static func said(_ words: String) -> Trouble { Trouble(.badServer, saying + plain(words)) }

    /// 是对面明说的，不是网络断了、回应坏了。
    static func isSaid(_ trouble: Trouble) -> Bool { trouble.message.hasPrefix(saying) }

    /// 服务器说的话是外面来的，去掉控制符，太长的截断。
    static func plain(_ words: String) -> String {
        let clean = words.split(whereSeparator: \.isWhitespace)
            .map { String(String.UnicodeScalarView($0.unicodeScalars.filter { $0.properties.generalCategory != .control })) }.filter { !$0.isEmpty }.joined(separator: " ")
        return clean.count <= 300 ? clean : clean.prefix(300) + "…"
    }

    // MARK: 有哪些分支

    /// `branch` 空着的是全部。
    static func askRefs(_ talents: GitTalents, _ branch: String?) -> Data {
        var ask = Data()
        ask.line("command=ls-refs")
        ask.line("object-format=\(talents.format.rawValue)")
        ask.put(.split)
        ask.line("symrefs")
        if talents.tellsUnborn { ask.line("unborn") }
        ask.line("ref-prefix HEAD")
        ask.line("ref-prefix \(branches)\(branch ?? "")")
        ask.put(.end)
        return ask
    }

    static func readRefs(_ body: Data, _ format: GitFormat) throws -> GitRefs {
        // 没有收尾的就是没说完。照着做的话，会以为分支没了。
        let lines = try lines(body)
        guard Packets.scan(body).all.last == .mark(.end) else { throw Trouble(.badServer, "服务器的回应不完整") }
        var refs = GitRefs()
        for line in lines {
            let parts = line.split(separator: " ", omittingEmptySubsequences: false)
            guard parts.count >= 2, parts[0] == "unborn" || format.isID(parts[0]) else { throw Trouble(.badServer, "服务器给的分支看不懂") }
            if parts[1] == "HEAD" {
                refs.head = parts.dropFirst(2).first { $0.hasPrefix("symref-target:") }.map { String($0.dropFirst(14)) }
                refs.isUnborn = parts[0] == "unborn"
            } else if parts[1].hasPrefix(branches) { refs.branches[Exact(String(parts[1]))] = String(parts[0]) }
        }
        return refs
    }

    // MARK: 取东西

    /// `have` 是手上已经有的那个提交，对面只给变了的。`isWhole` 是要提交，不是单独几个文件。
    static func askFetch(_ talents: GitTalents, _ want: [String], have: String? = nil, isWhole: Bool = true, onlyFolders: Bool = false) -> Data {
        var ask = Data()
        ask.line("command=fetch")
        ask.line("object-format=\(talents.format.rawValue)")
        ask.put(.split)
        for id in want { ask.line("want \(id)") }
        if let have {
            ask.line("shallow \(have)")
            ask.line("have \(have)")
        }
        if isWhole { ask.line("deepen 1") }
        if onlyFolders { ask.line("filter blob:none") }
        // 不说 thin-pack：说了它会照着手上没有的东西拼。
        for word in ["no-progress", "ofs-delta", "done"] { ask.line(word) }
        ask.put(.end)
        return ask
    }

    /// 从 `since` 以后到 `tip` 一路上的提交，别的都不要。
    static func askHistory(_ talents: GitTalents, _ tip: String, since: String?) -> Data {
        var ask = Data()
        ask.line("command=fetch")
        ask.line("object-format=\(talents.format.rawValue)")
        ask.put(.split)
        ask.line("want \(tip)")
        if let since { ask.line("have \(since)") }
        for word in ["filter tree:0", "no-progress", "ofs-delta", "done"] { ask.line(word) }
        ask.put(.end)
        return ask
    }

    /// 边来边拆取来的回应，里面那一包交给 `pack`。没有包、断在半截、对面中途说不行的，都要报错。
    final class Taking: @unchecked Sendable {
        let pack: GitPack
        private var rest = Data()
        private var isPack = false, isEnded = false, isStarted = false

        init(_ format: GitFormat, most: Int = GitPack.most) throws { pack = try GitPack(format, most: most) }

        func add(_ chunk: Data) throws {
            if rest.isEmpty {
                let used = try chunk.withUnsafeBytes(take)
                if used < chunk.count { rest = Data(chunk.dropFirst(used)) }
            } else {
                rest.append(chunk)
                let used = try rest.withUnsafeBytes(take)
                rest = used == rest.count ? Data() : Data(rest.dropFirst(used))
            }
        }

        private func take(_ bytes: UnsafeRawBufferPointer) throws -> Int {
            let (used, isGood) = try Packets.walk(bytes, one)
            guard isGood else { throw Trouble(.badServer, isStarted ? "服务器的回应不完整" : "这个地址不是 Git 仓库") }
            return used
        }

        private func one(_ mark: Packets.Mark?, _ bytes: UnsafeRawBufferPointer) throws {
            isStarted = true
            if let mark { return isEnded = isPack && mark == .end }
            isEnded = false
            if !isPack || bytes.starts(with: "ERR ".utf8) {
                let line = Packets.line(Data(bytes))
                if line.hasPrefix("ERR ") { throw GitWire.said(String(line.dropFirst(4))) }
                if !isPack { return isPack = line == "packfile" }
            }
            guard let band = bytes.first else { return }
            let own = UnsafeRawBufferPointer(rebasing: bytes.dropFirst())
            switch band {
            case 1: try pack.add(own)
            case 2: break
            case 3: throw GitWire.said(String(decoding: own, as: UTF8.self))
            default: throw Trouble(.badServer, "服务器的回应看不懂")
            }
        }

        /// 都到了。`elsewhere` 见 `GitPack.finish`。
        func finish(_ elsewhere: GitPack.Elsewhere = { _ in nil }) throws -> GitPack {
            guard isEnded, rest.isEmpty else { throw Trouble(.badServer, "服务器的回应不完整") }
            try pack.finish(elsewhere)
            return pack
        }
    }

    static func readFetch(_ body: Data, _ format: GitFormat, _ elsewhere: GitPack.Elsewhere = { _ in nil }) throws -> GitPack {
        let taking = try Taking(format)
        try taking.add(body)
        return try taking.finish(elsewhere)
    }

    // MARK: 推过去

    /// 推之前打招呼的回应：现在各条分支在哪里，它会什么。
    static func readPushing(_ body: Data) throws -> (refs: [Exact: String], talents: Set<String>) {
        var refs: [Exact: String] = [:], talents = Set<String>()
        for line in try welcomed(body) where !line.hasPrefix("shallow ") && line != "version 1" {
            let parts = line.split(separator: "\0", maxSplits: 1, omittingEmptySubsequences: false)
            if parts.count > 1 { talents.formUnion(parts[1].split(separator: " ").map(String.init)) }
            let own = parts[0].split(separator: " ")
            if own.count == 2, own[1] != "capabilities^{}" { refs[Exact(String(own[1]))] = String(own[0]) }
        }
        return (refs, talents)
    }

    /// 把 `branch` 从 `old` 换到 `now`，后面接着是那一包。旧的写明了，对面已经不是它就不收，绝不强推。
    ///
    /// 新提交接着的那一个，我们手上没有它的过去，要说一声。只写对面说它会的，写了别的它就不理了。
    static func askPush(_ format: GitFormat, _ branch: String, _ old: String?, _ now: String, _ offered: Set<String>) -> Data {
        var ask = Data()
        if let old { ask.line("shallow \(old)") }
        let words = ["report-status", "side-band-64k", "object-format=\(format.rawValue)"].filter(offered.contains)
        ask.pack(Data("\(old ?? format.zero) \(now) \(branch)\0 \(words.joined(separator: " "))".utf8))
        ask.put(.end)
        return ask
    }

    /// 推完的回应。断在半截的照听到的算，什么都没听清就是不知道。
    static func readPushed(_ body: Data, _ branch: String) -> GitVerdict {
        var (report, aside, hasBands) = (Data(), Data(), Bool?.none)
        for case let .data(data) in Packets.scan(body).all {
            guard let band = data.first else { continue }
            if hasBands == nil { hasBands = 1...3 ~= band }
            // 没分道的老服务器，里外是一样的包。
            if hasBands == false { report.pack(data) } else if band == 1 { report.append(data.dropFirst()) } else { aside.append(data.dropFirst()) }
        }
        var unpacked = ""
        let words = tidied(String(decoding: aside, as: UTF8.self))
        for packet in Packets.scan(report).all {
            guard let line = packet.line else { continue }
            if line.hasPrefix("unpack ") { unpacked = String(line.dropFirst(7)) }
            if line == "ok \(branch)" { return GitVerdict(isTaken: true) }
            if line == "ng \(branch)" || line.hasPrefix("ng \(branch) ") { return GitVerdict(isTaken: false, say: plain(String(line.dropFirst(3 + branch.count))), aside: words) }
        }
        // 包都没解开，就不会有哪条分支动过。
        return unpacked.isEmpty || unpacked == "ok" ? GitVerdict() : GitVerdict(isTaken: false, say: plain(unpacked), aside: words)
    }

    /// 服务器顺带说的，去掉进度条和一行行的装饰。
    private static func tidied(_ text: String) -> String {
        plain(text.split(separator: "\n").map { line in
            let last = line.split(separator: "\r").last.map { $0.trimmingCharacters(in: .whitespaces) } ?? ""
            return last.hasPrefix("error: ") ? String(last.dropFirst(7)) : last
        }.filter { $0.contains { $0.isLetter || $0.isNumber } }.joined(separator: "\n"))
    }
}
