import Foundation

// MARK: - `/api/v1/*` 自建服务端公开与访客问答接口数据模型及客户端（严格对齐 `服务端接口.md` 与 `api.json`）

public struct ServerApiError: Error, LocalizedError, Sendable, Equatable {
    public let status: Int
    public let code: String
    public let message: String

    public init(status: Int, code: String, message: String) {
        self.status = status
        self.code = code
        self.message = message
    }

    public var errorDescription: String? { message }
    public var isChanged: Bool { status == 412 || code == "changed" }
    public var isNotFound: Bool { status == 404 }
}

public struct ServerSiteInfo: Sendable, Equatable {
    public var api: Int
    public var version: String
    public var name: String
    public var address: String
    public var takesQuestions: Bool
    public var answers: Bool
    public var waiting: Int
    public var wechat: Bool
    public var etag: String?

    public init(
        api: Int,
        version: String,
        name: String,
        address: String,
        takesQuestions: Bool,
        answers: Bool,
        waiting: Int,
        wechat: Bool = false,
        etag: String? = nil
    ) {
        self.api = api
        self.version = version
        self.name = name
        self.address = address
        self.takesQuestions = takesQuestions
        self.answers = answers
        self.waiting = waiting
        self.wechat = wechat
        self.etag = etag
    }
}

public struct ServerBookSummary: Sendable, Equatable, Identifiable {
    public var id: String { folder }
    public var folder: String
    public var name: String
    public var color: Int
    public var docs: Int
    public var isPublic: Bool
    public var url: String?
    public var auto: Bool
    public var few: Bool
    public var articles: Int
    public var changes: Int

    public init(
        folder: String,
        name: String,
        color: Int,
        docs: Int,
        isPublic: Bool,
        url: String? = nil,
        auto: Bool,
        few: Bool,
        articles: Int,
        changes: Int
    ) {
        self.folder = folder
        self.name = name
        self.color = color
        self.docs = docs
        self.isPublic = isPublic
        self.url = url
        self.auto = auto
        self.few = few
        self.articles = articles
        self.changes = changes
    }
}

public struct ServerBookNoteItem: Sendable, Equatable, Identifiable {
    public var id: String { path }
    public var path: String
    public var title: String
    public var group: String?
    /// `same` / `changed` / `fresh` / `held` / `draft` / `broken` / `gone` / `torn`，遇到未来新增状态原样保留不报错。
    public var state: String
    public var isPublic: Bool
    public var url: String?

    public init(path: String, title: String, group: String? = nil, state: String, isPublic: Bool, url: String? = nil) {
        self.path = path
        self.title = title
        self.group = group
        self.state = state
        self.isPublic = isPublic
        self.url = url
    }

    public var canSelectForPublish: Bool {
        state != "draft" && state != "broken" && state != "gone"
    }

    public var stateLabel: String {
        switch state {
        case "same": "已公开"
        case "changed": "改过待更新"
        case "fresh": "新写未公开"
        case "held": "不公开"
        case "draft": "草稿"
        case "broken": "编码异常"
        case "gone": "库里已删"
        case "torn": "待修复"
        default: state
        }
    }
}

public struct ServerLostLink: Sendable, Equatable {
    public var title: String
    public var count: Int

    public init(title: String, count: Int) {
        self.title = title
        self.count = count
    }
}

public struct ServerPublicFile: Sendable, Equatable {
    public var path: String
    public var size: Int64

    public init(path: String, size: Int64) {
        self.path = path
        self.size = size
    }
}

public struct ServerBookDetail: Sendable, Equatable {
    public var summary: ServerBookSummary
    public var notes: [ServerBookNoteItem]
    public var lost: [ServerLostLink]
    public var pictures: Int
    public var files: [ServerPublicFile]
    public var etag: String?

    public init(
        summary: ServerBookSummary,
        notes: [ServerBookNoteItem],
        lost: [ServerLostLink],
        pictures: Int,
        files: [ServerPublicFile],
        etag: String? = nil
    ) {
        self.summary = summary
        self.notes = notes
        self.lost = lost
        self.pictures = pictures
        self.files = files
        self.etag = etag
    }
}

public struct ServerNoteDetail: Sendable, Equatable {
    public var path: String
    public var title: String
    public var group: String?
    public var state: String
    public var isPublic: Bool
    public var url: String?
    public var folder: String
    public var few: Bool
    public var etag: String?

