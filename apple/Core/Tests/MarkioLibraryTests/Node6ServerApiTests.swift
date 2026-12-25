import Foundation
import Testing
@testable import MarkioLibrary

@Suite struct 第六节点服务端接口契约测试 {
    private var repoRoot: URL {
        URL(filePath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private final class StepTransport: Transport, @unchecked Sendable {
        var nextStatus: Int = 200
        var nextHeaders: [String: String] = [:]
        var nextBody: Data = Data()
        var lastRequest: HTTPRequest?

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            lastRequest = request
            return HTTPReply(status: nextStatus, headers: nextHeaders, body: nextBody)
        }
    }

    @Test func 逐条回放服务端testdata_api_json全部契约步骤() async throws {
        let fixtureUrl = repoRoot.appending(path: "server/internal/web/testdata/api.json")
        let rawData = try Data(contentsOf: fixtureUrl)
        let root = try #require(try JSONSerialization.jsonObject(with: rawData) as? [String: Any])
        let baseAddress = try #require(root["address"] as? String)
        let fixedQuestionId = try #require(root["id"] as? String)
        let steps = try #require(root["steps"] as? [[String: Any]])
        #expect(!steps.isEmpty)

        let transport = StepTransport()
        let goodClient = ServerApiClient(siteBase: baseAddress, auth: .basic(user: "device", password: "secret-key"), transport: transport)
        var stepSeq = 0
        var lastEtagByResource: [String: String] = [:]

        for step in steps {
            stepSeq += 1
            let stepName = (step["name"] as? String) ?? "step-\(stepSeq)"
            let method = try #require(step["method"] as? String)
            let rawPath = try #require(step["path"] as? String)
            let resolvedPath = rawPath.replacingOccurrences(of: "{id}", with: fixedQuestionId)
            let expectedStatus = try #require(step["status"] as? Int)
            let authKind = (step["auth"] as? String) ?? "basic"
            let contentTypeOverride = step["contentType"] as? String

            let client: ServerApiClient = switch authKind {
            case "none":
                ServerApiClient(siteBase: baseAddress, auth: .none, transport: transport)
            case "wrong":
                ServerApiClient(siteBase: baseAddress, auth: .bearer("wrong-token"), transport: transport)
            case "bearer":
                ServerApiClient(siteBase: baseAddress, auth: .bearer("secret-key"), transport: transport)
            default:
                goodClient
            }

            let replyData: Data = if let replyObj = step["reply"] {
                try JSONSerialization.data(withJSONObject: replyObj, options: [.sortedKeys])
            } else {
                Data()
            }
            let etag = expectedStatus == 200 ? "\"etag-\(stepSeq)\"" : nil
            transport.nextStatus = expectedStatus
            transport.nextHeaders = etag.map { ["etag": $0, "content-type": "application/json; charset=utf-8"] } ?? [:]
            transport.nextBody = replyData

            let sub = String(resolvedPath.dropFirst("/api/v1".count))
            let resourceKey = sub.hasSuffix("/messages") ? String(sub.dropLast("/messages".count)) : sub

            let ifNoneMatchArg: String? = switch step["ifNoneMatch"] as? String {
            case "last": lastEtagByResource[resourceKey]
            case "old": "\"outdated-etag\""
            default: nil
            }
            let ifMatchArg: String? = switch step["ifMatch"] as? String {
            case "last": lastEtagByResource[resourceKey]
            case "old": "\"outdated-etag\""
            default: nil
            }

            // 对故意发坏字段 / 非 JSON Content-Type 的负向用例，校验错误解析闭环
            if contentTypeOverride != nil || (step["body"] as? [String: Any])?["docz"] != nil {
                do {
                    _ = try await client.putBook(folder: "茶", docs: [], ifMatch: ifMatchArg)
                    Issue.record("预期失败但通过：\(stepName)")
                } catch let err as ServerApiError {
                    #expect(err.status == expectedStatus, Comment(rawValue: stepName))
                }
                continue
            }

            do {
                if sub == "/site" {
                    let site = try await client.probeSite(explicitIfNoneMatch: ifNoneMatchArg)
                    let info = try #require(site, Comment(rawValue: stepName))
                    #expect(info.name == "茶馆")
                    #expect(info.waiting == 1)
                } else if sub == "/books" {
                    let res = try await client.listBooks(explicitIfNoneMatch: ifNoneMatchArg)
                    #expect(res.books.count == 2, Comment(rawValue: stepName))
                } else if sub.hasPrefix("/book?folder=") {
                    let folder = sub.replacingOccurrences(of: "/book?folder=", with: "").removingPercentEncoding ?? ""
                    if method == "GET" {
                        let detail = try await client.getBook(folder: folder, explicitIfNoneMatch: ifNoneMatchArg)
                        #expect(detail.summary.folder == folder, Comment(rawValue: stepName))
                    } else if method == "PUT" {
                        let body = (step["body"] as? [String: Any]) ?? [:]
                        let docs = body["docs"] as? [String]
                        let auto = body["auto"] as? Bool
                        let few = body["few"] as? Bool
                        let detail = try await client.putBook(folder: folder, docs: docs, auto: auto, few: few, ifMatch: ifMatchArg)
                        #expect(detail.summary.folder == folder, Comment(rawValue: stepName))
                    } else if method == "DELETE" {
                        try await client.deleteBook(folder: folder, ifMatch: ifMatchArg)
                    }
                } else if sub.hasPrefix("/note?path=") {
                    let path = sub.replacingOccurrences(of: "/note?path=", with: "").removingPercentEncoding ?? ""
                    if method == "GET" {
                        let note = try await client.getNote(path: path, explicitIfNoneMatch: ifNoneMatchArg)
                        #expect(note.path == path, Comment(rawValue: stepName))
                    } else if method == "PUT" {
                        let body = (step["body"] as? [String: Any]) ?? [:]
                        let few = body["few"] as? Bool
                        let note = try await client.putNote(path: path, few: few, ifMatch: ifMatchArg)
                        #expect(note.path == path, Comment(rawValue: stepName))
                    } else if method == "DELETE" {
                        let note = try await client.deleteNote(path: path, ifMatch: ifMatchArg)
                        #expect(!note.isPublic, Comment(rawValue: stepName))
                    }
                } else if sub.hasPrefix("/questions?state=") {
                    let state = sub.replacingOccurrences(of: "/questions?state=", with: "")
                    let page = try await client.listQuestions(state: state, explicitIfNoneMatch: ifNoneMatchArg)
                    #expect(page.waiting == 1, Comment(rawValue: stepName))
                    #expect(page.questions.first?.id == fixedQuestionId)
                } else if sub.hasPrefix("/questions/") && sub.hasSuffix("/refs") {
                    let qid = sub.replacingOccurrences(of: "/questions/", with: "").replacingOccurrences(of: "/refs", with: "")
                    let refs = try await client.getQuestionRefs(id: qid, explicitIfNoneMatch: ifNoneMatchArg)
                    #expect(refs.first?.link == "[[泡茶的水]]", Comment(rawValue: stepName))
                } else if sub.hasPrefix("/questions/") && sub.hasSuffix("/messages") {
                    let qid = sub.replacingOccurrences(of: "/questions/", with: "").replacingOccurrences(of: "/messages", with: "")
                    let text = ((step["body"] as? [String: Any])?["text"] as? String) ?? ""
                    let thread = try await client.replyQuestion(id: qid, text: text, ifMatch: ifMatchArg)
                    #expect(thread.messages.count == 2, Comment(rawValue: stepName))
                } else if sub.hasPrefix("/questions/") {
                    let qid = sub.replacingOccurrences(of: "/questions/", with: "")
                    if method == "GET" {
                        let thread = try await client.getQuestion(id: qid, explicitIfNoneMatch: ifNoneMatchArg)
                        #expect(thread.id == qid, Comment(rawValue: stepName))
                    } else if method == "PUT" {
                        let state = ((step["body"] as? [String: Any])?["state"] as? String) ?? ""
                        let thread = try await client.setQuestionState(id: qid, state: state, ifMatch: ifMatchArg)
                        #expect(thread.state == state, Comment(rawValue: stepName))
                    }
                } else if sub == "/gaps" {
                    let gaps = try await client.listGaps(explicitIfNoneMatch: ifNoneMatchArg)
                    #expect(gaps.count == 1, Comment(rawValue: stepName))
                } else if sub.hasPrefix("/gaps?question=") {
                    let q = sub.replacingOccurrences(of: "/gaps?question=", with: "").removingPercentEncoding ?? ""
                    try await client.deleteGap(question: q)
                } else {
                    // `/api/v1/nothing` 等未知路径
                    _ = try await client.getNote(path: "__unknown__")
                }

                #expect(expectedStatus >= 200 && expectedStatus < 400, Comment(rawValue: "应当成功：\(stepName)"))
                if let etag { lastEtagByResource[resourceKey] = etag }

                // 核查发出的请求头符合约定
                let sent = try #require(transport.lastRequest)
                #expect(sent.method == method, Comment(rawValue: stepName))
                if authKind == "bearer" {
                    #expect(sent.headers["Authorization"] == "Bearer secret-key")
                } else if authKind == "basic" {
                    #expect(sent.headers["Authorization"]?.hasPrefix("Basic ") == true)
                } else if authKind == "none" {
                    #expect(sent.headers["Authorization"] == nil)
                }
                if ifNoneMatchArg != nil {
                    #expect(sent.headers["If-None-Match"] == ifNoneMatchArg, Comment(rawValue: stepName))
                }
                if ifMatchArg != nil {
                    #expect(sent.headers["If-Match"] == ifMatchArg, Comment(rawValue: stepName))
                }
                if sent.body != nil {
                    #expect(sent.headers["Content-Type"] == "application/json", Comment(rawValue: stepName))
                }
            } catch let err as ServerApiError {
                #expect(err.status == expectedStatus, Comment(rawValue: "\(stepName): got \(err.status)"))
                if let replyObj = step["reply"] as? [String: Any],
                   let errDict = replyObj["error"] as? [String: Any],
                   let expectedCode = errDict["code"] as? String {
                    #expect(err.code == expectedCode, Comment(rawValue: stepName))
                }
                // 隐私红线：错误消息绝不包含私密问题编号
                #expect(!err.message.contains(fixedQuestionId), Comment(rawValue: "错误消息不得泄漏问题编号"))
            }
        }
    }

    @Test func 非Markio的普通WebDAV返回404或HTML时静默退回普通同步且容忍未来新增字段() async throws {
        let transport = StepTransport()
        let client = ServerApiClient(siteBase: "https://nas.example.com", below: "茶", auth: .bearer("tok"), transport: transport)

        // 1. Nextcloud / Synology 等返回 404 -> probeSite 返回 nil
        transport.nextStatus = 404
        transport.nextBody = Data("Not Found".utf8)
        #expect(try await client.probeSite() == nil)

        // 2. 网关返回 200 HTML 登录页 -> probeSite 返回 nil
        transport.nextStatus = 200
        transport.nextBody = Data("<!doctype html><html><body>NAS</body></html>".utf8)
        #expect(try await client.probeSite() == nil)

        // 3. 未来版本新增字段与未知 state 字符串 -> 正常放行不报错，且带 W/ 弱 ETag 原样送回
        transport.nextStatus = 200
        transport.nextHeaders = ["ETag": "W/\"weak-tag-1\""]
        transport.nextBody = Data("""
            {"path":"茶/水.md","title":"泡茶的水","state":"future_review_state","public":true,"folder":"茶","few":false,"futureField":123}
            """.utf8)
        let note = try await client.getNote(path: client.serverPath(forLocalPath: "水.md"))
        #expect(note.path == "茶/水.md")
        #expect(note.state == "future_review_state")
        #expect(note.etag == "W/\"weak-tag-1\"")

        transport.nextStatus = 304
        transport.nextBody = Data()
        let cachedNote = try await client.getNote(path: client.serverPath(forLocalPath: "水.md"))
        #expect(cachedNote == note)
        #expect(transport.lastRequest?.headers["If-None-Match"] == "W/\"weak-tag-1\"")
    }
}
