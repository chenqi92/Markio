import Foundation

/// 按字节收，自己切行：一个汉字可能断在两包之间，`\r\n` 也可能。
struct Lines {
    private var rest: [UInt8] = []
    /// 上一包正好停在 `\r` 上，下一包开头的 `\n` 和它是一回事。
    private var isHalf = false

    mutating func feed(_ bytes: some Sequence<UInt8>) -> [[UInt8]] {
        var out: [[UInt8]] = []
        for byte in bytes {
            defer { isHalf = byte == 13 }
            switch byte {
            case 10 where isHalf: continue
            case 10, 13:
                out.append(rest)
                rest = []
            default: rest.append(byte)
            }
        }
        return out
    }

    /// 最后没有换行的那一行。
    mutating func finish() -> [UInt8]? {
        defer { rest = [] }
        return rest.isEmpty ? nil : rest
    }
}

/// 一边收一边认。说完以后 `reply` 是整段，要带回去的都在里面。
struct Listener {
    private(set) var reply: Reply
    private(set) var usage: Usage?
    private(set) var isOver = false

    private let wire: Provider.Wire
    private var lines = Lines()
    /// 几行 `data:` 合起来才是一件的。
    private var pending: [UInt8] = []
    /// 不是流，一次给完的。
    private var whole: [UInt8]?
    private var hasBegun = false
    private var why: End?
    private var blocks: [Int: Block] = [:]
    private var order: [Int] = []
    private var calls: [Int: Rough] = [:]
    private var lead = Lead()
    private var details: [JSON] = []
    /// 有的家要求做工具的那几轮把想的也带回去。
    private var reasoning = ""

    init(_ provider: Provider, model: String) { (wire, reply) = (provider.wire, Reply(provider: provider.id, model: model)) }

    /// 还没攒齐的一块。
    private struct Block {
        var head: [String: JSON]
        var words = ""
        var signature = ""
        var isClosed = false
    }

    private struct Rough {
        var id = "", name = "", input = ""
        var extra: [String: JSON] = [:]
    }

    mutating func feed(_ bytes: some Sequence<UInt8>) -> [Event] {
        guard !isOver else { return [] }
        return lines.feed(bytes).flatMap { line($0) }
    }

    /// 连接到头了。没说停就断的算断了。
    mutating func finish() -> [Event] {
        guard !isOver else { return [] }
        var out = lines.finish().map { line($0) } ?? []
        if isOver { return out }
        if let whole { return out + complete(whole) }
        if !pending.isEmpty { out += took(pending) }
        if !isOver { out += over(why ?? .cut) }
        return out
    }

    private mutating func line(_ line: [UInt8]) -> [Event] {
        guard !isOver else { return [] }
        if whole != nil {
            whole! += line + [10]
            return []
        }
        guard let first = line.first(where: { $0 != 32 && $0 != 9 }) else { return [] }
        // 地址少写了一截，对面拿首页来答。
        if !hasBegun, first == UInt8(ascii: "<") { return over(.failed, .page) }
        if !hasBegun, first == UInt8(ascii: "{") || first == UInt8(ascii: "[") {
            whole = line + [10]
            return []
        }
        let name = Array("data:".utf8)
        guard line.starts(with: name) else {
            // 保活、事件的名字，都不用管。
            hasBegun = hasBegun || line.first == UInt8(ascii: ":") || line.starts(with: Array("event:".utf8))
            return []
        }
        hasBegun = true
        var data = line[name.count...]
        if data.first == 32 { data = data.dropFirst() }
        if data.elementsEqual("[DONE]".utf8) { return over(why ?? .done) }
        pending += pending.isEmpty ? Array(data) : [10] + data
        guard let event = JSON(Data(pending)) else { return [] }
        pending = []
        return took(event)
    }

    private mutating func took(_ data: [UInt8]) -> [Event] { JSON(Data(data)).map { took($0) } ?? [] }

    private mutating func took(_ event: JSON) -> [Event] {
        if let error = event["error"], error != .null { return failed(error) }
        return switch wire {
        case .anthropic: anthropic(event)
        case .openai: openai(event)
        }
    }

