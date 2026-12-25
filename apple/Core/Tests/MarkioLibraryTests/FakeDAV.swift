import Foundation
@testable import MarkioLibrary

/// 一次请求要出什么岔子。
enum Fault: Sendable {
    /// 没到对面。
    case lost
    /// 对面做完了，回应丢了。
    case replyLost
    /// 只收到前半截就断了。
    case cut
    /// 给一份登录页，状态还是 200。
    case login
    /// 列目录列到一半断了，可是样子像完整的回应。
    case halfList
    /// 声称一切正常，却说里面什么都没有。
    case emptyList
    case status(Int)
    case slow(Int, Int)
}

/// 进程里的 WebDAV 服务器。脾气可以调：认不认版本条件、给不给标记、能不能换名字。
final class FakeDAV: Transport, @unchecked Sendable {
    struct Manner: Sendable {
        var tag: (@Sendable (Int, Data) -> String?)? = { version, _ in "\"v\(version)\"" }
        var guardsPut = true
        var guardsDelete = true
        var guardsMove = true
        var canMove = true
        var honorsOverwrite = true
        /// 直接往原来的文件里写，断了就剩前半截。
        var tears = false
        var tellsTag = true
        /// 对着条件一律说不行。
        var hatesConditions = false
        var isAbsolute = false
        var prefix = "/dav/笔记"
    }

    struct File: Sendable {
        var data: Data
        var version: Int
        var modified: Date
    }

    static let address = URL(string: "https://nas.example/dav/%E7%AC%94%E8%AE%B0/")!

    private let lock = NSRecursiveLock()
    private var stored: [String: File] = [:]
    private var folders: Set<String> = [""]
    private var next = 0
    private var plan: (@Sendable (HTTPRequest) -> Fault?)?
    private var seen: [HTTPRequest] = []
    private var time: (@Sendable () -> Date)?
    var manner: Manner
    var password = "密码"

    init(_ manner: Manner = Manner(), now: (@Sendable () -> Date)? = nil) { (self.manner, time) = (manner, now) }

    func remote(_ transport: (any Transport)? = nil, width: Int = 4, address: URL = FakeDAV.address) -> WebDAV {
        WebDAV(address: address, user: "小陈", password: "密码", transport: transport ?? self, width: width)
    }

    /// 接下来的请求照这个出岔子。
    func fail(_ plan: (@Sendable (HTTPRequest) -> Fault?)?) { lock.withLock { self.plan = plan } }

    /// 收到过的请求。
    var requests: [HTTPRequest] { lock.withLock { seen } }
    func forgetRequests() { lock.withLock { seen = [] } }

    /// 看得见的文件。
    var all: [String: String] {
        lock.withLock { stored.filter { !Paths.name($0.key).hasPrefix(".") }.mapValues { String(decoding: $0.data, as: UTF8.self) } }
    }

    var leftovers: [String] { lock.withLock { stored.keys.filter { Paths.name($0).hasPrefix(".") } } }

    /// 别的程序直接在服务器上改。
    func put(_ text: String, _ path: String) { put(Data(text.utf8), path) }

    func put(_ data: Data, _ path: String, modified: Date? = nil) {
        lock.withLock {
            next += 1
            stored[path] = File(data: data, version: next, modified: modified ?? now())
            var folder = Paths.folder(path)
            while !folder.isEmpty {
                folders.insert(folder)
                folder = Paths.folder(folder)
            }
        }
    }

    func delete(_ path: String) { lock.withLock { _ = stored.removeValue(forKey: path) } }

    private func now() -> Date { time?() ?? .now }

