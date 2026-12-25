import Foundation

/// Dropbox 里的一个文件夹。
///
/// 它按位置认东西，不分大小写，拿全小写的位置当编号。版本看 `rev`，写和删都能带着；挪地方不能，只防得住新名字被占。
final class Dropbox: Remote, Browsing, Listening, @unchecked Sendable {
    static let label = "Dropbox"
    static let apiBase = "https://api.dropboxapi.com/2/files/"
    static let contentBase = "https://content.dropboxapi.com/2/files/"
    static let notifyBase = "https://notify.dropboxapi.com/2/files/"
    static let asidePrefix = ".markio-case-"
    static let defaultSlice = 8 << 20
    static let defaultLarge = 32 << 20

    let caller: Caller
    let atlas: Atlas
    let origin: Place.Dropbox
    let depth: Int
    let gate = NSLock()
    let writing = AsyncGate()
    var canWrite = false
    /// 现在用的一片多大、多大才分片。只有测试会改小。
    var pieces: (piece: Int, whole: Int) = (Dropbox.defaultSlice, Dropbox.defaultLarge)

    struct Half: Sendable { var session: String, at: Int, hash: String }
    var halves: [String: Half] = [:]

    final class Walk: @unchecked Sendable {
        let marker: String?
        let isFresh: Bool
        var all: [String: Thing]
        var next: String?
        var isGone = false
        var asked: Set<String> = []
        init(marker: String?, isFresh: Bool, all: [String: Thing]) {
            (self.marker, self.isFresh, self.all) = (marker, isFresh, all)
            self.next = isFresh ? nil : marker
        }
    }
    var walk: Walk?

    init(_ origin: Place.Dropbox, _ key: Key, _ transport: any Transport) {
        let trimmed = origin.path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        self.origin = Place.Dropbox(path: trimmed.isEmpty ? "" : "/\(trimmed)", account: key.account ?? origin.account)
        self.caller = Caller(Self.label, service: "dropbox", key: key, transport: transport, hosts: ["api.dropboxapi.com", "content.dropboxapi.com"])
        self.depth = trimmed.isEmpty ? 0 : trimmed.split(separator: "/").count
        self.atlas = Atlas("")
    }

    var identity: String {
        "dropbox|\(origin.account)|\(origin.path.lowercased().precomposedStringWithCanonicalMapping)"
    }

    var settled: Place.Origin? { .dropbox(origin) }
    var isExact: Bool { true }
    var hasOwnTags: Bool { true }
    var isCaseBlind: Bool { true }

    func spell(_ path: String) -> String { atlas.spell(path) }

    func use(_ ledger: Ledger, isWriting: Bool) throws {
        gate.withLock { canWrite = isWriting }
        try atlas.use(ledger)
    }

    func hash(of data: Data) -> String? { ContentHash.of(data) }

    // MARK: 问

    func full(_ path: String) -> String { "\(origin.path)/\(path)" }

    func ask(_ what: String, _ body: String) async throws -> HTTPReply {
        let reply = try await caller.ask(HTTPRequest(
            method: "POST",
            url: URL(string: Self.apiBase + what)!,
            headers: ["Content-Type": "application/json"],
            body: Data(body.utf8)
        ))
        return try heard(reply)
    }

    private func heard(_ reply: HTTPReply) throws -> HTTPReply {
        if Self.tags(reply).contains("too_many_write_operations") { throw caller.rest() }
        return reply
    }

    /// 传内容的两样，参数写在头里，只能用 ASCII。
    func carry(_ what: String, _ argument: String, _ data: Data?) async throws -> HTTPReply {
        var headers = ["Dropbox-API-Arg": argument]
        if data != nil { headers["Content-Type"] = "application/octet-stream" }
        let reply = try await caller.ask(HTTPRequest(
            method: "POST",
            url: URL(string: Self.contentBase + what)!,
            headers: headers,
            body: data
        ))
        return try heard(reply)
    }

    static func tags(_ reply: HTTPReply) -> [String] {
        guard reply.status == 409, let error = CloudJSON.maybe(reply.body)?.get("error") else { return [] }
        var all = [String]()
        func walk(_ at: Any) {
            guard let dict = at as? [String: Any] else { return }
            if let tag = dict[".tag"] as? String { all.append(tag) }
            for (k, v) in dict where k != ".tag" { walk(v) }
        }
        walk(error.raw)
        return all
    }

