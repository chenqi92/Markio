import Foundation
import MarkioText

/// 搜索、反向链接、标签、待办。全部能从原件重新算出来，坏了就扔掉重来，不影响读写。
final class Index: @unchecked Sendable {
    /// 要放进来的一篇。
    struct Entry: Sendable {
        var row: Catalog.Row
        var reading: Reading
    }

    /// 写的时候也能查：各用各的连接。
    private final class Ends: Sendable {
        let writing: Database
        let reading: Database

        init(_ url: URL) throws {
            writing = try .disposable(url, layout: Index.layout, schema: Index.schema)
            reading = try Database(url, layout: Index.layout, schema: Index.schema)
        }

        func close() {
            writing.close()
            reading.close()
        }
    }

    /// 切词、分段的规则变了就加一，旧的扔掉重来。
    private static let layout = 4

    /// 全文索引不另存一份原文，删的时候要交回当初写进去的字，所以 `docs.names` 和 `blocks.text` 要留着。
    /// `blocks.clean` 是洗过的那一份，和原文一样的是空的。
    private static let schema = """
    CREATE TABLE docs (key INTEGER PRIMARY KEY, doc TEXT UNIQUE, place TEXT, state TEXT, names TEXT);
    CREATE INDEX docs_place ON docs (place);
    CREATE TABLE blocks (doc INTEGER, seq INTEGER, kind TEXT, start INTEGER, end INTEGER, text TEXT, clean TEXT, lead INTEGER);
    CREATE INDEX blocks_doc ON blocks (doc, seq);
    CREATE TABLE passages (doc INTEGER, title TEXT, section TEXT, first INTEGER, last INTEGER, start INTEGER, end INTEGER, size INTEGER);
    CREATE INDEX passages_doc ON passages (doc);
    CREATE TABLE links (doc INTEGER, tail TEXT, target TEXT, label TEXT, start INTEGER, end INTEGER);
    CREATE INDEX links_doc ON links (doc);
    CREATE INDEX links_tail ON links (tail);
    CREATE TABLE tags (doc INTEGER, key TEXT, name TEXT, PRIMARY KEY (doc, key)) WITHOUT ROWID;
    CREATE INDEX tags_key ON tags (key);
    CREATE TABLE todos (doc INTEGER, mark INTEGER, text TEXT);
    CREATE INDEX todos_doc ON todos (doc);
    CREATE VIRTUAL TABLE words USING fts5(names, body, content = '', tokenize = 'ascii', prefix = '1')
    """

    private let url: URL
    let readingQueue = DispatchQueue(label: "markio.index.read", qos: .userInteractive)
    private let lock = NSLock()
    private var ends: Ends?
    private var resets = 0
    private var isEmptied = false

    init(_ url: URL) { self.url = url }

    deinit { ends?.close() }

    /// 刚才扔掉重来过，要把文档都再读一遍。问过一次就算知道了。
    func takeEmptied() -> Bool {
        lock.withLock {
            defer { isEmptied = false }
            return isEmptied
        }
    }

    private func open() throws -> Ends {
        try lock.withLock {
            if let ends { return ends }
            let ready = try Ends(url)
            ends = ready
            return ready
        }
    }

    private func use<T>(_ side: KeyPath<Ends, Database>, _ work: (Database) throws -> T) throws -> T {
        let used = try open()
        do {
            return try work(used[keyPath: side])
        } catch let failure as Database.Failure where !failure.isPassing {
            lock.withLock {
                // 别的线程可能已经换过了。
                guard ends === used, resets < 5 else { return }
                used.close()
                Database.delete(url)
                (ends, isEmptied) = (nil, true)
                resets += 1
            }
            return try work(try open()[keyPath: side])
        }
    }

    // MARK: 放进去

    /// 这一处各篇的样子，和目录里对不上的就要重新读。
    func states(in place: Place.ID) throws -> [DocID: String] {
        let all = try use(\.reading) { db in
            try db.rows("SELECT doc, state FROM docs WHERE place = ?", place) { (UUID(uuidString: $0.text(0)), $0.text(1)) }
        }
        return Dictionary(all.compactMap { id, state in id.map { ($0, state) } }) { $1 }
    }

    func put(_ entries: [Entry]) throws {
        if entries.isEmpty { return }
        try use(\.writing) { db in try db.transaction { for entry in entries { try put(entry, db) } } }
    }

