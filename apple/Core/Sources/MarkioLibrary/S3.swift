import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

/// S3 和照着它做的那些：MinIO、R2、阿里云、腾讯云。
final class S3: Remote, Browsing {
    let identity: String
    private let endpoint: URL, region: String, bucket: String, prefix: String, folderPrefix: String, keyID: String, secret: String
    private let transport: any Transport
    private let state = NSLock()
    /// 桶名放在主机名里，还是放在路径里。有的只认前一种。
    nonisolated(unsafe) private var isHostStyle: Bool
    /// 这台设备的钟和对面差多少秒。差太多对面不认签名。
    nonisolated(unsafe) private var skew: TimeInterval = 0

    init(endpoint: URL, region: String, bucket: String, prefix: String, keyID: String, secret: String, transport: any Transport) {
        let folder = prefix.split(separator: "/").joined(separator: "/")
        self.folderPrefix = folder
        (self.endpoint, self.region, self.bucket, self.keyID, self.secret) = (endpoint, region.isEmpty ? "us-east-1" : region, bucket, keyID, secret)
        (self.prefix, self.transport) = (folder.isEmpty ? "" : folder + "/", transport)
        isHostStyle = endpoint.host()?.hasPrefix(bucket + ".") == true
        identity = "s3|\(endpoint.absoluteString)|\(bucket)|\(self.prefix)|\(keyID)"
    }

    // MARK: 请求

    private func send(
        _ method: String, _ key: String, query: [(String, String)] = [], _ headers: [String: String] = [:], body: Data? = nil
    ) async throws -> HTTPReply {
        for _ in 0..<3 {
            let (host, skew) = state.withLock { (isHostStyle, self.skew) }
            let request = try signed(method, key, query, headers, body, host, Date.now + skew)
            let reply = try await transport.send(request)
            guard !reply.isDone, let code = Self.code(reply) else { return reply }
            if code == "RequestTimeTooSkewed", let there = reply.headers["date"].flatMap(HTTPDate.read) {
                state.withLock { self.skew = there.timeIntervalSinceNow }
            } else if !host, code.contains("Domain") || code.contains("PathStyle") {
                state.withLock { isHostStyle = true }
            } else {
                return reply
            }
        }
        throw Trouble(.badServer, "服务器一直不认这个地址")
    }

    func signed(
        _ method: String, _ key: String, _ query: [(String, String)], _ headers: [String: String], _ body: Data?, _ isHostStyle: Bool, _ now: Date
    ) throws -> HTTPRequest {
        var host = endpoint.host() ?? ""
        if isHostStyle, !host.hasPrefix(bucket + ".") { host = bucket + "." + host }
        if let port = endpoint.port { host += ":\(port)" }
        let path = (isHostStyle ? "/" : "/\(encoded(bucket))/") + encoded(key)
        let tail = query.map { (encodedAll($0), encodedAll($1)) }.sorted { $0 < $1 }.map { "\($0)=\($1)" }.joined(separator: "&")
        guard let url = URL(string: "\(endpoint.scheme ?? "https")://\(host)\(path)\(tail.isEmpty ? "" : "?" + tail)") else {
            throw Trouble(.badServer, "S3 的地址不对")
        }
        let (day, clock) = Calendar.utc.digits(now)
        let time = "\(day)T\(clock)Z"
        let hash = Digest.hex(body ?? Data())
        var all = ["host": host, "x-amz-content-sha256": hash, "x-amz-date": time]
        for (name, value) in headers { all[name.lowercased()] = value }
        let names = all.keys.sorted(), signedNames = names.joined(separator: ";")
        let lines = names.map { "\($0):\(all[$0]!)\n" }.joined()
        let canonical = [method, path, tail, lines, signedNames, hash].joined(separator: "\n")
        let scope = "\(day)/\(region)/s3/aws4_request"
        let what = "AWS4-HMAC-SHA256\n\(time)\n\(scope)\n\(Digest.hex(Data(canonical.utf8)))"
        let key = [day, region, "s3", "aws4_request"].reduce(Array("AWS4\(secret)".utf8)) { Digest.hmac($0, $1) }
        all["authorization"] = "AWS4-HMAC-SHA256 Credential=\(keyID)/\(scope), SignedHeaders=\(signedNames), Signature=\(Digest.hex(Digest.hmac(key, what)))"
        all["host"] = nil
        all["accept-encoding"] = "identity"
        return HTTPRequest(method: method, url: url, headers: all, body: body)
    }