    public init(
        path: String,
        title: String,
        group: String? = nil,
        state: String,
        isPublic: Bool,
        url: String? = nil,
        folder: String,
        few: Bool,
        etag: String? = nil
    ) {
        self.path = path
        self.title = title
        self.group = group
        self.state = state
        self.isPublic = isPublic
        self.url = url
        self.folder = folder
        self.few = few
        self.etag = etag
    }
}

public struct ServerQuestionMessage: Sendable, Equatable {
    public var mine: Bool
    public var text: String
    public var time: String

    public init(mine: Bool, text: String, time: String) {
        self.mine = mine
        self.text = text
        self.time = time
    }
}

public struct ServerQuestionItem: Sendable, Equatable, Identifiable {
    public var id: String
    public var question: String
    /// `waiting` / `answered` / `solved` / `spam`，未来新增状态原样保留。
    public var state: String
    public var updated: String
    public var count: Int
    public var doc: String?
    public var last: ServerQuestionMessage

    public init(
        id: String,
        question: String,
        state: String,
        updated: String,
        count: Int,
        doc: String? = nil,
        last: ServerQuestionMessage
    ) {
        self.id = id
        self.question = question
        self.state = state
        self.updated = updated
        self.count = count
        self.doc = doc
        self.last = last
    }

    public var stateLabel: String {
        switch state {
        case "waiting": "等着回"
        case "answered": "已回复"
        case "solved": "已解决"
        case "spam": "垃圾"
        default: state
        }
    }
}

public struct ServerQuestionsPage: Sendable, Equatable {
    public var waiting: Int
    public var more: Bool
    public var questions: [ServerQuestionItem]
    public var etag: String?

    public init(waiting: Int, more: Bool, questions: [ServerQuestionItem], etag: String? = nil) {
        self.waiting = waiting
        self.more = more
        self.questions = questions
        self.etag = etag
    }
}

public struct ServerQuestionThread: Sendable, Equatable {
    public var id: String
    public var question: String
    public var state: String
    public var updated: String
    public var count: Int
    public var doc: String?
    public var messages: [ServerQuestionMessage]
    public var etag: String?

    public init(
        id: String,
        question: String,
        state: String,
        updated: String,
        count: Int,
        doc: String? = nil,
        messages: [ServerQuestionMessage],
        etag: String? = nil
    ) {
        self.id = id
        self.question = question
        self.state = state
        self.updated = updated
        self.count = count
        self.doc = doc
        self.messages = messages
        self.etag = etag
    }
}

public struct ServerQuestionRef: Sendable, Equatable, Identifiable {
    public var id: String { "\(path)#\(section ?? "")" }
    public var title: String
    public var section: String?
    public var url: String
    public var path: String
    public var text: String
    public var link: String

    public init(title: String, section: String? = nil, url: String, path: String, text: String, link: String) {
        self.title = title
        self.section = section
        self.url = url
        self.path = path
        self.text = text
        self.link = link
    }
}

public struct ServerGapItem: Sendable, Equatable, Identifiable {
    public var id: String { question }
    public var question: String
    public var count: Int
    public var last: String
    public var doc: String?

    public init(question: String, count: Int, last: String, doc: String? = nil) {
        self.question = question
        self.count = count
        self.last = last
        self.doc = doc
    }
}

// MARK: - ServerApiClient（ETag / If-None-Match 304 缓存、If-Match 412 冲突拦截、不泄漏问题编号）

