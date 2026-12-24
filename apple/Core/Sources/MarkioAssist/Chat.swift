import Foundation
import MarkioLibrary

/// 一段对话。存在本机，不同步。
public struct Chat: Identifiable, Hashable, Sendable, Codable {
    /// 问了一句，和它答的。
    public struct Turn: Identifiable, Hashable, Sendable, Codable {
        public var id = UUID()
        /// 人打的原话，给人看的。
        public var question: String
        /// 带着什么，标签上的名字。
        public var carried: [String] = []
        /// 没发出去的几处。
        public var withheld = 0
        /// 太长没给它看的多少字。
        public var missing = 0
        public var answer = ""
        public var thinking = ""
        /// 想了几秒。
        public var thought: Double?
        public var steps: [Step] = []
        public var proposals: [Proposal] = []
        /// 编了号的几段，答里的 `[3]` 点了跳过去。
        public var cites: [Cite] = []
        public var usage = Usage()
        public var end = End.done
        /// 没成是因为什么。
        public var trouble: String?
        /// 前面说过的有几次没带上，有几次只带了问答、没带正文。
        public var dropped = 0
        public var bared = 0
        /// 真发出去的和真收回来的，下一句要一个字不改地带着。头一条是问的这一句，带着的东西都在里面，重来就再发它。
        var sent: [Message] = []
        /// 光是问的那句话，不带别的。
        var asked: Cleaned?
        /// 带过哪几样东西。
        var stamps: [String] = []
        /// 前面带过、这一句里没再带的那几样。前面的放不下了，这一句里要补上。
        var leans: [String] = []
        /// 只许在哪里翻，接着说的时候也一样。
        var scope: Scope?
        var tag: String?
        var usesTools = false

        public init(question: String, carried: [String] = []) { (self.question, self.carried) = (question, carried) }

        /// 真发出去过。没有的要重新备料。
        public var isAsked: Bool { if case .user? = sent.first { true } else { false } }

        /// 问了、也答了的，才带给下一句。
        var told: [Message] { if case .user? = sent.last { sent.dropLast() } else { sent } }

        /// 太长断了、翻了太多轮的，有东西可以接着，才能接着说。
        public var canGoOn: Bool { [.long, .pause, .tool].contains(end) && !told.isEmpty }
        /// 说出来过点什么。
        public var hasWords: Bool { !answer.isEmpty || !proposals.isEmpty }
    }

    public var id = UUID()
    /// 人起的名字，没起就是头一句问话。
    public var name: String?
    public var created: Date
    public var modified: Date
    public var turns: [Turn] = []

    public init(now: Date = .now) { (created, modified) = (now, now) }

    public var title: String {
        if let name, !name.isEmpty { return name }
        let first = turns.first?.question.split(whereSeparator: \.isNewline).first.map { $0.trimmingCharacters(in: .whitespaces) } ?? ""
        return first.isEmpty ? "新的对话" : first.count > 24 ? first.prefix(24) + "…" : first
    }

    /// 一共用了多少。
    public var usage: Usage { turns.reduce(Usage()) { $0 + $1.usage } }

    var lastNumber: Int { turns.flatMap(\.cites).map(\.number).max() ?? 0 }

    /// 写成一篇笔记。
    public var note: String {
        // 后面的回答也会用前面编过的号。
        let cites = turns.flatMap(\.cites)
        var out = "# \(title)\n"
        for turn in turns {
            out += "\n" + turn.question.split(omittingEmptySubsequences: false, whereSeparator: \.isNewline).map { $0.isEmpty ? ">" : "> \($0)" }.joined(separator: "\n") + "\n"
            if !turn.answer.isEmpty { out += "\n" + Chat.linked(turn.answer, cites).trimmingCharacters(in: .newlines) + "\n" }
        }
        return out
    }

    /// `[3]` 离开了对话就没处点了，换成指着那一篇的双链。代码里的不是编号。
    public static func linked(_ answer: String, _ cites: [Cite]) -> String {
        let names = Dictionary(cites.map { ($0.number, $0.name) }) { first, _ in first }
        guard !names.isEmpty else { return answer }
        var numbers = Numbers(names.keys) { number, before in
            let name = names[number] ?? ""
            return name.contains { "[]|#\n".contains($0) } ? "（\(name)）" : (before?.isWhitespace == true ? "" : " ") + "[[\(name)]]"
        }
        return numbers.feed(answer) + numbers.finish()
    }
}

/// 单子上的一条，不把整段对话都读进界面。
public struct ChatCard: Identifiable, Hashable, Sendable {
    public var id: UUID
    public var title: String
    public var modified: Date
}

