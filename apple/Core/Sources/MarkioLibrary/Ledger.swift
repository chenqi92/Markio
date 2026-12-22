import Foundation

/// 一处来源的同步记录。边同步边存，断在哪一步都能接着来。
final class Ledger: Sendable {
    /// 两边上次说好的一篇。对面的 `version` 那一版就是 `hash` 这份内容，而且本地已经包含它。
    struct Base: Sendable {
        var path: String
        /// 对面的名字。只有重音字母的拼法可能和 `path` 不同。
        var there: String
        var hash: String
        var version: RemoteVersion
    }

    /// 写过去、还没把握的一次。
    struct Sent: Sendable {
        var id = 0
        var path: String
        /// 写之前对面的内容，新建的没有。
        var before: String?
        var mine: String
        /// 写好的时候。
        var at: Date
        /// 对面说写好了。没说的可能写成了，也可能没有。
        var isHeard = false
    }

    /// 再大的不留原文，合不了就两份都留。
    static let mostText = 4 << 20

    private let db: Database

    init(_ url: URL) throws {
        db = try .precious(url, layout: 1, schema: """
        CREATE TABLE bases (path TEXT PRIMARY KEY, there TEXT, hash TEXT, tag TEXT, weak INTEGER, size INTEGER, modified REAL, settled INTEGER);
        CREATE TABLE sent (id INTEGER PRIMARY KEY, path TEXT, before TEXT, mine TEXT, at REAL, heard INTEGER);
        CREATE TABLE texts (hash TEXT PRIMARY KEY, text BLOB);
        CREATE TABLE allowed (path TEXT PRIMARY KEY);
        CREATE TABLE hashes (path TEXT PRIMARY KEY, stamp TEXT, hash TEXT);
        CREATE TABLE facts (name TEXT PRIMARY KEY, value TEXT);
        CREATE INDEX sent_path ON sent (path);
        """)
        try db.run("CREATE TABLE IF NOT EXISTS leaving (path TEXT PRIMARY KEY)")
    }

    func close() { db.close() }

    private func key(_ path: String) -> String { path.precomposedStringWithCanonicalMapping }

    // MARK: 说好的

    /// 换了服务器、桶或账号，以前的记录一条都不能用：拿它去对，会以为文件全被删了。
    func belong(to identity: String) throws {
        if try fact("identity") == identity { return }
        try db.transaction {
            for table in ["bases", "sent", "texts", "allowed", "leaving", "facts"] { try db.run("DELETE FROM \(table)") }
            try setFact("identity", identity)
        }
    }

    func fact(_ name: String) throws -> String? { try db.rows("SELECT value FROM facts WHERE name = ?", name) { $0.maybe(0) }.first ?? nil }

    func setFact(_ name: String, _ value: String?) throws { try db.run("INSERT OR REPLACE INTO facts VALUES (?, ?)", name, value) }

    func traits() throws -> RemoteTraits? { try fact("traits").flatMap { try? JSONDecoder().decode(RemoteTraits.self, from: Data($0.utf8)) } }

    func setTraits(_ traits: RemoteTraits?) throws {
        try setFact("traits", traits.map { String(decoding: try JSONEncoder().encode($0), as: UTF8.self) })
    }

    func bases() throws -> [String: Base] {
        let all = try db.rows("SELECT path, there, hash, tag, weak, size, modified, settled FROM bases") { row in
            Base(path: row.text(0), there: row.text(1), hash: row.text(2), version: RemoteVersion(
                tag: row.maybe(3), isWeak: row.int(4) != 0, size: row.int(5), modified: row.date(6), isSettled: row.int(7) != 0))
        }
        return Dictionary(all.map { ($0.path, $0) }) { $1 }
    }