package final class ServerApiClient: @unchecked Sendable {
    package enum AuthStyle: Sendable, Equatable {
        case bearer(String)
        case basic(user: String, password: String)
        case none
    }

    private struct CachedEntry {
        var etag: String
        var body: Data
    }

    package let siteBase: String
    package let below: String
    private let auth: AuthStyle
    private let transport: any Transport
    private let lock = NSLock()
    private var cache: [String: CachedEntry] = [:]

    package init(siteBase: String, below: String = "", auth: AuthStyle, transport: any Transport) {
        var trimmed = siteBase.trimmingCharacters(in: .whitespacesAndNewlines)
        while trimmed.hasSuffix("/") { trimmed.removeLast() }
        self.siteBase = trimmed
        self.below = below.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        self.auth = auth
        self.transport = transport
    }

    package func serverPath(forLocalPath localPath: String) -> String {
        let clean = localPath.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        if below.isEmpty { return clean }
        return clean.isEmpty ? below : "\(below)/\(clean)"
    }

    package func serverFolder(forLocalFolder localFolder: String) -> String {
        let clean = localFolder.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        if below.isEmpty { return clean }
        if clean.isEmpty {
            return below.split(separator: "/").first.map(String.init) ?? below
        }
        let joined = "\(below)/\(clean)"
        return joined.split(separator: "/").first.map(String.init) ?? joined
    }

    package func cachedETag(for resourcePath: String) -> String? {
        lock.lock()
        defer { lock.unlock() }
        return cache[resourcePath]?.etag
    }

    private func putCache(_ resourcePath: String, etag: String?, body: Data) {
        guard let etag, !etag.isEmpty else { return }
        lock.lock()
        cache[resourcePath] = CachedEntry(etag: etag, body: body)
        lock.unlock()
    }

    private func getCache(_ resourcePath: String) -> CachedEntry? {
        lock.lock()
        defer { lock.unlock() }
        return cache[resourcePath]
    }

    private func clearCache(_ resourcePath: String) {
        lock.lock()
        cache.removeValue(forKey: resourcePath)
        lock.unlock()
    }

    private static func encodeQueryValue(_ value: String) -> String {
        var allowed = CharacterSet.urlQueryAllowed
        allowed.remove(charactersIn: "&=+#?")
        return value.addingPercentEncoding(withAllowedCharacters: allowed) ?? value
    }

    private static func encodePathSegment(_ segment: String) -> String {
        var allowed = CharacterSet.urlPathAllowed
        allowed.remove(charactersIn: "/?#")
        return segment.addingPercentEncoding(withAllowedCharacters: allowed) ?? segment
    }

    private func makeRequest(
        method: String,
        apiSubpath: String,
        jsonBody: [String: Any]? = nil,
        rawBody: Data? = nil,
        contentType: String? = nil,
        ifNoneMatch: String? = nil,
        ifMatch: String? = nil
    ) throws -> HTTPRequest {
        guard let url = URL(string: "\(siteBase)/api/v1\(apiSubpath)") else {
            throw ServerApiError(status: 400, code: "bad_url", message: "服务端接口地址无效")
        }
        var headers: [String: String] = ["Accept": "application/json"]
        switch auth {
        case let .bearer(secret) where !secret.isEmpty:
            headers["Authorization"] = "Bearer \(secret)"
        case let .basic(user, password):
            let cred = Data("\(user):\(password)".utf8).base64EncodedString()
            headers["Authorization"] = "Basic \(cred)"
        default:
            break
        }
        if let ifNoneMatch, !ifNoneMatch.isEmpty {
            headers["If-None-Match"] = ifNoneMatch
        }
        if let ifMatch, !ifMatch.isEmpty {
            headers["If-Match"] = ifMatch
        }

        var bodyData: Data?
        if let rawBody {
            bodyData = rawBody
            headers["Content-Type"] = contentType ?? "application/json"
        } else if let jsonBody {
            bodyData = try JSONSerialization.data(withJSONObject: jsonBody, options: [.sortedKeys])
            headers["Content-Type"] = contentType ?? "application/json"
        }
        var req = HTTPRequest(method: method, url: url, headers: headers, body: bodyData)
        req.patience = 20
        return req
    }

    private static func extractETag(_ headers: [String: String]) -> String? {
        for (k, v) in headers where k.caseInsensitiveCompare("etag") == .orderedSame {
            return v
        }
        return nil
    }

    private static func decodeError(status: Int, body: Data, redactedContext: String) -> ServerApiError {
        if let root = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any],
           let errObj = root["error"] as? [String: Any],
           let code = errObj["code"] as? String,
           let msg = errObj["message"] as? String {
            return ServerApiError(status: status, code: code, message: msg)
        }
        let fallback = switch status {
        case 401: ServerApiError(status: 401, code: "unauthorized", message: "设备密码不对，或者已经收回")
        case 404: ServerApiError(status: 404, code: "not_found", message: "没有找到\(redactedContext)")
        case 412: ServerApiError(status: 412, code: "changed", message: "别处刚改过，先拿新的再改")
        case 429: ServerApiError(status: 429, code: "slow_down", message: "请求太频繁，稍后再试")
        default: ServerApiError(status: status, code: "failed", message: "\(redactedContext)失败（\(status)）")
        }
        return fallback
    }

    private func sendGet(
        subpath: String,
        explicitIfNoneMatch: String? = nil,
        redactedContext: String
    ) async throws -> (data: Data, etag: String?) {
        let cached = getCache(subpath)
        let inm = explicitIfNoneMatch ?? cached?.etag
        let req = try makeRequest(method: "GET", apiSubpath: subpath, ifNoneMatch: inm)
        let reply = try await transport.send(req)
        if reply.status == 304, let cached {
            return (cached.body, cached.etag)
        }
        guard reply.status == 200 else {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: redactedContext)
        }
        let etag = Self.extractETag(reply.headers)
        putCache(subpath, etag: etag, body: reply.body)
        return (reply.body, etag)
    }

    // MARK: 2. 网站 `/site`（404 或非 JSON 返回 nil，退回普通 WebDAV，静默隐藏“公开”与“问题”）

    package func probeSite(explicitIfNoneMatch: String? = nil) async throws -> ServerSiteInfo? {
        let subpath = "/site"
        let cached = getCache(subpath)
        let req = try makeRequest(method: "GET", apiSubpath: subpath, ifNoneMatch: explicitIfNoneMatch ?? cached?.etag)
        let reply = try await transport.send(req)
        if reply.status == 304, let cached {
            return Self.parseSiteInfo(cached.body, etag: cached.etag)
        }
        if reply.status == 404 {
            return nil
        }
        if reply.status != 200 {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "网站信息")
        }
        let etag = Self.extractETag(reply.headers)
        guard let parsed = Self.parseSiteInfo(reply.body, etag: etag) else {
            return nil
        }
        putCache(subpath, etag: etag, body: reply.body)
        return parsed
    }

    private static func parseSiteInfo(_ data: Data, etag: String?) -> ServerSiteInfo? {
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let api = obj["api"] as? Int,
              let name = obj["name"] as? String,
              let address = obj["address"] as? String
        else { return nil }
        return ServerSiteInfo(
            api: api,
            version: (obj["version"] as? String) ?? "",
            name: name,
            address: address,
            takesQuestions: (obj["takesQuestions"] as? Bool) ?? false,
            answers: (obj["answers"] as? Bool) ?? false,
            waiting: (obj["waiting"] as? Int) ?? 0,
            wechat: (obj["wechat"] as? Bool) ?? false,
            etag: etag
        )
    }

    // MARK: 3. 文集 `/books` 与 `/book`

    package func listBooks(explicitIfNoneMatch: String? = nil) async throws -> (books: [ServerBookSummary], etag: String?) {
        let (data, etag) = try await sendGet(subpath: "/books", explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "文集列表")
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let rawBooks = obj["books"] as? [[String: Any]]
        else {
            throw ServerApiError(status: 500, code: "bad_reply", message: "服务端返回的文集列表格式不可识别")
        }
        return (rawBooks.compactMap(Self.parseBookSummary), etag)
    }

    package func getBook(folder: String, explicitIfNoneMatch: String? = nil) async throws -> ServerBookDetail {
        let subpath = "/book?folder=\(Self.encodeQueryValue(folder))"
        let (data, etag) = try await sendGet(subpath: subpath, explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "文集详情")
        return try Self.parseBookDetail(data, etag: etag)
    }

    package func putBook(
        folder: String,
        docs: [String]? = nil,
        auto: Bool? = nil,
        few: Bool? = nil,
        ifMatch: String? = nil
    ) async throws -> ServerBookDetail {
        let subpath = "/book?folder=\(Self.encodeQueryValue(folder))"
        var payload: [String: Any] = [:]
        if let docs { payload["docs"] = docs }
        if let auto { payload["auto"] = auto }
        if let few { payload["few"] = few }
        let req = try makeRequest(method: "PUT", apiSubpath: subpath, jsonBody: payload, ifMatch: ifMatch)
        let reply = try await transport.send(req)
        if reply.status == 412 { clearCache(subpath) }
        guard reply.status == 200 else {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "公开文集")
        }
        let etag = Self.extractETag(reply.headers)
        putCache(subpath, etag: etag, body: reply.body)
        return try Self.parseBookDetail(reply.body, etag: etag)
    }

    package func deleteBook(folder: String, ifMatch: String? = nil, ignoreNotFoundOnRetry: Bool = false) async throws {
        let subpath = "/book?folder=\(Self.encodeQueryValue(folder))"
        let req = try makeRequest(method: "DELETE", apiSubpath: subpath, ifMatch: ifMatch)
        let reply = try await transport.send(req)
        clearCache(subpath)
        if reply.status == 204 { return }
        if ignoreNotFoundOnRetry, reply.status == 404 { return }
        throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "取消公开文集")
    }

    private static func parseBookSummary(_ obj: [String: Any]) -> ServerBookSummary? {
        guard let folder = obj["folder"] as? String,
              let name = obj["name"] as? String
        else { return nil }
        return ServerBookSummary(
            folder: folder,
            name: name,
            color: (obj["color"] as? Int) ?? 0,
            docs: (obj["docs"] as? Int) ?? 0,
            isPublic: (obj["public"] as? Bool) ?? false,
            url: obj["url"] as? String,
            auto: (obj["auto"] as? Bool) ?? false,
            few: (obj["few"] as? Bool) ?? false,
            articles: (obj["articles"] as? Int) ?? 0,
            changes: (obj["changes"] as? Int) ?? 0
        )
    }

    private static func parseBookDetail(_ data: Data, etag: String?) throws -> ServerBookDetail {
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let summary = parseBookSummary(obj)
        else {
            throw ServerApiError(status: 500, code: "bad_reply", message: "服务端返回的文集详情格式不可识别")
        }
        let rawNotes = (obj["notes"] as? [[String: Any]]) ?? []
        let notes = rawNotes.compactMap { item -> ServerBookNoteItem? in
            guard let path = item["path"] as? String,
                  let title = item["title"] as? String
            else { return nil }
            return ServerBookNoteItem(
                path: path,
                title: title,
                group: item["group"] as? String,
                state: (item["state"] as? String) ?? "",
                isPublic: (item["public"] as? Bool) ?? false,
                url: item["url"] as? String
            )
        }
        let rawLost = (obj["lost"] as? [[String: Any]]) ?? []
        let lost = rawLost.compactMap { item -> ServerLostLink? in
            guard let title = item["title"] as? String else { return nil }
            return ServerLostLink(title: title, count: (item["count"] as? Int) ?? 0)
        }
        let rawFiles = (obj["files"] as? [[String: Any]]) ?? []
        let files = rawFiles.compactMap { item -> ServerPublicFile? in
            guard let path = item["path"] as? String else { return nil }
            let size = (item["size"] as? Int64) ?? Int64((item["size"] as? Int) ?? 0)
            return ServerPublicFile(path: path, size: size)
        }
        return ServerBookDetail(
            summary: summary,
            notes: notes,
            lost: lost,
            pictures: (obj["pictures"] as? Int) ?? 0,
            files: files,
            etag: etag
        )
    }

    // MARK: 4. 单篇 `/note`

    package func getNote(path: String, explicitIfNoneMatch: String? = nil) async throws -> ServerNoteDetail {
        let subpath = "/note?path=\(Self.encodeQueryValue(path))"
        let (data, etag) = try await sendGet(subpath: subpath, explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "文章公开状态")
        return try Self.parseNoteDetail(data, etag: etag)
    }

    package func putNote(path: String, few: Bool? = nil, ifMatch: String? = nil) async throws -> ServerNoteDetail {
        let subpath = "/note?path=\(Self.encodeQueryValue(path))"
        let bodyDict: [String: Any]? = few.map { ["few": $0] }
        let req = try makeRequest(method: "PUT", apiSubpath: subpath, jsonBody: bodyDict, ifMatch: ifMatch)
        let reply = try await transport.send(req)
        if reply.status == 412 { clearCache(subpath) }
        guard reply.status == 200 else {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "公开单篇文章")
        }
        let etag = Self.extractETag(reply.headers)
        putCache(subpath, etag: etag, body: reply.body)
        return try Self.parseNoteDetail(reply.body, etag: etag)
    }

    package func deleteNote(path: String, ifMatch: String? = nil) async throws -> ServerNoteDetail {
        let subpath = "/note?path=\(Self.encodeQueryValue(path))"
        let req = try makeRequest(method: "DELETE", apiSubpath: subpath, ifMatch: ifMatch)
        let reply = try await transport.send(req)
        if reply.status == 412 { clearCache(subpath) }
        guard reply.status == 200 else {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "收回公开文章")
        }
        let etag = Self.extractETag(reply.headers)
        putCache(subpath, etag: etag, body: reply.body)
        return try Self.parseNoteDetail(reply.body, etag: etag)
    }

    private static func parseNoteDetail(_ data: Data, etag: String?) throws -> ServerNoteDetail {
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let path = obj["path"] as? String,
              let title = obj["title"] as? String
        else {
            throw ServerApiError(status: 500, code: "bad_reply", message: "服务端返回的单篇状态格式不可识别")
        }
        return ServerNoteDetail(
            path: path,
            title: title,
            group: obj["group"] as? String,
            state: (obj["state"] as? String) ?? "",
            isPublic: (obj["public"] as? Bool) ?? false,
            url: obj["url"] as? String,
            folder: (obj["folder"] as? String) ?? "",
            few: (obj["few"] as? Bool) ?? false,
            etag: etag
        )
    }

    // MARK: 5. 访客问题 `/questions`（严禁在任何错误描述或日志里拼入问题编号 `id`）

    package func listQuestions(state: String? = nil, explicitIfNoneMatch: String? = nil) async throws -> ServerQuestionsPage {
        let subpath = if let state, !state.isEmpty {
            "/questions?state=\(Self.encodeQueryValue(state))"
        } else {
            "/questions"
        }
        let (data, etag) = try await sendGet(subpath: subpath, explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "访客问题列表")
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
            throw ServerApiError(status: 500, code: "bad_reply", message: "服务端返回的问题列表格式不可识别")
        }
        let rawList = (obj["questions"] as? [[String: Any]]) ?? []
        let items = rawList.compactMap { q -> ServerQuestionItem? in
            guard let id = q["id"] as? String,
                  let question = q["question"] as? String,
                  let lastObj = q["last"] as? [String: Any],
                  let lastMsg = Self.parseMessage(lastObj)
            else { return nil }
            return ServerQuestionItem(
                id: id,
                question: question,
                state: (q["state"] as? String) ?? "waiting",
                updated: (q["updated"] as? String) ?? "",
                count: (q["count"] as? Int) ?? 1,
                doc: q["doc"] as? String,
                last: lastMsg
            )
        }
        return ServerQuestionsPage(
            waiting: (obj["waiting"] as? Int) ?? 0,
            more: (obj["more"] as? Bool) ?? false,
            questions: items,
            etag: etag
        )
    }

    package func getQuestion(id: String, explicitIfNoneMatch: String? = nil) async throws -> ServerQuestionThread {
        let subpath = "/questions/\(Self.encodePathSegment(id))"
        let (data, etag) = try await sendGet(subpath: subpath, explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "访客提问详情")
        return try Self.parseQuestionThread(data, etag: etag)
    }

    package func getQuestionRefs(id: String, explicitIfNoneMatch: String? = nil) async throws -> [ServerQuestionRef] {
        let subpath = "/questions/\(Self.encodePathSegment(id))/refs"
        let (data, _) = try await sendGet(subpath: subpath, explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "候选引用段落")
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let rawRefs = obj["refs"] as? [[String: Any]]
        else { return [] }
        return rawRefs.compactMap { r -> ServerQuestionRef? in
            guard let title = r["title"] as? String,
                  let path = r["path"] as? String,
                  let link = r["link"] as? String
            else { return nil }
            return ServerQuestionRef(
                title: title,
                section: r["section"] as? String,
                url: (r["url"] as? String) ?? "",
                path: path,
                text: (r["text"] as? String) ?? "",
                link: link
            )
        }
    }

    package func replyQuestion(id: String, text: String, ifMatch: String? = nil) async throws -> ServerQuestionThread {
        let threadSubpath = "/questions/\(Self.encodePathSegment(id))"
        let postSubpath = "\(threadSubpath)/messages"
        let req = try makeRequest(method: "POST", apiSubpath: postSubpath, jsonBody: ["text": text], ifMatch: ifMatch)
        let reply = try await transport.send(req)
        if reply.status == 412 { clearCache(threadSubpath) }
        guard reply.status == 200 else {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "回复访客提问")
        }
        let etag = Self.extractETag(reply.headers)
        putCache(threadSubpath, etag: etag, body: reply.body)
        return try Self.parseQuestionThread(reply.body, etag: etag)
    }

    package func setQuestionState(id: String, state: String, ifMatch: String? = nil) async throws -> ServerQuestionThread {
        let subpath = "/questions/\(Self.encodePathSegment(id))"
        let req = try makeRequest(method: "PUT", apiSubpath: subpath, jsonBody: ["state": state], ifMatch: ifMatch)
        let reply = try await transport.send(req)
        if reply.status == 412 { clearCache(subpath) }
        guard reply.status == 200 else {
            throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "更新问题状态")
        }
        let etag = Self.extractETag(reply.headers)
        putCache(subpath, etag: etag, body: reply.body)
        return try Self.parseQuestionThread(reply.body, etag: etag)
    }

    private static func parseMessage(_ obj: [String: Any]) -> ServerQuestionMessage? {
        guard let text = obj["text"] as? String else { return nil }
        return ServerQuestionMessage(
            mine: (obj["mine"] as? Bool) ?? false,
            text: text,
            time: (obj["time"] as? String) ?? ""
        )
    }

    private static func parseQuestionThread(_ data: Data, etag: String?) throws -> ServerQuestionThread {
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let id = obj["id"] as? String,
              let question = obj["question"] as? String
        else {
            throw ServerApiError(status: 500, code: "bad_reply", message: "服务端返回的问题对话格式不可识别")
        }
        let rawMsgs = (obj["messages"] as? [[String: Any]]) ?? []
        return ServerQuestionThread(
            id: id,
            question: question,
            state: (obj["state"] as? String) ?? "waiting",
            updated: (obj["updated"] as? String) ?? "",
            count: (obj["count"] as? Int) ?? rawMsgs.count,
            doc: obj["doc"] as? String,
            messages: rawMsgs.compactMap(parseMessage),
            etag: etag
        )
    }

    // MARK: 6. 没写到的 `/gaps`

    package func listGaps(explicitIfNoneMatch: String? = nil) async throws -> [ServerGapItem] {
        let (data, _) = try await sendGet(subpath: "/gaps", explicitIfNoneMatch: explicitIfNoneMatch, redactedContext: "未覆盖提问列表")
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let rawGaps = obj["gaps"] as? [[String: Any]]
        else { return [] }
        return rawGaps.compactMap { g -> ServerGapItem? in
            guard let question = g["question"] as? String else { return nil }
            return ServerGapItem(
                question: question,
                count: (g["count"] as? Int) ?? 1,
                last: (g["last"] as? String) ?? "",
                doc: g["doc"] as? String
            )
        }
    }

    package func deleteGap(question: String, ignoreNotFoundOnRetry: Bool = false) async throws {
        let subpath = "/gaps?question=\(Self.encodeQueryValue(question))"
        let req = try makeRequest(method: "DELETE", apiSubpath: subpath)
        let reply = try await transport.send(req)
        clearCache("/gaps")
        if reply.status == 204 { return }
        if ignoreNotFoundOnRetry, reply.status == 404 { return }
        throw Self.decodeError(status: reply.status, body: reply.body, redactedContext: "忽略未覆盖提问")
    }
}

