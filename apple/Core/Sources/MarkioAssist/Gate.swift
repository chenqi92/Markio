import Foundation
import MarkioLibrary

/// 给本机别的 AI 软件查笔记的口子，照 MCP 官方文档 2026-07-28 版写，也听得懂先要握手的那几版。只看不改。
///
/// 每个请求自己说清楚要什么，这里不记前面说过什么。监听端口的事不在这里，见 `Hall`。
public struct Gate: Sendable {
    /// 现在的版本，和还要先握手的那几版，新的在前。
    static let modern = "2026-07-28", legacy = ["2025-11-25", "2025-06-18", "2025-03-26"]
    public static let path = "/mcp"
    /// 一分钟最多做这么多件。
    static let most = 240

    private let tools: [Tool]
    private let token: String
    private let version: String
    private let desk: @Sendable () -> any ToolDesk
    private let recent = Locked<[Date]>([])

    /// 每件事都用一张新的桌子，读过多少各算各的。
    public init(_ library: Library, _ catalogue: Catalogue, token: String, version: String) {
        self.init(catalogue.tools, token: token, version: version) { NoteDesk(library, canWrite: false) }
    }

    init(_ tools: [Tool], token: String, version: String, desk: @escaping @Sendable () -> any ToolDesk) {
        (self.tools, self.token, self.version, self.desk) = (tools.filter { !$0.writes }, token, version, desk)
    }

    /// 一个随机的令牌。
    public static func token() -> String {
        var dice = SystemRandomNumberGenerator()
        return (0..<4).map { _ in String(format: "%016llx", dice.next() as UInt64) }.joined()
    }

    /// 拷给别的软件的那一段配置。
    public static func setup(port: Int, token: String) -> String {
        """
        {
          "mcpServers": {
            "markio": {
              "type": "http",
              "url": "http://127.0.0.1:\(port)\(path)",
              "headers": { "Authorization": "Bearer \(token)" }
            }
          }
        }
        """
    }

    // MARK: 放不放进来

    public func answer(_ request: Request) async -> Answer {
        // 网页把域名指到本机也进不来：说的是哪台机器、从哪个网页来的，都要是本机。
        guard let host = request["host"], Self.isHere(host) else { return Answer(403) }
        if let origin = request["origin"], !(URLComponents(string: origin)?.host.map(Self.isHere) ?? false) { return Answer(403) }
        guard request.path.split(separator: "?").first.map(String.init) == Self.path else { return Answer(404) }
        guard isKnown(request["authorization"]) else { return Answer(401, headers: ["WWW-Authenticate": "Bearer"]) }
        guard request.method == "POST" else { return Answer(405, headers: ["Allow": "POST"]) }
        guard let body = JSON(request.body) else { return Answer(400, Self.error(nil, -32700, "Parse error")) }
        guard body["jsonrpc"]?.string == "2.0", let method = body["method"]?.string else {
            // 老的几版里，对面也会回话。这里从来不问，收下就行。
            return body["jsonrpc"]?.string == "2.0" && (body["result"] ?? body["error"]) != nil ? Answer(202) : Answer(400, Self.error(nil, -32600, "Invalid request"))
        }
        guard let id = body["id"] else { return Answer(202) }
        guard id.string != nil || id.int != nil else { return Answer(400, Self.error(nil, -32600, "Invalid request")) }
        return await answer(method, id, body["params"] ?? [:], request)
    }

    private static func isHere(_ host: String) -> Bool {
        let name = host.lowercased().split(separator: ":", omittingEmptySubsequences: false).first.map(String.init) ?? ""
        return name == "127.0.0.1" || name == "localhost"
    }

    /// 比多久都一样，猜不出对了几个字。
    private func isKnown(_ said: String?) -> Bool {
        guard let said, said.lowercased().hasPrefix("bearer ") else { return false }
        let (given, own) = (Array(said.dropFirst(7).utf8), Array(token.utf8))
        guard given.count == own.count, !own.isEmpty else { return false }
        return zip(given, own).reduce(UInt8(0)) { $0 | ($1.0 ^ $1.1) } == 0
    }

