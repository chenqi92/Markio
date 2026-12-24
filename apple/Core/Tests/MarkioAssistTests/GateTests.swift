import Foundation
import MarkioLibrary
import Testing

@testable import MarkioAssist

/// 给别的软件查笔记的口子。
@Suite struct GateTests {
    /// 记着叫它做了什么。
    private final class Desk: ToolDesk {
        let seen = Locked<[Call]>([])
        func run(_ call: Call, _ tell: @Sendable (Step) -> Void) async -> (outcome: Outcome, proposal: Proposal?) {
            seen.change { $0.append(call) }
            return (Outcome(id: call.id, said: Cleaned(cleaning: "找到了 password: hunter2secret")), nil)
        }
    }

    private static let token = "0123456789abcdef"

    private func gate(_ desk: Desk = Desk()) throws -> Gate { Gate(AI.catalogue.tools, token: Self.token, version: "2.0") { desk } }

    private func request(_ method: String, _ params: JSON = [:], id: JSON? = 1, headers: [String: String?] = [:], isModern: Bool = true) -> Gate.Request {
        var params = params.fields ?? [:], own = ["host": "127.0.0.1:5000", "authorization": "Bearer " + Self.token, "content-type": "application/json"]
        if isModern {
            params["_meta"] = ["io.modelcontextprotocol/protocolVersion": "2026-07-28", "io.modelcontextprotocol/clientCapabilities": [:]]
            (own["mcp-protocol-version"], own["mcp-method"]) = ("2026-07-28", method)
            if method == "tools/call" { own["mcp-name"] = params["name"]?.string }
        }
        for (name, value) in headers { own[name] = value }
        var body: [String: JSON] = ["jsonrpc": "2.0", "method": .text(method), "params": .fields(params)]
        body["id"] = id
        return Gate.Request(method: "POST", path: "/mcp", headers: own, body: JSON.fields(body).data)
    }