// MARK: - Library 公共桥接（自动复用每处 WebDAV `/dav` 来源的 ServerApiClient 与 ETag 缓存）

extension Library {
    private func resolveServerApiClient(for place: Place.ID) throws -> ServerApiClient? {
        guard let about = places.first(where: { $0.id == place }),
              case let .webdav(address, _) = about.origin,
              let (site, below) = WebDAV.postOf(address)
        else { return nil }
        guard let storedKey = try? key(of: place), !storedKey.secret.isEmpty else {
            return nil
        }
        if let existing = sites[place]?.serverApi,
           existing.siteBase == site,
           existing.below == below {
            return existing
        }
        let wire = wires.wire(for: place, origin: about.origin)
        let client = ServerApiClient(siteBase: site, below: below, auth: .bearer(storedKey.secret), transport: wire)
        sites[place]?.serverApi = client
        return client
    }

    private func requireServerApiClient(for place: Place.ID) throws -> ServerApiClient {
        guard let client = try resolveServerApiClient(for: place) else {
            throw ServerApiError(status: 404, code: "not_markio_server", message: "当前来源未连接 Markio 服务端")
        }
        return client
    }

    public func serverProbeSite(in place: Place.ID) async throws -> ServerSiteInfo? {
        guard let client = try resolveServerApiClient(for: place) else { return nil }
        return try await client.probeSite()
    }