/// 以前存的少了几样、哪一样认不得，别的照旧，不能因为添了一样就整段读不出来。
extension Chat.Turn {
    public init(from decoder: any Decoder) throws {
        let box = try decoder.container(keyedBy: CodingKeys.self)
        func take<T: Decodable>(_ key: CodingKeys, _ usual: T) throws -> T { try box.decodeIfPresent(T.self, forKey: key) ?? usual }
        self.init(question: try box.decode(String.self, forKey: .question), carried: try take(.carried, []))
        (id, withheld, missing, dropped, bared) = (try box.decode(UUID.self, forKey: .id), try take(.withheld, 0), try take(.missing, 0), try take(.dropped, 0), try take(.bared, 0))
        (answer, thinking, thought) = (try take(.answer, ""), try take(.thinking, ""), try box.decodeIfPresent(Double.self, forKey: .thought))
        (steps, proposals, cites, usage) = (try take(.steps, []), try take(.proposals, []), try take(.cites, []), try take(.usage, Usage()))
        (end, trouble) = (try take(.end, .done), try box.decodeIfPresent(String.self, forKey: .trouble))
        (sent, asked, stamps, leans) = (try take(.sent, []), try box.decodeIfPresent(Cleaned.self, forKey: .asked), try take(.stamps, []), try take(.leans, []))
        (scope, tag, usesTools) = (try box.decodeIfPresent(Scope.self, forKey: .scope), try box.decodeIfPresent(String.self, forKey: .tag), try take(.usesTools, false))
    }
}

/// 存着的全部对话，一个一个文件，在 `home/chats` 里。几个窗口共用一份。
public actor Chats {
    private let folder: URL
    private var known: [UUID: Chat]?
    /// 删掉的。正说着的那一段删了，停下来的时候不能又存回去。
    private var gone: Set<UUID> = []

    public init(home: URL) { folder = home.appending(path: "chats", directoryHint: .isDirectory) }

    private func file(_ id: UUID) -> URL { folder.appending(path: id.uuidString + ".json") }

    private func all() -> [UUID: Chat] {
        if let known { return known }
        let disk = FileManager.default
        // 还没有这个文件夹是没说过话。别的读不出来，这次先不记着，下次再看。
        guard let files = try? disk.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil) else {
            if !disk.fileExists(atPath: folder.path(percentEncoded: false)) { known = [:] }
            return [:]
        }
        var out: [UUID: Chat] = [:]
        for file in files where file.pathExtension == "json" {
            guard let data = try? Data(contentsOf: file) else { continue }
            // 坏了的挪到一边留着，不能让后来存的盖掉它。
            if let one = try? JSONDecoder().decode(Chat.self, from: data) { out[one.id] = one } else { try? disk.moveItem(at: file, to: file.appendingPathExtension("bad")) }
        }
        known = out
        return out
    }

    /// 最近说过的在前。`words` 是在名字和说过的话里找。
    public func list(_ words: String = "") -> [ChatCard] {
        let words = words.trimmingCharacters(in: .whitespacesAndNewlines)
        return all().values.filter { chat in
            words.isEmpty || chat.title.localizedStandardContains(words) || chat.turns.contains { $0.question.localizedStandardContains(words) || $0.answer.localizedStandardContains(words) }
        }.sorted { ($1.modified.timeIntervalSinceReferenceDate, $0.id.uuidString) < ($0.modified.timeIntervalSinceReferenceDate, $1.id.uuidString) }
            .map { ChatCard(id: $0.id, title: $0.title, modified: $0.modified) }
    }

    public func open(_ id: UUID) -> Chat? { all()[id] }

    /// 没说过话的不存。
    public func save(_ chat: Chat) throws {
        guard !chat.turns.isEmpty, !gone.contains(chat.id) else { return }
        // 先记着：没存进去的，再试的时候还拿得出来。
        var all = all()
        all[chat.id] = chat
        known = all
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Self.keep(try JSONEncoder().encode(chat), at: file(chat.id))
    }

    /// 只改这一轮，别的窗口在同一段对话里添的都留着。`old` 是重来时换掉的那一轮。返回合好的，删掉了的是空的。
    public func put(_ turn: Chat.Turn, in own: Chat, instead old: UUID? = nil) throws -> Chat? {
        guard !gone.contains(own.id) else { return nil }
        var chat = all()[own.id] ?? own
        if let at = chat.turns.firstIndex(where: { $0.id == turn.id }) ?? chat.turns.firstIndex(where: { $0.id == old }) { chat.turns[at] = turn } else { chat.turns.append(turn) }
        chat.modified = .now
        try save(chat)
        return chat
    }

    /// 没存进去的再存一次。
    public func save(_ id: UUID) throws { if let chat = all()[id] { try save(chat) } }

    /// 先写在旁边、落了盘，再换上去。断电了，旧的新的总有一份在。
    private static func keep(_ data: Data, at url: URL) throws {
        let beside = url.appendingPathExtension("new")
        do {
            try data.write(to: beside)
            let file = try FileHandle(forWritingTo: beside)
            defer { try? file.close() }
            try file.synchronize()
            guard Foundation.rename(beside.path(percentEncoded: false), url.path(percentEncoded: false)) == 0 else { throw CocoaError(.fileWriteUnknown) }
        } catch {
            try? FileManager.default.removeItem(at: beside)
            throw error
        }
    }

    public func rename(_ id: UUID, to name: String) throws {
        guard var chat = all()[id] else { return }
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        chat.name = name.isEmpty ? nil : name
        try save(chat)
    }

    public func delete(_ id: UUID) throws {
        _ = all()
        gone.insert(id)
        known?[id] = nil
        if FileManager.default.fileExists(atPath: file(id).path(percentEncoded: false)) { try FileManager.default.removeItem(at: file(id)) }
    }
}
