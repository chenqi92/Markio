import Foundation
import MarkioLibrary
import MarkioText

/// 意思相近也找得到：每一段请对面换算成一串数，存在本机，问的时候比谁最像。
///
/// 改了哪段重算哪段，换了模型自动重来，随时能停、能清。
public actor Nearness {
    /// 一次请对面换算几段。
    static let batch = 48

    private let file: URL
    private var store: Vectors?
    /// 刚问过的那一句，接着问同一句不用再发。
    private var last: (question: String, model: String, value: [Float])?

    public init(home: URL) { file = home.appending(path: "vectors.db") }

    private func open() throws -> Vectors {
        if let store { return store }
        let new = try Vectors(file)
        store = new
        return new
    }

    private static func name(_ provider: Provider, _ model: String) -> String { [provider.id, provider.origin ?? "", model].joined(separator: " ") }

    /// 对面不收的几段，连着的。
    private struct Refused {
        var marks: [String] = []
        var fault: Fault?
        var hasWorked = false
    }

    /// 攒着还没发的几篇。
    private struct Load {
        var docs: [DocID] = []
        var texts: [String: Cleaned] = [:]
        var spots: [DocID: [Vectors.Spot]] = [:]
    }

    /// 把变过的几段换算好。`tell` 是做完了几篇、一共几篇。
    public func build(_ library: Library, _ phone: Phone, _ provider: Provider, model: String, key: String?, _ tell: @Sendable (Int, Int) -> Void = { _, _ in }) async throws {
        let store = try open()
        try store.use(Self.name(provider, model))
        let wanted = try await library.versions(), known = try store.states()
        try store.remove(known.keys.filter { wanted[$0] == nil })
        let todo = wanted.filter { known[$0.key] != $0.value }.map(\.key).sorted { $0.uuidString < $1.uuidString }
        tell(0, todo.count)
        var load = Load(), waiting: [Load] = [], refused = Refused()
        for (at, doc) in todo.enumerated() {
            try Task.checkCancellation()
            for (about, clean, range) in try await library.pieces(of: doc) {
                let text = Self.text(about, clean)
                if text.isEmpty { continue }
                let mark = Digest.hex(Data(text.text.utf8))
                load.texts[mark] = text
                load.spots[doc, default: []].append(.init(range: range, mark: mark))
            }
            load.docs.append(doc)
            guard load.texts.count >= Self.batch || at == todo.count - 1 else { continue }
            let missing = try store.missing(load.texts.keys).sorted()
            for from in stride(from: 0, to: missing.count, by: Self.batch) {
                refused = try await measure(missing[from..<min(missing.count, from + Self.batch)], load.texts, refused, store) { try await phone.vectors($0, provider, model: model, key: key) }
            }
            waiting.append(load)
            try settle(&waiting, refused, wanted, store)
            load = Load()
            tell(at + 1, todo.count)
        }
        if let fault = refused.fault {
            // 这一趟一段都没收，多半不是这几段的事。
            guard refused.hasWorked else { throw fault }
            try store.keep(refused.marks.map { ($0, []) })
            refused = Refused()
            try settle(&waiting, refused, wanted, store)
        }
        try store.sweep()
    }

    /// 嫌太长的一半一半地试，就剩一段还不收的先放一边：也许是账户的毛病，后面有收了的才算是这一段不行。
    private func measure(_ marks: ArraySlice<String>, _ texts: [String: Cleaned], _ old: Refused, _ store: Vectors, _ ask: @Sendable ([Cleaned]) async throws -> [[Float]]) async throws -> Refused {
        try Task.checkCancellation()
        do {
            let values = try await ask(marks.map { texts[$0]! })
            try store.keep(Array(zip(marks, values)).map { ($0, $1) } + old.marks.map { ($0, []) })
            return Refused(hasWorked: true)
        } catch let fault as Fault where fault.isPicky {
            if marks.count > 1 {
                let half = marks.startIndex + marks.count / 2, first = try await measure(marks[..<half], texts, old, store, ask)
                return try await measure(marks[half...], texts, first, store, ask)
            }
            var refused = old
            refused.marks += marks
            refused.fault = fault
            if refused.marks.count >= 3 { throw fault }
            return refused
        }
    }

    /// 没有还悬着的几段，那几篇才算做完。
    private func settle(_ waiting: inout [Load], _ refused: Refused, _ wanted: [DocID: String], _ store: Vectors) throws {
        guard refused.marks.isEmpty else { return }
        for one in waiting { for doc in one.docs { try store.put(doc, wanted[doc]!, one.spots[doc] ?? []) } }
        waiting = []
    }

    /// 发出去的一段：题目、小节、正文，都洗过。太长的只看前面。
    private static func text(_ about: Passage, _ clean: String) -> Cleaned {
        Cleaned(cleaning: [about.title, about.section, clean].filter { !$0.isEmpty }.joined(separator: "\n")).prefix(6000)
    }

    /// 照字面找到的和意思相近的合着排：两边各自的名次加起来，都靠前的最前。
    public func answers(_ question: String, in scope: Scope, tagged tag: String?, most: Int, _ library: Library, _ phone: Phone, _ provider: Provider, model: String, key: String?) async throws -> [Cited] {
        let plain = try await library.answers(question, in: scope, tagged: tag, most: most).found
        let store = try open(), name = Self.name(provider, model), asked = Cleaned(cleaning: question).prefix(2000)
        if last?.question != asked.text || last?.model != name {
            guard let value = try await phone.vectors([asked], provider, model: model, key: key).first else { return plain }
            last = (asked.text, name, value)
        }
        let known = try await library.versions(), wanted = try await library.wanted(scope, tag), cards = Set(try await library.docs().filter(wanted).map(\.id))
        // 改过还没重算的那几篇，位置对不上，先不算。
        let states = try store.states(), near = try await library.cited(try store.near(last!.value, within: { cards.contains($0) && states[$0] == known[$0] }, most: most))
        var ranks: [String: (cited: Cited, score: Double)] = [:]
        for list in [plain, near] { for (at, one) in list.enumerated() { ranks[one.id, default: (one, 0)].score += 1 / Double(61 + at) } }
        // 同分的照段落的先后。
        return ranks.values.sorted { ($1.score, $0.cited.card.id.uuidString, $0.cited.range.lowerBound) < ($0.score, $1.cited.card.id.uuidString, $1.cited.range.lowerBound) }.prefix(most).map(\.cited)
    }

    /// 都不要了。
    public func clear() {
        store?.close()
        (store, last) = (nil, nil)
        Vectors.delete(file)
    }

    /// 换算好了几篇。没开过的是零。
    public func count() -> Int { FileManager.default.fileExists(atPath: file.path(percentEncoded: false)) ? (try? open().states().count) ?? 0 : 0 }
}

extension Phone {
    /// 每一段换算成一串数，一段对一串。
    func vectors(_ texts: [Cleaned], _ provider: Provider, model: String, key: String?) async throws -> [[Float]] {
        guard provider.canMeasure, let url = provider.url("/embeddings") else { throw Fault("这一家没有这个功能") }
        let body: JSON = ["model": .text(model), "input": .list(texts.map { .text($0.text) }), "encoding_format": "float"]
        let reply = try await patiently(HTTPRequest(method: "POST", url: url, headers: Speaker.headers(provider, key), body: body.data))
        let rows = (reply["data"]?.list ?? []).enumerated().map { ($1["index"]?.int ?? $0, ($1["embedding"]?.list ?? []).compactMap(\.real)) }.sorted { $0.0 < $1.0 }.map(\.1)
        guard rows.count == texts.count, let long = rows.first?.count, long > 0, rows.allSatisfy({ $0.count == long }) else { throw Fault("对面回的数不对") }
        return rows
    }
}

extension Provider {
    /// 只有第二种说法的才有这一样。
    public var canMeasure: Bool { wire == .openai }
}

extension JSON {
    var real: Float? {
        switch self {
        case let .int(value): Float(value)
        case let .number(value): Float(value)
        default: nil
        }
    }
}