    private func said(_ answer: Gate.Answer) throws -> JSON { try #require(JSON(answer.body)) }

    @Test func 没有令牌的进不来() async throws {
        let gate = try gate()
        for headers in [["authorization": nil], ["authorization": "Bearer 0123456789abcdee"], ["authorization": "Bearer "], ["authorization": Self.token]] as [[String: String?]] {
            let answer = await gate.answer(request("tools/list", headers: headers))
            #expect(answer.status == 401)
            #expect(answer.body.isEmpty)
        }
        #expect(await gate.answer(request("tools/list")).status == 200)
    }

    @Test func 网页绕不进来() async throws {
        let gate = try gate()
        #expect(await gate.answer(request("tools/list", headers: ["origin": "https://example.com"])).status == 403)
        #expect(await gate.answer(request("tools/list", headers: ["origin": "null"])).status == 403)
        #expect(await gate.answer(request("tools/list", headers: ["host": "example.com:5000"])).status == 403)
        #expect(await gate.answer(request("tools/list", headers: ["host": "127.0.0.1.example.com"])).status == 403)
        #expect(await gate.answer(request("tools/list", headers: ["origin": "http://localhost:3000"])).status == 200)
    }

    @Test func 只收一种() async throws {
        let gate = try gate()
        for method in ["GET", "DELETE", "PUT"] {
            var one = request("tools/list")
            one.method = method
            let answer = await gate.answer(one)
            #expect(answer.status == 405)
            #expect(answer.headers["Allow"] == "POST")
        }
        var other = request("tools/list")
        other.path = "/别处"
        #expect(await gate.answer(other).status == 404)
        other = request("tools/list")
        other.body = Data("不是".utf8)
        #expect(try said(await gate.answer(other))["error"]?["code"]?.int == -32700)
    }

    @Test func 问得出会什么() async throws {
        let answer = try await gate().answer(request("server/discover", id: "d1")), said = try said(answer)
        #expect(answer.status == 200)
        #expect(said["id"] == "d1")
        let result = try #require(said["result"])
        #expect(result["resultType"] == "complete")
        #expect(result["supportedVersions"]?.list?.first == "2026-07-28")
        #expect(result["capabilities"]?["tools"] == [:])
        #expect(result["ttlMs"]?.int ?? -1 >= 0)
        #expect(result["cacheScope"] == "private")
        #expect(result["_meta"]?["io.modelcontextprotocol/serverInfo"]?["name"] == "Markio")
    }

    @Test func 只给只读的几样() async throws {
        let result = try #require(try said(await gate().answer(request("tools/list")))["result"]), names = result["tools"]?.list?.compactMap { $0["name"]?.string }
        #expect(names == ["search_notes", "read_note", "list_notes", "list_tags", "list_tasks"])
        for tool in result["tools"]?.list ?? [] { #expect(tool["inputSchema"]?["type"] == "object") }
        let desk = Desk(), refused = try said(await gate(desk).answer(request("tools/call", ["name": "edit_note", "arguments": ["path": "a.md", "old": "a", "new": "b"]])))
        #expect(refused["error"]?["code"]?.int == -32602)
        #expect(desk.seen.change { $0.isEmpty })
    }

    @Test func 做完给回去的也洗过() async throws {
        let desk = Desk(), answer = try await gate(desk).answer(request("tools/call", ["name": "search_notes", "arguments": ["query": "茶"]]))
        let result = try #require(try said(answer)["result"])
        #expect(result["resultType"] == "complete")
        #expect(result["isError"] == false)
        let text = try #require(result["content"]?.list?.first?["text"]?.string)
        #expect(!text.contains("hunter2secret"))
        #expect(desk.seen.change { $0.map(\.input) } == [["query": "茶"]])
    }

    @Test func 头和正文要对得上() async throws {
        let gate = try gate(), call: JSON = ["name": "list_tags"]
        for headers in [["mcp-protocol-version": nil], ["mcp-protocol-version": "2025-11-25"], ["mcp-method": "tools/list"], ["mcp-method": nil], ["mcp-name": "read_note"], ["mcp-name": nil]] as [[String: String?]] {
            let answer = await gate.answer(request("tools/call", call, headers: headers))
            #expect(answer.status == 400, "\(headers)")
            #expect(try said(answer)["error"]?["code"]?.int == -32020, "\(headers)")
        }
        #expect(await gate.answer(request("tools/call", call, headers: ["mcp-name": "=?base64?\(Data("list_tags".utf8).base64EncodedString())?="])).status == 200)
    }

    @Test func 不认识的版本说认识哪几版() async throws {
        let gate = try gate()
        var one = request("tools/list", headers: ["mcp-protocol-version": "2030-01-01"], isModern: false)
        var error = try said(await gate.answer(one))["error"]
        #expect(error?["code"]?.int == -32022)
        #expect(error?["data"]?["requested"] == "2030-01-01")
        #expect(error?["data"]?["supported"]?.list?.first == "2026-07-28")
        one = request("tools/list", ["_meta": ["io.modelcontextprotocol/protocolVersion": "2030-01-01", "io.modelcontextprotocol/clientCapabilities": [:]]], headers: ["mcp-protocol-version": "2030-01-01"], isModern: false)
        let answer = await gate.answer(one)
        error = try said(answer)["error"]
        #expect(answer.status == 400)
        #expect(error?["code"]?.int == -32022)
    }

    @Test func 少了要紧的就不收() async throws {
        let gate = try gate()
        var answer = await gate.answer(request("tools/list", headers: ["mcp-protocol-version": "2026-07-28", "mcp-method": "tools/list"], isModern: false))
        #expect(answer.status == 400)
        #expect(try said(answer)["error"]?["code"]?.int == -32602)
        answer = await gate.answer(request("prompts/list"))
        #expect(answer.status == 404)
        #expect(try said(answer)["error"]?["code"]?.int == -32601)
        answer = await gate.answer(request("notifications/随便", id: nil))
        #expect(answer.status == 202)
        #expect(answer.body.isEmpty)
        #expect(await gate.answer(request("tools/list", id: .null)).status == 400)
    }

    @Test func 听通知的先应一声再收尾() async throws {
        let answer = try await gate().answer(request("subscriptions/listen", ["notifications": ["toolsListChanged": true]], id: 7))
        #expect(answer.headers["Content-Type"] == "text/event-stream")
        let events = String(decoding: answer.body, as: UTF8.self).components(separatedBy: "\n\n").filter { !$0.isEmpty }.compactMap { JSON(String($0.dropFirst(6))) }
        #expect(events.count == 2)
        #expect(events[0]["method"] == "notifications/subscriptions/acknowledged")
        #expect(events[0]["params"]?["notifications"] == [:])
        #expect(events[1]["id"] == 7)
    }

    @Test(arguments: ["2025-11-25", "2025-06-18", "2025-03-26"]) func 要握手的老版本也行(_ version: String) async throws {
        let gate = try gate()
        let hello = try said(await gate.answer(request("initialize", ["protocolVersion": .text(version), "capabilities": [:], "clientInfo": ["name": "x", "version": "1"]], isModern: false)))["result"]
        #expect(hello?["protocolVersion"] == .text(version))
        #expect(hello?["serverInfo"]?["name"] == "Markio")
        #expect(await gate.answer(request("notifications/initialized", id: nil, headers: ["mcp-protocol-version": version], isModern: false)).status == 202)
        let list = try said(await gate.answer(request("tools/list", headers: ["mcp-protocol-version": version], isModern: false)))["result"]
        #expect(list?["tools"]?.list?.count == 5)
        #expect(list?["resultType"] == nil)
        let called = try said(await gate.answer(request("tools/call", ["name": "list_tags"], headers: ["mcp-protocol-version": version], isModern: false)))["result"]
        #expect(called?["content"]?.list?.count == 1)
        #expect(try said(await gate.answer(request("ping", headers: ["mcp-protocol-version": version], isModern: false)))["result"] == [:])
        #expect(try said(await gate.answer(request("prompts/list", headers: ["mcp-protocol-version": version], isModern: false)))["error"]?["code"]?.int == -32601)
    }

    @Test func 太新的握手给最近的那一版() async throws {
        let hello = try said(await gate().answer(request("initialize", ["protocolVersion": "2030-01-01"], isModern: false)))["result"]
        #expect(hello?["protocolVersion"] == "2025-11-25")
    }

    @Test func 要得太快就歇一下() async throws {
        let desk = Desk(), gate = try gate(desk)
        var last: JSON?
        for _ in 0...Gate.most { last = try said(await gate.answer(request("tools/call", ["name": "list_tags"])))["result"] }
        #expect(last?["isError"] == true)
        #expect(desk.seen.change { $0.count } == Gate.most)
    }

    // MARK: 读请求

    @Test func 一个字节一个字节来也读得出() throws {
        let raw = Data("POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: 6\r\n\r\n茶水POST /mcp HTTP/1.1\r\nHost: x\r\nTransfer-Encoding: chunked\r\n\r\n3\r\n茶\r\n3;x=1\r\n水\r\n0\r\nX: y\r\n\r\nGET / HTTP/1.1\r\nConnection: close\r\n\r\n".utf8)
        for step in [1, 7, raw.count] {
            var reader = Gate.Reader(), all: [Gate.Request] = [], at = 0
            while at < raw.count {
                all += try reader.feed(raw[at..<min(raw.count, at + step)])
                at += step
            }
            #expect(all.map(\.method) == ["POST", "POST", "GET"])
            #expect(all.map { String(decoding: $0.body, as: UTF8.self) } == ["茶水", "茶水", ""])
            #expect(all.map(\.isLast) == [false, false, true])
        }
    }

    @Test(arguments: [
        ("POST /mcp HTTP/1.1\r\nContent-Length: 9999999\r\n\r\n", 413), ("随便写的\r\n\r\n", 400), ("POST /mcp HTTP/1.1\r\nContent-Length: 1\r\nContent-Length: 2\r\n\r\n", 400),
        ("POST /mcp HTTP/1.1\r\nTransfer-Encoding: gzip\r\n\r\n", 400), ("POST /mcp HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\n", 400),
    ])
    func 读不懂的回一句就挂断(_ raw: String, _ status: Int) throws {
        var reader = Gate.Reader()
        do {
            _ = try reader.feed(Data(raw.utf8))
            Issue.record("该拒绝的")
        } catch { #expect(error.answer.status == status) }
    }

    @Test func 配置读得回来() throws {
        let setup = try #require(JSON(Gate.setup(port: 5123, token: "abc"))), own = setup["mcpServers"]?["markio"]
        #expect(own?["url"] == "http://127.0.0.1:5123/mcp")
        #expect(own?["headers"]?["Authorization"] == "Bearer abc")
        #expect(Gate.token().count == 64)
        #expect(Gate.token() != Gate.token())
    }
}
