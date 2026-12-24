import Foundation
import MarkioLibrary

/// 把一串话写成这一家听得懂的请求。
enum Speaker {
    static func request(_ ask: Ask, key: String?) throws -> HTTPRequest {
        let tail = switch ask.provider.wire {
        case .anthropic: "/v1/messages"
        case .openai: "/chat/completions"
        }
        guard let url = ask.provider.url(tail) else { throw Trouble(.badServer, "模型的地址写得不对") }
        let body = switch ask.provider.wire {
        case .anthropic: anthropic(ask)
        case .openai: openai(ask)
        }
        return HTTPRequest(method: "POST", url: url, headers: headers(ask.provider, key), body: body.data)
    }

    static func headers(_ provider: Provider, _ key: String?) -> [String: String] {
        var out = ["content-type": "application/json"]
        let key = key ?? ""
        switch provider.wire {
        case .anthropic:
            out["anthropic-version"] = "2026-10-21"
            if !key.isEmpty { out["x-api-key"] = key }
        case .openai: if !key.isEmpty { out["authorization"] = "Bearer " + key }
        }
        return out
    }

    /// 接下来要说的那一段，前面都是什么。
    static func stamp(_ ask: Ask) -> String {
        var out = Stamp(ask)
        for message in mended(ask.messages) { out.add(written(message, ask, out).0) }
        return out.now
    }

    // MARK: 两种写法

    private static func anthropic(_ ask: Ask) -> JSON {
        var body: [String: JSON] = ["model": .text(ask.model), "max_tokens": .int(Ask.limit), "stream": true, "messages": .list(messages(ask))]
        if let system = ask.system, !system.isEmpty { body["system"] = [["type": "text", "text": .text(system.text), "cache_control": ["type": "ephemeral"]]] }
        if !ask.tools.isEmpty { body["tools"] = .list(tools(ask)) }
        if !ask.tools.isEmpty, !ask.mayCall { body["tool_choice"] = ["type": "none"] }
        return .fields(body)
    }

    private static func openai(_ ask: Ask) -> JSON {
        var said = messages(ask)
        if let system = ask.system, !system.isEmpty { said.insert(["role": "system", "content": .text(system.text)], at: 0) }
        var body: [String: JSON] = ["model": .text(ask.model), ask.provider.limitKey: .int(Ask.limit), "stream": true, "messages": .list(said)]
        if ask.provider.givesUsage { body["stream_options"] = ["include_usage": true] }
        if !ask.tools.isEmpty { body["tools"] = .list(tools(ask)) }
        if !ask.tools.isEmpty, !ask.mayCall { body["tool_choice"] = "none" }
        return .fields(body)
    }

    private static func tools(_ ask: Ask) -> [JSON] {
        ask.tools.map { tool in
            switch ask.provider.wire {
            case .anthropic: ["name": .text(tool.name), "description": .text(tool.description), "input_schema": tool.input]
            case .openai: ["type": "function", "function": ["name": .text(tool.name), "description": .text(tool.description), "parameters": tool.input]]
            }
        }
    }

    private static func messages(_ ask: Ask) -> [JSON] {
        var (stamp, out) = (Stamp(ask), [JSON]())
        for message in mended(ask.messages) {
            let (own, all) = written(message, ask, stamp)
            stamp.add(own)
            out += all
        }
        return out
    }

    /// 一句话写成几条。一条也写不出来的就不写。
    private static func written(_ message: Message, _ ask: Ask, _ stamp: Stamp) -> (own: JSON, all: [JSON]) {
        let all: [JSON]
        switch message {
        case let .user(said): all = [["role": "user", "content": .text(said.text)]]
        case let .outcomes(outcomes):
            all = switch ask.provider.wire {
            case .anthropic:
                [["role": "user", "content": .list(outcomes.map { one in
                    var block: [String: JSON] = ["type": "tool_result", "tool_use_id": .text(one.id), "content": .text(one.said.text)]
                    if one.isError { block["is_error"] = true }
                    return .fields(block)
                })]]
            case .openai: outcomes.map { ["role": "tool", "tool_call_id": .text($0.id), "content": .text($0.said.text)] }
            }
        case let .assistant(reply):
            // 思考只带给说这句话的那一个，签过名的那种前面的话也得一个字没变。
            let isSame = reply.provider == ask.provider.id && reply.model == ask.model, isOwn = isSame && reply.stamp.map { $0 == stamp.now } ?? true
            all = switch ask.provider.wire {
            case .anthropic: anthropic(reply, isOwn)
            case .openai: openai(reply, isSame, isOwn)
            }
        }
        return (.list(all), all)
    }

    private static func anthropic(_ reply: Reply, _ isOwn: Bool) -> [JSON] {
        var blocks: [JSON]
        if let content = reply.content {
            blocks = isOwn ? content : content.filter { !["thinking", "redacted_thinking"].contains($0["type"]?.string ?? "") }
        } else {
            blocks = reply.text.isEmpty ? [] : [["type": "text", "text": .text(reply.text)]]
            blocks += reply.calls.map { ["type": "tool_use", "id": .text($0.id), "name": .text($0.name), "input": $0.input] }
        }
        // 只想了、什么都没说就停了的，不带。
        let isBare = blocks.allSatisfy { ["thinking", "redacted_thinking"].contains($0["type"]?.string ?? "") }
        return isBare ? [] : [["role": "assistant", "content": .list(blocks)]]
    }

    private static func openai(_ reply: Reply, _ isSame: Bool, _ isOwn: Bool) -> [JSON] {
        if reply.isEmpty { return [] }
        var out: [String: JSON] = ["role": "assistant", "content": reply.text.isEmpty ? .null : .text(reply.text)]
        if !reply.calls.isEmpty {
            out["tool_calls"] = .list(reply.calls.map { call in
                var one: [String: JSON] = ["id": .text(call.id), "type": "function", "function": ["name": .text(call.name), "arguments": .text(call.input.written)]]
                if isOwn { one.merge(call.extra ?? [:]) { own, _ in own } }
                return .fields(one)
            })
        }
        if isSame { out.merge((reply.keep ?? [:]).filter { isOwn || $0.key == "reasoning_content" }) { own, _ in own } }
        return [.fields(out)]
    }

    /// 要做的事都得有个交代，不然对面不收。停在半路的，补一句没做。
    private static func mended(_ messages: [Message]) -> [Message] {
        var out: [Message] = []
        for (at, message) in messages.enumerated() {
            switch message {
            case let .assistant(reply) where !reply.calls.isEmpty:
                out.append(message)
                var done: [Outcome] = []
                if at + 1 < messages.count, case let .outcomes(given) = messages[at + 1] { done = given }
                let missing = reply.calls.filter { call in !done.contains { $0.id == call.id } }
                out.append(.outcomes(done + missing.map { Outcome(id: $0.id, said: Cleaned(cleaning: "停下了，没有做"), isError: true) }))
            case .outcomes: continue
            default: out.append(message)
            }
        }
        return out
    }

    /// 从头到这里的指纹。
    private struct Stamp {
        private(set) var now: String

        init(_ ask: Ask) { now = Digest.hex(JSON.list([.text(ask.system?.text ?? ""), .list(Speaker.tools(ask))]).data) }

        mutating func add(_ message: JSON) { if message.list?.isEmpty == false { now = Digest.hex(Data(now.utf8) + message.data) } }
    }
}
