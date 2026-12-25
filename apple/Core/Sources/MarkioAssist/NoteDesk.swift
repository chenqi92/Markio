import Foundation
import MarkioLibrary
import MarkioText

/// 让模型自己翻笔记的那几样工具。读的当场给，改的只记成一张单子。
///
/// 给回去的每一个字也要过清洗。读过的总量有个头，读满了就让它拿手上的答。
public final class NoteDesk: ToolDesk {
    private let library: Library
    private let scope: Scope
    private let tag: String?
    /// 另外带上的几篇，在不在那一片里都翻得到。
    private let also: Set<DocID>
    /// 能不能提议改动。给别的软件用的时候不能。
    private let canWrite: Bool
    private let room: Locked<Room>
    /// 这一次里已经提议过的，后面再改同一篇要接着算。
    private let planned: Locked<[Suggestion]>

    /// 一次最多给这么多。
    private static let most = 12_000

    public init(_ library: Library, in scope: Scope = .all, tagged tag: String? = nil, also: Set<DocID> = [], canWrite: Bool = true, context: Int? = nil, planned: [Suggestion] = []) {
        (self.library, self.scope, self.tag, self.also, self.canWrite, self.planned) = (library, scope, tag, also, canWrite, Locked(planned))
        room = Locked(Room(context: context))
    }

    public func run(_ call: Call, _ tell: @Sendable (Step) -> Void) async -> (outcome: Outcome, proposal: Proposal?) {
        var step = Step(id: call.id, say: Self.doing(call))
        tell(step)
        var proposal: Proposal?
        let said: Cleaned, isError: Bool
        do {
            let done = try await work(call)
            // 读满了，不再往里放。
            let (kept, missing) = room.change { $0.fit(done.said) }
            (said, isError, proposal) = (missing == 0 ? kept : .joined([kept, Cleaned(cleaning: "\n\n已经读了很多，后面放不下了，先拿手上的回答。")]), false, done.proposal)
            step.say = done.say
        } catch {
            (said, isError) = (Cleaned(keeping: error is CancellationError ? "停下了，没有做" : (error as? Trouble)?.message ?? error.localizedDescription), true)
        }
        (step.isDone, step.isError) = (true, isError)
        tell(step)
        return (Outcome(id: call.id, said: said, isError: isError), proposal)
    }

    private static func doing(_ call: Call) -> String {
        let path = (call.input["path"]?.string).map(shown) ?? ""
        return switch call.name {
        case "search_notes": "在找“\(call.input["query"]?.string ?? "")”"
        case "read_note": "在读“\(path)”"
        case "list_notes": "在看“\(call.input["folder"]?.string.flatMap { $0.isEmpty ? nil : $0 } ?? "全部")”里有什么"
        case "list_tags": "在看有哪些标签"
        case "list_tasks": "在看没做完的事"
        case "edit_note", "append_note": "想改“\(path)”"
        case "create_note": "想新建“\(path)”"
        default: "在做 \(call.name)"
        }
    }

    private static func shown(_ path: String) -> String {
        let name = path.split(separator: "/").last.map(String.init) ?? path
        return name.hasSuffix(".md") ? String(name.dropLast(3)) : name
    }

    private struct Done {
        var said: Cleaned, say: String
        var proposal: Proposal?
    }

    private func work(_ call: Call) async throws -> Done {
        let input = call.input
        func need(_ name: String) throws -> String {
            guard let value = input[name]?.string, !value.isEmpty || name == "new" else { throw Trouble(.other, "少了 \(name)") }
            return value
        }
        switch call.name {
        case "search_notes": return try await search(try need("query"), input["folder"]?.string, input["tag"]?.string)
        case "read_note": return try await read(try need("path"), from: max(1, input["from"]?.int ?? 1))
        case "list_notes": return try await list(input["folder"]?.string ?? "")
        case "list_tags": return try await tags()
        case "list_tasks": return try await tasks(input["folder"]?.string ?? "")
        case "edit_note" where canWrite: return try await edit(try need("path"), .swap(old: try need("old"), new: try need("new")))
        case "append_note" where canWrite: return try await edit(try need("path"), .append(try need("text")))
        case "create_note" where canWrite: return try await create(try need("path"), try need("text"))
        default: throw Trouble(.other, "没有“\(call.name)”这个工具")
        }
    }

    // MARK: 路径

