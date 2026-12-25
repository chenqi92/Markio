import Foundation
import MarkioLibrary

/// 往下说一句要的全部：说什么、带着什么、问谁。
public struct Prompt: Sendable {
    public var words: String
    /// 屏幕上写成什么。点了“总结”的，写总结两个字就够了。
    public var name: String?
    /// 标签上的名字。
    public var carried: [String]
    public var materials: [Material]
    /// 带着的那几样是什么，跟着这一轮存下来。
    public var loads: [Load]?
    /// 要在哪里找段落。空的是不找。
    public var scope: Scope?
    public var tag: String?
    /// 让它自己翻。
    public var usesTools: Bool
    /// 换一种找法，连意思相近的一起。不成就照字面找。
    public var finds: (@Sendable (String, Scope, String?, Int) async throws -> [Cited])?

    public init(_ words: String, name: String? = nil, carried: [String] = [], materials: [Material] = [], scope: Scope? = nil, tag: String? = nil, usesTools: Bool = false) {
        (self.words, self.name, self.carried, self.materials, self.scope, self.tag, self.usesTools) = (words, name, carried, materials, scope, tag, usesTools)
    }
}

extension Chat {
    /// 正在说的一句。一件件事传进来，`turn` 跟着变，界面照着它画。
    public struct Live: Sendable {
        public private(set) var turn: Turn
        /// 刚添上去的字，编号对不上的已经去掉了。
        public private(set) var fresh = ""
        private var numbers: Numbers
        private var began: Date?

        init(_ turn: Turn, known: Set<Int>) { (self.turn, numbers) = (turn, Numbers(known)) }

        /// 屏幕上备料之前就摆了一轮，编号照它的，不然说完了认不出是同一轮。
        public mutating func call(it id: UUID) { turn.id = id }

        public mutating func hear(_ heard: Dialogue.Heard, now: Date = .now) {
            fresh = ""
            switch heard {
            case let .text(words):
                settleThought(now)
                fresh = numbers.feed(words)
                turn.answer += fresh
            case let .thinking(words):
                if began == nil { began = now }
                turn.thinking += words
            case let .step(step):
                settleThought(now)
                // 做工具之前说的话，和做完以后说的，分成两段。
                if !turn.answer.isEmpty, !turn.answer.hasSuffix("\n\n") {
                    fresh = numbers.finish() + "\n\n"
                    turn.answer += fresh
                }
                if let at = turn.steps.firstIndex(where: { $0.id == step.id }) { turn.steps[at] = step } else { turn.steps.append(step) }
            case let .proposal(one): turn.proposals.append(one)
            case let .usage(usage): turn.usage = usage
            case let .over(end, fault, said):
                settleThought(now)
                fresh = numbers.finish()
                turn.answer += fresh
                (turn.end, turn.trouble) = (end, fault?.errorDescription)
                turn.sent += said
                // 它自己翻的时候换掉的，也要说。
                for case let .outcomes(all) in said { turn.withheld += all.reduce(0) { $0 + $1.said.count } }
            }
        }

        private mutating func settleThought(_ now: Date) {
            guard let began else { return }
            turn.thought = (turn.thought ?? 0) + max(0, now.timeIntervalSince(began))
            self.began = nil
        }
    }

    /// 发之前备好的。
    public struct Ready: Sendable {
        public var live: Live
        /// 空的是没有什么好问的，已经在本机答了。
        public var ask: Ask?
        public var desk: NoteDesk?
    }

    /// 前面说过的，拣放得下的带上。
    private struct Past {
        var messages: [Message] = []
        var stamps: Set<String> = []
        var dropped = 0, bared = 0

        /// 给这一句留够 `need` 那么多。先从最早的起去掉附带的正文，还放不下才整轮不带。上一问一答总留着。
        init(_ turns: [Turn], room: Int, need: Int) {
            var all = turns.filter { !$0.told.isEmpty }.map { (turn: $0, messages: $0.told, isBare: false) }, need = need
            func size(_ messages: [Message]) -> Int { messages.reduce(0) { $0 + Room.size($1.words) } }
            // 这一句再长，也不为它把前面的都扔掉。
            func isFull() -> Bool { all.reduce(0) { $0 + size($1.messages) } + min(need, room / 2) > room }
            for at in all.indices where isFull() {
                guard let short = all[at].turn.short, size(short) < size(all[at].messages) else { continue }
                (all[at].messages, all[at].isBare) = (short, true)
                // 去掉的正文要是还带着，这一句里得再给一遍。
                need = room
            }
            while all.count > 1, isFull() {
                all.removeFirst()
                dropped += 1
            }
            messages = all.flatMap(\.messages)
            bared = all.count { $0.isBare }
            stamps = Set(all.filter { !$0.isBare }.flatMap(\.turn.stamps))
        }
    }

