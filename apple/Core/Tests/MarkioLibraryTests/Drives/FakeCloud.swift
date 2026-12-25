import Foundation
@testable import MarkioLibrary
import Testing

#if os(macOS) || os(Linux)
/// 假的 OneDrive、Dropbox（`sync/fake`）。只把说好的那几个网址接到本地假服务上面，回来的地址换回去：Core 里用的一直是真的网址，一个请求都不会出去。
final class FakeCloud: FakeServer, @unchecked Sendable {
    static let host = "chen-my.sharepoint.com"
    private static let graph = "https://graph.microsoft.com"
    private static let lift = "https://up.example"
    private static let fetch = "https://down.example"
    private static let site = "https://" + host
    private static let office = "https://login.microsoftonline.com"

    private static let doors: [String: String] = [
        graph: "",
        lift: "",
        fetch: "",
        office: "",
        site: "/site",
        "https://api.dropboxapi.com": "/api",
        "https://content.dropboxapi.com": "/content",
        "https://notify.dropboxapi.com": "/notify",
    ]

    let isOne: Bool
    private let isOffice: Bool
    private let home: String
    private let web = Web(timeout: 60)
    private let gate = NSRecursiveLock()
    private var seen: [HTTPRequest] = []
    private var texts: [String: String] = [:]
    private var recordedWrong: [String] = []
    private var plan: (@Sendable (HTTPRequest) -> Fault?)?
    var clerk: (@Sendable (String) -> HTTPReply)?
    var token = "T1"
    private(set) var folder = ""
    private(set) var other = ""

    init(isOne: Bool, isWork: Bool = false, isMute: Bool = false, isBusy: Bool = false, more: String = "") {
        self.isOne = isOne
        self.isOffice = more.contains("host=")
        let query = "kind=\(isOne ? "onedrive" : "dropbox")\(isWork ? "&work=1" : "")\(isMute ? "&mute=1" : "")\(isBusy ? "&busy=1" : "")\(more.isEmpty ? "" : "&" + more)"
        let made = try! CloudJSON.read(FakeHost.post("\(FakeHost.at)/new?\(query)"))
        self.home = made.text("at")!
        if isOne {
            folder = makeFolder("", "笔记", isInside: false)
            other = makeFolder("", "别的", isInside: false)
            _ = raw("PUT", "/v1.0/me/drive/items/\(other):/\(percentEncodeAll("无关.md")):/content", body: Data("无关".utf8))
        } else {
            _ = rawJSON("POST", "/2/files/create_folder_v2", ["path": "/笔记"])
            _ = rawJSON("POST", "/2/files/create_folder_v2", ["path": "/笔记本"])
            load("/笔记本/无关.md", Data("无关".utf8))
        }
    }

    deinit { web.close() }

    var origin: Place.Origin {
        isOne ? .onedrive(.init(id: folder, path: "笔记")) : .dropbox(.init(path: "/笔记", account: "小陈"))
    }

    var serviceID: String { isOne ? "onedrive" : "dropbox" }

    var secret: String {
        Grant(.init(service: serviceID, app: "APP", access: "T1", refresh: "R1", account: isOne ? nil : "小陈")).secret
    }

    var wrong: [String] {
        gate.withLock {
            if let data = try? call("GET", "\(home)/leaks"),
               let leaks = try? JSONSerialization.jsonObject(with: data) as? [String] {
                recordedWrong += leaks
            }
            return recordedWrong
        }
    }

    var requests: [HTTPRequest] { gate.withLock { seen } }
    func forgetRequests() { gate.withLock { seen = [] } }
    func fail(_ plan: (@Sendable (HTTPRequest) -> Fault?)?) { gate.withLock { self.plan = plan } }

    func remote(over transport: any Transport) -> any Remote {
        try! origin.remote(secret: secret, transport: transport)!
    }

    static func isList(_ request: HTTPRequest) -> Bool {
        let path = request.url.path(percentEncoded: false)
        return path.hasSuffix("/root/delta") || (path.contains("/list_folder") && request.url.host()?.hasPrefix("api") == true)
    }