    private func put(_ entry: Entry, _ db: Database) throws {
        let (row, reading) = (entry.row, entry.reading)
        let old = try remove(row.id, db)
        let names = Self.names([row.title ?? "", Paths.stem(row.path)] + row.aliases)
        try db.run("INSERT INTO docs (key, doc, place, state, names) VALUES (?, ?, ?, ?, ?)", old, row.id, row.place, row.state, names)
        let key = old ?? db.lastID
        try db.run("INSERT INTO words (rowid, names, body) VALUES (?, ?, ?)", key, names, Self.body(reading.blocks.map(\.text)))
        if !reading.blocks.isEmpty {
            try db.batch("INSERT INTO blocks VALUES (?, ?, ?, ?, ?, ?, ?, ?)") { step in
                for (seq, block) in reading.blocks.enumerated() {
                    let leadValue: (any Storable)? = reading.leads[seq]
                    try step([key, seq, block.kind.rawValue, block.range.lowerBound, block.range.upperBound, block.text, reading.cleans[seq], leadValue])
                }
            }
        }
        let allPassages = reading.passages(title: row.title ?? Paths.stem(row.path))
        if !allPassages.isEmpty {
            try db.batch("INSERT INTO passages VALUES (?, ?, ?, ?, ?, ?, ?, ?)") { step in
                for one in allPassages {
                    try step([key, one.about.title, one.about.section, one.blocks.lowerBound, one.blocks.upperBound, one.range.lowerBound, one.range.upperBound, one.about.length])
                }
            }
        }
        if !reading.links.isEmpty {
            try db.batch("INSERT INTO links VALUES (?, ?, ?, ?, ?, ?)") { step in
                for link in reading.links {
                    try step([key, Self.tail(link.target), link.target, link.label, link.range.lowerBound, link.range.upperBound])
                }
            }
        }
        for tag in reading.tags {
            // `工作/周报` 也算 `工作`。
            let parts = tag.split(separator: "/")
            for count in 1...max(parts.count, 1) where !parts.isEmpty {
                let name = parts[..<count].joined(separator: "/")
                try db.run("INSERT OR IGNORE INTO tags VALUES (?, ?, ?)", key, Self.tagKey(name), name)
            }
        }
        if !reading.todos.isEmpty {
            try db.batch("INSERT INTO todos VALUES (?, ?, ?)") { step in
                for todo in reading.todos { try step([key, todo.mark, todo.text]) }
            }
        }
    }

    func remove(_ ids: [DocID]) throws {
        if ids.isEmpty { return }
        try use(\.writing) { db in try db.transaction { for id in ids { _ = try remove(id, db) } } }
    }

    func remove(place: Place.ID) throws { try remove(Array(states(in: place).keys)) }

    private func remove(_ id: DocID, _ db: Database) throws -> Int? {
        guard let (key, names) = try db.rows("SELECT key, names FROM docs WHERE doc = ?", id, map: { ($0.int(0), $0.text(1)) }).first else { return nil }
        let texts = try db.rows("SELECT text FROM blocks WHERE doc = ? ORDER BY seq", key) { $0.text(0) }
        try db.run("INSERT INTO words (words, rowid, names, body) VALUES ('delete', ?, ?, ?)", key, names, Self.body(texts))
        try db.run("DELETE FROM docs WHERE key = ?", key)
        for table in ["blocks", "passages", "links", "tags", "todos"] { try db.run("DELETE FROM \(table) WHERE doc = ?", key) }
        return key
    }

    /// 隔开几段的记号，免得上一段的末尾和下一段的开头连成一个词。
    private static let wall = " ¶ "

    private static func names(_ names: [String]) -> String { names.map { Fold($0).words }.filter { !$0.isEmpty }.joined(separator: wall) }

    private static func body(_ texts: [String]) -> String { texts.map { Fold($0).words }.joined(separator: wall) }

    /// 链接和文档都按最后一段名字对，再细看到底指的是谁。
    static func tail(_ target: String) -> String { Links.key(Paths.isDoc(target) ? Paths.stem(target) : Paths.name(target)) }

    static func tagKey(_ name: String) -> String { name.precomposedStringWithCompatibilityMapping.lowercased() }

    // MARK: 查

    struct Hit: Sendable {
        var doc: DocID
        /// 命中最多的那一段。只有名字对得上的没有。
        var block: Passage?
    }

