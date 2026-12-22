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
            writing = try .disposable(url, layout: 1, schema: Index.schema)
            reading = try Database(url, layout: 1, schema: Index.schema)
        }

        func close() {
            writing.close()
            reading.close()
        }
    }

    /// 全文索引不另存一份原文，删的时候要交回当初写进去的字，所以 `docs.names` 和 `blocks.text` 要留着。
    private static let schema = """
    CREATE TABLE docs (key INTEGER PRIMARY KEY, doc TEXT UNIQUE, place TEXT, state TEXT, names TEXT);
    CREATE INDEX docs_place ON docs (place);
    CREATE TABLE blocks (doc INTEGER, seq INTEGER, kind TEXT, start INTEGER, end INTEGER, text TEXT);
    CREATE INDEX blocks_doc ON blocks (doc, seq);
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
        for (seq, block) in reading.blocks.enumerated() {
            try db.run("INSERT INTO blocks VALUES (?, ?, ?, ?, ?, ?)", key, seq, block.kind.rawValue, block.range.lowerBound, block.range.upperBound, block.text)
        }
        for link in reading.links {
            try db.run("INSERT INTO links VALUES (?, ?, ?, ?, ?, ?)", key, Self.tail(link.target), link.target, link.label, link.range.lowerBound, link.range.upperBound)
        }
        for tag in reading.tags {
            // `工作/周报` 也算 `工作`。
            let parts = tag.split(separator: "/")
            for count in 1...max(parts.count, 1) where !parts.isEmpty {
                let name = parts[..<count].joined(separator: "/")
                try db.run("INSERT OR IGNORE INTO tags VALUES (?, ?, ?)", key, Self.tagKey(name), name)
            }
        }
        for todo in reading.todos { try db.run("INSERT INTO todos VALUES (?, ?, ?)", key, todo.mark, todo.text) }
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
        for table in ["blocks", "links", "tags", "todos"] { try db.run("DELETE FROM \(table) WHERE doc = ?", key) }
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
    }

    /// 空格隔开的几个词都要有。名字对得上的排在前面。
    func search(_ query: String, in place: Place.ID?, limit: Int) throws -> [Hit] {
        let words = query.split(whereSeparator: \.isWhitespace).map { Fold(String($0)) }.filter { !$0.isEmpty }
        guard !words.isEmpty, limit > 0 else { return [] }
        let all = words.map(\.phrase).joined(separator: " AND ")
        return try use(\.reading) { db in
            var (found, seen) = ([(key: Int, doc: String)](), Set<Int>())
            for match in ["names : (\(all))", all] where found.count < limit {
                let hits = try db.rows("""
                SELECT docs.key, docs.doc FROM words JOIN docs ON docs.key = words.rowid
                WHERE words MATCH ?1 AND (?2 IS NULL OR docs.place = ?2) ORDER BY bm25(words, 10.0, 1.0) LIMIT ?3
                """, match, place, limit) { (key: $0.int(0), doc: $0.text(1)) }
                found += hits.filter { seen.insert($0.key).inserted }
            }
            return try found.prefix(limit).compactMap { key, doc in
                guard let doc = UUID(uuidString: doc) else { return nil }
                return Hit(doc: doc, block: try best(of: words, in: key, db))
            }
        }
    }

    private func best(of words: [Fold], in key: Int, _ db: Database) throws -> Passage? {
        var best: (count: Int, block: Passage)?
        for block in try passages(of: key, db) {
            let folded = Fold(block.text)
            let marks = words.map(folded.ranges)
            let count = marks.count { !$0.isEmpty }
            guard count > best?.count ?? 0 else { continue }
            best = (count, Passage(text: block.text, marks: marks.flatMap(\.self), range: block.range))
            if count == words.count { break }
        }
        return best?.block
    }

    private func passages(of key: Int, _ db: Database) throws -> [Passage] {
        try db.rows("SELECT text, start, end FROM blocks WHERE doc = ? ORDER BY seq", key) { Passage(text: $0.text(0), range: $0.int(1)..<$0.int(2)) }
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

    /// 每个标签有几篇。大小写不同的算一个，用写得最多的那种写法。
    func tags() throws -> [TagCount] {
        let all = try use(\.reading) { db in
            try db.rows("SELECT key, name, COUNT(*) FROM tags GROUP BY key, name ORDER BY COUNT(*) DESC, name") { ($0.text(0), $0.text(1), $0.int(2)) }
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