    private mutating func failed(_ error: JSON) -> [Event] {
        let code = (error["code"]?.plain ?? error["type"]?.string) ?? "", message = error["message"]?.string ?? error.string ?? ""
        return over(.failed, Fault(code: code, message: message))
    }

    // MARK: 一种说话方式

    private mutating func anthropic(_ event: JSON) -> [Event] {
        let at = event["index"]?.int ?? 0
        switch event["type"]?.string {
        case "message_start": return count(event["message"]?["usage"])
        case "content_block_start":
            guard let head = event["content_block"]?.fields else { return [] }
            blocks[at] = Block(head: head)
            order.append(at)
            switch head["type"]?.string {
            case "thinking":
                let words = head["thinking"]?.string ?? ""
                blocks[at]?.words = words
                return think(words)
            case "redacted_thinking": return think("")
            case "text":
                let words = head["text"]?.string ?? ""
                blocks[at]?.words = words
                return say(words)
            default: return []
            }
        case "content_block_delta":
            guard let delta = event["delta"] else { return [] }
            switch delta["type"]?.string {
            case "text_delta":
                let words = delta["text"]?.string ?? ""
                blocks[at]?.words += words
                return say(words)
            case "thinking_delta":
                let words = delta["thinking"]?.string ?? ""
                blocks[at]?.words += words
                return think(words)
            case "signature_delta": blocks[at]?.signature += delta["signature"]?.string ?? ""
            case "input_json_delta": blocks[at]?.words += delta["partial_json"]?.string ?? ""
            default: break
            }
        case "content_block_stop": blocks[at]?.isClosed = true
        case "message_delta":
            if let stop = event["delta"]?["stop_reason"]?.string {
                why = switch stop {
                case "max_tokens", "model_context_window_exceeded": .long
                case "tool_use": .tool
                case "refusal": .refused
                case "pause_turn": .pause
                default: .done
                }
            }
            return count(event["usage"])
        case "message_stop": return over(why ?? .done)
        default: break
        }
        return []
    }

    private func call(_ block: Block) -> Call? {
        guard let id = block.head["id"]?.string, let name = block.head["name"]?.string else { return nil }
        let given = block.words.isEmpty ? block.head["input"] ?? [:] : JSON(block.words)
        guard let input = given, input.fields != nil else { return nil }
        return Call(id: id, name: name, input: input)
    }

    /// 要做的几件，收全了的才算。
    private var tools: [Call] {
        order.compactMap { at in blocks[at].flatMap { $0.isClosed && $0.head["type"]?.string == "tool_use" ? call($0) : nil } }
    }

    /// 要原样带回去的整段。没收全的思考、断在半截的参数，带回去对面不认，去掉。
    private var content: [JSON] {
        order.compactMap { at in
            guard let block = blocks[at] else { return nil }
            var head = block.head
            switch head["type"]?.string {
            case "thinking":
                guard block.isClosed, !block.signature.isEmpty else { return nil }
                (head["thinking"], head["signature"]) = (.text(block.words), .text(block.signature))
            case "text":
                if block.words.isEmpty { return nil }
                head["text"] = .text(block.words)
            case "tool_use":
                guard block.isClosed, let call = call(block), reply.calls.contains(call) else { return nil }
                head["input"] = call.input
            default: if !block.isClosed { return nil }
            }
            return .fields(head)
        }
    }

    private mutating func count(_ usage: JSON?) -> [Event] {
        guard let usage else { return [] }
        var now = self.usage ?? Usage()
        if let read = usage["input_tokens"]?.int {
            // 用缓存的也算读进去的。
            now.read = max(now.read, read + (usage["cache_read_input_tokens"]?.int ?? 0) + (usage["cache_creation_input_tokens"]?.int ?? 0))
        }
        if let wrote = usage["output_tokens"]?.int { now.wrote = wrote }
        self.usage = now
        return [.usage(now)]
    }

    // MARK: 另一种

