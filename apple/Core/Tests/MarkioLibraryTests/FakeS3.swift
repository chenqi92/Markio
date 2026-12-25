import Foundation
@testable import MarkioLibrary

/// 进程里的 S3。每个请求都照收到的样子重新算一遍签名，写法有一点不一致就不认。
final class FakeS3: Transport, @unchecked Sendable {
    struct Manner: Sendable {
        var guardsPut = true
        var guardsDelete = true
        var tellsTag = true
        /// 一页最多几条，逼着人翻页。
        var page = 4
        /// 桶名只能放在主机名里。
        var isHostOnly = false
    }

    struct File: Sendable {
        var data: Data
        var version: Int
        var modified: Date
    }

    static let endpoint = URL(string: "https://s3.example")!
    static let bucket = "bi-ji"

    private let lock = NSRecursiveLock()
    private var stored: [String: File] = [:]
    private var next = 0
    private var plan: (@Sendable (HTTPRequest) -> Fault?)?
    private var seen: [HTTPRequest] = []
    private var time: (@Sendable () -> Date)?
    let prefix: String
    var manner: Manner
    var secret = "钥匙"

    init(_ manner: Manner = Manner(), prefix: String = "笔记/a+b &", now: (@Sendable () -> Date)? = nil) {
        (self.manner, self.prefix, time) = (manner, prefix, now)
    }

    func remote(over transport: any Transport) -> any Remote { remote(transport) }

    func remote(_ transport: (any Transport)? = nil, bucket: String = FakeS3.bucket, endpoint: URL = FakeS3.endpoint) -> S3 {
        S3(endpoint: endpoint, region: "cn-north-1", bucket: bucket, prefix: prefix, keyID: "AKIDEXAMPLE", secret: "钥匙", transport: transport ?? self)
    }

    func fail(_ plan: (@Sendable (HTTPRequest) -> Fault?)?) { lock.withLock { self.plan = plan } }

    var requests: [HTTPRequest] { lock.withLock { seen } }

    /// 看得见的文件，不带前面那一段。
    var all: [String: String] {
        lock.withLock {
            Dictionary(uniqueKeysWithValues: stored.compactMap { key, file in
                key.hasPrefix(prefix + "/") && !Paths.name(key).hasPrefix(".") ? (String(key.dropFirst(prefix.count + 1)), String(decoding: file.data, as: UTF8.self)) : nil
            })
        }
    }

    func put(_ text: String, _ path: String) { lock.withLock { store(Data(text.utf8), prefix + "/" + path) } }
    func delete(_ path: String) { lock.withLock { _ = stored.removeValue(forKey: prefix + "/" + path) } }
    /// 桶里别人的东西。
    func putOutside(_ text: String, _ key: String) { lock.withLock { store(Data(text.utf8), key) } }

    private func store(_ data: Data, _ key: String) {
        next += 1
        stored[key] = File(data: data, version: next, modified: time?() ?? .now)
    }

    static func isList(_ request: HTTPRequest) -> Bool { request.method == "GET" && request.url.query()?.contains("list-type=2") == true }