    /// 一处来源就只写路径，几处的前面写上来源的名字。
    private func label(_ place: Place.ID, _ path: String) async -> String {
        let places = await library.places
        return places.count > 1 ? (places.first { $0.id == place }?.name ?? "") + "/" + path : path
    }

    /// 翻得到的那几篇。
    private func reach() async throws -> [DocCard] {
        let isWanted = try await library.wanted(scope, tag)
        return try await library.docs().filter { isWanted($0) || also.contains($0.id) }
    }

    /// 翻得到的那几处来源。整个库都翻得到的时候，空着的也算。
    private func sites(_ cards: [DocCard]) async -> [Place] {
        let places = await library.places, own = Set(cards.map(\.place))
        return scope == .all && tag == nil ? places : places.filter { own.contains($0.id) }
    }

    /// 照它写的找到那一篇。写成双链、不带扩展名、只写名字的都认。
    private func find(_ written: String) async throws -> DocCard {
        var path = written.trimmingCharacters(in: CharacterSet(charactersIn: "[]《》“” \n/"))
        if let bar = path.firstIndex(where: { $0 == "|" || $0 == "#" }) { path = String(path[..<bar]) }
        let cards = try await reach(), places = await library.places
        func same(_ card: DocCard, _ path: String) -> Bool { card.path == path || card.path == path + ".md" }
        var found = cards.filter { same($0, path) }
        if found.isEmpty, let slash = path.firstIndex(of: "/"), let place = places.first(where: { $0.name == path[..<slash] }) {
            found = cards.filter { $0.place == place.id && same($0, String(path[path.index(after: slash)...])) }
        }
        if found.isEmpty { found = cards.filter { $0.original == nil && ($0.stem == path || $0.name == path || $0.file == path) } }
        switch found.count {
        case 1: return found[0]
        case 0: throw Trouble(.notFound, "没有“\(written)”这一篇，先用 list_notes 或 search_notes 看看路径")
        default:
            var paths: [String] = []
            for card in found.prefix(8) { paths.append(await label(card.place, card.path)) }
            throw Trouble(.other, "有几篇都对得上，写全路径：\(paths.joined(separator: "、"))")
        }
    }

    /// 文件夹在哪一处。空的是最外面。`cards` 是翻得到的那几篇，别处的就说没有。
    private func folder(_ written: String, _ cards: [DocCard]) async throws -> (place: Place.ID?, path: String) {
        let path = written.trimmingCharacters(in: CharacterSet(charactersIn: " /\n")), places = await library.places
        if path.isEmpty { return (places.count == 1 ? places[0].id : nil, "") }
        let first = path.prefix { $0 != "/" }
        if places.count > 1, let place = await sites(cards).first(where: { $0.name == first }) { return (place.id, String(path.dropFirst(first.count + 1))) }
        if let card = cards.first(where: { $0.path.hasPrefix(path + "/") }) { return (card.place, path) }
        throw Trouble(.notFound, "没有“\(written)”这个文件夹")
    }

    // MARK: 只读的

    private func search(_ query: String, _ folder: String?, _ tag: String?) async throws -> Done {
        var cards = try await reach()
        if let folder, !folder.isEmpty, case let (place?, path) = try await self.folder(folder, cards) { cards.removeAll { !($0.place == place && (path.isEmpty || $0.path.hasPrefix(path + "/"))) } }
        // 先定下是哪几篇再找，别处写得再多也挤不掉这里的。
        let ids = cards.map(\.id)
        // 先按段打分，一段都没有再照字面找。
        var found = try await library.answers(query, in: .docs(ids), tagged: tag, most: 8).found.map { ($0.card, $0.section, Cleaned.stored($0.clean), $0.range) }
        if found.isEmpty, tag == nil {
            let hits = try await library.search(query, within: Set(ids), limit: 8)
            found = try await library.cleaned(hits).compactMap { hit, clean in hit.range.map { (hit.card, "", Self.around(query, Cleaned.stored(clean)), $0) } }
        }
        guard !found.isEmpty else { return Done(said: Cleaned(cleaning: "没有找到。换个说法再试，或者就是没写过。"), say: "找“\(query)”，没有找到") }
        var parts: [Cleaned] = []
        for (card, section, text, range) in found {
            let line = await self.line(of: range.lowerBound, in: card)
            parts.append(.joined([Cleaned(cleaning: "\(await label(card.place, card.path))\(section.isEmpty ? "" : " · \(section)")（第 \(line) 行）\n"), text]))
        }
        return Done(said: .joined(parts, by: "\n\n"), say: "找“\(query)”，看了 \(found.count) 段")
    }

