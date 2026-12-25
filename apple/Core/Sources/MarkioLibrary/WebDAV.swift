import Foundation

/// WebDAV：NAS、Nextcloud、坚果云，和各种把网盘转成 WebDAV 的工具。
///
/// 这类服务器说的和做的常常不一样，所以只信实测（见 `probe`）和写完以后的核对。
final class WebDAV: Remote, @unchecked Sendable {
    static let draftPrefix = ".markio-tmp-"

    let identity: String
    let home: URL
    let user: String
    let server: Server
    let login: Login
    /// 给自己起的名字，随机的：自己做的，它就不会再告诉自己。
    let me: String = (0..<12).map { _ in String(format: "%02x", UInt8.random(in: 0...255)) }.joined()
    let post: (site: String, below: String)?
    let news = NSLock()
    var mark = ""
    var deaf = false
    var hearing = false
    var levels: [String: Level]?
    var seenAt: ContinuousClock.Instant = .now
    var epoch = 0
    var stale: [String: Int] = [:]
    var told = 0

    /// 确定有的文件夹，写新文件时不用再建。
    private let folders = Known()
    /// 列目录时同时问几个文件夹。
    private let width: Int
    let peerTemplate: Place.Peer?

    init(
        address: URL, user: String, password: String, transport: any Transport, width: Int = 4,
        customIdentity: String? = nil, peerTemplate: Place.Peer? = nil
    ) {
        self.width = width
        self.user = user
        self.peerTemplate = peerTemplate
        let text = address.absoluteString
        let homeURL = text.hasSuffix("/") ? address : URL(string: text + "/") ?? address
        home = homeURL
        let subPath = peerTemplate != nil ? homeURL.path.trimmingCharacters(in: CharacterSet(charactersIn: "/")) : ""
        identity = if let customIdentity {
            subPath.isEmpty || subPath == "dav" ? customIdentity : "\(customIdentity)/\(subPath)"
        } else {
            "webdav|\(homeURL.absoluteString)|\(user)"
        }
        let login = Login(user: user, password: password, isEncrypted: address.scheme == "https")
        self.login = login
        server = Server(home: home, transport: transport) { login.sign(&$0) }
        post = Self.postOf(home)
    }

    // MARK: 请求

    func url(_ path: String, isFolder: Bool = false) -> URL {
        URL(string: home.absoluteString + encoded(path) + (isFolder && !path.isEmpty ? "/" : "")) ?? home
    }

    func send(_ method: String, _ url: URL, _ headers: [String: String] = [:], body: Data? = nil) async throws -> HTTPReply {
        let request = HTTPRequest(method: method, url: url, headers: isDeaf ? headers : named(headers), body: body)
        let reply = try await server.send(request)
        return login.learn(reply) ? try await server.send(request) : reply
    }

    private func ask(_ url: URL, depth: Int) async throws -> HTTPReply {
        try await send("PROPFIND", url, ["Depth": "\(depth)", "Content-Type": "application/xml; charset=utf-8"], body: DavXML.ask)
    }

    private static func version(_ entry: DavXML.Entry, seen: Date) -> RemoteVersion {
        version(tag: entry.tag, size: entry.size ?? -1, modified: entry.modified, seen: seen)
    }

    private static func version(tag: String?, size: Int, modified: String?, seen: Date) -> RemoteVersion {
        let isWeak = tag?.hasPrefix("W/") == true
        var out = RemoteVersion(tag: tag.map { isWeak ? String($0.dropFirst(2)) : $0 }, isWeak: isWeak, size: size, modified: modified.flatMap(HTTPDate.read))
        out.isSettled = out.condition != nil || size >= 0 && out.modified.map { seen.timeIntervalSince($0) > 10 } == true
        return out
    }

    // MARK: 看