    struct Passage: Sendable {
        var text: String
        var marks: [Range<Int>] = []
        var range: Range<Int>
        var lead: Int? = nil
    }

    /// 空格隔开的几个词都要有。名字对得上的排在前面。`scope` 是只要这几篇里的。
    func search(_ query: String, in place: Place.ID?, within scope: ((DocID) -> Bool)? = nil, limit: Int) throws -> [Hit] {
        let words = query.split(whereSeparator: \.isWhitespace).map { Fold(String($0)) }.filter { !$0.isEmpty }
        guard !words.isEmpty, limit > 0 else { return [] }
        let all = words.map(\.phrase).joined(separator: " AND ")
        return try use(\.reading) { db in
            var (found, seen) = ([(key: Int, doc: String)](), Set<Int>())
            for match in ["names : (\(all))", all] where found.count < limit {
                let hits = try db.rows("""
                SELECT docs.key, docs.doc FROM words JOIN docs ON docs.key = words.rowid
                WHERE words MATCH ?1 AND (?2 IS NULL OR docs.place = ?2) ORDER BY bm25(words, 10.0, 1.0) LIMIT ?3
                """, match, place, scope == nil ? limit : -1) { (key: $0.int(0), doc: $0.text(1)) }
                found += hits.filter { hit in (scope.map { UUID(uuidString: hit.doc).map($0) ?? false } ?? true) && seen.insert(hit.key).inserted }
            }
            return try found.prefix(limit).compactMap { key, doc in
                guard let doc = UUID(uuidString: doc) else { return nil }
                return Hit(doc: doc, block: try best(of: words, in: key, db))
            }
        }
    }

    private func best(of words: [Fold], in key: Int, _ db: Database) throws -> Passage? {
        var best: (count: Int, block: Passage)?
        try db.scan("SELECT text, start, end, lead FROM blocks WHERE doc = ? ORDER BY seq", key) { row in
            let text = row.text(0)
            let folded = Fold(text)
            let marks = words.map(folded.ranges)
            let count = marks.count { !$0.isEmpty }
            if count > best?.count ?? 0 {
                best = (count, Passage(text: text, marks: marks.flatMap(\.self), range: row.int(1)..<row.int(2), lead: row.maybeInt(3)))
                if count == words.count { return false }
            }
            return true
        }
        return best?.block
    }

    /// 问一句话，几段里有答案。
    struct Answer: Sendable {
        var doc: DocID
        var about: MarkioText.Passage
        /// 能发出去的那一份。
        var clean: String
        /// 在原文的哪里。
        var range: Range<Int>
        var score: Double
        /// 问到的词盖住几成。
        var cover: Double
    }