    public func serverListBooks(in place: Place.ID) async throws -> [ServerBookSummary] {
        let client = try requireServerApiClient(for: place)
        return try await client.listBooks().books
    }

    public func serverGetBook(in place: Place.ID, localFolder: String) async throws -> ServerBookDetail {
        let client = try requireServerApiClient(for: place)
        let folder = client.serverFolder(forLocalFolder: localFolder)
        return try await client.getBook(folder: folder)
    }

    public func serverPutBook(
        in place: Place.ID,
        localFolder: String,
        docs: [String]? = nil,
        auto: Bool? = nil,
        few: Bool? = nil,
        ifMatch: String? = nil
    ) async throws -> ServerBookDetail {
        let client = try requireServerApiClient(for: place)
        let folder = client.serverFolder(forLocalFolder: localFolder)
        return try await client.putBook(folder: folder, docs: docs, auto: auto, few: few, ifMatch: ifMatch)
    }

    public func serverDeleteBook(in place: Place.ID, localFolder: String, ifMatch: String? = nil) async throws {
        let client = try requireServerApiClient(for: place)
        let folder = client.serverFolder(forLocalFolder: localFolder)
        try await client.deleteBook(folder: folder, ifMatch: ifMatch)
    }

    public func serverGetNote(in place: Place.ID, localPath: String) async throws -> ServerNoteDetail {
        let client = try requireServerApiClient(for: place)
        let path = client.serverPath(forLocalPath: localPath)
        return try await client.getNote(path: path)
    }

