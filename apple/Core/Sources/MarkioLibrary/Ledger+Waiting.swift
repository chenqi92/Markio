import Foundation

/// 对面有、这里还没有取的，和别的不归这台设备管的。
extension Ledger {
    /// 对面有、说好了先不取的一个附件。它没有“说好的”那一行，本地没有不算是删了。
    struct Later: Equatable, Sendable {
        /// 摆在树上的哪里。
        var path: String
        /// 对面在哪里。和 `path` 不是同一个的，是应用里挪过、还没告诉对面。
        var there: String
        var version: RemoteVersion

        var isMoved: Bool { !Paths.same(path, there) }
    }

    private func norm(_ path: String) -> String { path.precomposedStringWithCanonicalMapping }

    func laters() throws -> [Later] {
        try db.rows("SELECT path, there, tag, weak, size, modified, settled FROM laters ORDER BY path", map: Self.readLater)
    }

    func later(at path: String) throws -> Later? {
        try db.rows("SELECT path, there, tag, weak, size, modified, settled FROM laters WHERE path = ?", norm(path), map: Self.readLater).first
    }

    /// 一个文件夹里面有几个。
    func laters(in folder: String) throws -> [Later] {
        let f = norm(folder)
        return try laters().filter { f.isEmpty || Paths.isInside($0.path, f) }
    }

    private static func readLater(_ row: Database.Row) -> Later {
        Later(
            path: row.text(0), there: row.text(1),
            version: RemoteVersion(
                tag: row.maybe(2), isWeak: row.int(3) != 0, size: row.int(4),
                modified: row.date(5), isSettled: row.int(6) != 0
            )
        )
    }

    func postpone(_ one: Later) throws {
        let v = one.version
        try db.run(
            "INSERT OR REPLACE INTO laters VALUES (?, ?, ?, ?, ?, ?, ?)",
            norm(one.path), one.there, v.tag, v.isWeak, v.size, v.modified, v.isSettled
        )
    }

    /// 不用再等了：取来了、对面没了、不归这里管了。
    func dismiss(_ paths: some Sequence<String>) throws {
        try db.transaction {
            for path in paths { try db.run("DELETE FROM laters WHERE path = ?", norm(path)) }
        }
    }

    /// 应用里挪了还没取的，先在树上换地方，对面下一趟跟上。
    func moveLaters(_ all: [(old: String, now: String)]) throws {
        try db.transaction {
            for (old, now) in all {
                try db.run("UPDATE OR REPLACE laters SET path = ? WHERE path = ?", norm(now), norm(old))
            }
        }
    }

    // MARK: 不归这里管的

    /// 不管的那几夹在对面里面有什么，各记几十个：以后整夹改了名，还认得出是它。
    func shadows() throws -> [String: (tag: String?, size: Int)] {
        var all = [String: (tag: String?, size: Int)]()
        for row in try db.rows("SELECT path, tag, size FROM shadows", map: { ($0.text(0), $0.maybe(1), $0.int(2)) }) {
            all[row.0] = (row.1, row.2)
        }
        return all
    }

    func setShadows(known: [String: (tag: String?, size: Int)], now: [String: (tag: String?, size: Int)]) throws {
        if known.count == now.count, now.allSatisfy({ k, v in known[k].map { $0.tag == v.tag && $0.size == v.size } == true }) {
            return
        }
        try db.transaction {
            try db.run("DELETE FROM shadows")
            for (path, (tag, size)) in now {
                try db.run("INSERT INTO shadows VALUES (?, ?, ?)", norm(path), tag, size)
            }
        }
    }

    /// 只发的时候，对面多出来、改过、没有拿的，和那时候的样子。记过的不再说一遍。
    func passed() throws -> [String: String] {
        var all = [String: String]()
        for row in try db.rows("SELECT path, print FROM passed", map: { ($0.text(0), $0.text(1)) }) {
            all[row.0] = row.1
        }
        return all
    }

    func setPassed(known: [String: String], now: [String: String]) throws {
        if known == now { return }
        try db.transaction {
            for path in known.keys where now[path] == nil {
                try db.run("DELETE FROM passed WHERE path = ?", norm(path))
            }
            for (path, print) in now where known[path] != print {
                try db.run("INSERT OR REPLACE INTO passed VALUES (?, ?)", norm(path), print)
            }
        }
    }

    // MARK: 一行一个的几样

    static let followedFact = "followed"
    static let foldersFact = "folders"

    func lines(_ name: String) throws -> Set<String> {
        guard let text = try fact(name), !text.isEmpty else { return [] }
        return Set(text.split(separator: "\n", omittingEmptySubsequences: true).map { String($0).precomposedStringWithCanonicalMapping })
    }

    func setLines(_ name: String, _ values: some Sequence<String>) throws {
        let sorted = Set(values.map { $0.precomposedStringWithCanonicalMapping }).sorted(by: Paths.precedes)
        let text = sorted.joined(separator: "\n")
        if (try fact(name) ?? "") != text {
            try setFact(name, text.isEmpty ? nil : text)
        }
    }

    /// 上次列目录看到的文件夹。空值是还没有列过。
    func folders() throws -> [String: Int?]? {
        guard let text = try fact(Self.foldersFact) else { return nil }
        var all = [String: Int?]()
        for line in text.split(separator: "\n", omittingEmptySubsequences: true) {
            guard let space = line.firstIndex(of: " ") else { continue }
            let countPart = line[..<space]
            let path = String(line[line.index(after: space)...]).precomposedStringWithCanonicalMapping
            all[path] = Int(countPart)
        }
        return all
    }

    func setFolders(_ now: [String: Int?]) throws {
        let text = now.sorted { Paths.precedes($0.key, $1.key) }
            .map { "\($0.value.map(String.init) ?? "?") \($0.key.precomposedStringWithCanonicalMapping)" }
            .joined(separator: "\n")
        if try fact(Self.foldersFact) != text {
            try setFact(Self.foldersFact, text)
        }
    }

    /// 换了地址，也许还是同一处。那里正是说好的那一版、本地也有的，说好的接着算；别的都忘掉，两边重新对一遍，谁也不删。
    func rebase(to identity: String, there: RemoteListing, here: Set<String>) throws {
        if try self.identity() == identity { return }
        var files = [String: RemoteFile]()
        for file in there.files where files[norm(file.path)] == nil {
            files[norm(file.path)] = file
        }
        let hereNorm = Set(here.map(norm))
        var kept = [(base: Base, text: Data?)]()
        for old in try bases().values {
            if hereNorm.contains(norm(old.path)), let file = files[norm(old.path)], old.isAt(file) {
                kept.append((old, try text(old.hash)))
            }
        }
        try db.transaction {
            try belong(to: identity)
            for (old, data) in kept {
                try agree(old, text: data)
            }
        }
    }
}