    /// 很长的一块只给找到的那几个字前后。先洗再切。
    private static func around(_ query: String, _ text: Cleaned) -> Cleaned {
        let most = 1200, whole = text.text.utf16.count
        if whole <= most { return text }
        let at = query.split(whereSeparator: \.isWhitespace).compactMap { text.text.range(of: $0, options: .caseInsensitive)?.lowerBound.utf16Offset(in: text.text) }.min() ?? 0
        return text.suffix(whole - max(0, min(at - most / 3, whole - most))).prefix(most)
    }

    private func text(_ card: DocCard) async throws -> String { try await library.open(card.id, quietly: true).text }

    private func line(of place: Int, in card: DocCard) async -> Int {
        guard let text = try? await text(card) else { return 1 }
        return text.utf16.prefix(place).count { $0 == 10 } + 1
    }

    private func read(_ path: String, from: Int) async throws -> Done {
        let card = try await find(path), text = try await text(card), lines = LineIndex(Array(text.utf16)), name = await label(card.place, card.path)
        guard from <= lines.count else { throw Trouble(.other, "“\(name)”只有 \(lines.count) 行") }
        let start = lines.range(of: from - 1).lowerBound
        var room = Room(context: Self.most * 10 / 7)
        let (held, missing) = Held(text, start..<text.utf16.count).fitted(in: &room)
        // 断在一行的末尾，接着读的时候从下一行起。
        let next = lines.line(at: held.range.upperBound) + 1, isWhole = from == 1 && missing == 0
        let head = Cleaned(cleaning: isWhole ? "\(name)，共 \(lines.count) 行\n\n" : "\(name)，共 \(lines.count) 行，从第 \(from) 行起\n\n")
        let tail = Cleaned(cleaning: missing == 0 ? "" : "\n\n后面还有，从第 \(max(next, from + 1)) 行接着读")
        return Done(said: .joined([head, held.cleaned, tail]), say: isWhole ? "读了“\(card.name)”" : "读了“\(card.name)”的一段")
    }

    private func list(_ folder: String) async throws -> Done {
        let cards = try await reach(), (place, path) = try await self.folder(folder, cards)
        guard let place else {
            // 几处来源，先说有哪几处。
            let names = await sites(cards).map { place in "\(place.name)/（\(cards.count { $0.place == place.id }) 篇）" }
            return Done(said: Cleaned(cleaning: names.joined(separator: "\n")), say: "看了有哪几处笔记")
        }
        let lead = path.isEmpty ? "" : path + "/", inside = cards.filter { $0.place == place && $0.path.hasPrefix(lead) }
        var (folders, files) = ([String: Int](), [String]())
        for card in inside {
            let rest = card.path.dropFirst(lead.count)
            if let slash = rest.firstIndex(of: "/") { folders[String(rest[..<slash]), default: 0] += 1 } else { files.append(String(rest)) }
        }
        let all = folders.sorted { Natural.isBefore($0.key, $1.key) }.map { "\($0.key)/（\($0.value) 篇）" } + files.sorted(by: Natural.isBefore), most = 200
        let said = all.isEmpty ? "这里面没有笔记" : all.prefix(most).joined(separator: "\n") + (all.count > most ? "\n还有 \(all.count - most) 个没列" : "")
        return Done(said: Cleaned(cleaning: said), say: "看了“\(path.isEmpty ? "全部" : path)”里有什么")
    }

    private func tags() async throws -> Done {
        let isWhole = scope == .all && tag == nil, all = try await isWhole ? library.tags() : library.tags(within: Set(reach().map(\.id)))
        return Done(said: Cleaned(cleaning: all.isEmpty ? "一个标签都没有" : all.prefix(500).map { "#\($0.name) \($0.count)" }.joined(separator: "\n")), say: "看了有哪些标签")
    }