    /// 最合适的几段。每个词几段里有、一共几段，都照整个库算；`within` 是只要这几篇里的。
    func answers(_ question: String, within scope: ((DocID) -> Bool)?, most: Int, isOver: () -> Bool = { false }) throws -> [Answer] {
        let asked = Terms.of(question), wanted = Terms.Wanted(asked)
        guard !asked.isEmpty, most > 0 else { return [] }
        return try use(\.reading) { db in
            var keys = Set<Int>()
            for stub in Set(asked.map(Terms.stub)) {
                let fold = Fold(stub)
                if !fold.isEmpty { keys.formUnion(try db.rows("SELECT rowid FROM words WHERE words MATCH ?", fold.phrase) { $0.int(0) }) }
            }
            guard !keys.isEmpty, let (count, length) = try db.rows("SELECT COUNT(*), SUM(size) FROM passages", map: { ($0.int(0), $0.int(1)) }).first else { return [] }
            var (hits, places) = ([(doc: DocID, key: Int, first: Int, last: Int, range: Range<Int>, size: Int, weights: [String: Double])](), [String: Int]())
            for key in keys.sorted() {
                // 问的人已经走了，不接着翻。
                if isOver() { throw CancellationError() }
                guard let doc = try db.rows("SELECT doc FROM docs WHERE key = ?", key, map: { UUID(uuidString: $0.text(0)) }).first ?? nil else { continue }
                let texts = try db.rows("SELECT text FROM blocks WHERE doc = ? ORDER BY seq", key) { $0.text(0) }
                for (title, section, first, last, range, size) in try db.rows("SELECT title, section, first, last, start, end, size FROM passages WHERE doc = ? ORDER BY rowid", key, map: {
                    ($0.text(0), $0.text(1), $0.int(2), $0.int(3), $0.int(4)..<$0.int(5), $0.int(6))
                }) {
                    let about = MarkioText.Passage(title: title, section: section, text: texts[min(first, texts.count)..<min(last, texts.count)].joined(separator: "\n"))
                    let weights = about.weights(among: wanted)
                    if weights.isEmpty { continue }
                    for word in weights.keys { places[word, default: 0] += 1 }
                    hits.append((doc, key, first, last, range, size, weights))
                }
            }
            let scale = Scale(asked, places: places, count: count, length: length)
            let best = hits.enumerated().compactMap { at, hit -> (at: Int, score: Double, cover: Double)? in
                guard scope?(hit.doc) ?? true, let (score, cover) = scale.score(hit.weights, length: hit.size) else { return nil }
                return (at, score, cover)
            }.sorted { ($1.score, $0.at) < ($0.score, $1.at) }.prefix(most)
            return try best.map { one in
                let hit = hits[one.at]
                let texts = try db.rows("SELECT text, COALESCE(clean, text) FROM blocks WHERE doc = ? AND seq >= ? AND seq < ? ORDER BY seq", hit.key, hit.first, hit.last) { ($0.text(0), $0.text(1)) }
                let (title, section) = try db.rows("SELECT title, section FROM passages WHERE doc = ? AND first = ? AND last = ?", hit.key, hit.first, hit.last) { ($0.text(0), $0.text(1)) }.first ?? ("", "")
                return Answer(doc: hit.doc, about: .init(title: title, section: section, text: texts.map(\.0).joined(separator: "\n")), clean: texts.map(\.1).joined(separator: "\n"), range: hit.range, score: one.score, cover: one.cover)
            }
        }
    }

    struct Piece: Sendable {
        var about: MarkioText.Passage
        /// 能发出去的那一份。
        var clean: String
        var range: Range<Int>
    }

    /// 这一篇切成的几段。
    func pieces(of doc: DocID) throws -> [Piece] {
        try use(\.reading) { db in
            guard let key = try db.rows("SELECT key FROM docs WHERE doc = ?", doc, map: { $0.int(0) }).first else { return [] }
            let texts = try db.rows("SELECT text, COALESCE(clean, text) FROM blocks WHERE doc = ? ORDER BY seq", key) { ($0.text(0), $0.text(1)) }
            return try db.rows("SELECT title, section, first, last, start, end FROM passages WHERE doc = ? ORDER BY rowid", key) { row in
                let own = texts[min(row.int(2), texts.count)..<min(row.int(3), texts.count)]
                return Piece(about: .init(title: row.text(0), section: row.text(1), text: own.map(\.0).joined(separator: "\n")), clean: own.map(\.1).joined(separator: "\n"), range: row.int(4)..<row.int(5))
            }
        }
    }

    /// 从 `start` 起的那一块，洗过的。
    func clean(of doc: DocID, at start: Int) throws -> String? {
        try use(\.reading) { db in
            try db.rows("SELECT COALESCE(clean, text) FROM blocks JOIN docs ON docs.key = blocks.doc WHERE docs.doc = ? AND start = ? ORDER BY seq LIMIT 1", doc, start) { $0.text(0) }.first
        }
    }

    /// 开头是 `words` 的一段现在在哪里，原来在 `range`。不在了就是空的。
    func place(of words: String, was range: Range<Int>, in doc: DocID) throws -> Range<Int>? {
        let blocks = try use(\.reading) { db in
            try db.rows("SELECT start, end, COALESCE(clean, text) FROM blocks JOIN docs ON docs.key = blocks.doc WHERE docs.doc = ? ORDER BY seq", doc) { ($0.int(0)..<$0.int(1), Array($0.text(2).utf16)) }
        }
        var (all, firsts) = ([UInt16](), [Int]())
        for (_, text) in blocks {
            if !all.isEmpty { all.append(10) }
            firsts.append(all.count)
            all += text
        }
        let words = Array(words.utf16)
        guard !words.isEmpty, all.count >= words.count else { return nil }
        var best: Range<Int>?
        for at in 0...all.count - words.count where all[at] == words[0] && all[at..<at + words.count].elementsEqual(words) {
            let from = firsts.lastIndex { $0 <= at }!, to = firsts.lastIndex { $0 < at + words.count }!, own = blocks[from].0.lowerBound..<blocks[to].0.upperBound
            // 一个字没动的，照原来那么长。
            if own.lowerBound == range.lowerBound, blocks.contains(where: { $0.0.upperBound == range.upperBound }) { return range }
            if best.map({ abs(own.lowerBound - range.lowerBound) < abs($0.lowerBound - range.lowerBound) }) ?? true { best = own }
        }
        return best
    }