    static func refusal(_ reply: HTTPReply, _ doing: String) -> any Error {
        if reply.status == 409 {
            let tags = tags(reply)
            if tags.contains("file_ancestor") {
                return Refused.no(Trouble(.exists, "\(doing)：上面有一级在对面是文件，不是文件夹"))
            }
            if tags.contains("conflict") {
                return tags.contains("folder")
                    ? Refused.no(Trouble(.exists, "\(doing)：对面已经有一个这样叫的文件夹"))
                    : Refused.changed
            }
            if tags.contains(where: { $0.hasSuffix("insufficient_space") || $0.hasSuffix("insufficient_quota") }) {
                return Refused.no(Trouble(.full, "\(label) 没有空间了"))
            }
            if tags.contains("upload_traffic_limit_reached") {
                return Refused.no(Trouble(.full, "\(label) 这个月的上传流量用完了"))
            }
            if tags.contains("disallowed_name") || tags.contains("malformed_path") {
                return Refused.no(Trouble(.invalidName, "\(doing)：\(label) 不收这个名字"))
            }
            if tags.contains(where: { ["no_write_permission", "restricted_content", "access_restricted"].contains($0) }) {
                return Refused.no(Trouble(.noPermission, "\(doing)：\(label) 不许"))
            }
            if tags.contains("payload_too_large") || tags.contains("too_large") {
                return Refused.no(Trouble(.tooLarge, "\(doing)：文件太大，\(label) 不收"))
            }
            if tags.contains("not_found") {
                return Refused.no(Trouble(.notFound, "\(doing)：找不到"))
            }
            return Refused.no(Trouble(.badServer, "\(doing)：\(label) 没收（\(tags.last ?? "409")）"))
        }
        return reply.refusal(doing)
    }

    static func lost() -> Trouble { Trouble(.notFound, "\(label) 里找不到这个文件夹了") }

    func readItem(_ item: CloudJSON) throws -> Thing {
        guard let lower = item.text("path_lower"), let name = item.text("name") else { throw CloudJSON.broken }
        let id = rest(lower)
        let isFolder = item.text(".tag") == "folder"
        let why = !isFolder && item.flag("is_downloadable") == false ? "\(Self.label) 的在线文档，没有动它" : nil
        return Thing(
            id: id,
            up: Self.above(id),
            name: name,
            kind: isFolder ? .folder : (why == nil ? .file : .odd),
            cTag: item.text("rev"),
            hash: item.text("content_hash"),
            size: item.number("size") ?? -1,
            modified: item.date("server_modified"),
            why: why
        )
    }

    /// 从来源这一层往里算的位置，拿它当编号，它自己是空的。
    func rest(_ lower: String) -> String {
        if depth == 0 {
            return lower.hasPrefix("/") ? String(lower.dropFirst()) : lower
        }
        var idx = lower.startIndex
        for _ in 0..<depth {
            guard idx < lower.endIndex else { return "" }
            let after = lower.index(after: idx)
            guard let nextSlash = lower[after...].firstIndex(of: "/") else { return "" }
            idx = nextSlash
        }
        let next = idx < lower.endIndex ? lower.index(after: idx) : lower.endIndex
        return String(lower[next...])
    }

    static func above(_ id: String) -> String {
        guard let slash = id.lastIndex(of: "/") else { return "" }
        return String(id[..<slash])
    }

    static func version(of thing: Thing) -> RemoteVersion {
        RemoteVersion(
            tag: thing.cTag,
            size: thing.size,
            modified: thing.modified,
            isSettled: thing.cTag != nil,
            hash: ContentHash.isOne(thing.hash) ? thing.hash : nil
        )
    }

    // MARK: 看

    func look(_ path: String) async throws -> RemoteVersion? {
        guard let thing = try await get(path), thing.isFile else { return nil }
        return Self.version(of: thing)
    }

    func get(_ path: String) async throws -> Thing? {
        let reply = try await ask("get_metadata", "{\"path\":\(CloudJSON.quote(full(path)))}")
        if Self.tags(reply).contains("not_found") { return nil }
        guard reply.status == 200 else { throw Self.refusal(reply, "看“\(path)”") }
        return try readItem(CloudJSON.read(reply.body))
    }