    public func serverPutNote(
        in place: Place.ID,
        localPath: String,
        few: Bool? = nil,
        ifMatch: String? = nil
    ) async throws -> ServerNoteDetail {
        let client = try requireServerApiClient(for: place)
        let path = client.serverPath(forLocalPath: localPath)
        return try await client.putNote(path: path, few: few, ifMatch: ifMatch)
    }

    public func serverDeleteNote(in place: Place.ID, localPath: String, ifMatch: String? = nil) async throws -> ServerNoteDetail {
        let client = try requireServerApiClient(for: place)
        let path = client.serverPath(forLocalPath: localPath)
        return try await client.deleteNote(path: path, ifMatch: ifMatch)
    }

    public func serverListQuestions(in place: Place.ID, state: String? = nil) async throws -> ServerQuestionsPage {
        let client = try requireServerApiClient(for: place)
        return try await client.listQuestions(state: state)
    }

    public func serverGetQuestion(in place: Place.ID, id: String) async throws -> ServerQuestionThread {
        let client = try requireServerApiClient(for: place)
        return try await client.getQuestion(id: id)
    }

    public func serverGetQuestionRefs(in place: Place.ID, id: String) async throws -> [ServerQuestionRef] {
        let client = try requireServerApiClient(for: place)
        return try await client.getQuestionRefs(id: id)
    }

    public func serverReplyQuestion(in place: Place.ID, id: String, text: String, ifMatch: String? = nil) async throws -> ServerQuestionThread {
        let client = try requireServerApiClient(for: place)
        return try await client.replyQuestion(id: id, text: text, ifMatch: ifMatch)
    }

    public func serverSetQuestionState(in place: Place.ID, id: String, state: String, ifMatch: String? = nil) async throws -> ServerQuestionThread {
        let client = try requireServerApiClient(for: place)
        return try await client.setQuestionState(id: id, state: state, ifMatch: ifMatch)
    }

    public func serverListGaps(in place: Place.ID) async throws -> [ServerGapItem] {
        let client = try requireServerApiClient(for: place)
        return try await client.listGaps()
    }

    public func serverDeleteGap(in place: Place.ID, question: String) async throws {
        let client = try requireServerApiClient(for: place)
        try await client.deleteGap(question: question)
    }
}
