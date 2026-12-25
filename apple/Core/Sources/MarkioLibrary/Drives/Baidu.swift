import Foundation

/// 百度网盘开放平台只读来源：没有可靠的条件覆盖写接口，一律只收不发。
final class BaiduRemote: Remote, Browsing, @unchecked Sendable {
    private static let label = "百度网盘"
    private static let apiHost = "pan.baidu.com"
    private static let base = "https://pan.baidu.com"

    private let lock = NSLock()
    private var origin: Place.Baidu
    private let key: Key
    private let transport: any Transport
    private let breather = Breather(label)

    init(_ origin: Place.Baidu, _ key: Key, _ transport: any Transport) {
        var clean = origin
        clean.path = Self.cleanFolder(origin.path)
        self.origin = clean
        self.key = key
        self.transport = transport
    }

    var identity: String {
        let current = lock.withLock { origin }
        let who = current.account.isEmpty ? "baidu" : current.account
        return "baidu://\(who)\(current.path.isEmpty ? "/" : current.path)"
    }

    var settled: Place.Origin? { lock.withLock { .baidu(origin) } }

    private static func cleanFolder(_ raw: String) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        return trimmed.isEmpty ? "" : "/\(trimmed)"
    }

    private func accessToken() async throws -> String {
        if key.isGrant {
            guard key.serviceID == "baidu" else { throw Tokens.elsewhere }
            return try await key.ready()
        }
        let plain = key.secret.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !plain.isEmpty else { throw Tokens.expired() }
        return plain
    }

    func probe(writing _: Bool) async throws -> RemoteTraits {
        let token = try await accessToken()
        let info = try await askJSON("\(Self.base)/rest/2.0/xpan/nas?method=uinfo", query: [], token: token)
        if let uk = info.number("uk") {
            lock.withLock { origin.account = String(uk) }
        } else if let name = info.text("baidu_name"), !name.isEmpty {
            lock.withLock { if origin.account.isEmpty { origin.account = name } }
        }
        let folder = lock.withLock { origin.path }
        if !folder.isEmpty {
            _ = try await askJSON(
                "\(Self.base)/rest/2.0/xpan/file?method=list",
                query: [("dir", folder), ("start", "0"), ("limit", "1")],
                token: token
            )
        }
        return RemoteTraits()
    }

    func folders() async throws -> [CloudFolder] {
        let token = try await accessToken()
        let current = lock.withLock { origin }
        let dir = current.path.isEmpty ? "/" : current.path
        var out = [CloudFolder]()
        var start = 0
        let limit = 1000
        while true {
            let page = try await askJSON(
                "\(Self.base)/rest/2.0/xpan/file?method=list",
                query: [("dir", dir), ("folder", "1"), ("start", String(start)), ("limit", String(limit))],
                token: token
            )
            let items = try page.list("list")
            for item in items where item.number("isdir") == 1 {
                guard let itemPath = item.text("path") else { continue }
                let clean = Self.cleanFolder(itemPath)
                let name = item.text("server_filename") ?? Paths.name(clean.trimmingCharacters(in: CharacterSet(charactersIn: "/")))
                if !name.isEmpty {
                    out.append(CloudFolder(name: name, origin: .baidu(Place.Baidu(path: clean, account: current.account))))
                }
            }
            if items.count < limit { break }
            start += items.count
        }
        return out.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    func makeFolder(_: String) async throws -> CloudFolder {
        throw Self.readOnlyTrouble
    }

    func list() async throws -> RemoteListing {
        let token = try await accessToken()
        let root = lock.withLock { origin.path }
        let dir = root.isEmpty ? "/" : root
        let prefix = root.isEmpty ? "/" : "\(root)/"
        let listing = RemoteListing(isWhole: true, isCaseBlind: false)
        var out = listing
        var cursor = 0
        var seenCursors = Set<Int>()
        while true {
            let page = try await askJSON(
                "\(Self.base)/rest/2.0/xpan/multimedia?method=listall",
                query: [("path", dir), ("recursion", "1"), ("start", String(cursor)), ("limit", "1000")],
                token: token
            )
            for item in try page.list("list") {
                if item.number("isdir") == 1 { continue }
                guard let fullPath = item.text("path"),
                      let fsId = item.number("fs_id"),
                      let size = item.number("size")
                else { throw CloudJSON.broken }
                guard fullPath.hasPrefix(prefix) else { continue }
                let rel = String(fullPath.dropFirst(prefix.count))
                guard !rel.isEmpty else { continue }
                guard Paths.isSound(rel) else {
                    out.unseen[rel] = "名字在这台设备上用不了"
                    continue
                }
                if Skipped.hides(path: rel) { continue }
                let mtime = item.number("server_mtime") ?? 0
                let md5 = item.text("md5") ?? ""
                let tag = "\(fsId):\(md5):\(mtime)"
                let modified = mtime > 0 ? Date(timeIntervalSince1970: TimeInterval(mtime)) : nil
                out.files.append(RemoteFile(path: rel, version: RemoteVersion(tag: tag, size: size, modified: modified, isSettled: true)))
            }
            let hasMore = page.number("has_more") ?? 0
            if hasMore == 0 { break }
            guard let next = page.number("cursor"), seenCursors.insert(next).inserted else {
                throw CloudJSON.broken
            }
            cursor = next
        }
        return out
    }

    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        let token = try await accessToken()
        let fsId: Int
        if let tag = listed?.tag, let head = tag.split(separator: ":").first, let parsed = Int(head) {
            fsId = parsed
        } else if let found = try await findFile(path, token: token) {
            fsId = found.fsId
        } else {
            throw Refused.no(Trouble(.notFound, "“\(Paths.name(path))”在对面已经没有了"))
        }

        let metaPage = try await askJSON(
            "\(Self.base)/rest/2.0/xpan/multimedia?method=filemetas",
            query: [("fsids", "[\(fsId)]"), ("dlink", "1")],
            token: token
        )
        guard let item = try metaPage.list("list").first,
              let dlink = item.text("dlink"), !dlink.isEmpty
        else {
            throw Refused.no(Trouble(.notFound, "“\(Paths.name(path))”在对面已经没有了"))
        }
        let size = item.number("size") ?? listed?.size ?? -1
        let mtime = item.number("server_mtime") ?? 0
        let md5 = item.text("md5") ?? ""
        let version = RemoteVersion(
            tag: "\(fsId):\(md5):\(mtime)",
            size: size,
            modified: mtime > 0 ? Date(timeIntervalSince1970: TimeInterval(mtime)) : listed?.modified,
            isSettled: true
        )
        let data = try await download(dlink: dlink, token: token)
        return (data, version)
    }

    func look(_ path: String) async throws -> RemoteVersion? {
        let token = try await accessToken()
        return try await findFile(path, token: token)?.version
    }

    func write(_: Data, to _: String, over _: RemoteVersion?, _: RemoteTraits) async throws -> RemoteVersion {
        throw Refused.no(Self.readOnlyTrouble)
    }

    func remove(_: String, _: RemoteVersion, _: RemoteTraits) async throws {
        throw Refused.no(Self.readOnlyTrouble)
    }

    func move(_: String, to _: String, _: RemoteVersion, _: RemoteTraits) async throws -> RemoteVersion {
        throw Refused.no(Self.readOnlyTrouble)
    }

    private static var readOnlyTrouble: Trouble {
        Trouble(.readOnly, "百度网盘没有防覆盖的接口，只收不发")
    }

    private func findFile(_ path: String, token: String) async throws -> (fsId: Int, version: RemoteVersion)? {
        let root = lock.withLock { origin.path }
        let parentRel = Paths.folder(path)
        let dir = switch (root.isEmpty, parentRel.isEmpty) {
        case (true, true): "/"
        case (true, false): "/\(parentRel)"
        case (false, true): root
        case (false, false): "\(root)/\(parentRel)"
        }
        let targetName = Paths.name(path)
        var start = 0
        while true {
            let page = try await askJSON(
                "\(Self.base)/rest/2.0/xpan/file?method=list",
                query: [("dir", dir), ("start", String(start)), ("limit", "1000")],
                token: token
            )
            let items = try page.list("list")
            for item in items where item.number("isdir") != 1 {
                let name = item.text("server_filename") ?? item.text("path").map(Paths.name) ?? ""
                if name == targetName, let fsId = item.number("fs_id") {
                    let size = item.number("size") ?? -1
                    let mtime = item.number("server_mtime") ?? 0
                    let md5 = item.text("md5") ?? ""
                    return (
                        fsId,
                        RemoteVersion(
                            tag: "\(fsId):\(md5):\(mtime)",
                            size: size,
                            modified: mtime > 0 ? Date(timeIntervalSince1970: TimeInterval(mtime)) : nil,
                            isSettled: true
                        )
                    )
                }
            }
            if items.count < 1000 { return nil }
            start += items.count
        }
    }

    private func askJSON(_ endpoint: String, query: [(String, String)], token: String) async throws -> CloudJSON {
        try breather.check()
        let sep = endpoint.contains("?") ? "&" : "?"
        let allFields = query + [("access_token", token)]
        guard let url = URL(string: "\(endpoint)\(sep)\(Tokens.form(allFields))"),
              url.scheme == "https",
              url.host(percentEncoded: false)?.lowercased() == Self.apiHost
        else { throw CloudJSON.broken }
        let reply = try await transport.send(HTTPRequest(method: "GET", url: url, headers: ["Accept": "application/json", "Accept-Encoding": "identity"]))
        if reply.status == 429 || reply.status == 503 {
            throw breather.take(Self.retryAfter(reply))
        }
        if reply.status == 401 {
            throw Tokens.expired()
        }
        guard reply.isDone else {
            throw Trouble(.badServer, "百度网盘出错了（\(reply.status)）")
        }
        let page = try CloudJSON.read(reply.body)
        let errno = page.number("errno") ?? 0
        if errno != 0 {
            throw mapErrno(errno)
        }
        return page
    }

    private func download(dlink: String, token: String) async throws -> Data {
        try breather.check()
        let sep = dlink.contains("?") ? "&" : "?"
        guard let firstURL = percentExact("\(dlink)\(sep)access_token=\(percentEncodeAll(token))"),
              firstURL.scheme == "https",
              let firstHost = firstURL.host(percentEncoded: false)?.lowercased(),
              firstHost == "d.pcs.baidu.com" || firstHost.hasSuffix(".pcs.baidu.com") || firstHost.hasSuffix(".baidupcs.com") || firstHost == Self.apiHost
        else {
            throw Trouble(.badServer, "百度网盘给的下载地址不安全，没有跟过去")
        }
        var current = firstURL
        for step in 0..<6 {
            var headers = ["Accept-Encoding": "identity"]
            if step == 0 { headers["User-Agent"] = "pan.baidu.com" }
            let reply = try await transport.send(HTTPRequest(method: "GET", url: current, headers: headers))
            if reply.status == 429 || reply.status == 503 {
                throw breather.take(Self.retryAfter(reply))
            }
            if reply.status == 401, step == 0 {
                throw Tokens.expired()
            }
            if [301, 302, 303, 307, 308].contains(reply.status), let loc = reply.headers["location"] {
                guard let next = percentExact(loc), next.scheme == "https" else {
                    throw Trouble(.badServer, "百度网盘跳转的地址不加密，没有跟过去")
                }
                current = next
                continue
            }
            if !reply.isDone {
                if let json = CloudJSON.maybe(reply.body), let errno = json.number("errno"), errno != 0 {
                    throw mapErrno(errno)
                }
                throw Trouble(.badServer, "百度网盘下载失败（\(reply.status)）")
            }
            return reply.body
        }
        throw Trouble(.badServer, "百度网盘下载来回跳转太多次")
    }

    private func mapErrno(_ errno: Int) -> Trouble {
        switch errno {
        case -6, 110, 111:
            Tokens.expired()
        case 31034, 31024:
            breather.take(60)
        case -9, 31066:
            Trouble(.notFound, "百度网盘上找不到这个文件夹或文件")
        case -7:
            Trouble(.noPermission, "百度网盘没有授权访问这个目录")
        default:
            Trouble(.badServer, "百度网盘出错了（errno \(errno)）")
        }
    }

    private static func retryAfter(_ reply: HTTPReply) -> TimeInterval? {
        guard let raw = reply.headers["retry-after"]?.trimmingCharacters(in: .whitespaces),
              let secs = Double(raw), secs.isFinite, secs > 0
        else { return nil }
        return min(secs, 3600)
    }
}