    func read(_ path: String, listed _: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        let doing = "取“\(path)”"
        func short() -> Trouble { Trouble(.badServer, "\(doing)：没有收全，下次再取") }
        let reply = try await carry("download", "{\"path\":\(CloudJSON.quote(full(path), isPlain: true))}", nil)
        if Self.tags(reply).contains("not_found") { throw Refused.changed }
        if reply.status != 200 { throw reply.isDone ? short() : Self.refusal(reply, doing) }
        guard let about = reply.headers["dropbox-api-result"] else { throw short() }
        let thing = try readItem(CloudJSON.read(Data(about.utf8)))
        if (thing.size >= 0 && thing.size != reply.body.count) || (ContentHash.isOne(thing.hash) && ContentHash.of(reply.body) != thing.hash) {
            throw short()
        }
        if atlas.find(path)?.cTag != thing.cTag { putWithAncestors(thing, path: path) }
        return (reply.body, Self.version(of: thing))
    }

    // MARK: 等着它说变了

    var isReady: Bool { atlas.marker != nil }

    func listen() async throws -> (hasChanged: Bool, pause: TimeInterval) {
        let timeout = 60
        guard let marker = atlas.marker else { throw Trouble(.other, "还没有列过目录") }
        let req = HTTPRequest(
            method: "POST",
            url: URL(string: Self.notifyBase + "list_folder/longpoll")!,
            headers: ["Content-Type": "application/json"],
            body: Data("{\"cursor\":\(CloudJSON.quote(marker)),\"timeout\":\(timeout)}".utf8)
        )
        let reply = try await caller.bare(req)
        if reply.status == 409 { return (true, 0) }
        if reply.status != 200 { throw Trouble.of(Self.refusal(reply, "等着对面说变了"), "等着对面说变了") }
        let page = try CloudJSON.read(reply.body)
        guard let changes = page.flag("changes") else { throw CloudJSON.broken }
        let backoff = min(max(Double(page.number("backoff") ?? 0), 0), 3_600)
        return (changes, backoff)
    }

    // MARK: 连上之前挑文件夹

    func folders() async throws -> [CloudFolder] {
        var all = [Thing]()
        var reply = try await ask("list_folder", "{\"path\":\(CloudJSON.quote(origin.path)),\"recursive\":false,\"include_deleted\":false,\"limit\":2000}")
        var asked = Set<String>()
        while true {
            if Self.tags(reply).contains("not_found") { throw Self.lost() }
            if reply.status != 200 { throw Self.refusal(reply, "看有哪些文件夹") }
            let page = try CloudJSON.read(reply.body)
            for entry in try page.list("entries") where entry.text(".tag") == "folder" {
                all.append(try readItem(entry))
            }
            if page.flag("has_more") != true { break }
            guard let cursor = page.text("cursor"), asked.insert(cursor).inserted else {
                throw Trouble(.badServer, "服务器给的文件列表翻不完")
            }
            reply = try await ask("list_folder/continue", "{\"cursor\":\(CloudJSON.quote(cursor))}")
        }
        return all.filter { $0.id != atlas.root && !Skipped.hides($0.name) }
            .sorted { $0.name.precomposedStringWithCanonicalMapping < $1.name.precomposedStringWithCanonicalMapping }
            .map { folder($0.name) }
    }

    func makeFolder(_ name: String) async throws -> CloudFolder {
        if let problem = Self.problem(name) { throw Trouble(.invalidName, problem) }
        if name.contains("/") { throw Trouble(.invalidName, "名字里不能有 /") }
        let reply = try await ask("create_folder_v2", "{\"path\":\(CloudJSON.quote(full(name))),\"autorename\":false}")
        if Self.tags(reply).contains("conflict") { throw Trouble(.exists, "已经有“\(name)”了") }
        guard reply.isDone else { throw Self.refusal(reply, "新建文件夹“\(name)”") }
        return folder(name)
    }

    private func folder(_ name: String) -> CloudFolder {
        CloudFolder(name: name, origin: .dropbox(.init(path: full(name), account: origin.account)))
    }

    static func problem(_ path: String) -> String? {
        for name in path.split(separator: "/", omittingEmptySubsequences: false) {
            if name.isEmpty || (name.last?.isWhitespace == true) {
                return "\(label) 的名字结尾不能是空格"
            }
            if name.contains("\\") {
                return "\(label) 的名字里不能有 \\"
            }
            if name.utf16.count > 255 {
                return "名字太长，\(label) 放不下"
            }
        }
        return nil
    }
}
