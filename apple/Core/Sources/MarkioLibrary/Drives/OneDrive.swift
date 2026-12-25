import Foundation

/// OneDrive 里的一个文件夹，走 Microsoft Graph。个人的、公司的一样用。
///
/// 东西都按编号认，位置自己拼。版本看 `cTag`：`eTag` 没人动也会自己变。公司的盘列目录时不给 `cTag`，那时先用 `eTag`，
/// 它变了而内容看着没变的再单独问一次。
final class OneDrive: Remote, Browsing, @unchecked Sendable {
    static let label = "OneDrive"
    static let trialPrefix = ".markio-probe-"
    static let defaultSlice = 32 * 320 * 1024

    let home: String
    let caller: Caller
    let gate = NSLock()
    var atlas: Atlas
    var ledger: Ledger?
    var origin: Place.OneDrive
    /// 每个编号头一次看到时怎么写的。
    var spelled: [String: String] = [:]
    /// 这一趟里问过、对面没有的文件夹。
    var missing: Set<String> = []
    /// 建到别处去过的。
    var strayed: Set<String> = []
    /// 传到一半的：往哪里传，是哪一份内容，盖的是哪一版、放进哪个文件夹。
    struct Half: Sendable { var url: URL, hash: String, over: String? }
    var halves: [String: Half] = [:]
    /// 翻到一半的目录。
    final class Walk: @unchecked Sendable {
        let marker: String?
        let isFresh: Bool
        var next: URL?
        var last: String?
        var seen: [String: Thing?] = [:]
        var order: [String] = []
        var away: Set<String> = []
        var asked: Set<String> = []
        init(marker: String?, isFresh: Bool, next: URL?) {
            (self.marker, self.isFresh, self.next) = (marker, isFresh, next)
        }
    }
    var walk: Walk?
    var tellsInside = true
    var tellsAlone = true
    /// 现在用的一片多大。只有测试会改小。
    var piece: Int = OneDrive.defaultSlice
    /// 公司的盘不给 `cTag`，一趟里最多为它单独问这么多夹、这么多个。只有测试会改小。
    var mostAsked: Int = 200
    let making = AsyncGate()

    init(_ origin: Place.OneDrive, _ key: Key, _ transport: any Transport) {
        self.origin = origin
        let host = origin.isChina ? "microsoftgraph.chinacloudapi.cn" : "graph.microsoft.com"
        self.home = "https://\(host)/v1.0/me/drive"
        let caller = Caller(Self.label, service: origin.isChina ? Services.china.id : "onedrive", key: key, transport: transport, hosts: [host])
        caller.family = origin.isChina ? ".sharepoint.cn" : ".sharepoint.com"
        self.caller = caller
        self.atlas = Atlas("")
        let rootID = own(origin.id)
        self.atlas = Atlas(rootID)
        caller.homeFinder = { [weak self] in try await self?.homeHost() }
    }

    /// 个人的盘，同一个编号在不同的回应里大小写可能不一样、开头可能少一个零。按头一次看到的写。
    func own(_ id: String) -> String {
        var trimmed = id[...]
        while trimmed.first == "0" { trimmed.removeFirst() }
        let key = String(trimmed).uppercased()
        return gate.withLock {
            if let ready = spelled[key] { return ready }
            spelled[key] = id
            return id
        }
    }

    static func pathKey(_ path: String) -> String { path.precomposedStringWithCanonicalMapping }

    var identity: String {
        let current = gate.withLock { origin }
        return "onedrive|\(current.isChina ? "cn" : "")|\(current.id)"
    }

    var settled: Place.Origin? { .onedrive(gate.withLock { origin }) }
    var isExact: Bool { true }
    var hasOwnTags: Bool { true }
    var isCaseBlind: Bool { true }

    func spell(_ path: String) -> String { currentAtlas.spell(path) }

    var currentAtlas: Atlas { gate.withLock { atlas } }

    func use(_ ledger: Ledger, isWriting _: Bool) throws {
        let target: Atlas? = gate.withLock {
            if self.ledger === ledger { return nil }
            self.ledger = ledger
            return atlas
        }
        guard let target else { return }
        try target.use(ledger)
        for id in target.things.keys { _ = own(id) }
    }

    func hash(of data: Data) -> String? { QuickXor.of(data) }

    // MARK: 问

    func url(_ rest: String) throws -> URL {
        guard let u = percentExact(home + rest) else { throw CloudJSON.broken }
        return u
    }

    /// 编号里可能有叹号，那是能原样写的。
    static func item(_ id: String) -> String {
        "/items/" + percentEncodeAll(id).replacing("%21", with: "!")
    }

    /// 一个文件夹里叫这个名字的。
    static func item(_ folder: String, _ name: String) -> String {
        "\(item(folder)):/\(percentEncodeAll(name))"
    }

    func ask(_ method: String, _ rest: String, body: String? = nil, tag: String? = nil) async throws -> HTTPReply {
        var headers: [String: String] = [:]
        if body != nil { headers["Content-Type"] = "application/json" }
        if let tag { headers["If-Match"] = tag }
        return try await caller.ask(HTTPRequest(method: method, url: try url(rest), headers: headers, body: body.map { Data($0.utf8) }))
    }