    private func encodedAll(_ text: String) -> String { encoded(text).replacingOccurrences(of: "/", with: "%2F") }

    private static func code(_ reply: HTTPReply) -> String? {
        let text = String(decoding: reply.body.prefix(4_096), as: UTF8.self)
        guard let start = text.range(of: "<Code>"), let end = text.range(of: "</Code>"), start.upperBound <= end.lowerBound else { return nil }
        return String(text[start.upperBound..<end.lowerBound])
    }

    private func refusal(_ reply: HTTPReply, _ doing: String) -> any Error {
        switch Self.code(reply) {
        case "InvalidAccessKeyId", "SignatureDoesNotMatch", "InvalidSecurity", "ExpiredToken":
            Refused.no(Trouble(.badCredentials, "访问密钥不对"))
        case "NoSuchBucket": Refused.no(Trouble(.notFound, "没有叫“\(bucket)”的桶"))
        case "PermanentRedirect", "AuthorizationHeaderMalformed", "TemporaryRedirect":
            Refused.no(Trouble(.badServer, "桶不在这个区域，看看地址和区域填得对不对"))
        // 两台设备同时带着条件写，对面让后到的重来。
        case "ConditionalRequestConflict", "PreconditionFailed": Refused.changed
        default: 300..<400 ~= reply.status ? Trouble(.badServer, "服务器让转到别处去，没有跟过去") : reply.refusal(doing)
        }
    }

    /// 两边的引号写法不一样，统一成带引号的。
    private static func version(_ tag: String?, _ size: Int, _ modified: Date?) -> RemoteVersion {
        let bare = tag?.trimmingCharacters(in: CharacterSet(charactersIn: "\"")) ?? ""
        return RemoteVersion(tag: bare.isEmpty ? nil : "\"\(bare)\"", size: size, modified: modified, isSettled: !bare.isEmpty)
    }

    private static func version(_ reply: HTTPReply, size: Int?) -> RemoteVersion {
        version(reply.headers["etag"], size ?? reply.headers["content-length"].flatMap { Int($0) } ?? -1, reply.headers["last-modified"].flatMap(HTTPDate.read))
    }

    // MARK: 看

    func list() async throws -> RemoteListing {
        var (out, token, seen) = (RemoteListing(), String?.none, Set<String>())
        repeat {
            var query = [("list-type", "2"), ("encoding-type", "url"), ("max-keys", "1000"), ("prefix", prefix)]
            if let token { query.append(("continuation-token", token)) }
            let reply = try await send("GET", "", query: query)
            guard reply.status == 200 else {
                let error = refusal(reply, "打开这个桶")
                throw (error as? Refused)?.trouble ?? error
            }
            guard let page = Page.read(reply.body), page.isWhole(bucket: bucket, prefix: prefix) else {
                throw Trouble(.badServer, "服务器给的文件列表不完整")
            }
            for item in page.items {
                let path = String(item.key.dropFirst(prefix.count))
                // `/` 结尾的是假装的文件夹。
                guard item.key.hasPrefix(prefix), !path.hasSuffix("/"), !path.isEmpty else { continue }
                if Skipped.hides(path: path) { continue }
                if (try? Paths.check(path)) == nil {
                    out.unseen[path] = "“\(path)”这个名字放不进文件夹"
                    continue
                }
                out.files.append(RemoteFile(path: path, version: Self.version(item.tag, item.size, item.modified)))
            }
            token = page.next
            // 同一页翻来翻去，永远列不完。
            if let token, !seen.insert(token).inserted { throw Trouble(.badServer, "服务器给的文件列表翻不完") }
        } while token != nil
        return out
    }