    /// 备好这一句。找段落在这里做，一段都没找到就直说，不发。
    public func ready(_ prompt: Prompt, _ catalogue: Catalogue, _ library: Library, to provider: Provider, _ model: ModelInfo) async throws -> Ready {
        let system = catalogue.system + (prompt.usesTools ? "\n" + catalogue.toolSystem : "")
        var room = Room(context: model.context), turn = Turn(question: prompt.name ?? prompt.words, carried: prompt.carried)
        turn.loads = prompt.loads
        room.take(system)
        var found: [(name: String, cited: Cited)] = []
        if let scope = prompt.scope, !prompt.usesTools {
            let places = await library.places
            let near = try await prompt.finds?(prompt.words, scope, prompt.tag, 12), plain = near == nil ? try await library.answers(prompt.words, in: scope, tagged: prompt.tag, most: 12).found : []
            found = (near ?? plain).map { one in
                (places.count > 1 ? (places.first { $0.id == one.card.place }?.name ?? "") + "/" + one.card.path : one.card.path, one)
            }
            // 接着上一句往下问的，这一句里没有新词，拿前面找过的答就行。
            if found.isEmpty, prompt.materials.isEmpty, turns.last?.cites.isEmpty ?? true {
                turn.answer = "笔记里没有写过这个。"
                return Ready(live: Live(turn, known: []), ask: nil, desk: nil)
            }
        }
        let given = Set(turns.filter { !$0.told.isEmpty }.flatMap(\.stamps))
        let need = Room.size(prompt.words) + prompt.materials.reduce(0) { $0 + (given.contains($1.stamp) ? 0 : Room.size($1.text.text)) } + found.reduce(0) { $0 + Room.size($1.cited.clean) + 20 }
        let past = Past(turns, room: room.left, need: need)
        for message in past.messages { room.take(message.words) }
        let question = Question(prompt.words, with: prompt.materials, found: found, known: past.stamps, after: lastNumber, room: &room)
        (turn.withheld, turn.missing, turn.cites, turn.stamps) = (question.withheld, question.missing, question.cites, question.stamps)
        (turn.dropped, turn.bared, turn.space) = (past.dropped, past.bared, Room(context: model.context).left)
        turn.leans = prompt.materials.map(\.stamp).filter(past.stamps.contains)
        (turn.sent, turn.asked, turn.scope, turn.tag, turn.usesTools) = ([.user(question.message)], Cleaned(cleaning: prompt.words), prompt.scope, prompt.tag, prompt.usesTools)
        return ready(turn, ask(turn, past.messages, catalogue, provider, model), library, model)
    }

    private func ready(_ turn: Turn, _ ask: Ask, _ library: Library, _ model: ModelInfo) -> Ready {
        let known = Set((turns.flatMap(\.cites) + turn.cites).map(\.number))
        // 前面提议过、还没定的，后面再改同一篇要接着它算。
        let planned = turn.proposals.filter { $0.state == .waiting }.map(\.change)
        // 一起带着的那几篇，不在那一片里也读得了、改得了。
        let also = Set((turn.loads ?? []).compactMap { if case let .doc(id, _) = $0 { id } else { nil } })
        return Ready(live: Live(turn, known: known), ask: ask, desk: turn.usesTools ? NoteDesk(library, in: turn.scope ?? .all, tagged: turn.tag, also: also, context: model.context, planned: planned) : nil)
    }

    private func ask(_ turn: Turn, _ history: [Message], _ catalogue: Catalogue, _ provider: Provider, _ model: ModelInfo) -> Ask {
        let messages = history + turn.sent, hasCalled = messages.contains { if case let .assistant(reply) = $0 { !reply.calls.isEmpty } else { false } }
        var ask = Ask(
            provider, model: model.id, system: Cleaned(cleaning: catalogue.system + (turn.usesTools ? "\n" + catalogue.toolSystem : "")), tools: turn.usesTools || hasCalled ? catalogue.tools : [], messages: messages)
        ask.mayCall = turn.usesTools
        return ask
    }

