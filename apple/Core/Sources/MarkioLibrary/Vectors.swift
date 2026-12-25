import Foundation
import MarkioText

/// 每一段换算成的一串数，存在一个能随时扔掉重来的文件里。原文不在里面，只有它在哪一篇的哪里。
package final class Vectors: Sendable {
    /// 一段：在哪一篇的哪里，字的指纹是什么。
    package struct Spot: Hashable, Sendable {
        package var range: Range<Int>
        package var mark: String
        package init(range: Range<Int>, mark: String) { (self.range, self.mark) = (range, mark) }
    }

    private static let schema = """
    CREATE TABLE about (name TEXT PRIMARY KEY, value TEXT) WITHOUT ROWID;
    CREATE TABLE docs (key INTEGER PRIMARY KEY, doc TEXT UNIQUE, state TEXT);
    CREATE TABLE spots (doc INTEGER, start INTEGER, end INTEGER, mark TEXT);
    CREATE INDEX spots_doc ON spots (doc);
    CREATE INDEX spots_mark ON spots (mark);
    CREATE TABLE vectors (mark TEXT PRIMARY KEY, most REAL, value BLOB)
    """

    private let url: URL
    private let db: Database

    package init(_ url: URL) throws {
        self.url = url
        db = try Self.plain { try .disposable(url, layout: 2, schema: Self.schema) }
    }

    /// 出错了说人话。
    private static func plain<T>(_ work: () throws -> T) throws -> T {
        do { return try work() } catch let failure as Database.Failure { throw Trouble(.unsaved, "意思相近的没存下：\(failure.say)") }
    }

    private func change(_ work: () throws -> Void) throws { try Self.plain { try db.transaction(work) } }

    private func rows<T>(_ sql: String, _ value: (any Storable)? = nil, map: (Database.Row) throws -> T) throws -> [T] {
        try Self.plain { if let value { try db.rows(sql, value, map: map) } else { try db.rows(sql, map: map) } }
    }

    package func close() { db.close() }
    package static func delete(_ url: URL) { Database.delete(url) }

    /// 是哪个模型换算的。换了就全部重来。
    package func use(_ model: String) throws {
        if try rows("SELECT value FROM about WHERE name = 'model'", map: { $0.text(0) }).first == model { return }
        try change {
            for table in ["about", "docs", "spots", "vectors"] { try db.run("DELETE FROM \(table)") }
            try db.run("INSERT INTO about VALUES ('model', ?)", model)
        }
    }

    package func states() throws -> [DocID: String] {
        Dictionary(try rows("SELECT doc, state FROM docs") { (UUID(uuidString: $0.text(0)), $0.text(1)) }.compactMap { id, state in id.map { ($0, state) } }) { $1 }
    }

    /// 哪几个指纹还没换算过。
    package func missing(_ marks: some Sequence<String>) throws -> Set<String> {
        try Set(marks).filter { try rows("SELECT 1 FROM vectors WHERE mark = ?", $0) { _ in true }.isEmpty }
    }

    /// 空的一串是对面不收这一段，记下来不再问。
    package func keep(_ values: [(mark: String, value: [Float])]) throws {
        try change { for (mark, value) in values { let small = Self.shrunk(value); try db.run("INSERT OR REPLACE INTO vectors VALUES (?, ?, ?)", mark, small.most, small.bytes) } }
    }

    /// 这一篇的几段都换算好了，一起换上。
    package func put(_ doc: DocID, _ state: String, _ spots: [Spot]) throws {
        try change {
            try drop(doc)
            try db.run("INSERT INTO docs (doc, state) VALUES (?, ?)", doc, state)
            let key = db.lastID
            for spot in spots { try db.run("INSERT INTO spots VALUES (?, ?, ?, ?)", key, spot.range.lowerBound, spot.range.upperBound, spot.mark) }
        }
    }

    package func remove(_ docs: some Sequence<DocID>) throws { try change { for doc in docs { try drop(doc) } } }

    private func drop(_ doc: DocID) throws {
        guard let key = try db.rows("SELECT key FROM docs WHERE doc = ?", doc, map: { $0.int(0) }).first else { return }
        try db.run("DELETE FROM spots WHERE doc = ?", key)
        try db.run("DELETE FROM docs WHERE key = ?", key)
    }

    /// 没有哪一段还用着的，扔掉。
    package func sweep() throws { try change { try db.run("DELETE FROM vectors WHERE mark NOT IN (SELECT mark FROM spots)") } }

    /// 最像的几段，从像到不像。`floor` 是比大多数段落都像得多，才算是在说这件事。
    package func near(_ value: [Float], within: (DocID) -> Bool, most: Int) throws -> [(doc: DocID, range: Range<Int>, score: Double)] {
        let asked = Self.unit(value)
        guard !asked.isEmpty else { return [] }
        let docs = Dictionary(uniqueKeysWithValues: try rows("SELECT key, doc FROM docs") { ($0.int(0), UUID(uuidString: $0.text(1))) }.compactMap { key, doc in doc.flatMap { within($0) ? (key, $0) : nil } })
        var (count, sum, squares) = (0, 0.0, 0.0), best: [(doc: DocID, range: Range<Int>, score: Double)] = []
        _ = try rows("SELECT spots.doc, start, end, most, value FROM spots JOIN vectors USING (mark) WHERE most > 0") { row in
            let score = row.bytes(4) { Self.dot(asked, $0) } * row.real(3)
            (count, sum, squares) = (count + 1, sum + score, squares + score * score)
            guard let doc = docs[row.int(0)], best.count < most || score > best[best.count - 1].score else { return }
            best.insert((doc, row.int(1)..<row.int(2), score), at: best.firstIndex { $0.score < score } ?? best.count)
            if best.count > most { best.removeLast() }
        }
        guard count > 0 else { return [] }
        let mean = sum / Double(count), spread = max(0, squares / Double(count) - mean * mean).squareRoot(), floor = mean + spread * (count < 50 ? 1 : 2)
        return count < 4 ? best : best.filter { $0.score >= floor }
    }

    // MARK: 数

    /// 长短都算成一，只比方向。
    private static func unit(_ value: [Float]) -> [Float] {
        let long = value.reduce(0) { $0 + $1 * $1 }.squareRoot()
        return long > 0 && long.isFinite ? value.map { $0 / long } : []
    }

    /// 一个数一个字节，差不出什么，小四倍。
    private static func shrunk(_ value: [Float]) -> (most: Double, bytes: Data) {
        let own = unit(value), most = own.reduce(0) { max($0, abs($1)) }
        guard most > 0 else { return (0, Data()) }
        return (Double(most) / 127, Data(own.map { UInt8(bitPattern: Int8(($0 / most * 127).rounded())) }))
    }

    private static func dot(_ a: [Float], _ b: UnsafeRawBufferPointer) -> Double {
        guard a.count == b.count else { return 0 }
        return a.withUnsafeBufferPointer { a in
            var total: Float = 0
            for at in 0..<a.count { total += a[at] * Float(Int8(bitPattern: b[at])) }
            return Double(total)
        }
    }
}