    // MARK: 接请求

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        let fault = lock.withLock {
            seen.append(request)
            return plan?(request)
        }
        await Task.yield()
        return try lock.withLock {
            switch fault {
            // 对面整个收好才算数，断在半路就是没写。
            case .lost, .cut: throw Trouble(.offline, "断了")
            case .login: return HTTPReply(status: 200, headers: ["content-type": "text/html"], body: Data("<html><body>请登录</body></html>".utf8))
            case let .status(code): return HTTPReply(status: code, headers: [:])
            case .halfList where Self.isList(request):
                let whole = answer(request)
                return HTTPReply(status: whole.status, headers: whole.headers, body: whole.body.prefix(whole.body.count * 2 / 3))
            case .emptyList where Self.isList(request): return page([], [], prefix + "/", nil, 0)
            case .replyLost:
                _ = answer(request)
                throw Trouble(.offline, "断了")
            default: return answer(request)
            }
        }
    }

    private func reply(_ status: Int, _ headers: [String: String] = [:], _ body: Data = Data()) -> HTTPReply {
        var headers = headers
        headers["date"] = HTTPDate.write(time?() ?? .now)
        if headers["content-length"] == nil { headers["content-length"] = "\(body.count)" }
        return HTTPReply(status: status, headers: headers, body: body)
    }

    private func refuse(_ status: Int, _ code: String) -> HTTPReply { reply(status, [:], Data("<?xml version=\"1.0\"?><Error><Code>\(code)</Code></Error>".utf8)) }

    private func answer(_ request: HTTPRequest) -> HTTPReply {
        guard let parts = URLComponents(url: request.url, resolvingAgainstBaseURL: true), isSigned(request, parts) else {
            return refuse(403, "SignatureDoesNotMatch")
        }
        let isHostStyle = parts.host?.hasPrefix(Self.bucket + ".") == true
        if manner.isHostOnly, !isHostStyle { return refuse(400, "InvalidRequest") }
        let path = parts.percentEncodedPath.dropFirst()
        let bucket = isHostStyle ? Self.bucket : String(path.prefix { $0 != "/" })
        guard bucket == Self.bucket else { return refuse(404, "NoSuchBucket") }
        guard let key = (isHostStyle ? path : path.dropFirst(bucket.count + 1)).removingPercentEncoding else { return refuse(400, "InvalidURI") }
        if Self.isList(request) { return list(parts) }
        let file = stored[key], tag = file.map { "\"\($0.version)-\($0.data.count)\"" }
        var about = ["last-modified": file.map { HTTPDate.write($0.modified) } ?? ""]
        about["etag"] = tag
        switch request.method {
        case "HEAD":
            guard let file else { return reply(404) }
            about["content-length"] = "\(file.data.count)"
            return reply(200, about)
        case "GET": return file.map { reply(200, about, $0.data) } ?? refuse(404, "NoSuchKey")
        case "PUT":
            if manner.guardsPut {
                if let wanted = request.header("If-Match"), wanted != tag { return refuse(tag == nil ? 404 : 412, tag == nil ? "NoSuchKey" : "PreconditionFailed") }
                if request.header("If-None-Match") != nil, tag != nil { return refuse(412, "PreconditionFailed") }
            }
            store(request.body ?? Data(), key)
            let fresh = stored[key]!
            return reply(200, manner.tellsTag ? ["etag": "\"\(fresh.version)-\(fresh.data.count)\""] : [:])
        case "DELETE":
            if manner.guardsDelete, let wanted = request.header("If-Match"), tag != nil, wanted != tag { return refuse(412, "PreconditionFailed") }
            stored[key] = nil
            return reply(204)
        default: return refuse(405, "MethodNotAllowed")
        }
    }

    private func isSigned(_ request: HTTPRequest, _ parts: URLComponents) -> Bool {
        guard let text = request.header("Authorization"), let match = text.wholeMatch(of: /AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE\/((\d{8})\/(.*?)\/s3\/aws4_request), SignedHeaders=(.*?), Signature=([0-9a-f]{64})/),
              let time = request.header("X-Amz-Date"), let hash = request.header("X-Amz-Content-Sha256"), hash == Digest.hex(request.body ?? Data())
        else { return false }
        let names = match.4.split(separator: ";").map(String.init)
        guard names.contains("host"), names == names.sorted() else { return false }
        let host = request.header("Host") ?? parts.host.map { $0 + (parts.port.map { ":\($0)" } ?? "") }
        let lines = names.map { "\($0):\($0 == "host" ? host ?? "" : request.header($0) ?? "")\n" }.joined()
        let query = (parts.percentEncodedQuery ?? "").split(separator: "&").sorted().joined(separator: "&")
        let whole = [request.method, parts.percentEncodedPath, query, lines, String(match.4), hash].joined(separator: "\n")
        let key = [String(match.2), String(match.3), "s3", "aws4_request"].reduce(Array("AWS4\(secret)".utf8)) { Digest.hmac($0, $1) }
        return Digest.hex(Digest.hmac(key, "AWS4-HMAC-SHA256\n\(time)\n\(match.1)\n\(Digest.hex(Data(whole.utf8)))")) == match.5
    }

    private func list(_ parts: URLComponents) -> HTTPReply {
        let asked = Dictionary((parts.queryItems ?? []).map { ($0.name, $0.value ?? "") }) { $1 }
        let askedPrefix = asked["prefix"] ?? ""
        let delimiter = asked["delimiter"] ?? ""
        var fileKeys = [String]()
        var folderSet = Set<String>()
        for key in stored.keys where key.hasPrefix(askedPrefix) {
            let tail = key.dropFirst(askedPrefix.count)
            if delimiter == "/", let slash = tail.firstIndex(of: "/") {
                let sub = askedPrefix + String(tail[...slash])
                folderSet.insert(sub)
            } else {
                fileKeys.append(key)
            }
        }
        let sortedFiles = fileKeys.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
        let sortedFolders = folderSet.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
        let total = sortedFiles.count + sortedFolders.count
        let from = asked["continuation-token"].flatMap { Int($0.dropFirst(3)) } ?? 0
        let fileSlice: [String]
        let folderSlice: [String]
        if from < sortedFiles.count {
            fileSlice = Array(sortedFiles.dropFirst(from).prefix(manner.page))
            let rem = manner.page - fileSlice.count
            folderSlice = rem > 0 ? Array(sortedFolders.prefix(rem)) : []
        } else {
            fileSlice = []
            folderSlice = Array(sortedFolders.dropFirst(from - sortedFiles.count).prefix(manner.page))
        }
        let count = fileSlice.count + folderSlice.count
        return page(fileSlice, folderSlice, askedPrefix, from + count < total ? "页/=\(from + count)" : nil, count)
    }

    /// 名字照要求编过码，空格写成加号。
    private func page(_ keys: [String], _ folders: [String], _ askedPrefix: String, _ token: String?, _ count: Int) -> HTTPReply {
        let plain = { (text: String) in encoded(text).replacingOccurrences(of: "%20", with: "+") }
        let items = keys.map { key in
            let file = stored[key]!, time = file.modified.formatted(Date.ISO8601FormatStyle(includingFractionalSeconds: true))
            return "<Contents><Key>\(plain(key))</Key><LastModified>\(time)</LastModified><ETag>&quot;\(file.version)-\(file.data.count)&quot;</ETag><Size>\(file.data.count)</Size></Contents>"
        }
        let common = folders.map { "<CommonPrefixes><Prefix>\(plain($0))</Prefix></CommonPrefixes>" }
        let more = token.map { "<NextContinuationToken>\($0)</NextContinuationToken>" } ?? ""
        let xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/"><Name>\(Self.bucket)</Name><Prefix>\(plain(askedPrefix))</Prefix>\
        <KeyCount>\(count)</KeyCount><EncodingType>url</EncodingType><IsTruncated>\(token != nil)</IsTruncated>\(more)\(items.joined())\(common.joined())</ListBucketResult>
        """
        return reply(200, ["content-type": "application/xml"], Data(xml.utf8))
    }
}

extension HTTPRequest {
    func header(_ name: String) -> String? { headers.first { $0.key.lowercased() == name.lowercased() }?.value }
}