    // MARK: 说的是哪一版

    private static let meta = "io.modelcontextprotocol/"

    private func answer(_ method: String, _ id: JSON, _ params: JSON, _ request: Request) async -> Answer {
        let said = params["_meta"]?[Self.meta + "protocolVersion"]?.string, header = request["mcp-protocol-version"]
        let isOld = said.map(Self.legacy.contains) ?? (method == "initialize" || header == nil || Self.legacy.contains(header!))
        if isOld { return await old(method, id, params) }
        guard let said else {
            return header == Self.modern ? Answer(400, Self.error(id, -32602, "Missing _meta \(Self.meta)protocolVersion")) : unsupported(id, header ?? "")
        }
        guard let header else { return mismatch(id, "MCP-Protocol-Version header is missing") }
        guard header == said else { return mismatch(id, "MCP-Protocol-Version header does not match the body") }
        guard said == Self.modern else { return unsupported(id, said) }
        guard request["mcp-method"] == method else { return mismatch(id, "Mcp-Method header does not match the body") }
        if method == "tools/call", Self.decoded(request["mcp-name"]) != params["name"]?.string { return mismatch(id, "Mcp-Name header does not match the body") }
        guard params["_meta"]?[Self.meta + "clientCapabilities"]?.fields != nil else { return Answer(400, Self.error(id, -32602, "Missing _meta \(Self.meta)clientCapabilities")) }
        switch method {
        case "server/discover":
            return done(id, ["supportedVersions": .list(([Self.modern] + Self.legacy).map(JSON.text)), "capabilities": ["tools": [:]], "instructions": .text(Self.about), "ttlMs": 3_600_000, "cacheScope": "private"])
        case "tools/list": return done(id, ["tools": listed, "ttlMs": 3_600_000, "cacheScope": "private"])
        case "tools/call": return await call(id, params) { done(id, $0) }
        case "subscriptions/listen":
            // 没有什么会变的好通知：先应一声，再好好收尾。
            let own: JSON = [Self.meta + "subscriptionId": id]
            let hello: JSON = ["jsonrpc": "2.0", "method": "notifications/subscriptions/acknowledged", "params": ["_meta": own, "notifications": [:]]]
            let bye: JSON = ["jsonrpc": "2.0", "id": id, "result": ["resultType": "complete", "_meta": own]]
            return Answer(200, Data([hello, bye].map { "data: \($0.written)\n\n" }.joined().utf8), headers: ["Content-Type": "text/event-stream", "Cache-Control": "no-cache"])
        default: return Answer(404, Self.error(id, -32601, "Method not found"))
        }
    }

    /// 要先握手的那几版。不发会话编号，每句话照样各是各的。
    private func old(_ method: String, _ id: JSON, _ params: JSON) async -> Answer {
        func done(_ result: JSON) -> Answer { Answer(200, ["jsonrpc": "2.0", "id": id, "result": result]) }
        switch method {
        case "initialize":
            let wanted = params["protocolVersion"]?.string ?? ""
            return done(["protocolVersion": .text(Self.legacy.contains(wanted) ? wanted : Self.legacy[0]), "capabilities": ["tools": [:]], "serverInfo": name, "instructions": .text(Self.about)])
        case "ping": return done([:])
        case "tools/list": return done(["tools": listed])
        case "tools/call": return await call(id, params) { done(.fields($0)) }
        default: return Answer(200, Self.error(id, -32601, "Method not found"))
        }
    }

    // MARK: 做

    private static let about = "只读地查 Markio 里的笔记。先用 search_notes 找，再用 read_note 读全文。"
    private var name: JSON { ["name": "Markio", "version": .text(version)] }

    private var listed: JSON {
        .list(tools.map { ["name": .text($0.name), "description": .text($0.description), "inputSchema": $0.input, "annotations": ["readOnlyHint": true, "openWorldHint": false]] })
    }