    func isList(_ request: HTTPRequest) -> Bool {
        isOne
            ? request.url.path(percentEncoded: false).hasSuffix("/root/delta")
            : (request.url.path(percentEncoded: false).contains("/list_folder") && request.url.host()?.hasPrefix("api") == true)
    }

    static func isRead(_ request: HTTPRequest) -> Bool {
        let path = request.url.path(percentEncoded: false)
        return path.hasPrefix("/down/") || path.contains("/test/content/") || path.hasSuffix("/files/download")
    }

    static func isWrite(_ request: HTTPRequest) -> Bool {
        let path = request.url.path(percentEncoded: false)
        return request.method == "PUT" || path.hasSuffix("/files/upload") || path.contains("/upload_session/")
    }

    static func isRemoval(_ request: HTTPRequest) -> Bool {
        request.method == "DELETE" || request.url.path(percentEncoded: false).hasSuffix("/files/delete_v2")
    }

    static func isMove(_ request: HTTPRequest) -> Bool {
        request.method == "PATCH" || request.url.path(percentEncoded: false).hasSuffix("/files/move_v2")
    }

    // MARK: 接请求

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        let fault = gate.withLock { () -> Fault? in
            seen.append(request)
            return plan?(request)
        }
        switch fault {
        case nil: return try await pass(request)
        case .lost, .cut: throw Trouble(.offline, "断了")
        case .replyLost:
            _ = try await pass(request)
            throw Trouble(.offline, "断了")
        case .login:
            return HTTPReply(status: 200, headers: ["content-type": "text/html"], body: Data("<html><body>请登录</body></html>".utf8))
        case .halfList:
            var whole = try await pass(request)
            whole.body = Data(whole.body.prefix(whole.body.count / 2))
            return whole
        case .emptyList:
            return empty(request)
        case let .status(code):
            return HTTPReply(status: code, headers: [:])
        case let .slow(seconds, status):
            return HTTPReply(status: status, headers: ["retry-after": "\(seconds)"])
        }
    }

    private func empty(_ request: HTTPRequest) -> HTTPReply {
        let body: String
        if isOne {
            let link = (request.url.query()?.isEmpty == false) ? request.url.absoluteString : request.url.absoluteString + "?token=0"
            body = "{\"value\":[],\"@odata.deltaLink\":\(CloudJSON.quote(link))}"
        } else {
            let cursor = request.body.flatMap { CloudJSON.maybe($0)?.text("cursor") } ?? "0|1|/笔记"
            body = "{\"entries\":[],\"cursor\":\(CloudJSON.quote(cursor)),\"has_more\":false}"
        }
        return HTTPReply(status: 200, headers: [:], body: Data(body.utf8))
    }

    private func pass(_ request: HTTPRequest) async throws -> HTTPReply {
        let hostPrefix = "\(request.url.scheme ?? "https")://\(request.url.host(percentEncoded: false) ?? "")"
        let auth = request.headers.first { $0.key.lowercased() == "authorization" }?.value
        let isToken = request.url.absoluteString == Services.find(serviceID)?.token
        let path = request.url.path(percentEncoded: false)
        if !isToken, path.contains("/oauth2/"), path.hasSuffix("/token") {
            gate.withLock { recordedWrong.append("续期令牌送错了地方：\(request.url.absoluteString)") }
            return HTTPReply(status: 404, headers: [:])
        }
        if isToken, !isOffice {
            let handler = gate.withLock { clerk }
            guard let handler else { fatalError("没想到会来换令牌") }
            return handler(String(decoding: request.body ?? Data(), as: UTF8.self))
        }
        guard let door = Self.doors[hostPrefix] else {
            fatalError("去了没说好的地方：\(request.url)")
        }
        var headers = request.headers
        let expectedToken = gate.withLock { token }
        if !isOffice, let auth {
            for k in headers.keys where k.lowercased() == "authorization" { headers.removeValue(forKey: k) }
            headers["Authorization"] = auth == "Bearer \(expectedToken)" ? "Bearer T1" : "Bearer 不认"
        }
        let tail = String(request.url.absoluteString.dropFirst(hostPrefix.count))
        var forwarded = request
        forwarded.url = percentExact(home + door + tail)!
        forwarded.headers = headers
        return back(try await web.send(forwarded))
    }

    private func back(_ reply: HTTPReply) -> HTTPReply {
        guard isOne else { return reply }
        func real(_ text: String) -> String {
            text.replacing("\(home)/up/", with: "\(Self.lift)/up/")
                .replacing("\(home)/down/", with: "\(Self.fetch)/down/")
                .replacing("\(home)/site/", with: "\(Self.site)/")
                .replacing(home, with: Self.graph)
        }
        var headers = Dictionary(uniqueKeysWithValues: reply.headers.map { ($0.key.lowercased(), real($0.value)) })
        guard headers["content-type"]?.lowercased().hasPrefix("application/json") == true else {
            return HTTPReply(status: reply.status, headers: headers, body: reply.body)
        }
        headers.removeValue(forKey: "content-length")
        let replaced = real(String(decoding: reply.body, as: UTF8.self))
        return HTTPReply(status: reply.status, headers: headers, body: Data(replaced.utf8))
    }

    // MARK: 绕过 Core，当成别的程序、别的人

    @discardableResult
    private func call(_ method: String, _ urlText: String, body: Data? = nil, headers: [String: String] = [:], isMissingFine: Bool = false) throws -> Data {
        var req = URLRequest(url: percentExact(urlText)!)
        req.httpMethod = method
        req.httpBody = body
        req.setValue("Bearer T1", forHTTPHeaderField: "Authorization")
        for (k, v) in headers { req.setValue(v, forHTTPHeaderField: k) }
        let done = DispatchSemaphore(value: 0)
        let result = Box<(Data, Int)>((Data(), 0))
        URLSession.shared.dataTask(with: req) { data, response, _ in
            let code = (response as? HTTPURLResponse)?.statusCode ?? 0
            result.change { $0 = (data ?? Data(), code) }
            done.signal()
        }.resume()
        done.wait()
        let (data, code) = result.value
        if 200..<300 ~= code { return data }
        if isMissingFine { return Data() }
        throw Part.Odd(description: "\(method) \(urlText) -> \(code) \(String(decoding: data, as: UTF8.self))")
    }

    @discardableResult
    private func raw(_ method: String, _ path: String, body: Data? = nil) -> CloudJSON? {
        let data = try! call(method, home + path, body: body)
        return data.isEmpty ? nil : try! CloudJSON.read(data)
    }

    @discardableResult
    private func rawJSON(_ method: String, _ path: String, _ object: [String: Any]) -> CloudJSON? {
        let body = try! JSONSerialization.data(withJSONObject: object)
        let data = try! call(method, home + path, body: body, headers: ["Content-Type": "application/json"])
        return data.isEmpty ? nil : try! CloudJSON.read(data)
    }

    private func load(_ path: String, _ body: Data, mode: String = "overwrite") {
        _ = try! call(
            "POST",
            "\(home)/2/files/upload",
            body: body,
            headers: [
                "Content-Type": "application/octet-stream",
                "Dropbox-API-Arg": "{\"path\":\(CloudJSON.quote(path, isPlain: true)),\"mode\":\"\(mode)\"}",
            ]
        )
    }

    private func item(_ path: String, root: String? = nil) -> CloudJSON? {
        var currentID = root ?? folder
        var last: CloudJSON?
        let parts = path.split(separator: "/").map(String.init)
        if parts.isEmpty {
            let data = try! call("GET", "\(home)/v1.0/me/drive/items/\(currentID)", isMissingFine: true)
            return data.isEmpty ? nil : try? CloudJSON.read(data)
        }
        for name in parts {
            let data = try! call("GET", "\(home)/v1.0/me/drive/items/\(currentID):/\(percentEncodeAll(name))", isMissingFine: true)
            guard !data.isEmpty, let node = try? CloudJSON.read(data), let id = node.text("id") else { return nil }
            currentID = id
            last = node
        }
        return last
    }

    func about(_ path: String) -> HTTPReply {
        let parts = path.split(separator: "/").map(String.init)
        var currentID = folder
        var data = Data()
        for name in parts {
            data = try! call("GET", "\(home)/v1.0/me/drive/items/\(currentID):/\(percentEncodeAll(name))")
            currentID = try! CloudJSON.read(data).text("id")!
        }
        return back(HTTPReply(status: 200, headers: ["content-type": "application/json"], body: data))
    }

    @discardableResult
    func makeBook(_ name: String) -> String {
        rawJSON("POST", "/v1.0/me/drive/test/package", ["name": name, "parentReference": ["id": folder]])!.text("id")!
    }

    func idOf(_ path: String) -> String { item(path)!.text("id")! }

    @discardableResult
    func makeFolder(_ parentPath: String, _ name: String, isInside: Bool = true) -> String {
        let up = isInside ? enter(parentPath) : "root!1"
        return rawJSON("POST", "/v1.0/me/drive/items/\(up)/children", ["name": name, "folder": [:] as [String: Any]])!.text("id")!
    }

    private func enter(_ path: String) -> String {
        if path.isEmpty { return folder }
        return item(path)?.text("id") ?? makeFolder(Paths.folder(path), Paths.name(path))
    }

    func put(_ text: String, _ path: String) { put(Data(text.utf8), path) }

    func put(_ data: Data, _ path: String) {
        if isOne {
            _ = raw("PUT", "/v1.0/me/drive/items/\(enter(Paths.folder(path))):/\(percentEncodeAll(Paths.name(path))):/content", body: data)
        } else {
            load("/笔记/\(path)", data)
        }
    }

    func delete(_ path: String) {
        if !isOne {
            _ = rawJSON("POST", "/2/files/delete_v2", ["path": path.isEmpty ? "/笔记" : "/笔记/\(path)"])
        } else {
            let target = path.isEmpty ? folder : idOf(path)
            _ = try! call("DELETE", "\(home)/v1.0/me/drive/items/\(target)")
        }
    }

    func move(_ from: String, _ to: String, fromOutside: String? = nil, outside: String? = nil) {
        if !isOne {
            _ = rawJSON("POST", "/2/files/move_v2", ["from_path": "/笔记/\(from)", "to_path": "/笔记/\(to)"])
            return
        }
        let id = item(from, root: fromOutside)!.text("id")!
        let parent = outside ?? enter(Paths.folder(to))
        _ = rawJSON("PATCH", "/v1.0/me/drive/items/\(id)", ["name": Paths.name(to), "parentReference": ["id": parent]])
    }

    @discardableResult
    func putOutside(_ subFolder: String, _ name: String, _ text: String) -> String {
        let id = item(subFolder, root: other)?.text("id")
            ?? rawJSON("POST", "/v1.0/me/drive/items/\(other)/children", ["name": subFolder, "folder": [:] as [String: Any]])!.text("id")!
        _ = raw("PUT", "/v1.0/me/drive/items/\(id):/\(percentEncodeAll(name)):/content", body: Data(text.utf8))
        return id
    }

    func outside(_ path: String) -> String? {
        guard let id = item(path, root: other)?.text("id") else { return nil }
        let data = try! call("GET", "\(home)/v1.0/me/drive/test/data/\(id)")
        return String(decoding: data, as: UTF8.self)
    }

    func lag(_ times: Int) { _ = try! call("POST", "\(home)/lag?times=\(times)") }
    func bump() { _ = try! call("POST", "\(home)/v1.0/me/drive/test/bump") }
    func breaks(_ fault: [String: Any]) {
        _ = try! call("POST", "\(home)/fault", body: try! JSONSerialization.data(withJSONObject: fault), headers: ["Content-Type": "application/json"])
    }

    private func inside(_ id: String) -> [CloudJSON] {
        var all: [CloudJSON] = []
        var next: String? = "\(home)/v1.0/me/drive/items/\(id)/children"
        while let url = next {
            let page = try! CloudJSON.read(try! call("GET", url))
            all += try! page.list("value")
            next = page.text("@odata.nextLink")
        }
        return all
    }

    private func listed(_ kind: String) -> [CloudJSON] {
        var found: [String: CloudJSON] = [:]
        var page = rawJSON("POST", "/2/files/list_folder", ["path": "/笔记", "recursive": true])!
        while true {
            for entry in try! page.list("entries") where entry.text(".tag") == kind {
                found[entry.text("path_lower")!] = entry
            }
            if page.flag("has_more") != true { return Array(found.values) }
            page = rawJSON("POST", "/2/files/list_folder/continue", ["cursor": page.text("cursor")!])!
        }
    }

    private func everything() -> [(path: String, tag: String, read: () -> Data)] {
        var out: [(String, String, () -> Data)] = []
        if isOne {
            var queue: [(id: String, path: String)] = [(folder, "")]
            var head = 0
            while head < queue.count {
                let current = queue[head]
                head += 1
                for one in inside(current.id) {
                    let id = one.text("id")!
                    let path = Paths.join(current.path, one.text("name")!)
                    if one.get("folder") != nil || one.get("package") != nil {
                        queue.append((id, path))
                    } else if one.get("file") != nil {
                        let tag = "\(id) \(one.text("cTag") ?? one.text("eTag") ?? "")"
                        out.append((path, tag, { [self] in try! self.call("GET", "\(self.home)/v1.0/me/drive/test/data/\(id)") }))
                    }
                }
            }
            return out
        }
        for one in listed("file") {
            let full = one.text("path_display")!
            let rel = String(full.dropFirst("/笔记/".count))
            let rev = one.text("rev") ?? ""
            out.append((rel, rev, { [self] in
                try! self.call("POST", "\(self.home)/2/files/download", headers: ["Dropbox-API-Arg": "{\"path\":\(CloudJSON.quote(full, isPlain: true))}"])
            }))
        }
        return out
    }

    var all: [String: String] {
        var out: [String: String] = [:]
        for (path, tag, read) in everything() where !Skipped.hides(path: path) {
            let norm = path.precomposedStringWithCanonicalMapping
            if out[norm] != nil {
                out[norm] = "两个名字看起来一样"
            } else {
                let text: String = gate.withLock {
                    if let cached = texts[tag] { return cached }
                    let loaded = String(decoding: read(), as: UTF8.self)
                    texts[tag] = loaded
                    return loaded
                }
                out[norm] = text
            }
        }
        return out
    }

    var files: [String: Data] {
        Dictionary(uniqueKeysWithValues: everything().filter { !Skipped.hides(path: $0.path) }.map { ($0.path.precomposedStringWithCanonicalMapping, $0.read()) })
    }

    var leftovers: [String] {
        everything().map(\.path).filter { Skipped.hides(path: $0) }
    }
}

func fiveCloud(_ isOne: Bool) async throws -> (server: FakeCloud, one: Rig, two: Rig) {
    let server = FakeCloud(isOne: isOne)
    let one = Rig(server), two = Rig(server, name: "手机")
    try one.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\($0).md", words($0 * 10..<$0 * 10 + 6)) }))
    try await one.fine()
    try await two.fine()
    server.forgetRequests()
    return (server, one, two)
}

func sameCloud(_ server: FakeCloud, _ devices: Rig..., at: SourceLocation = #_sourceLocation) {
    let remoteAll = server.all
    for device in devices {
        let localAll = Dictionary(uniqueKeysWithValues: device.disk.all().map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) })
        #expect(localAll == remoteAll, sourceLocation: at)
    }
    #expect(server.wrong.isEmpty, "令牌泄露或送错：\(server.wrong)", sourceLocation: at)
    #expect(server.leftovers.isEmpty, "留下了临时文件：\(server.leftovers)", sourceLocation: at)
}
#endif