    // MARK: 接请求

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        let fault = lock.withLock {
            seen.append(request)
            return plan?(request)
        }
        await Task.yield()
        return try lock.withLock {
            switch fault {
            case .lost: throw Trouble(.offline, "断了")
            case .cut where request.method == "PUT":
                if manner.tears || path(request.url)?.contains(".markio-tmp") == true, let path = path(request.url), let body = request.body, allows(request, path) {
                    put(body.prefix(body.count / 2), path)
                }
                throw Trouble(.offline, "断了")
            case .login: return HTTPReply(status: 200, headers: ["content-type": "text/html"], body: Data("<html><body>请登录</body></html>".utf8))
            case let .status(code): return HTTPReply(status: code, headers: [:])
            case .halfList where request.method == "PROPFIND":
                let whole = answer(request)
                return HTTPReply(status: whole.status, headers: whole.headers, body: whole.body.prefix(whole.body.count * 2 / 3))
            case .emptyList where request.method == "PROPFIND" && request.headers["Depth"] == "1":
                guard let path = path(request.url), folders.contains(path) else { return reply(404) }
                return list([entry(path, isFolder: true)])
            case .replyLost, .cut:
                _ = answer(request)
                throw Trouble(.offline, "断了")
            default: return answer(request)
            }
        }
    }

    private func path(_ url: URL) -> String? {
        guard let whole = URLComponents(url: url, resolvingAgainstBaseURL: true)?.percentEncodedPath.removingPercentEncoding else { return nil }
        let folder = whole.hasSuffix("/") ? String(whole.dropLast()) : whole
        if folder == manner.prefix { return "" }
        guard folder.hasPrefix(manner.prefix + "/") else { return nil }
        return String(folder.dropFirst(manner.prefix.count + 1))
    }

    private func tag(_ path: String) -> String? { stored[path].flatMap { manner.tag?($0.version, $0.data) } }

    private func reply(_ status: Int, _ headers: [String: String] = [:], _ body: Data = Data()) -> HTTPReply {
        var headers = headers
        headers["date"] = HTTPDate.write(now())
        headers["content-length"] = "\(body.count)"
        return HTTPReply(status: status, headers: headers, body: body)
    }

    private func allows(_ request: HTTPRequest, _ path: String) -> Bool {
        let guarded = request.method == "PUT" && manner.guardsPut || request.method == "DELETE" && manner.guardsDelete
        if let wanted = request.headers["If-Match"] {
            if manner.hatesConditions { return false }
            if guarded, stored[path] == nil || tag(path) != wanted || wanted.hasPrefix("W/") { return false }
        }
        if request.headers["If-None-Match"] != nil {
            if manner.hatesConditions { return false }
            if guarded, stored[path] != nil { return false }
        }
        return true
    }

    private func answer(_ request: HTTPRequest) -> HTTPReply {
        guard request.headers["Authorization"] == "Basic " + Data("小陈:\(password)".utf8).base64EncodedString() else {
            return reply(401, ["www-authenticate": "Basic realm=\"nas\""])
        }
        guard let path = path(request.url) else { return reply(404) }
        switch request.method {
        case "PROPFIND": return propfind(path, request.headers["Depth"] ?? "1")
        case "GET":
            guard let file = stored[path] else { return reply(404) }
            var headers = ["last-modified": HTTPDate.write(file.modified)]
            headers["etag"] = tag(path)
            return reply(200, headers, file.data)
        case "PUT":
            guard folders.contains(Paths.folder(path)) else { return reply(409) }
            guard allows(request, path) else { return reply(412) }
            let isNew = stored[path] == nil
            put(request.body ?? Data(), path)
            return reply(isNew ? 201 : 204, manner.tellsTag ? tag(path).map { ["etag": $0] } ?? [:] : [:])
        case "DELETE":
            guard stored[path] != nil || folders.contains(path) else { return reply(404) }
            guard allows(request, path) else { return reply(412) }
            stored = stored.filter { $0.key != path && !$0.key.hasPrefix(path + "/") }
            return reply(204)
        case "MKCOL":
            guard folders.contains(Paths.folder(path)) else { return reply(409) }
            return folders.insert(path).inserted ? reply(201) : reply(405)
        case "MOVE": return move(path, request)
        default: return reply(405)
        }
    }

    private func move(_ from: String, _ request: HTTPRequest) -> HTTPReply {
        guard manner.canMove else { return reply(501) }
        guard let file = stored[from] else { return reply(404) }
        guard let goal = request.headers["Destination"].flatMap({ URL(string: $0) }).flatMap(path) else { return reply(502) }
        if let condition = request.headers["If"] {
            if manner.hatesConditions { return reply(412) }
            if manner.guardsMove, !condition.contains("([\(tag(goal) ?? "没有")])") { return reply(412) }
        }
        if stored[goal] != nil, request.headers["Overwrite"] == "F", manner.honorsOverwrite { return reply(412) }
        let isNew = stored[goal] == nil
        stored[from] = nil
        put(file.data, goal, modified: now())
        return reply(isNew ? 201 : 204)
    }

    private func propfind(_ path: String, _ depth: String) -> HTTPReply {
        if let file = stored[path] { return list([entry(path, file)]) }
        guard folders.contains(path) else { return reply(404) }
        var out = [entry(path, isFolder: true)]
        if depth == "1" {
            out += folders.filter { !$0.isEmpty && Paths.folder($0) == path }.sorted().map { entry($0, isFolder: true) }
            out += stored.filter { Paths.folder($0.key) == path }.sorted { $0.key < $1.key }.map { entry($0.key, $0.value) }
        }
        return list(out)
    }

    private func list(_ entries: [String]) -> HTTPReply {
        let xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<D:multistatus xmlns:D=\"DAV:\">\(entries.joined())</D:multistatus>"
        return reply(207, ["content-type": "application/xml"], Data(xml.utf8))
    }

    private func entry(_ path: String, _ file: File? = nil, isFolder: Bool = false) -> String {
        let href = (manner.isAbsolute ? "https://nas.example" : "") + encoded(manner.prefix + "/" + path + (isFolder && !path.isEmpty ? "/" : ""))
        let name = href.replacingOccurrences(of: "&", with: "&amp;")
        guard let file else {
            return "<D:response><D:href>\(name)</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>"
        }
        let tag = tag(path).map { "<D:getetag>\($0.replacingOccurrences(of: "\"", with: "&quot;"))</D:getetag>" } ?? ""
        return """
        <D:response><D:href>\(name)</D:href><D:propstat><D:prop><D:resourcetype/><D:getcontentlength>\(file.data.count)</D:getcontentlength>\
        <D:getlastmodified>\(HTTPDate.write(file.modified))</D:getlastmodified>\(tag)</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
        """
    }
}