    struct Mention: Sendable {
        var doc: DocID
        var target: String
        var range: Range<Int>
        var block: Passage?
    }

    /// 最后一段名字对得上的链接。是不是真的指过来，还要看解析的结果。
    func mentions(of tails: Set<String>, in place: Place.ID) throws -> [Mention] {
        try use(\.reading) { db in
            try tails.sorted().flatMap { tail in
                try db.rows("""
                SELECT docs.doc, links.target, links.label, links.start, links.end, docs.key FROM links JOIN docs ON docs.key = links.doc
                WHERE links.tail = ? AND docs.place = ? ORDER BY docs.key, links.start
                """, tail, place) { row in (row.text(0), row.text(1), row.maybe(2), row.int(3)..<row.int(4), row.int(5)) }
            }.compactMap { doc, target, label, range, key in
                guard let doc = UUID(uuidString: doc) else { return nil }
                var block = try db.rows(
                    "SELECT text, start, end FROM blocks WHERE doc = ? AND start <= ? AND end >= ? ORDER BY start DESC, seq DESC LIMIT 1", key,
                    range.lowerBound, range.upperBound) { Passage(text: $0.text(0), range: $0.int(1)..<$0.int(2)) }.first
                if let text = block?.text { block?.marks = Fold(text).ranges(of: Fold(label ?? target)).prefix(1).map(\.self) }
                return Mention(doc: doc, target: target, range: range, block: block)
            }
        }
    }

    /// 每个标签有几篇。大小写不同的算一个，用写得最多的那种写法。`scope` 是只数这几篇。
    func tags(within scope: ((DocID) -> Bool)? = nil) throws -> [TagCount] {
        let all = try use(\.reading) { db -> [(String, String, Int)] in
            guard let scope else { return try db.rows("SELECT key, name, COUNT(*) FROM tags GROUP BY key, name ORDER BY COUNT(*) DESC, name") { ($0.text(0), $0.text(1), $0.int(2)) } }
            let rows = try db.rows("SELECT tags.key, tags.name, docs.doc FROM tags JOIN docs ON docs.key = tags.doc") { (key: $0.text(0), name: $0.text(1), doc: UUID(uuidString: $0.text(2))) }
            let groups = Dictionary(grouping: rows.filter { $0.doc.map(scope) ?? false }) { [$0.key, $0.name] }
            return groups.map { ($0[0], $0[1], $1.count) }.sorted { ($1.2, $0.1) < ($0.2, $1.1) }
        }
        var (order, counts) = ([String](), [String: TagCount]())
        for (key, name, count) in all {
            if counts[key] == nil { order.append(key) }
            counts[key, default: TagCount(name: name, count: 0)].count += count
        }
        return order.compactMap { counts[$0] }.sorted { $0.count == $1.count ? $0.name < $1.name : $0.count > $1.count }
    }

    func docs(tagged tag: String) throws -> [DocID] {
        let key = Self.tagKey(tag.trimmingCharacters(in: CharacterSet(charactersIn: "#/ ")))
        return try use(\.reading) { db in
            try db.rows("SELECT docs.doc FROM tags JOIN docs ON docs.key = tags.doc WHERE tags.key = ?", key) { UUID(uuidString: $0.text(0)) }
        }.compactMap(\.self)
    }

    /// 没做完的事，同一篇里按先后排。
    func todos() throws -> [DocID: [(text: String, mark: Int)]] {
        let all = try use(\.reading) { db in
            try db.rows("SELECT docs.doc, todos.text, todos.mark FROM todos JOIN docs ON docs.key = todos.doc ORDER BY todos.doc, todos.mark") {
                (UUID(uuidString: $0.text(0)), (text: $0.text(1), mark: $0.int(2)))
            }
        }
        var out = [DocID: [(text: String, mark: Int)]]()
        for case let (id?, todo) in all { out[id, default: []].append(todo) }
        return out
    }
}
