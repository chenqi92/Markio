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

        /// 对面还是说好的那一版。说不准的不算，要读出来比过才知道。
        func isAt(_ file: RemoteFile) -> Bool { version.same(as: file.version) && version.isSettled && there == file.path }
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

    /// 一个提交里的一样东西：推成了以后，哪里是哪一版。
    struct Pushed: Sendable {
        var path: String
        var there: String
        var hash = ""
        /// 空的是从对面删掉。
        var version: RemoteVersion?
        /// 改名的，原来叫什么。
        var old: String?
    }

    /// 推过、没听到回音的一个提交。
    struct Push: Sendable {
        var id: String
        /// 接在哪个提交后面。
        var since: String?
        var at: Date
        var files: [Pushed]
    }

    /// 再大的不留原文，合不了就两份都留。
    static let mostText = 4 << 20

    let db: Database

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
        // 后来才有的。不改结构的版本号：旧版本的应用照样打得开。
        for table in ["leaving (path TEXT PRIMARY KEY)", "trees (id TEXT PRIMARY KEY, data BLOB)", "strays (path TEXT PRIMARY KEY, hash TEXT)", "moves (path TEXT PRIMARY KEY, now TEXT)", "heavy (path TEXT PRIMARY KEY, hash TEXT)",
                      "pushes (id TEXT, since TEXT, at REAL, path TEXT, there TEXT, hash TEXT, tag TEXT, size INTEGER, old TEXT)",
                      "things (id TEXT PRIMARY KEY, up TEXT, name TEXT, kind INTEGER, etag TEXT, ctag TEXT, hash TEXT, size INTEGER, modified REAL, why TEXT)",
                      "laters (path TEXT PRIMARY KEY, there TEXT NOT NULL, tag TEXT, weak INTEGER, size INTEGER, modified REAL, settled INTEGER)",
                      "shadows (path TEXT PRIMARY KEY, tag TEXT, size INTEGER)",
                      "passed (path TEXT PRIMARY KEY, print TEXT)",
                      "passes (id INTEGER PRIMARY KEY, at REAL NOT NULL, until REAL, taken INTEGER, sent INTEGER, removed INTEGER, moved INTEGER, failed INTEGER, why TEXT)",
                      "steps (pass INTEGER NOT NULL, kind INTEGER NOT NULL, path TEXT NOT NULL, why TEXT)"] {
            try db.run("CREATE TABLE IF NOT EXISTS \(table)")
        }
        // 挪一夹几千篇，每一篇都要问一句它是从哪里挪来的。
        try db.run("CREATE INDEX IF NOT EXISTS moves_now ON moves (now)")
        try db.run("CREATE INDEX IF NOT EXISTS steps_pass ON steps (pass)")
    }

    func close() { db.close() }

    var commits: Int { db.commits }

    /// 几样一起记，要么都记下，要么都没记。
    func together<T>(_ work: () throws -> T) throws -> T { try db.transaction(work) }

    /// 也是一起记，只是不等落盘。断电可能少最后几笔，少了只是重看一遍的才这样记；接着要往对面写以前，先 `settle`。
    func lightly<T>(_ work: () throws -> T) throws -> T { try db.lightly(work) }

    func settle() throws { try db.settle() }

    private func key(_ path: String) -> String { path.precomposedStringWithCanonicalMapping }

    // MARK: 说好的

    func identity() throws -> String? { try fact("identity") }

    /// 换了服务器、桶或账号，以前的记录一条都不能用：拿它去对，会以为文件全被删了。
    func belong(to identity: String) throws {
        if try fact("identity") == identity { return }
        try db.transaction {
            for table in ["bases", "sent", "texts", "allowed", "leaving", "facts", "trees", "strays", "moves", "heavy", "pushes", "things", "laters", "shadows", "passed"] { try db.run("DELETE FROM \(table)") }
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
            for table in ["allowed", "leaving", "sent", "laters"] { try db.run("DELETE FROM \(table) WHERE path = ?", path) }
            for one in sent { try insert(one) }
        }
    }

    func forget(_ path: String) throws {
        try db.transaction {
            for table in ["bases", "sent", "allowed", "leaving", "moves"] { try db.run("DELETE FROM \(table) WHERE path = ?", key(path)) }
        }
    }

    /// 名字只改了大小写写法的，记录还是原来那一份。
    func respell(_ all: [(old: String, now: String, there: String)]) throws {
        try db.transaction {
            for (old, now, there) in all {
                let (oldKey, nowKey) = (key(old), key(now))
                try db.run("UPDATE OR REPLACE bases SET path = ?, there = ? WHERE path = ?", nowKey, there, oldKey)
                for table in ["sent", "allowed", "leaving", "moves"] {
                    try db.run("UPDATE OR REPLACE \(table) SET path = ? WHERE path = ?", nowKey, oldKey)
                }
            }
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

    // MARK: 推过、没听到回音的

    /// 送出去之前记下。同一个提交又送一次的，还算原来那一次。返回是不是头一次。
    func push(_ push: Push) throws -> Bool {
        if try !db.rows("SELECT id FROM pushes WHERE id = ? LIMIT 1", push.id, map: { $0.text(0) }).isEmpty { return false }
        try db.transaction {
            for one in push.files {
                try db.run("INSERT INTO pushes VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)", push.id, push.since, push.at, key(one.path), one.there, one.hash, one.version?.tag, one.version?.size, one.old.map(key))
            }
        }
        return true
    }

    func pushes() throws -> [Push] {
        let all = try db.rows("SELECT id, since, at, path, there, hash, tag, size, old FROM pushes ORDER BY rowid") { row in
            Push(id: row.text(0), since: row.maybe(1), at: row.date(2) ?? .distantPast, files: [
                Pushed(path: row.text(3), there: row.text(4), hash: row.text(5), version: row.maybe(6).map { RemoteVersion(tag: $0, size: row.int(7), isSettled: true) }, old: row.maybe(8)),
            ])
        }
        return all.reduce(into: []) { out, one in if out.last?.id == one.id { out[out.count - 1].files += one.files } else { out.append(one) } }
    }

    /// 有了结果。不说是哪一个就是全部。
    func unpush(_ id: String? = nil) throws { if let id { try db.run("DELETE FROM pushes WHERE id = ?", id) } else { try db.run("DELETE FROM pushes") } }

    /// 没听到回音的那一次其实推成了，照推成了记。以后本地又改过、又挪走、又放回来的，都是在这一版上做的。
    func landed(_ one: Pushed) throws {
        try db.transaction {
            let isAllowed = try !db.rows("SELECT path FROM allowed WHERE path = ?", key(one.path), map: { $0.text(0) }).isEmpty
            if let old = one.old {
                // 推过以后又在应用里挪走的，从这里接着算。
                let now = try db.rows("SELECT now FROM moves WHERE path = ?", key(old), map: { $0.text(0) }).first
                try forget(old)
                if let now, now != key(one.path) { try db.run("INSERT OR REPLACE INTO moves VALUES (?, ?)", key(one.path), now) }
            }
            guard let version = one.version else { return try forget(one.path) }
            try agree(.init(path: one.path, there: one.there, hash: one.hash, version: version), text: nil)
            // 后来在应用里删的，不用再问。
            if isAllowed { try allow([one.path]) }
        }
    }

    // MARK: 原文

    /// 先记下来，后面多半要用。没用上的 `sweep` 会清掉。
    func hold(_ text: Data, _ hash: String) throws { try keep(text, hash) }

    private func keep(_ text: Data?, _ hash: String) throws {
        guard let text, text.count <= Self.mostText else { return }
        try db.run("INSERT OR IGNORE INTO texts VALUES (?, ?)", hash, text)
    }

    func text(_ hash: String) throws -> Data? { try db.rows("SELECT text FROM texts WHERE hash = ?", hash) { $0.data(0) }.first }

    /// 没人再用的原文清掉。
    func sweep() throws {
        try db.run("""
        DELETE FROM texts WHERE hash NOT IN (SELECT hash FROM bases) AND hash NOT IN (SELECT mine FROM sent)
        AND hash NOT IN (SELECT before FROM sent WHERE before IS NOT NULL) AND hash NOT IN (SELECT hash FROM pushes)
        """)
    }

    // MARK: 准许删的

    func allowed() throws -> Set<String> { Set(try db.rows("SELECT path FROM allowed") { $0.text(0) }) }

    func allow(_ paths: [String]) throws {
        try db.transaction { for path in paths { try db.run("INSERT OR IGNORE INTO allowed VALUES (?)", key(path)) } }
    }

    /// 又放回来了、其实没做成的，以后再不见就不是这一次准许的。
    func disallow(_ paths: [String]) throws {
        try db.transaction { for path in paths { try db.run("DELETE FROM allowed WHERE path = ?", key(path)) } }
    }

    // MARK: 正要从对面删的

    /// 删之前先记下。没等到回音时多半已经删成了，之后同一个名字上再有别的内容，就不是原来那一篇了。
    func leaving() throws -> Set<String> { Set(try db.rows("SELECT path FROM leaving") { $0.text(0) }) }

    func leave(_ path: String) throws { try db.run("INSERT OR IGNORE INTO leaving VALUES (?)", key(path)) }

    /// 对面明说没删。
    func stay(_ path: String) throws { try db.run("DELETE FROM leaving WHERE path = ?", key(path)) }

    // MARK: 挪了地方、推不上去的

    /// 早就看见过、照规矩不推的那些，和当时的内容。以后新冒出来的、换了内容的，才可能是刚挪过去的。
    func strays() throws -> [String: String] { try table("strays", "hash") }

    func setStrays(_ now: [String: String], known: [String: String]) throws {
        let gone = known.keys.filter { now[$0] == nil }, changed = now.filter { known[$0.key] != $0.value }
        if gone.isEmpty, changed.isEmpty { return }
        try db.transaction {
            for path in gone { try db.run("DELETE FROM strays WHERE path = ?", key(path)) }
            for (path, hash) in changed { try db.run("INSERT OR REPLACE INTO strays VALUES (?, ?)", key(path), hash) }
        }
    }

    /// 应用里挪过、还没告诉对面的：原来在哪里，现在在哪里。
    func moves() throws -> [String: String] { try table("moves", "now") }

    /// 接着挪的，还从最早的那里算起；挪回来的就不算挪过。对面从来没有的不用记，推过没听到回音的也许有了，要记。
    ///
    /// 同一个名字上先后挪走两篇的，头一篇才是对面的那一篇，后来的不能把它换掉。
    func move(_ all: [(old: String, now: String)]) throws {
        try db.transaction {
            for (old, now) in all.map({ (key($0.old), key($0.now)) }) where old != now {
                let first = try db.rows("SELECT path FROM moves WHERE now = ?", old, map: { $0.text(0) }).first
                // 以前挪到那里去的早就不在了，不然放不下。
                try db.run("DELETE FROM moves WHERE now = ?", now)
                if let first {
                    try db.run("UPDATE moves SET now = ? WHERE path = ?", now, first)
                    try db.run("DELETE FROM moves WHERE path = ? AND now = path AND path IN (SELECT path FROM bases)", now)
                } else { try db.run("INSERT OR IGNORE INTO moves SELECT DISTINCT path, ? FROM (SELECT path FROM bases UNION SELECT path FROM pushes WHERE tag IS NOT NULL) WHERE path = ?", now, old) }
            }
        }
    }

    /// 挪过去的到了对面，或者又不在了：以后同一个名字上的是另一篇。
    func unmove(_ now: [String]) throws {
        try db.transaction { for path in now { try db.run("DELETE FROM moves WHERE now = ?", key(path)) } }
    }

    /// 人说过要放回对面去的，写明了不要也推。记成从这里挪到这里，以后又挪走的也跟得上。
    func want(_ paths: [String]) throws {
        try db.transaction { for path in paths { try db.run("INSERT OR REPLACE INTO moves VALUES (?, ?)", key(path), key(path)) } }
    }

    /// 单独推也太大、服务器不收的，和当时的内容。
    func heavy() throws -> [String: String] { try table("heavy", "hash") }

    func setHeavy(_ path: String, _ hash: String) throws { try db.run("INSERT OR REPLACE INTO heavy VALUES (?, ?)", key(path), hash) }

    /// 人说再试一次，也许服务器肯收了。
    func lighten() throws { try db.run("DELETE FROM heavy") }

    private func table(_ name: String, _ value: String) throws -> [String: String] {
        Dictionary(try db.rows("SELECT path, \(value) FROM \(name)") { ($0.text(0), $0.text(1)) }) { $1 }
    }

    // MARK: 对面的目录

    /// Git 仓库里每一级目录的原样字节，照编号放。没变过的下次不用再取。
    func trees() throws -> [String: Data] { Dictionary(try db.rows("SELECT id, data FROM trees") { ($0.text(0), $0.data(1)) }) { $1 } }

    /// 换成这些，不在里面的不留。
    func setTrees(_ all: [String: Data]) throws {
        try db.transaction {
            let known = Set(try db.rows("SELECT id FROM trees") { $0.text(0) })
            for id in known where all[id] == nil { try db.run("DELETE FROM trees WHERE id = ?", id) }
            for (id, data) in all where !known.contains(id) { try db.run("INSERT INTO trees VALUES (?, ?)", id, data) }
        }
    }

    /// 问到了哪里的标记，和下面那张表总是一起换。
    static let markerFact = "marker"

    /// 网盘上那个文件夹里有什么，照编号放。
    func things() throws -> [String: Thing] {
        let all = try db.rows("SELECT id, up, name, kind, etag, ctag, hash, size, modified, why FROM things") { row in
            Thing(
                id: row.text(0),
                up: row.maybe(1),
                name: row.text(2),
                kind: Thing.Sort(rawValue: row.int(3)) ?? .odd,
                eTag: row.maybe(4),
                cTag: row.maybe(5),
                hash: row.maybe(6),
                size: row.int(7),
                modified: row.date(8),
                why: row.maybe(9)
            )
        }
        return Dictionary(all.map { ($0.id, $0) }) { $1 }
    }

    func setThings(_ changed: [Thing], gone: [String], marker: String) throws {
        try db.transaction {
            for id in gone { try db.run("DELETE FROM things WHERE id = ?", id) }
            for one in changed {
                try db.run(
                    "INSERT OR REPLACE INTO things VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    one.id, one.up, one.name, one.kind.rawValue, one.eTag, one.cTag, one.hash, one.size, one.modified, one.why
                )
            }
            try setFact(Self.markerFact, marker)
        }
    }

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