    func look(_ path: String) async throws -> RemoteVersion? {
        let reply = try await send("HEAD", prefix + path)
        if reply.status == 404 { return nil }
        guard reply.status == 200 else { throw refusal(reply, "看“\(path)”") }
        return Self.version(reply, size: nil)
    }

    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        let reply = try await send("GET", prefix + path)
        guard reply.status == 200 else {
            throw reply.isDone ? Trouble(.badServer, "取“\(path)”：服务器给的不是整个文件") : refusal(reply, "取“\(path)”")
        }
        let version = Self.version(reply, size: reply.body.count), size = reply.body.count
        let promised = reply.headers["content-length"].flatMap { Int($0) }, short = Trouble(.badServer, "取“\(path)”：没有收全，下次再取")
        guard promised == nil || promised == size else { throw short }
        // 登录页的状态也是 200，可是没有标记，收下就会并进正文里。
        guard let tag = version.tag else { throw Trouble(.badServer, "取“\(path)”：服务器给的不像是这个文件") }
        if let listed, listed.tag == tag {
            guard listed.size < 0 || listed.size == size else { throw short }
            return (reply.body, listed)
        }
        // 和目录里说的不一样，再问一遍才算。
        guard let now = try await look(path), now.tag == tag else { throw Refused.changed }
        guard now.size < 0 || now.size == size else { throw short }
        return (reply.body, now)
    }

    // MARK: 写

    func write(_ data: Data, to path: String, over old: RemoteVersion?, _ traits: RemoteTraits) async throws -> RemoteVersion {
        var headers = ["content-type": Paths.isDoc(path) ? "text/markdown; charset=utf-8" : "application/octet-stream"]
        if traits.guards(old) {
            headers[old == nil ? "if-none-match" : "if-match"] = old?.condition ?? "*"
        } else {
            let now = try await look(path)
            guard now.map({ old?.same(as: $0) == true }) ?? (old == nil) else { throw Refused.changed }
        }
        let reply = try await send("PUT", prefix + path, headers, body: data)
        guard reply.isDone else { throw refusal(reply, "存“\(path)”") }
        // 整个收好才换上去，所以给的标记就是这一份的。
        if traits.tellsTag, reply.headers["etag"] != nil { return Self.version(reply, size: data.count) }
        guard let (now, version) = try? await read(path, listed: nil), now == data else { return .unknown }
        return version
    }

    func remove(_ path: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws {
        var headers = [String: String]()
        if traits.guardsRemoval, let tag = version.condition {
            headers["if-match"] = tag
        } else {
            guard let now = try await look(path) else { return }
            guard version.same(as: now) else { throw Refused.changed }
        }
        let reply = try await send("DELETE", prefix + path, headers)
        guard reply.isDone || reply.status == 404 else { throw refusal(reply, "删“\(path)”") }
    }

    /// S3 没有换名字这回事，引擎会先写新的再删旧的。
    @discardableResult
    func move(_: String, to _: String, _: RemoteVersion, _: RemoteTraits) async throws -> RemoteVersion {
        throw Refused.no(Trouble(.other, "S3 不能直接换名字"))
    }

    // MARK: 连上之前挑文件夹

    func folders() async throws -> [CloudFolder] {
        try await styled {
            var (all, seen, token) = ([String](), Set<String>(), String?.none)
            repeat {
                var query = [("list-type", "2"), ("encoding-type", "url"), ("max-keys", "1000"), ("prefix", prefix), ("delimiter", "/")]
                if let token { query.append(("continuation-token", token)) }
                let reply = try await send("GET", "", query: query)
                guard reply.status == 200 else {
                    let err = refusal(reply, "看有哪些文件夹")
                    throw (err as? Refused)?.trouble ?? err
                }
                guard let page = Page.read(reply.body), page.isWhole(bucket: bucket, prefix: prefix) else {
                    throw Trouble(.badServer, "服务器给的文件列表不完整")
                }
                for one in page.prefixes where one.hasPrefix(prefix) {
                    let tail = String(one.dropFirst(prefix.count)).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
                    if !tail.isEmpty, !Skipped.hides(tail) { all.append(tail) }
                }
                token = page.next
                if let token, !seen.insert(token).inserted { throw Trouble(.badServer, "服务器给的文件列表翻不完") }
            } while token != nil
            return Array(Set(all)).sorted(by: Paths.precedes).map { CloudFolder(name: $0, origin: inside($0)) }
        }
    }

    func makeFolder(_ name: String) async throws -> CloudFolder {
        if name.isEmpty || name.contains("/") || (try? Paths.check(name)) == nil {
            throw Trouble(.invalidName, name.isEmpty ? "要有个名字" : "“\(name)”不能当文件夹的名字")
        }
        if (try await folders()).contains(where: { Paths.same($0.name, name) }) {
            throw Trouble(.exists, "已经有“\(name)”了")
        }
        let reply = try await send("PUT", "\(prefix)\(name)/", body: Data())
        guard reply.isDone else {
            let err = refusal(reply, "新建文件夹“\(name)”")
            throw (err as? Refused)?.trouble ?? err
        }
        return CloudFolder(name: name, origin: inside(name))
    }

    private func inside(_ name: String) -> Place.Origin {
        .s3(endpoint: endpoint, region: region, bucket: bucket, prefix: Paths.join(folderPrefix, name), keyID: keyID)
    }

    // MARK: 试

    func probe(writing: Bool) async throws -> RemoteTraits {
        _ = try await styled { try await list() }
        guard writing else { return RemoteTraits(isHostStyle: state.withLock { isHostStyle }) }
        return try await Answer.agreed(where: { $0.guardsWrites && $0.guardsRemoval && $0.tellsTag }) {
            let key = prefix + ".markio-tmp-" + UUID().uuidString
            do {
                var traits = try await trial(key)
                traits.isHostStyle = state.withLock { isHostStyle }
                _ = try? await send("DELETE", key)
                return traits
            } catch {
                _ = try? await send("DELETE", key)
                throw (error as? Refused)?.trouble ?? error
            }
        }
    }

    private func styled<T>(_ work: () async throws -> T) async throws -> T {
        do {
            return try await work()
        } catch let first as Trouble where !first.isAway && first.code != .badCredentials && first.code != .untrusted {
            guard !state.withLock({ isHostStyle }) else { throw first }
            state.withLock { isHostStyle = true }
            do { return try await work() } catch {
                state.withLock { isHostStyle = false }
                throw first
            }
        }
    }

    func recall(_ traits: RemoteTraits) {
        if traits.isHostStyle { state.withLock { isHostStyle = true } }
    }

    private func trial(_ key: String) async throws -> RemoteTraits {
        let (one, two, wrong) = (Data("1".utf8), Data("22".utf8), "\"00000000000000000000000000000000\"")
        let ask = { [self] (method: String, headers: [String: String], body: Data?) in
            try await Answer.settled { try await send(method, key, headers, body: body) }
        }
        let holds = { (data: Data) in try await Answer.holds(ask("GET", [:], nil), data, of: [one, two]) }
        var traits = RemoteTraits()
        let first = try await ask("PUT", [:], one)
        guard first.isDone else { throw refusal(first, "试着写一个文件") }
        guard try await holds(one), let tag = try Self.version(await ask("HEAD", [:], nil), size: 1).tag else { throw Answer.unreadable }
        traits.tellsTag = Self.version(first, size: 1).tag == tag
        guard try await Answer(ask("PUT", ["if-match": wrong], two)) == .refused, try await Answer(ask("PUT", ["if-none-match": "*"], two)) == .refused,
              try await holds(one)
        else { return traits }
        let isAllowed = try await Answer(ask("PUT", ["if-match": tag], two)) == .done
        traits.guardsWrites = try await holds(two) && isAllowed
        let isRefused = try await Answer(ask("DELETE", ["if-match": wrong], nil)) == .refused
        traits.guardsRemoval = try await holds(two) && isRefused
        return traits
    }
}