    /// 挂得好好的，就只看说变了的那几夹；不然从头看。
    func list() async throws -> RemoteListing {
        let (asked, turn, start, initialKnown, isKept) = news.withLock { () -> ([(String, Int)], Int, Set<String>, [String: Level], Bool) in
            let asked = Array(stale)
            let turn = epoch
            let isWhole = !hearing || levels == nil || ContinuousClock.now - seenAt > Self.wholeInterval
            var known = isWhole ? [:] : (levels ?? [:])
            var start: Set<String> = [""]
            if !isWhole {
                start.removeAll()
                for (path, _) in asked {
                    for inside in Array(known.keys) where Paths.isInside(inside, path) {
                        known.removeValue(forKey: inside)
                    }
                    var above = Paths.folder(path)
                    while !above.isEmpty, known[above] == nil {
                        above = Paths.folder(above)
                    }
                    start.insert(above)
                }
            }
            return (asked, turn, start, known, !known.isEmpty)
        }
        let began = ContinuousClock.now
        var known = initialKnown
        let listing = try await crawl(start: Array(start), known: &known)
        news.withLock {
            for (path, count) in asked where stale[path] == count {
                stale.removeValue(forKey: path)
            }
            for folder in listing.closed {
                told += 1
                stale[folder] = told
            }
            levels = (hearing && turn == epoch) ? known : nil
            if !isKept { seenAt = began }
        }
        return listing
    }

    /// 从 `start` 这几夹往里看，哪一个没问清楚就记下哪一个，其余照常。
    private func crawl(start: [String], known: inout [String: Level]) async throws -> RemoteListing {
        var out = RemoteListing()
        var waiting = start
        var count = 0
        func lose(_ folder: String, in map: inout [String: Level]) {
            if let old = map.removeValue(forKey: folder) {
                for inside in old.folders { lose(inside, in: &map) }
            }
        }
        let startRoots = Set(start)
        try await withThrowingTaskGroup(of: Level.self) { group in
            var running = 0
            while running > 0 || !waiting.isEmpty {
                while running < width, !waiting.isEmpty {
                    let folder = waiting.removeLast()
                    count += 1
                    if count > 20_000 || folder.split(separator: "/").count > 64 {
                        out.unseen[folder] = "文件夹套得太深"
                        out.closed.insert(folder)
                        continue
                    }
                    running += 1
                    group.addTask { [self] in
                        do { return try await level(folder) } catch { return Level(folder: folder, failure: error) }
                    }
                }
                guard let lv = try await group.next() else { break }
                running -= 1
                let subSet = Set(lv.folders)
                if let old = known.removeValue(forKey: lv.folder) {
                    for gone in old.folders where !subSet.contains(gone) {
                        lose(gone, in: &known)
                    }
                }
                if let error = lv.failure {
                    if lv.folder.isEmpty || (startRoots.contains(lv.folder) && lv.folder.isEmpty) || error is CancellationError { throw error }
                    let trouble = (error as? Refused)?.trouble ?? error as? Trouble ?? Trouble.of(error, "文件夹")
                    if trouble.isAway || trouble.code == .badCredentials || trouble.code == .untrusted { throw trouble }
                    out.unseen[lv.folder] = trouble.message
                    out.closed.insert(lv.folder)
                    continue
                }
                known[lv.folder] = lv
                for sub in lv.folders where known[sub] == nil {
                    waiting.append(sub)
                }
            }
        }
        for lv in known.values {
            out.files += lv.files
            out.unseen.merge(lv.unclear) { $1 }
        }
        return out
    }

    /// 一个文件夹里看到的。
    struct Level: Sendable {
        var folder: String
        var files: [RemoteFile] = []
        var folders: [String] = []
        /// 说不清的，和原因。
        var unclear: [String: String] = [:]
        var failure: (any Error)?
    }

    func level(_ folder: String) async throws -> Level {
        let doing = folder.isEmpty ? "打开这个地址" : "打开文件夹“\(folder)”"
        let reply = try await ask(url(folder, isFolder: true), depth: 1)
        guard reply.status == 207 else {
            // 200 多半是登录页，或者根本不是 WebDAV。
            throw reply.isDone ? Trouble(.badServer, "\(doing)：对面不是 WebDAV，看看地址对不对") : reply.refusal(doing)
        }
        guard let entries = DavXML.read(reply.body) else { throw Trouble(.badServer, "\(doing)：服务器的回应不完整") }
        let all = entries.map { ($0, Self.parts($0.href)) }
        // 自己那一条最短。前面有代理的，路径开头可能和我们问的不一样，只看最后一级。
        guard let own = all.min(by: { $0.1.count < $1.1.count }), folder.isEmpty || own.1.last == Paths.name(folder),
              own.0.isFolder || all.count > 1
        else { throw Trouble(.badServer, "\(doing)：服务器列出来的不是这个文件夹") }
        folders.insert(folder)
        var out = Level(folder: folder)
        for (entry, parts) in all where parts.count == own.1.count + 1 && parts.starts(with: own.1) {
            guard let name = parts.last, !Skipped.hides(name), !name.contains("/") else { continue }
            let path = Paths.join(folder, name)
            if (try? Paths.check(name)) == nil {
                out.unclear[path] = "“\(name)”这个名字放不进文件夹"
            } else if !(200..<300 ~= entry.status) {
                out.unclear[path] = "服务器没说清楚（\(entry.status)）"
            } else if entry.isFolder {
                out.folders.append(path)
            } else {
                out.files.append(RemoteFile(path: path, version: Self.version(entry, seen: reply.date)))
            }
        }
        return out
    }

