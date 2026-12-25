import Foundation
@testable import MarkioAssist
@testable import MarkioLibrary
import Testing

/// 真的走一遍网络，对面是本机端口上的假模型。
struct PhoneTests {
    private func ask(_ fake: FakeModel, _ words: String = "你好") throws -> Ask {
        Ask(try AI.provider("custom").at(fake.base), model: "m", messages: [.user(Cleaned(cleaning: words))])
    }

    private struct Got {
        var text = "", thinking = "", end = End.cut, fault: Fault?, reply: Reply?, usage: Usage?
    }

    private func take(_ call: Phone.Call, stopAt most: Int = .max) async -> Got {
        var got = Got()
        for await heard in call.heard {
            switch heard {
            case let .event(.text(words)): got.text += words
            case let .event(.thinking(words)): got.thinking += words
            case .event: break
            case let .over(end, fault, reply, usage): (got.end, got.fault, got.reply, got.usage) = (end, fault, reply, usage)
            }
            if got.text.count >= most { call.stop() }
        }
        return got
    }

    private var quick: Phone {
        var phone = Phone()
        phone.sleep = { _ in }
        return phone
    }

    @Test func 一问一答() async throws {
        let fake = try FakeModel { _, _ in FakeModel.say("水温八十五度。", thinking: "先看水", step: 1) }
        let got = await take(quick.ask(try ask(fake), key: "K"))
        #expect(got.text == "水温八十五度。" && got.thinking == "先看水" && got.end == .done && got.usage == Usage(read: 120, wrote: 34))
        #expect(got.reply?.text == got.text)
        let seen = try #require(fake.seen.first)
        #expect(seen.path == "/v1/chat/completions" && seen.headers["authorization"] == "Bearer K" && seen.last == "你好")
    }

    @Test func 忙的时候自己再试两次() async throws {
        let fake = try FakeModel { _, at in at < 2 ? FakeModel.json(["error": ["message": "busy"]], status: 503) : FakeModel.say("好") }
        let got = await take(quick.ask(try ask(fake), key: nil))
        #expect(got.text == "好" && got.end == .done && fake.seen.count == 3)
        #expect(fake.seen[0].headers["authorization"] == nil)
    }

    @Test func 试过两次还不行就说出来() async throws {
        let fake = try FakeModel { _, _ in FakeModel.json(["error": ["message": "busy"]], status: 529) }
        let got = await take(quick.ask(try ask(fake), key: "K"))
        #expect(got.end == .failed && got.fault?.say == "对面太忙了，等一会儿再试" && fake.seen.count == 3)
    }

    @Test func 密钥不对不再试() async throws {
        let fake = try FakeModel { _, _ in FakeModel.json(["error": ["message": "no"]], status: 401) }
        let got = await take(quick.ask(try ask(fake), key: "K"))
        #expect(got.end == .failed && got.fault?.say == "密钥不对，或者没有权限" && fake.seen.count == 1)
    }

    /// 明文的公网地址，哪一条路都到不了线上。
    @Test func 明文的公网地址到门口就停() async throws {
        let count = Locked(0), phone = Phone(Closed { count.change { $0 += 1 } }), own = try AI.provider("custom").at("http://example.com/v1")
        let got = await take(phone.ask(Ask(own, model: "m", messages: [.user(Cleaned(cleaning: "你好"))]), key: "K"))
        #expect(got.end == .failed && got.fault?.say == "这个地址要用 https")
        for work in [{ _ = try await phone.models(own, key: "K", hides: AI.catalogue) }, { _ = try await phone.rulers(own, key: "K") }, { _ = try await phone.vectors([Cleaned(cleaning: "字")], own, model: "m", key: "K") }] as [() async throws -> Void] {
            await #expect { try await work() } throws: { $0.localizedDescription == "这个地址要用 https" }
        }
        #expect(count.value == 0)
    }

    /// 数一数有没有人来，来了就说连不上。
    private struct Closed: StreamTransport {
        let hear: @Sendable () -> Void
        init(_ hear: @escaping @Sendable () -> Void) { self.hear = hear }
        func stream(_ request: HTTPRequest) async throws -> HTTPStream {
            hear()
            throw Trouble(.badServer, "真的去连了")
        }
    }

    @Test func 出来过字的一次都不再试() async throws {
        let fake = try FakeModel { _, _ in
            FakeModel.Answer(chunks: [FakeModel.line(["choices": [["index": 0, "delta": ["content": "半句"], "finish_reason": NSNull()]]]), FakeModel.line(["error": ["message": "x", "code": 429]])])
        }
        let got = await take(quick.ask(try ask(fake), key: "K"))
        #expect(got.text == "半句" && got.end == .failed && got.fault?.say == "问得太快了，等一会儿再试" && fake.seen.count == 1)
    }