    /// 前面说过的，拣放得下的带上。问的是前面附着的正文、这回又没带上的，在这一句里补上。换成装得少的模型，这一句自己放不下的也裁好。
    private func recalled(_ turn: Turn, _ catalogue: Catalogue, _ model: ModelInfo) -> (turn: Turn, past: Past) {
        var (turn, room) = (turn, Room(context: model.context))
        room.take(catalogue.system + (turn.usesTools ? "\n" + catalogue.toolSystem : ""))
        while true {
            let past = Past(turns, room: room.left, need: turn.sent.reduce(0) { $0 + Room.size($1.words) }), lost = Set(turn.leans).subtracting(past.stamps)
            guard !lost.isEmpty, case let .user(first)? = turn.sent.first else {
                turn.squeeze(into: room.left - (past.messages + turn.sent.dropFirst()).reduce(0) { $0 + Room.size($1.words) })
                return (turn, past)
            }
            var own = room
            own.take(first.text)
            let from = turns.filter { !lost.isDisjoint(with: $0.stamps) }, (kept, missing) = own.fit(.joined(from.compactMap(\.attached), by: "\n\n"))
            if !kept.isEmpty { turn.sent[0] = .user(.joined([kept, first], by: "\n\n")) }
            turn.missing += missing
            turn.stamps += from.flatMap(\.stamps).filter { !turn.stamps.contains($0) }
            turn.leans.removeAll { lost.contains($0) || turn.stamps.contains($0) }
            turn.withheld = Cleaned.withheld(in: turn.sent[0].words)
        }
    }

    /// 同一句再问一遍，当时带着的一个字不少，重开过也一样。没真发出去过的、那时能翻笔记现在不许了的、那时没放下现在装得更多的返回空的，要重新备料。
    /// `isNew` 是另起一问，旧的那一轮也算前面说过的。
    public func again(_ old: Turn, isNew: Bool = false, usesTools: Bool = true, _ catalogue: Catalogue, _ library: Library, to provider: Provider, _ model: ModelInfo) -> Ready? {
        let space = Room(context: model.context).left
        guard case let .user(first)? = old.sent.first, usesTools || !old.usesTools, old.missing == 0 || space <= old.space ?? space || old.packed == nil else { return nil }
        var turn = Turn(question: old.question, carried: old.carried), own = self
        if !isNew { own.turns = Array(turns.prefix { $0.id != old.id }) }
        (turn.withheld, turn.missing, turn.cites, turn.stamps, turn.leans) = (Cleaned.withheld(in: first.text), old.missing, old.cites, old.stamps, old.leans)
        (turn.sent, turn.asked, turn.loads, turn.scope, turn.tag, turn.usesTools) = ([.user(first)], old.asked, old.loads, old.scope, old.tag, old.usesTools)
        let past: Past
        (turn, past) = own.recalled(turn, catalogue, model)
        (turn.dropped, turn.bared, turn.space) = (past.dropped, past.bared, space)
        return own.ready(turn, own.ask(turn, past.messages, catalogue, provider, model), library, model)
    }

    /// 太长断了，或者翻了太多轮，接着上面往下说。读过的都带着，工具也还能用。
    ///
    /// `usesTools` 是假的，读过的照样带着，不许再翻。
    public func more(_ old: Turn, usesTools: Bool = true, _ catalogue: Catalogue, _ library: Library, to provider: Provider, _ model: ModelInfo) -> Ready {
        var turn = old, own = self
        own.turns = Array(turns.prefix { $0.id != old.id })
        turn.sent = old.told
        // 翻到一半停下的，把结果给它就会接着做，不用再说什么。
        if case .outcomes? = turn.sent.last {} else { turn.sent.append(.user(Cleaned(cleaning: "接着上面断开的地方往下说，不要重复说过的。"))) }
        (turn.trouble, turn.end, turn.usesTools) = (nil, .done, old.usesTools && usesTools)
        let past: Past, withheld = old.withheld
        (turn, past) = own.recalled(turn, catalogue, model)
        turn.withheld = max(withheld, turn.withheld)
        // 这一回又裁掉了的，换回装得多的再重来，也要重新备料。
        if turn.missing > old.missing { turn.space = Room(context: model.context).left }
        return own.ready(turn, own.ask(turn, past.messages, catalogue, provider, model), library, model)
    }
}