    private func tasks(_ folder: String) async throws -> Done {
        let cards = try await reach(), ids = Set(cards.map(\.id)), (place, path) = try await self.folder(folder, cards), most = 200
        let all = try await library.todos().filter { todo in
            ids.contains(todo.card.id) && (place == nil || todo.card.place == place) && (path.isEmpty || todo.card.path.hasPrefix(path + "/"))
        }
        var (lines, texts) = ([Cleaned](), [DocID: (sieve: Sieve, lines: LineIndex)]())
        for todo in all.prefix(most) {
            if texts[todo.card.id] == nil {
                let sieve = Sieve((try? await text(todo.card)) ?? "")
                texts[todo.card.id] = (sieve, LineIndex(sieve.units))
            }
            // 从整篇里取这一行，光看一行认不出它在私钥中间。
            guard let (sieve, index) = texts[todo.card.id], todo.mark < sieve.units.count else { continue }
            let line = index.line(at: todo.mark), end = index.range(of: line).upperBound
            let words = sieve.cleaned(min(todo.mark + 2, end)..<end)
            lines.append(.joined([Cleaned(cleaning: "- [ ] "), words.trimmed, Cleaned(cleaning: "（\(await label(todo.card.place, todo.card.path))，第 \(line + 1) 行）")]))
        }
        if all.count > most { lines.append(Cleaned(cleaning: "还有 \(all.count - most) 件没列")) }
        return Done(said: lines.isEmpty ? Cleaned(cleaning: "没有没做完的事") : .joined(lines, by: "\n"), say: "看了没做完的事")
    }

    // MARK: 要改的

    private static func refuseMarks(_ words: String...) throws {
        if words.contains(where: { Cleaned.withheld(in: $0) > 0 }) { throw Trouble(.other, "里面有没发给你的内容，挑一段没有它的来改") }
    }

    private func edit(_ path: String, _ kind: Suggestion.Kind) async throws -> Done {
        switch kind {
        case let .swap(old, new):
            try Self.refuseMarks(old, new)
            if old == new { throw Trouble(.other, "old 和 new 一样，没有要改的") }
        case let .append(text), let .create(text): try Self.refuseMarks(text)
        }
        let card = try await find(path), name = await label(card.place, card.path), one = Suggestion(place: card.place, path: card.path, kind: kind)
        if await library.places.first(where: { $0.id == card.place })?.isReadOnly == true { throw Trouble(.readOnly, "“\(name)”所在的来源只能看，改不了") }
        // 前面提过的几处当成已经改好了，接着往下对。
        var text = try await text(card)
        for last in planned.value where last.place == card.place && last.path == card.path {
            if let edit = try? last.edit(in: text), let next = try? Edits.apply([edit], to: text) { text = next }
        }
        _ = try one.edit(in: text)
        planned.change { $0.append(one) }
        return Done(said: Cleaned(cleaning: "记下了，还没有改，等他点头。"), say: "提议改“\(card.name)”", proposal: Proposal(label: name, change: one))
    }

    private func create(_ written: String, _ text: String) async throws -> Done {
        try Self.refuseMarks(text)
        var path = written.trimmingCharacters(in: CharacterSet(charactersIn: " /\n"))
        if !path.lowercased().hasSuffix(".md") { path += ".md" }
        let places = await library.places.filter { !$0.isReadOnly }
        var place = places.first?.id
        if case let .place(own) = scope { place = own }
        if case let .folder(_, own) = scope { place = own }
        if await library.places.count > 1, let named = places.first(where: { path.hasPrefix($0.name + "/") }) { (place, path) = (named.id, String(path.dropFirst(named.name.count + 1))) }
        guard let place, places.contains(where: { $0.id == place }) else { throw Trouble(.readOnly, "没有能写的来源") }
        if case let .folder(inside, _) = scope, !inside.isEmpty, !path.hasPrefix(inside + "/") { throw Trouble(.other, "只能放在“\(inside)”里") }
        _ = try Paths.check(path)
        let isTaken = try await library.docs(in: place).contains { $0.path == path } || planned.value.contains { $0.place == place && $0.path == path }
        if isTaken { throw Trouble(.exists, "“\(path)”已经有了，换个名字") }
        let one = Suggestion(place: place, path: path, kind: .create(text))
        planned.change { $0.append(one) }
        return Done(said: Cleaned(cleaning: "记下了，还没有新建，等他点头。"), say: "提议新建“\(Self.shown(path))”", proposal: Proposal(label: await label(place, path), change: one))
    }
}

/// 几处一起用的一样东西。
final class Locked<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var inside: T
    init(_ value: T) { inside = value }
    var value: T { lock.withLock { inside } }
    @discardableResult func change<R>(_ work: (inout T) throws -> R) rethrows -> R { try lock.withLock { try work(&inside) } }
}