    private func call(_ id: JSON, _ params: JSON, _ done: ([String: JSON]) -> Answer) async -> Answer {
        guard let name = params["name"]?.string, let tool = tools.first(where: { $0.name == name }) else { return Answer(200, Self.error(id, -32602, "Unknown tool: \(params["name"]?.string ?? "")")) }
        let input = params["arguments"] ?? [:]
        guard input.fields != nil else { return Answer(200, Self.error(id, -32602, "Invalid arguments")) }
        func said(_ words: String, isError: Bool) -> Answer { done(["content": [["type": "text", "text": .text(words)]], "isError": .bool(isError)]) }
        guard isCalm() else { return said("要得太快了，过一分钟再来。", isError: true) }
        let outcome = await desk().run(Call(id: "gate", name: tool.name, input: input)) { _ in }.outcome
        return said(outcome.said.text, isError: outcome.isError)
    }

    private func isCalm(_ now: Date = .now) -> Bool {
        recent.change { all in
            all.removeAll { now.timeIntervalSince($0) > 60 }
            guard all.count < Self.most else { return false }
            all.append(now)
            return true
        }
    }

    // MARK: 回什么

    private func done(_ id: JSON, _ result: [String: JSON]) -> Answer {
        Answer(200, ["jsonrpc": "2.0", "id": id, "result": .fields(result.merging(["resultType": "complete", "_meta": [Self.meta + "serverInfo": name]]) { $1 })])
    }

    private func mismatch(_ id: JSON, _ words: String) -> Answer { Answer(400, Self.error(id, -32020, "Header mismatch: " + words)) }

    private func unsupported(_ id: JSON, _ asked: String) -> Answer {
        Answer(400, Self.error(id, -32022, "Unsupported protocol version", ["supported": .list(([Self.modern] + Self.legacy).map(JSON.text)), "requested": .text(asked)]))
    }

    private static func error(_ id: JSON?, _ code: Int, _ words: String, _ more: JSON? = nil) -> JSON {
        var error: [String: JSON] = ["code": .int(code), "message": .text(words)]
        error["data"] = more
        return .fields(["jsonrpc": "2.0", "error": .fields(error)].merging(id.map { ["id": $0] } ?? [:]) { $1 })
    }

    /// 名字里有西文以外的字，在头里是另一种写法。
    private static func decoded(_ value: String?) -> String? {
        guard let value, value.hasPrefix("=?base64?"), value.hasSuffix("?="), value.count >= 11 else { return value }
        return Data(base64Encoded: String(value.dropFirst(9).dropLast(2))).map { String(decoding: $0, as: UTF8.self) }
    }
}

// MARK: 收和发

extension Gate {
    /// 收到的一个请求。
    public struct Request: Sendable {
        public var method, path: String
        /// 名字都是小写。
        public var headers: [String: String]
        public var body: Data

        public init(method: String, path: String, headers: [String: String], body: Data = Data()) { (self.method, self.path, self.headers, self.body) = (method, path, headers, body) }

        subscript(name: String) -> String? { headers[name] }
        /// 说完要不要挂断。
        public var isLast: Bool { headers["connection"]?.lowercased().contains("close") == true }
    }

    public struct Answer: Sendable {
        public var status: Int
        public var headers: [String: String]
        public var body: Data

        init(_ status: Int, _ body: Data = Data(), headers: [String: String] = [:]) { (self.status, self.body, self.headers) = (status, body, headers) }
        init(_ status: Int, _ body: JSON, headers: [String: String] = [:]) { self.init(status, body.data, headers: ["Content-Type": "application/json"].merging(headers) { $1 }) }

        private static let words = [200: "OK", 202: "Accepted", 400: "Bad Request", 401: "Unauthorized", 403: "Forbidden", 404: "Not Found", 405: "Method Not Allowed", 413: "Content Too Large"]

