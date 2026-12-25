import Foundation
import MarkioText

/// 能回答一句话的一段。
public struct Cited: Identifiable, Hashable, Sendable {
    public var card: DocCard
    /// 在哪一小节。
    public var section: String
    /// 去掉标记的文字。账号块不在索引里，这里也就没有。
    public var text: String
    /// 洗过的，能发出去的那一份。建索引时照整篇认过。
    package var clean: String
    /// 在原文的哪里，跳过去用。
    public var range: Range<Int>
    public var score: Double
    /// 问到的词盖住几成。
    public var cover: Double

    public var id: String { "\(card.id)#\(range.lowerBound)" }

    /// 最相关的一两句，问到的字标出来。
    public func quote(for question: String, most: Int = 90) -> Quote { Quote(text, for: question, most: most) }
}

extension Library {
    /// 问一句话，不要模型也找得出原文。按段打分，和服务端是同一套。
    ///
    /// `scope` 是只在哪里找。每个词少见不少见，总照整个库算。
    public func answers(_ question: String, in scope: Scope = .all, tagged tag: String? = nil, most: Int = 12) async throws -> (match: Sureness, found: [Cited]) {
        let wanted = try await wanted(scope, tag), flag = Flag()
        // 合不上的另一份、刚删掉的不算，多要几段补上。
        let isIn = { @Sendable [catalog = records.catalog] (id: DocID) in catalog.card(id).map { $0.original == nil && wanted($0) } ?? false }
        let asked = Terms.of(question), hits = try await withTaskCancellationHandler {
            try await ask { index in try index.answers(question, within: isIn, most: most, isOver: { flag.isOn }) }
        } onCancel: { flag.turnOn() }
        // 打分按两个字一块。只问一个字的对不上，照平常的搜索找，不然写过的也会说成没写过。
        if hits.isEmpty, !asked.isEmpty, asked.allSatisfy({ $0.unicodeScalars.count == 1 }) {
            let some = try await ask { [catalog = records.catalog] index in
                try index.search(asked.sorted().joined(separator: " "), in: nil, within: isIn, limit: most * 4).compactMap { hit -> Cited? in
                    guard let block = hit.block, let card = catalog.card(hit.doc), let clean = try index.clean(of: hit.doc, at: block.range.lowerBound) else { return nil }
                    return Cited(card: card, section: "", text: block.text, clean: clean, range: block.range, score: 0, cover: 0)
                }.prefix(most)
            }
            return (some.isEmpty ? .nothing : .maybe, Array(some))
        }
        let found = hits.compactMap { hit in
            records.catalog.card(hit.doc).map { Cited(card: $0, section: hit.about.section, text: hit.about.text, clean: hit.clean, range: hit.range, score: hit.score, cover: hit.cover) }
        }
        return (Sureness(found.map(\.cover)), found)
    }

    /// 引过的那一段现在在哪里，后来改掉了就是空的。`words` 是当时开头的几个字。
    public func place(of words: String, was range: Range<Int>, in doc: DocID) async throws -> Range<Int>? { try await ask { try $0.place(of: words, was: range, in: doc) } }

    /// 照字面找到的那几块，整块洗过的字。搜索给人看的那一截切短过，标签切掉了就认不出后面是密码，不能拿去发。
    package func cleaned(_ hits: some Sequence<Found> & Sendable) async throws -> [(hit: Found, clean: String)] {
        let some = hits.compactMap { hit in hit.range.map { (hit, $0.lowerBound) } }
        return try await ask { index in try some.compactMap { hit, start in try index.clean(of: hit.card.id, at: start).map { (hit, $0) } } }
    }

    /// 只要哪几篇。
    package func wanted(_ scope: Scope, _ tag: String? = nil) async throws -> @Sendable (DocCard) -> Bool {
        let tagged: Set<DocID>? = if let tag { Set(try await ask { try $0.docs(tagged: tag) }) } else { nil }
        let named: Set<DocID> = if case let .docs(ids) = scope { Set(ids) } else { [] }
        return { card in
            guard tagged?.contains(card.id) ?? true else { return false }
            return switch scope {
            case .all: true
            case let .place(place): card.place == place
            case let .folder(path, place): card.place == place && (path.isEmpty || card.path.hasPrefix(path + "/"))
            case .docs: named.contains(card.id)
            }
        }
    }

    /// 给人问的话像不像一句问话。
    public nonisolated static func isQuestion(_ words: String) -> Bool { Terms.isQuestion(words) }
}