/// 列目录的一页。
private struct Page {
    struct Item {
        var key = "", tag: String?, size = -1, modified: Date?
    }

    var items: [Item] = []
    var fields: [String: String] = [:]
    var prefixes: [String] = []
    var folders: Int { prefixes.count }

    var next: String? { fields["IsTruncated"] == "true" ? fields["NextContinuationToken"] : nil }

    /// 问的就是这个桶、这个位置，而且一条不少。
    func isWhole(bucket: String, prefix: String) -> Bool {
        let isEncoded = fields["EncodingType"] == "url"
        let there = fields["Prefix"].map { isEncoded ? Self.plain($0) : $0 } ?? ""
        guard fields["Name"] ?? bucket == bucket, there == prefix, items.allSatisfy({ !$0.key.isEmpty && $0.size >= 0 }) else { return false }
        if let count = fields["KeyCount"].flatMap({ Int($0) }), count != items.count + folders { return false }
        switch fields["IsTruncated"] {
        case "true": return fields["NextContinuationToken"]?.isEmpty == false
        case "false": return true
        default: return false
        }
    }

    static func read(_ body: Data) -> Page? {
        let reader = Reader()
        guard XMLReading.run(body, reader), reader.isAnswer, reader.isWhole else { return nil }
        if reader.page.fields["EncodingType"] == "url" {
            for at in reader.page.items.indices { reader.page.items[at].key = plain(reader.page.items[at].key) }
            for at in reader.page.prefixes.indices { reader.page.prefixes[at] = plain(reader.page.prefixes[at]) }
        }
        return reader.page
    }