    /// 说好了新的一版。以前写过去没回音的，到这里都有了结果。
    func agree(_ base: Base, text: Data?, sent: [Sent] = []) throws {
        let (path, v) = (key(base.path), base.version)
        try db.transaction {
            try db.run("INSERT OR REPLACE INTO bases VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                       path, base.there, base.hash, v.tag, v.isWeak, v.size, v.modified, v.isSettled)
            try keep(text, base.hash)
            for table in ["allowed", "leaving", "sent"] { try db.run("DELETE FROM \(table) WHERE path = ?", path) }
            for one in sent { try insert(one) }
        }
    }

    func forget(_ path: String) throws {
        try db.transaction {
            for table in ["bases", "sent", "allowed", "leaving"] { try db.run("DELETE FROM \(table) WHERE path = ?", key(path)) }
        }
    }

    // MARK: 写过去的

    func sent() throws -> [String: [Sent]] {
        Dictionary(grouping: try db.rows("SELECT id, path, before, mine, at, heard FROM sent ORDER BY id", map: Self.sent), by: \.path)
    }

    func sent(to path: String) throws -> [Sent] {
        try db.rows("SELECT id, path, before, mine, at, heard FROM sent WHERE path = ? ORDER BY id", key(path), map: Self.sent)
    }

    private static func sent(_ row: Database.Row) -> Sent {
        Sent(id: row.int(0), path: row.text(1), before: row.maybe(2), mine: row.text(3), at: row.date(4) ?? .distantPast, isHeard: row.int(5) != 0)
    }

    /// 还有没核实过的，过一会儿要再看一眼。
    func isWaiting() throws -> Bool { try !db.rows("SELECT id FROM sent LIMIT 1") { $0.int(0) }.isEmpty }

    /// 写之前先记下打算写什么。
    func intend(_ sent: Sent, text: Data?) throws {
        try db.transaction {
            try keep(text, sent.mine)
            try db.run("DELETE FROM sent WHERE path = ? AND mine = ? AND before IS ? AND heard = 0", key(sent.path), sent.mine, sent.before)
            try insert(sent)
        }
    }

    /// 对面明说没收。
    func withdraw(_ sent: Sent) throws {
        try db.run("DELETE FROM sent WHERE path = ? AND mine = ? AND before IS ? AND heard = 0", key(sent.path), sent.mine, sent.before)
    }

    private func insert(_ one: Sent) throws {
        try db.run("INSERT INTO sent (path, before, mine, at, heard) VALUES (?, ?, ?, ?, ?)",
                   key(one.path), one.before, one.mine, one.at, one.isHeard)
    }

    // MARK: 原文

    private func keep(_ text: Data?, _ hash: String) throws {
        guard let text, text.count <= Self.mostText else { return }
        try db.run("INSERT OR IGNORE INTO texts VALUES (?, ?)", hash, text)
    }

    func text(_ hash: String) throws -> Data? { try db.rows("SELECT text FROM texts WHERE hash = ?", hash) { $0.data(0) }.first }

    /// 没人再用的原文清掉。
    func sweep() throws {
        try db.run("""
        DELETE FROM texts WHERE hash NOT IN (SELECT hash FROM bases) AND hash NOT IN (SELECT mine FROM sent)
        AND hash NOT IN (SELECT before FROM sent WHERE before IS NOT NULL)
        """)
    }

    // MARK: 准许删的

    func allowed() throws -> Set<String> { Set(try db.rows("SELECT path FROM allowed") { $0.text(0) }) }

    func allow(_ paths: [String]) throws {
        try db.transaction { for path in paths { try db.run("INSERT OR IGNORE INTO allowed VALUES (?)", key(path)) } }
    }

    /// 又放回来了，以后再不见就不是这一次准许的。
    func disallow(_ path: String) throws { try db.run("DELETE FROM allowed WHERE path = ?", key(path)) }

    // MARK: 正要从对面删的

    /// 删之前先记下。没等到回音时多半已经删成了，之后同一个名字上再有别的内容，就不是原来那一篇了。
    func leaving() throws -> Set<String> { Set(try db.rows("SELECT path FROM leaving") { $0.text(0) }) }

    func leave(_ path: String) throws { try db.run("INSERT OR IGNORE INTO leaving VALUES (?)", key(path)) }

    /// 对面明说没删。
    func stay(_ path: String) throws { try db.run("DELETE FROM leaving WHERE path = ?", key(path)) }

    // MARK: 本地内容

    func hashes() throws -> [String: (stamp: String, hash: String)] {
        let all = try db.rows("SELECT path, stamp, hash FROM hashes") { ($0.text(0), (stamp: $0.text(1), hash: $0.text(2))) }
        return Dictionary(all) { $1 }
    }

    func setHashes(_ new: [(path: String, stamp: String, hash: String)], gone: [String]) throws {
        if new.isEmpty, gone.isEmpty { return }
        try db.transaction {
            for path in gone { try db.run("DELETE FROM hashes WHERE path = ?", key(path)) }
            for one in new { try db.run("INSERT OR REPLACE INTO hashes VALUES (?, ?, ?)", key(one.path), one.stamp, one.hash) }
        }
    }
}