    private mutating func openai(_ event: JSON) -> [Event] {
        var out: [Event] = []
        if let usage = event["usage"], usage.fields != nil {
            let now = Usage(read: usage["prompt_tokens"]?.int ?? 0, wrote: usage["completion_tokens"]?.int ?? 0)
            self.usage = now
            out.append(.usage(now))
        }
        guard let choice = event["choices"]?.list?.first else { return out }
        if let delta = choice["delta"] ?? choice["message"] { out += words(delta) }
        if let stop = choice["finish_reason"]?.string {
            why = switch stop {
            case "length": .long
            case "tool_calls", "function_call": .tool
            case "content_filter": .refused
            default: .done
            }
        }
        return out
    }

    private mutating func words(_ delta: JSON) -> [Event] {
        var out: [Event] = []
        if let words = delta["reasoning_content"]?.string ?? delta["reasoning"]?.string, !words.isEmpty { out += think(words) }
        reasoning += delta["reasoning_content"]?.string ?? ""
        for detail in delta["reasoning_details"]?.list ?? [] { gather(detail) }
        switch delta["content"] {
        case let .text(words)?: out += lead.feed(words).flatMap { sort($0) }
        // 有的家把思考和正文分成几段放在一起给。
        case let .list(parts)?:
            for part in parts {
                if let words = part["text"]?.string { out += lead.feed(words).flatMap { sort($0) } }
                for own in part["thinking"]?.list ?? [] { if let words = own["text"]?.string { out += think(words) } }
            }
        default: break
        }
        if let words = delta["refusal"]?.string, !words.isEmpty {
            out += say(words)
            why = .refused
        }
        for one in delta["tool_calls"]?.list ?? [] { gather(call: one) }
        return out
    }

    private mutating func sort(_ piece: Lead.Piece) -> [Event] {
        switch piece {
        case let .thinking(words): think(words)
        case let .text(words): say(words)
        }
    }

    /// 参数碎着来，照第几个拼起来。
    private mutating func gather(call one: JSON) {
        let id = one["id"]?.string ?? "", known = id.isEmpty ? nil : calls.first { $0.value.id == id }?.key
        // 有的家不写是第几个：编号是新的就算又来了一个，不然接着上一个。
        let at = one["index"]?.int ?? known ?? (id.isEmpty ? max(0, calls.count - 1) : calls.count)
        var rough = calls[at] ?? Rough()
        if !id.isEmpty { rough.id = id }
        rough.name += one["function"]?["name"]?.string ?? ""
        switch one["function"]?["arguments"] {
        case let .text(words)?: rough.input += words
        case let given? where given.fields != nil: rough.input = given.written
        default: break
        }
        if let extra = one["extra_content"], extra != .null { rough.extra["extra_content"] = extra }
        calls[at] = rough
    }

    /// 要原样带回去的思考，照编号一段段接起来。
    private mutating func gather(_ detail: JSON) {
        guard var new = detail.fields else { return }
        guard let at = details.firstIndex(where: { $0["index"] == detail["index"] && $0["type"] == detail["type"] }), detail["index"] != nil, var old = details[at].fields else {
            return details.append(detail)
        }
        for key in ["text", "summary", "data"] {
            if let more = new[key]?.string, let was = old[key]?.string { new[key] = .text(was + more) }
        }
        old.merge(new) { was, now in now == .null ? was : now }
        details[at] = .fields(old)
    }

    // MARK: 收尾

    private mutating func say(_ words: String) -> [Event] {
        guard !words.isEmpty else { return [] }
        reply.text += words
        return [.text(words)]
    }

    private mutating func think(_ words: String) -> [Event] {
        reply.thinking += words
        return [.thinking(words)]
    }

    private mutating func over(_ end: End, _ fault: Fault? = nil) -> [Event] {
        isOver = true
        var (end, out) = (end, lead.finish().flatMap { sort($0) })
        // 出错的、断了的，一件都不做：也许只收到了一半。
        let isWhole = end != .failed && end != .cut
        switch wire {
        case .anthropic:
            if isWhole { reply.calls = tools }
            reply.content = content
        case .openai:
            for (at, rough) in calls.sorted(by: { $0.key < $1.key }) where isWhole {
                guard !rough.name.isEmpty, let input = rough.input.allSatisfy(\.isWhitespace) ? [:] : JSON(rough.input), input.fields != nil else { continue }
                var call = Call(id: rough.id.isEmpty ? "call_\(at)" : rough.id, name: rough.name, input: input)
                if !rough.extra.isEmpty { call.extra = rough.extra }
                reply.calls.append(call)
            }
            var keep: [String: JSON] = details.isEmpty ? [:] : ["reasoning_details": .list(details)]
            if !reply.calls.isEmpty, !reasoning.isEmpty { keep["reasoning_content"] = .text(reasoning) }
            if !keep.isEmpty { reply.keep = keep }
            // 有的家要做工具也只说“停了”。
            if end == .done, !reply.calls.isEmpty { end = .tool }
        }
        out += reply.calls.map(Event.tool)
        // 说要做工具，参数却断在半截，没有一件做得了。
        if end == .tool, reply.calls.isEmpty { end = calls.isEmpty && !order.contains { blocks[$0]?.head["type"]?.string == "tool_use" } ? .done : .cut }
        return out + [.end(end, fault)]
    }