    /// 网址里的路径拆成一级一级的名字。`%2F` 是名字里的斜杠，要先拆再解码；没编码的 `%` 原样留着。
    private static func parts(_ href: String) -> [String] {
        var path = href[...]
        if let scheme = path.range(of: "://") {
            path = path[scheme.upperBound...]
            path = path.firstIndex(of: "/").map { path[$0...] } ?? ""
        }
        return path.split(separator: "/").map { $0.removingPercentEncoding ?? String($0) }
    }

    func look(_ path: String) async throws -> RemoteVersion? {
        let reply = try await ask(url(path), depth: 0)
        if reply.status == 404 || reply.status == 410 { return nil }
        guard reply.status == 207 else { throw reply.isDone ? Trouble(.badServer, "服务器的回应不完整") : reply.refusal("看“\(path)”") }
        guard let entry = DavXML.read(reply.body)?.first, 200..<300 ~= entry.status || entry.status == 404 else {
            throw Trouble(.badServer, "服务器的回应不完整")
        }
        if entry.status == 404 { return nil }
        // 那里换成了文件夹，绝不能当成文件去删。
        if entry.isFolder { throw Refused.changed }
        return Self.version(entry, seen: reply.date)
    }

    /// 读出来的内容和版本一定是同一份：标记对不上时前后各看一眼，中间没变才算。
    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        do {
            return try await get(path, listed: listed)
        } catch let refused as Refused {
            stir(path)
            throw refused
        }
    }

    private func get(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        let doing = "取“\(path)”"
        let reply = try await send("GET", url(path))
        guard reply.status == 200 || reply.status == 204 else {
            throw reply.isDone ? Trouble(.badServer, "\(doing)：服务器给的不是整个文件") : reply.refusal(doing)
        }
        let promised = reply.headers["content-encoding"] == nil ? reply.headers["content-length"].flatMap { Int($0) } : nil
        let size = reply.body.count
        let told = Self.version(tag: reply.headers["etag"], size: size, modified: reply.headers["last-modified"], seen: reply.date)
        let short = Trouble(.badServer, "\(doing)：没有收全，下次再取")
        guard promised == nil || promised == size else { throw short }
        if let listed, told.condition != nil, told.tag == listed.tag {
            guard listed.size < 0 || listed.size == size else { throw short }
            return (reply.body, listed)
        }
        guard let now = try await look(path) else { throw Refused.changed }
        // 大小和目录里说的不一样：没收全，或者刚好有人在写，也可能给的是登录页。
        guard now.size < 0 || now.size == size else { throw short }
        if told.tag != nil, told.tag == now.tag { return (reply.body, now) }
        if told.tag == nil, now.tag == nil, told.modified != nil, told.modified == now.modified { return (reply.body, now) }
        // 两处给的写法不一样，只能再取一次，内容和标记都没动才敢信。
        let again = try await send("GET", url(path))
        guard again.status == reply.status, again.body == reply.body, try await look(path)?.same(as: now) == true else { throw Refused.changed }
        return (reply.body, now)
    }

    // MARK: 写

    func write(_ data: Data, to path: String, over old: RemoteVersion?, _ traits: RemoteTraits) async throws -> RemoteVersion {
        try await stirring(path) {
            let doing = "存“\(path)”", tag = old?.condition
            let canSwap = traits.canSwap(old), isGuarded = canSwap || traits.guards(old)
            try await makeRoom(Paths.folder(path))
            // 紧挨着写才看，中间隔得越久越可能有人插进来。
            if !isGuarded { try await check(path, is: old) }
            guard canSwap || !isGuarded && traits.canMove else {
                let condition = !isGuarded ? [:] : old == nil ? ["If-None-Match": "*"] : ["If-Match": tag ?? ""]
                let reply = try await put(data, url(path), condition)
                guard reply.isDone else { throw reply.refusal(doing) }
                if isGuarded, traits.tellsTag, let told = reply.headers["etag"] {
                    let version = Self.version(tag: told, size: data.count, modified: nil, seen: reply.date)
                    if version.isSettled { return version }
                }
                return try await confirm(path, data)
            }
            // 先写到旁边，再换上去：断在半路也不会留下半截。
            let draft = Paths.join(Paths.folder(path), Self.draftPrefix + UUID().uuidString)
            let sent = try await put(data, url(draft))
            guard sent.isDone else { throw sent.refusal(doing) }
            do {
                if !isGuarded { try await check(path, is: old) }
                var headers = ["Destination": url(path).absoluteString, "Overwrite": old == nil ? "F" : "T"]
                if canSwap, let tag { headers["If"] = "<\(url(path).absoluteString)> ([\(tag)])" }
                let reply = try await send("MOVE", url(draft), headers)
                guard reply.isDone, reply.status != 207 else { throw reply.refusal(doing) }
            } catch let refused as Refused {
                _ = try? await send("DELETE", url(draft))
                throw refused
            }
            return try await confirm(path, data)
        }
    }

    func put(_ data: Data, _ url: URL, _ headers: [String: String] = [:]) async throws -> HTTPReply {
        try await send("PUT", url, headers.merging(["Content-Type": "application/octet-stream"]) { $1 }, body: data)
    }

    /// 对面不管版本的，写之前自己看一眼。
    private func check(_ path: String, is old: RemoteVersion?) async throws {
        let now = try await look(path)
        guard now.map({ old?.same(as: $0) == true }) ?? (old == nil) else { throw Refused.changed }
    }

    /// 写完再读一遍，确认在那里的就是我们的，并弄清楚是哪一版。
    private func confirm(_ path: String, _ data: Data) async throws -> RemoteVersion {
        guard let (now, version) = try? await read(path, listed: nil) else { return .unknown }
        if now == data { return version }
        // 对面说收好了，其实只存了前半截。
        if data.starts(with: now) { throw Trouble(.badServer, "“\(path)”没有写全，下次再传") }
        return .unknown
    }

    private func makeRoom(_ path: String) async throws {
        guard !path.isEmpty, !folders.contains(path) else { return }
        try await makeRoom(Paths.folder(path))
        let reply = try await send("MKCOL", url(path, isFolder: true))
        // 405 是已经有了。
        guard reply.isDone || reply.status == 405 else {
            // 有的服务器对已经有的文件夹也说别的，问一眼才知道。
            guard try await ask(url(path, isFolder: true), depth: 0).status == 207 else { throw reply.refusal("新建文件夹“\(path)”") }
            return folders.insert(path)
        }
        folders.insert(path)
    }

    func remove(_ path: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws {
        try await stirring(path) {
            let tag = traits.guardsRemoval ? version.condition : nil
            if tag == nil {
                guard let now = try await look(path) else { return }
                guard version.same(as: now) else { throw Refused.changed }
            }
            let reply = try await send("DELETE", url(path), tag.map { ["If-Match": $0] } ?? [:])
            if reply.status == 404 || reply.status == 410 { return }
            guard reply.isDone, reply.status != 207 else { throw reply.refusal("删“\(path)”") }
        }
    }

    @discardableResult
    func move(_ from: String, to: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws -> RemoteVersion {
        try await stirring(from) {
            try await stirring(to) {
                try await makeRoom(Paths.folder(to))
                try await check(from, is: version)
                if !traits.guardsNewMove { try await check(to, is: nil) }
                let reply = try await send("MOVE", url(from), ["Destination": url(to).absoluteString, "Overwrite": "F"])
                guard reply.isDone, reply.status != 207 else { throw reply.refusal("给“\(from)”换名字") }
                return .unknown
            }
        }
    }
}

/// 几个任务一起用的名单。
final class Known: @unchecked Sendable {
    private let lock = NSLock()
    private var names: Set<String> = []
    func contains(_ name: String) -> Bool { lock.withLock { names.contains(name) } }
    func insert(_ name: String) { lock.withLock { _ = names.insert(name) } }
    func clear() { lock.withLock { names = [] } }
}