extension Library {
    /// 每一篇现在是哪一版。另一份、单独打开的不算。
    package func versions() async throws -> [DocID: String] {
        let cards = Set(records.catalog.cards(in: nil).filter { $0.original == nil && $0.isDoc && !$0.isLoose }.map(\.id))
        var out: [DocID: String] = [:]
        for place in places { out.merge(try await ask(waiting: true) { try $0.states(in: place.id) }.filter { cards.contains($0.key) }) { $1 } }
        return out
    }

    /// 这一篇切成的几段。账号块不在里面。
    package func pieces(of doc: DocID) async throws -> [(about: MarkioText.Passage, clean: String, range: Range<Int>)] { try await ask { try $0.pieces(of: doc) }.map { ($0.about, $0.clean, $0.range) } }

    /// 照编号和位置拿回那几段。
    package func cited(_ spots: [(doc: DocID, range: Range<Int>, score: Double)]) async throws -> [Cited] {
        let found = try await ask { index in try spots.map { spot in try index.pieces(of: spot.doc).first { $0.range == spot.range } } }
        return zip(spots, found).compactMap { spot, piece in
            guard let piece, let card = records.catalog.card(spot.doc) else { return nil }
            return Cited(card: card, section: piece.about.section, text: piece.about.text, clean: piece.clean, range: spot.range, score: spot.score, cover: 0)
        }
    }
}