    private func homeHost() async throws -> String? {
        let reply = try await ask("GET", "?$select=webUrl")
        guard reply.status == 200,
              let webUrl = CloudJSON.maybe(reply.body)?.text("webUrl"),
              let parsed = percentExact(webUrl),
              parsed.scheme?.lowercased() == "https"
        else { return nil }
        return parsed.host(percentEncoded: false)
    }

    static func refusal(_ reply: HTTPReply, _ doing: String) -> any Error {
        let code = CloudJSON.maybe(reply.body)?.get("error")?.text("code")
        if reply.status == 409 || reply.status == 412 { return Refused.changed }
        switch code {
        case "quotaLimitReached"?, "insufficientStorage"?:
            return Refused.no(Trouble(.full, "\(label) 没有空间了"))
        case "resourceLocked"? where reply.status == 403 || reply.status == 423,
             "notAllowed"? where reply.status == 403 || reply.status == 423:
            return Refused.no(Trouble(.other, "\(doing)：正被别的程序占着，过一会儿再试"))
        default:
            if reply.status == 400 {
                return Refused.no(Trouble(.invalidName, "\(doing)：\(label) 不收（\(code ?? "400")）"))
            }
            return reply.refusal(doing)
        }
    }

    /// 单独问一样，没有就是空的。
    func get(_ rest: String, _ doing: String) async throws -> Thing? {
        let reply = try await ask("GET", rest)
        if reply.status == 404 { return nil }
        guard reply.status == 200 else { throw Self.refusal(reply, doing) }
        return try readItem(CloudJSON.read(reply.body))
    }

    func readItem(_ item: CloudJSON) throws -> Thing {
        guard let rawID = item.text("id") else { throw CloudJSON.broken }
        let id = own(rawID)
        let isRoot = item.get("root") != nil
        let up: String? = if !isRoot, let above = item.get("parentReference")?.text("id") { own(above) } else { nil }
        let name: String
        if let n = item.text("name") {
            name = n
        } else if isRoot {
            name = ""
        } else {
            throw CloudJSON.broken
        }
        let why: String? = if item.get("remoteItem") != nil {
            "别人共享进来的快捷方式，没有动它"
        } else if item.get("package") != nil {
            "OneNote 笔记本这类，没有动它"
        } else if item.get("malware") != nil {
            "\(Self.label) 说它有病毒，没有动它"
        } else if item.get("folder") == nil && item.get("file") == nil {
            "\(Self.label) 没说清楚这是什么，没有动它"
        } else {
            nil
        }
        let kind: Thing.Sort = why != nil ? .odd : (item.get("folder") != nil ? .folder : .file)
        return Thing(
            id: id,
            up: up,
            name: name,
            kind: kind,
            eTag: item.text("eTag"),
            cTag: kind == .file ? item.text("cTag") : nil,
            hash: item.get("file")?.get("hashes")?.text("quickXorHash"),
            size: kind == .file ? (item.number("size") ?? -1) : -1,
            modified: item.date("lastModifiedDateTime"),
            why: why
        )
    }

    static func version(of thing: Thing) -> RemoteVersion {
        if let tag = thing.tag {
            let trustedHash = !Paths.isDoc(thing.name) && QuickXor.isOne(thing.hash) ? thing.hash : nil
            return RemoteVersion(tag: tag, size: thing.size, modified: thing.modified, isSettled: true, hash: trustedHash)
        }
        return RemoteVersion(size: thing.size, modified: thing.modified)
    }

    static func isIn(_ thing: Thing, _ up: String?) -> Bool { thing.up == nil || thing.up == up }

    // MARK: 看

    func look(_ path: String) async throws -> RemoteVersion? {
        guard let thing = try await locate(path), thing.isFile else { return nil }
        return Self.version(of: thing)
    }

    private func locate(_ path: String) async throws -> Thing? {
        let folder = Paths.folder(path)
        let folderKey = Self.pathKey(folder)
        if gate.withLock({ missing.contains(folderKey) }) { return nil }
        let up: String?
        if let known = currentAtlas.folderAt(folder) {
            up = known
        } else if let found = try await locate(folder), found.isFolder {
            up = found.id
        } else {
            up = nil
        }
        guard let up else {
            _ = gate.withLock { missing.insert(folderKey) }
            return nil
        }
        return try await get(Self.item(up, Paths.name(path)), "看“\(path)”")
    }