        /// 线上发出去的样子。
        public func data(isLast: Bool) -> Data {
            let all = headers.merging(["Content-Length": "\(body.count)", "Connection": isLast ? "close" : "keep-alive"]) { $1 }
            return Data("HTTP/1.1 \(status) \(Self.words[status] ?? "Error")\r\n\(all.sorted { $0.key < $1.key }.map { "\($0): \($1)\r\n" }.joined())\r\n".utf8) + body
        }
    }

    /// 从一条连接里一段一段读出请求。
    public struct Reader: Sendable {
        /// 问的话都不长，太大的不要。
        static let most = 1 << 20, mostHead = 32 << 10
        private var held = Data()

        public init() {}

        /// 收到更多。读不懂的、太大的抛出要回的那一句，回完就挂断。
        public mutating func feed(_ more: Data) throws(Refusal) -> [Request] {
            held.append(more)
            var out: [Request] = []
            while let one = try next() { out.append(one) }
            return out
        }

        public struct Refusal: Error { public var answer: Answer }

        private mutating func next() throws(Refusal) -> Request? {
            guard let end = held.range(of: Data("\r\n\r\n".utf8)) else {
                if held.count > Self.mostHead { throw Refusal(answer: Answer(400)) }
                return nil
            }
            let lines = String(decoding: held[held.startIndex..<end.lowerBound], as: UTF8.self).components(separatedBy: "\r\n"), first = lines[0].split(separator: " ")
            guard first.count == 3, first[2].hasPrefix("HTTP/1."), end.lowerBound - held.startIndex <= Self.mostHead else { throw Refusal(answer: Answer(400)) }
            var headers: [String: String] = [:]
            for line in lines.dropFirst() {
                guard let colon = line.firstIndex(of: ":") else { throw Refusal(answer: Answer(400)) }
                let name = line[..<colon].lowercased()
                // 说了两遍不一样的长度、两台机器，不猜哪个是真的。
                if headers[name] != nil, ["content-length", "host", "authorization", "origin"].contains(name) { throw Refusal(answer: Answer(400)) }
                headers[name] = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
            }
            let from = end.upperBound, body: Data, rest: Data.Index
            if headers["transfer-encoding"]?.lowercased() == "chunked" {
                guard let whole = try chunks(from) else { return nil }
                (body, rest) = whole
            } else {
                guard headers["transfer-encoding"] == nil, let size = Int(headers["content-length"] ?? "0"), size >= 0 else { throw Refusal(answer: Answer(400)) }
                if size > Self.most { throw Refusal(answer: Answer(413)) }
                guard held.endIndex - from >= size else { return nil }
                (body, rest) = (held[from..<from + size], from + size)
            }
            let request = Request(method: String(first[0]), path: String(first[1]), headers: headers, body: Data(body))
            held = Data(held[rest...])
            return request
        }

        /// 一块一块来的。没来齐就是空的。
        private func chunks(_ from: Data.Index) throws(Refusal) -> (Data, Data.Index)? {
            var (out, at) = (Data(), from)
            let line = Data("\r\n".utf8)
            while let end = held.range(of: line, in: at..<held.endIndex) {
                let written = String(decoding: held[at..<end.lowerBound], as: UTF8.self).split(separator: ";").first ?? ""
                guard let size = Int(written.trimmingCharacters(in: .whitespaces), radix: 16), size >= 0 else { throw Refusal(answer: Answer(400)) }
                if out.count + size > Self.most { throw Refusal(answer: Answer(413)) }
                if size == 0 {
                    // 末尾也许还跟着几行头，一直到空行。
                    var last = end.upperBound
                    while let next = held.range(of: line, in: last..<held.endIndex) {
                        if next.lowerBound == last { return (out, next.upperBound) }
                        last = next.upperBound
                    }
                    return nil
                }
                guard held.endIndex >= end.upperBound + size + 2 else { return nil }
                guard held[end.upperBound + size..<end.upperBound + size + 2] == line else { throw Refusal(answer: Answer(400)) }
                out.append(held[end.upperBound..<end.upperBound + size])
                at = end.upperBound + size + 2
            }
            return nil
        }
    }
}