    @Test func 停下来字还在连接也断了() async throws {
        let fake = try FakeModel { _, _ in
            var answer = FakeModel.say("一直说一直说一直说一直说", step: 1, pause: 0.02)
            (answer.chunks, answer.hangs) = (Array(answer.chunks.prefix(6)), true)
            return answer
        }
        let got = await take(quick.ask(try ask(fake), key: "K"), stopAt: 4)
        #expect(got.end == .stopped && got.fault == nil && got.text.hasPrefix("一直说一") && got.reply?.text == got.text)
        for _ in 0..<200 where fake.active > 0 { try await Task.sleep(for: .milliseconds(20)) }
        #expect(fake.active == 0)
    }

    @Test func 连不上() async throws {
        let fake = try FakeModel { _, _ in FakeModel.say("") }, ask = try ask(fake)
        fake.stop()
        let got = await take(quick.ask(ask, key: "K"))
        #expect(got.end == .failed && got.fault?.say == "连不上，看看网络和地址")
    }

    @Test func 不跟着跳到别处去() async throws {
        let other = try FakeModel { _, _ in FakeModel.say("上当") }, place = other.base
        let fake = try FakeModel { _, _ in FakeModel.json([:], status: 307, headers: ["location": place + "/chat/completions"]) }
        let got = await take(quick.ask(try ask(fake), key: "K"))
        #expect(got.end == .failed && other.seen.isEmpty)
    }

    @Test func 回来的是网页就说地址不对() async throws {
        let fake = try FakeModel { _, _ in FakeModel.Answer(headers: ["content-type": "text/html"], chunks: [Data("<html>\n<body>首页</body></html>".utf8)]) }
        let got = await take(quick.ask(try ask(fake), key: "K"))
        #expect(got.end == .failed && got.fault?.say == "这个地址回的是网页，不是接口" && got.text.isEmpty && fake.seen.count == 1)
        await #expect { try await quick.models(try AI.provider("custom").at(fake.base), key: "K", hides: AI.catalogue) } throws: { ($0 as? Fault)?.say == "这个地址回的是网页，不是接口" }
    }

    @Test func 名单一页一页要齐() async throws {
        let fake = try FakeModel { seen, _ in
            seen.path.contains("after_id=b") ? FakeModel.json(["data": [["id": "c"], ["id": "b"]], "has_more": false]) : FakeModel.json(["data": [["id": "a"], ["id": "b"]], "has_more": true, "last_id": "b"])
        }
        let own = try AI.provider("anthropic").at("http://127.0.0.1:\(fake.port)")
        let models = try await quick.models(own, key: "K", hides: AI.catalogue)
        #expect(models.map(\.id) == ["a", "b", "c"])
        #expect(fake.seen.map(\.path) == ["/v1/models?limit=1000", "/v1/models?limit=1000&after_id=b"])
        #expect(fake.seen[0].headers["x-api-key"] == "K")
    }

    @Test func 名单拿不到就说为什么() async throws {
        let fake = try FakeModel { _, _ in FakeModel.json(["error": ["message": "no"]], status: 403) }
        await #expect { try await quick.models(try AI.provider("custom").at(fake.base), key: "K", hides: AI.catalogue) } throws: { ($0 as? Fault)?.say == "密钥不对，或者没有权限" }
    }

    @Test func 思考只带给同一个前面也没变的() throws {
        let provider = try AI.provider("anthropic"), ask = Ask(provider, model: "m", messages: [.user(Cleaned(cleaning: "问"))])
        var reply = Reply(provider: "anthropic", model: "m")
        (reply.text, reply.stamp) = ("答", Speaker.stamp(ask))
        reply.content = [["type": "thinking", "thinking": "想", "signature": "s"], ["type": "text", "text": "答"]]
        func sent(_ messages: [Message], tools: [Tool] = []) throws -> String {
            String(decoding: try #require(Speaker.request(Ask(provider, model: "m", tools: tools, messages: messages), key: nil).body), as: UTF8.self)
        }
        let next = Message.user(Cleaned(cleaning: "再问"))
        #expect(try sent([.user(Cleaned(cleaning: "问")), .assistant(reply), next]).contains("signature"))
        #expect(try !sent([.user(Cleaned(cleaning: "改过的问")), .assistant(reply), next]).contains("signature"))
        #expect(try !sent([.user(Cleaned(cleaning: "问")), .assistant(reply), next], tools: Array(AI.catalogue.tools.prefix(1))).contains("signature"))
    }

    @Test func 停在半路的事也有个交代() throws {
        var reply = Reply(provider: "openai", model: "m")
        reply.calls = [Call(id: "a", name: "list_tags", input: [:]), Call(id: "b", name: "list_tags", input: [:])]
        let messages: [Message] = [.user(Cleaned(cleaning: "问")), .assistant(reply), .outcomes([Outcome(id: "a", said: Cleaned(cleaning: "茶"))]), .user(Cleaned(cleaning: "算了"))]
        let body = try #require(JSON(Speaker.request(Ask(AI.provider("openai"), model: "m", messages: messages), key: nil).body!))
        #expect(body["messages"]?.list?.map { $0["role"]?.string ?? "" } == ["user", "assistant", "tool", "tool", "user"])
    }
}