    func read(_ path: String, listed _: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        let doing = "取“\(path)”"
        guard let thing = currentAtlas.find(path), thing.isFile else { throw Refused.changed }
        func short() -> Trouble { Trouble(.badServer, "\(doing)：没有收全，下次再取") }
        func fits(_ it: Thing, _ data: Data) -> Bool {
            (it.size < 0 || it.size == data.count) && (!QuickXor.isOne(it.hash) || QuickXor.of(data) == it.hash)
        }
        func fetchOnce() async throws -> (data: Data, isPage: Bool) {
            let reply = try await caller.fetch(HTTPRequest(method: "GET", url: try url("\(Self.item(thing.id))/content")))
            if reply.status == 404 { throw Refused.changed }
            if reply.status != 200 { throw reply.isDone ? short() : Self.refusal(reply, doing) }
            let ext = Paths.ext(path).lowercased()
            let isWeb = (reply.headers["content-type"]?.lowercased().hasPrefix("text/html") == true) && ext != "html" && ext != "htm"
            if let lenText = reply.headers["content-length"], let promised = Int(lenText), promised != reply.body.count {
                throw short()
            }
            return (reply.body, isWeb)
        }

        let (data, isPage) = try await fetchOnce()
        if fits(thing, data) { return (data, Self.version(of: thing)) }
        guard let now = try await get(Self.item(thing.id), doing),
              Self.isIn(now, thing.up),
              now.name == thing.name
        else { throw Refused.changed }
        var updated = now
        updated.up = thing.up
        currentAtlas.put(updated)
        if now.tag != thing.tag {
            guard fits(now, data) else { throw Refused.changed }
            return (data, Self.version(of: now))
        }
        if isPage || (Paths.isDoc(path) && thing.size >= 0 && data.count != thing.size) { throw short() }
        let (again, _) = try await fetchOnce()
        guard again == data else { throw short() }
        return (data, Self.version(of: thing))
    }

    // MARK: 连上之前挑文件夹

    func folders() async throws -> [CloudFolder] {
        let current = gate.withLock { origin }
        guard let all = try await children(current.id.isEmpty ? "root" : current.id, "看有哪些文件夹") else {
            throw Self.lost()
        }
        return all.filter { $0.isFolder && !Skipped.hides($0.name) }
            .sorted { $0.name.precomposedStringWithCanonicalMapping < $1.name.precomposedStringWithCanonicalMapping }
            .map { folder($0, under: current) }
    }

    func makeFolder(_ name: String) async throws -> CloudFolder {
        let current = gate.withLock { origin }
        if name.contains("/") || OneDriveNames.problem(name, above: current.path) != nil {
            throw Trouble(.invalidName, OneDriveNames.problem(name, above: current.path) ?? "名字里不能有 /")
        }
        let target = current.id.isEmpty ? "root" : current.id
        let reply = try await ask("POST", "\(Self.item(target))/children", body: Self.folderBody(name))
        if reply.status == 404 { throw Self.lost() }
        if reply.status == 409 { throw Trouble(.exists, "已经有“\(name)”了") }
        guard reply.isDone else { throw Self.refusal(reply, "新建文件夹“\(name)”") }
        return folder(try readItem(CloudJSON.read(reply.body)), under: current)
    }

    private func folder(_ thing: Thing, under base: Place.OneDrive) -> CloudFolder {
        CloudFolder(name: thing.name, origin: .onedrive(.init(id: thing.id, path: Paths.join(base.path, thing.name), isChina: base.isChina)))
    }

    static func folderBody(_ name: String) -> String {
        "{\"name\":\(CloudJSON.quote(name)),\"folder\":{},\"@microsoft.graph.conflictBehavior\":\"fail\"}"
    }

    static func lost() -> Trouble { Trouble(.notFound, "\(label) 里找不到这个文件夹了") }
}

/// OneDrive 不收的名字。本地就叫这个的不替人改名，说清楚为什么。
enum OneDriveNames {
    private static let unusable: Set<Character> = Set("\"*:<>?/\\|")
    private static let reserved: Set<String> = {
        var set: Set<String> = [".LOCK", "CON", "PRN", "AUX", "NUL", "_VTI_", "DESKTOP.INI"]
        for port in ["COM", "LPT"] {
            for digit in 0...9 { set.insert("\(port)\(digit)") }
        }
        return set
    }()
    private static let longest = 400

    static func problem(_ path: String, above: String = "", isThere: Bool = false) -> String? {
        let segments = path.split(separator: "/", omittingEmptySubsequences: false).map(String.init)
        if above.isEmpty, !isThere, let top = segments.first, top.lowercased() == "forms" {
            return "“\(top)”是 OneDrive 留着自己用的名字"
        }
        for name in segments {
            if let bad = name.first(where: { unusable.contains($0) }) {
                return "OneDrive 的名字里不能有 \(bad)"
            }
            if name.isEmpty || name.first == " " || name.last == " " {
                return "OneDrive 的名字开头结尾不能是空格"
            }
            if reserved.contains(name.uppercased()) || name.hasPrefix("~$") || name.range(of: "_vti_", options: .caseInsensitive) != nil {
                return "“\(name)”是 OneDrive 留着自己用的名字"
            }
            if name.utf16.count > 255 {
                return "名字太长，OneDrive 放不下"
            }
        }
        let total = (above.isEmpty ? 0 : above.utf16.count + 1) + path.utf16.count
        return total > longest ? "连文件夹一共超过 \(longest) 个字，OneDrive 放不下" : nil
    }
}