extension Chat.Turn {
    /// 这一句里附带的，问的话去掉。
    fileprivate var attached: Cleaned? {
        guard case let .user(first)? = sent.first, let asked, first.text.hasSuffix(asked.text) else { return nil }
        return first.prefix(first.text.utf16.count - asked.text.utf16.count).trimmed
    }

    /// 头一条放不下了：问的话一个字不少，附着的从头再放一遍，放不下的算没给它看。编了号的几段要么整段给，要么不给。
    fileprivate mutating func squeeze(into left: Int) {
        guard case let .user(first)? = sent.first, Room.size(first.text) > left, let asked, let attached else { return }
        let text = attached.text as NSString, whole = NSRange(location: 0, length: text.length), about = Cleaned(cleaning: Question.found)
        // 笔记里也许正好写着这几个字，从后往前认。
        let head = cites.first.map { text.range(of: Question.found + "[\($0.number)] ", options: .backwards) }.flatMap { $0.location == NSNotFound ? nil : $0.location }
        let tail = head.map { NSMaxRange(text.range(of: "\n\n" + Question.rule, options: .backwards, range: NSRange(location: $0, length: whole.length - $0))) - Question.rule.utf16.count - 2 } ?? whole.length
        let rule = head == nil ? attached.part(0..<0) : attached.part(tail..<whole.length).trimmed
        var (room, parts, passages, own) = (Room(left: left), [Cleaned](), [Cleaned](), [Cite]())
        // 收尾的记号和中间的空行也占地方，留够了，同一个模型再来一遍就不会又裁一刀。
        room.take(asked.text + Question.closing + String(repeating: "\n", count: 16) + (head == nil ? "" : about.text + rule.text))
        var (notes, lost) = room.fit(attached.part(0..<(head ?? whole.length)).trimmed)
        // 切在一篇中间的，把它收住。
        if notes.text.components(separatedBy: Question.opening).count > notes.text.components(separatedBy: Question.closing).count { notes = .joined([notes, Cleaned(cleaning: Question.closing)]) }
        if !notes.isEmpty { parts.append(notes) }
        if let head {
            var starts = [head + about.text.utf16.count]
            for cite in cites.dropFirst() {
                let next = text.range(of: "\n\n[\(cite.number)] ", range: NSRange(location: starts.last!, length: tail - starts.last!))
                if next.location == NSNotFound { break }
                starts.append(next.location + 2)
            }
            for (at, cite) in zip(starts.indices, cites) {
                let one = attached.part(starts[at]..<(at + 1 < starts.count ? starts[at + 1] - 2 : tail))
                guard Room.size(one.text) <= room.left || passages.isEmpty else { continue }
                let kept = room.fit(one).kept
                if kept.isEmpty { continue }
                passages.append(kept)
                own.append(cite)
            }
            if !passages.isEmpty { parts += [.joined([about, .joined(passages, by: "\n\n")]), rule] }
        }
        sent[0] = .user(.joined(parts + [asked], by: "\n\n"))
        (cites, withheld) = (own, Cleaned.withheld(in: sent[0].words))
        missing += lost
        // 截过的不算带过整份，下一句还要再带。
        if lost > 0 { (stamps, leans) = ([], []) }
    }

    /// 只留问答，附带的正文、翻过的笔记都不要。没说出话来的就没有。
    fileprivate var short: [Message]? {
        let said = told.compactMap { if case let .assistant(reply) = $0 { reply } else { nil } }, words = said.map(\.text).filter { !$0.isEmpty }.joined(separator: "\n\n")
        guard let last = said.last, !words.isEmpty else { return nil }
        var reply = Reply(provider: last.provider, model: last.model)
        reply.text = words
        return [.user(asked ?? Cleaned(cleaning: question)), .assistant(reply)]
    }
}

extension Message {
    /// 占地方的那些字。
    var words: String {
        switch self {
        case let .user(said): said.text
        case let .assistant(reply): reply.text + reply.calls.map(\.input.written).joined()
        case let .outcomes(all): all.map(\.said.text).joined()
        }
    }
}