    /// 一次给完的那种。
    private mutating func complete(_ bytes: [UInt8]) -> [Event] {
        whole = nil
        guard let all = JSON(Data(bytes)) else { return over(.failed, Fault(code: "", message: "")) }
        if let error = all["error"], error != .null { return failed(error) }
        switch wire {
        case .openai:
            guard all["choices"]?.list?.isEmpty == false else { return over(.failed, Fault(code: "", message: "")) }
            return openai(all) + over(why ?? .done)
        case .anthropic:
            guard let content = all["content"]?.list else { return over(.failed, Fault(code: "", message: "")) }
            var out = count(all["usage"])
            for (at, block) in content.enumerated() {
                out += anthropic(["type": "content_block_start", "index": .int(at), "content_block": block])
                blocks[at]?.signature = block["signature"]?.string ?? ""
                out += anthropic(["type": "content_block_stop", "index": .int(at)])
            }
            _ = anthropic(["type": "message_delta", "delta": ["stop_reason": all["stop_reason"] ?? "end_turn"]])
            return out + over(why ?? .done)
        }
    }
}

/// 本机模型把思考写在正文开头的 `<think>…</think>` 里。
private struct Lead {
    enum Piece { case thinking(String), text(String) }
    private enum State { case start, thinking, after, text }

    private var state = State.start
    /// 还看不出是什么的几个字。
    private var held = ""
    private var hasThought = false
    private static let open = "<think>", close = "</think>"

    mutating func feed(_ words: String) -> [Piece] {
        if state == .text { return words.isEmpty ? [] : [.text(words)] }
        held += words
        var out: [Piece] = []
        while true {
            switch state {
            case .start:
                let rest = held.drop(while: \.isWhitespace)
                if rest.hasPrefix(Self.open) {
                    (state, held) = (.thinking, String(rest.dropFirst(Self.open.count)))
                    out.append(.thinking(""))
                    continue
                }
                if rest.isEmpty || Self.open.hasPrefix(rest) { return out }
                state = .text
            case .thinking:
                if !hasThought { held = String(held.drop(while: \.isWhitespace)) }
                if let end = held.range(of: Self.close) {
                    out.append(.thinking(Self.trimmed(held[..<end.lowerBound])))
                    (state, held) = (.after, String(held[end.upperBound...]))
                    continue
                }
                // 末尾像是收尾记号的开头，和末尾的空白，先留着。
                let keep = (1..<Self.close.count).reversed().first { held.hasSuffix(Self.close.prefix($0)) } ?? 0
                let sure = Self.trimmed(held.dropLast(keep))
                if !sure.isEmpty {
                    out.append(.thinking(sure))
                    (held, hasThought) = (String(held.dropFirst(sure.count)), true)
                }
                return out
            case .after:
                held = String(held.drop(while: \.isWhitespace))
                if held.isEmpty { return out }
                state = .text
            case .text:
                if !held.isEmpty { out.append(.text(held)) }
                held = ""
                return out
            }
        }
    }

    mutating func finish() -> [Piece] {
        defer { held = "" }
        guard !held.isEmpty else { return [] }
        return switch state {
        case .thinking: [.thinking(held)]
        case .start, .text: [.text(held)]
        case .after: []
        }
    }

    private static func trimmed(_ text: Substring) -> String { String(text.reversed().drop(while: \.isWhitespace).reversed()) }
}