    /// 这里的编码把空格写成加号。
    private static func plain(_ text: String) -> String {
        text.replacingOccurrences(of: "+", with: " ").removingPercentEncoding ?? text
    }

    private final class Reader: NSObject, XMLParserDelegate {
        var page = Page()
        var isAnswer = false
        var isWhole = false
        private var path: [String] = [], text = "", item = Item()
        private static let dates = Date.ISO8601FormatStyle(includingFractionalSeconds: true)

        func parser(_: XMLParser, didStartElement name: String, namespaceURI _: String?, qualifiedName _: String?, attributes _: [String: String] = [:]) {
            if path.isEmpty { isAnswer = name == "ListBucketResult" }
            path.append(name)
            text = ""
            if name == "Contents" { item = Item() }
        }

        func parser(_: XMLParser, foundCharacters more: String) { text += more }

        func parser(_: XMLParser, didEndElement _: String, namespaceURI _: String?, qualifiedName _: String?) {
            let (name, parent) = (path.removeLast(), path.last)
            isWhole = path.isEmpty
            switch (name, parent) {
            case ("Key", "Contents"): item.key = text
            case ("ETag", "Contents"): item.tag = text
            case ("Size", "Contents"): item.size = Int(text) ?? -1
            case ("LastModified", "Contents"): item.modified = (try? Self.dates.parse(text)) ?? (try? Date.ISO8601FormatStyle().parse(text))
            case ("Contents", _): page.items.append(item)
            case ("Prefix", "CommonPrefixes"): page.prefixes.append(text)
            case (_, "ListBucketResult"): page.fields[name] = text
            default: break
            }
            text = ""
        }
    }
}
