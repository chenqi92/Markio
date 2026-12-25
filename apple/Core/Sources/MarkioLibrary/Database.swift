import Foundation
#if canImport(SQLite3)
import SQLite3
#else
import CSQLite
#endif

/// 一个 SQLite 文件。一条一条地用，几个线程同时来就排队。
final class Database: @unchecked Sendable {
    struct Failure: Error {
        var code: Int32
        var message: String
        /// 给人看的。系统的原话是英文，常见的几种换成人话。
        var say: String {
            switch code & 0xff {
            case SQLITE_FULL: "没有空间了"
            case SQLITE_CANTOPEN, SQLITE_PERM, SQLITE_READONLY, SQLITE_IOERR: "文件读写不了"
            case SQLITE_BUSY, SQLITE_LOCKED: "正被别的占着"
            case SQLITE_CORRUPT, SQLITE_NOTADB: "文件坏了"
            default: message
            }
        }
        /// 文件坏了，只能扔掉重来。
        var isBroken: Bool { code & 0xff == SQLITE_CORRUPT || code & 0xff == SQLITE_NOTADB }
        /// 过一会儿自己会好的，重新建也没用。
        var isPassing: Bool { [SQLITE_BUSY, SQLITE_LOCKED, SQLITE_FULL, SQLITE_NOMEM, SQLITE_INTERRUPT].contains(code & 0xff) }
    }

    private let url: URL
    private let layout: Int
    private let schema: String
    private let isPrecious: Bool
    private let migrate: ((Database, Int) throws -> Void)?
    private let lock = NSRecursiveLock()
    private var handle: OpaquePointer?
    private var statements: [String: OpaquePointer] = [:]
    private var depth = 0
    /// 正在记的这一笔不等落盘。
    private var isLight = false
    /// 从什么时候起欠着没落盘的。
    private var owed: ContinuousClock.Instant?
    /// 落过几次盘。真的磁盘上一次要好几毫秒，几千篇不能一篇一次。
    private(set) var commits = 0

    /// 里面的都能重新算出来：打不开、坏了、结构变了，一律扔掉重来。
    static func disposable(_ url: URL, layout: Int, schema: String) throws -> Database {
        if let ready = try? Database(url, layout: layout, schema: schema) { return ready }
        delete(url)
        return try Database(url, layout: layout, schema: schema)
    }

    /// 里面的东西别处没有：坏了先挪到一边留着，再开一个新的。`migrate` 把旧版结构一步步升上来。
    static func precious(
        _ url: URL, layout: Int, schema: String, migrate: ((Database, Int) throws -> Void)? = nil
    ) throws -> Database {
        do {
            return try Database(url, layout: layout, schema: schema, isPrecious: true, migrate: migrate)
        } catch let failure as Failure where failure.isBroken {
            try setAside(url)
            return try Database(url, layout: layout, schema: schema, isPrecious: true, migrate: migrate)
        }
    }

    private static func setAside(_ url: URL) throws {
        let (name, mark) = (url.path(percentEncoded: false), UUID().uuidString.prefix(8))
        for suffix in ["", "-wal", "-shm"] where FileManager.default.fileExists(atPath: name + suffix) {
            try FileManager.default.moveItem(atPath: name + suffix, toPath: "\(name).坏的-\(mark)\(suffix)")
        }
    }

    init(
        _ url: URL, layout: Int, schema: String, isPrecious: Bool = false, migrate: ((Database, Int) throws -> Void)? = nil
    ) throws {
        (self.url, self.layout, self.schema, self.isPrecious, self.migrate) = (url, layout, schema, isPrecious, migrate)
        do { try open() } catch {
            close()
            throw error
        }
    }

    private func open() throws {
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let flags = SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_NOMUTEX
        let code = sqlite3_open_v2(url.path(percentEncoded: false), &handle, flags, nil)
        guard code == SQLITE_OK else { throw failure(code) }
        sqlite3_busy_timeout(handle, 5_000)
        try script("PRAGMA journal_mode = WAL; PRAGMA synchronous = \(isPrecious ? "FULL" : "NORMAL");")
        switch try all("PRAGMA user_version", [], { $0.int(0) }).first {
        case layout: break
        case 0:
            try script("BEGIN IMMEDIATE")
            do { try script(schema + "; PRAGMA user_version = \(layout); COMMIT") } catch {
                try? script("ROLLBACK")
                throw error
            }
        case let other? where other > 0 && other < layout && migrate != nil:
            for step in (other + 1)...layout {
                try script("BEGIN IMMEDIATE")
                do {
                    try migrate!(self, step)
                    try script("PRAGMA user_version = \(step); COMMIT")
                } catch {
                    try? script("ROLLBACK")
                    throw error
                }
            }
        case let other: throw Failure(code: SQLITE_ERROR, message: "结构是第 \(other ?? -1) 版，这里只认第 \(layout) 版")
        }
    }

    /// 某张表现在有哪些列，供可重入的结构升级检查用。
    func tableColumns(_ table: String) throws -> Set<String> {
        Set(try all("PRAGMA table_info(\(table))", []) { $0.text(1) })
    }

    /// 用着用着才发现坏了的，这一次算失败，换上新的给下一次用。
    private func healing<T>(_ work: () throws -> T) throws -> T {
        try lock.withLock {
            do { return try work() } catch let failure as Failure where failure.isBroken && isPrecious && depth == 0 {
                close()
                do {
                    try Self.setAside(url)
                    try open()
                } catch { close() }
                throw failure
            }
        }
    }

    deinit { close() }

    func close() {
        lock.withLock {
            statements.values.forEach { sqlite3_finalize($0) }
            statements = [:]
            sqlite3_close_v2(handle)
            handle = nil
        }
    }

    static func delete(_ url: URL) {
        for suffix in ["", "-wal", "-shm"] {
            try? FileManager.default.removeItem(at: URL(filePath: url.path(percentEncoded: false) + suffix))
        }
    }

    private func script(_ sql: String) throws {
        let code = sqlite3_exec(handle, sql, nil, nil, nil)
        if code != SQLITE_OK { throw failure(code) }
    }

    func run(_ sql: String, _ values: (any Storable)?...) throws {
        _ = try healing {
            if depth == 0 { commits += 1 }
            return try all(sql, values) { _ in }
        }
    }

    /// 同一条写入语句连跑几千几万遍时只准备和加锁一次，省去调试态逐行拆箱与字典查找。
    func batch(_ sql: String, _ feed: ((_ step: ([(any Storable)?]) throws -> Void) throws -> Void)) throws {
        _ = try healing {
            if depth == 0 { commits += 1 }
            try lock.withLock {
                let statement = try prepare(sql)
                defer {
                    sqlite3_reset(statement)
                    sqlite3_clear_bindings(statement)
                }
                try feed { values in
                    sqlite3_reset(statement)
                    sqlite3_clear_bindings(statement)
                    for (at, value) in values.enumerated() { value?.bind(to: statement, at: Int32(at + 1)) }
                    let code = sqlite3_step(statement)
                    guard code == SQLITE_DONE || code == SQLITE_ROW else { throw failure(code) }
                }
            }
        }
    }

    func rows<T>(_ sql: String, _ values: (any Storable)?..., map: (Row) throws -> T) throws -> [T] { try healing { try all(sql, values, map) } }

    /// 按行流式读，返回 `false` 立即停在当前行，省去把整篇剩余段落全解出来。
    func scan(_ sql: String, _ values: (any Storable)?..., body: (Row) throws -> Bool) throws {
        try healing {
            try lock.withLock {
                let statement = try prepare(sql)
                defer {
                    sqlite3_reset(statement)
                    sqlite3_clear_bindings(statement)
                }
                for (at, value) in values.enumerated() { value?.bind(to: statement, at: Int32(at + 1)) }
                while true {
                    switch sqlite3_step(statement) {
                    case SQLITE_ROW:
                        if try !body(Row(statement: statement)) { return }
                    case SQLITE_DONE:
                        return
                    case let code:
                        throw failure(code)
                    }
                }
            }
        }
    }

    var lastID: Int { lock.withLock { Int(sqlite3_last_insert_rowid(handle)) } }

    private func all<T>(_ sql: String, _ values: [(any Storable)?], _ map: (Row) throws -> T) throws -> [T] {
        try lock.withLock {
            let statement = try prepare(sql)
            defer {
                sqlite3_reset(statement)
                sqlite3_clear_bindings(statement)
            }
            for (at, value) in values.enumerated() { value?.bind(to: statement, at: Int32(at + 1)) }
            var out = [T]()
            while true {
                switch sqlite3_step(statement) {
                case SQLITE_ROW: out.append(try map(Row(statement: statement)))
                case SQLITE_DONE: return out
                case let code: throw failure(code)
                }
            }
        }
    }

    private func prepare(_ sql: String) throws -> OpaquePointer {
        if let ready = statements[sql] { return ready }
        var statement: OpaquePointer?
        let code = sqlite3_prepare_v3(handle, sql, -1, UInt32(SQLITE_PREPARE_PERSISTENT), &statement, nil)
        guard code == SQLITE_OK, let statement else { throw failure(code) }
        statements[sql] = statement
        return statement
    }

    /// 要么都成，要么都不算。套着用时只算最外面那一层。
    func transaction<T>(_ work: () throws -> T) throws -> T {
        try healing {
            depth += 1
            defer { depth -= 1 }
            if depth > 1 { return try work() }
            try script("BEGIN IMMEDIATE")
            do {
                let out = try work()
                try script("COMMIT")
                if !isLight { commits += 1 }
                return out
            } catch {
                try? script("ROLLBACK")
                throw error
            }
        }
    }

    /// 记下来，先不等它落到盘上：应用被杀掉也还在，只有断电才可能少最后几笔。真的磁盘上几千篇一篇等一次，要等好几分钟。
    ///
    /// 最多欠一秒，隔得久了就等一次。
    func lightly<T>(_ work: () throws -> T) throws -> T {
        try lock.withLock {
            guard isPrecious, depth == 0 else { return try transaction(work) }
            try script("PRAGMA synchronous = NORMAL")
            isLight = true
            defer {
                isLight = false
                try? script("PRAGMA synchronous = FULL")
            }
            let out = try transaction(work)
            if let owed, .now - owed >= .seconds(1) {
                try script("PRAGMA synchronous = FULL")
                try settle()
            } else if owed == nil { owed = .now }
            return out
        }
    }

    /// 欠着的都等到落了盘。
    func settle() throws {
        try lock.withLock {
            if owed == nil { return }
            // 要真的写一笔才会等，前面的跟着一起落。写的还是原来那个数。
            try script("PRAGMA user_version = \(layout)")
            (owed, commits) = (nil, commits + 1)
        }
    }

    private func failure(_ code: Int32) -> Failure {
        Failure(code: code, message: handle.map { String(cString: sqlite3_errmsg($0)) } ?? "打不开")
    }

    struct Row {
        fileprivate let statement: OpaquePointer
        func int(_ at: Int32) -> Int { Int(sqlite3_column_int64(statement, at)) }
        func real(_ at: Int32) -> Double { sqlite3_column_double(statement, at) }
        func text(_ at: Int32) -> String {
            guard let bytes = sqlite3_column_text(statement, at) else { return "" }
            return String(decoding: UnsafeBufferPointer(start: bytes, count: Int(sqlite3_column_bytes(statement, at))), as: UTF8.self)
        }
        func isNull(_ at: Int32) -> Bool { sqlite3_column_type(statement, at) == SQLITE_NULL }
        func maybeInt(_ at: Int32) -> Int? { isNull(at) ? nil : int(at) }
        func date(_ at: Int32) -> Date? { isNull(at) ? nil : Date(timeIntervalSinceReferenceDate: real(at)) }
        func maybe(_ at: Int32) -> String? { isNull(at) ? nil : text(at) }
        func data(_ at: Int32) -> Data {
            guard let bytes = sqlite3_column_blob(statement, at) else { return Data() }
            return Data(bytes: bytes, count: Int(sqlite3_column_bytes(statement, at)))
        }
        /// 不抄出来，就地看一眼。
        func bytes<T>(_ at: Int32, _ look: (UnsafeRawBufferPointer) -> T) -> T {
            look(UnsafeRawBufferPointer(start: sqlite3_column_blob(statement, at), count: Int(sqlite3_column_bytes(statement, at))))
        }
    }
}

/// 能存进一格的东西。
protocol Storable {
    func bind(to statement: OpaquePointer, at index: Int32)
}

private var transient: sqlite3_destructor_type { unsafeBitCast(-1, to: sqlite3_destructor_type.self) }

extension Int: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) { sqlite3_bind_int64(statement, index, Int64(self)) }
}

extension Bool: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) { sqlite3_bind_int64(statement, index, self ? 1 : 0) }
}

extension Double: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) { sqlite3_bind_double(statement, index, self) }
}

extension Date: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) { timeIntervalSinceReferenceDate.bind(to: statement, at: index) }
}

extension String: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) {
        // 带上长度，文字中间有零字节也存得全。
        sqlite3_bind_text(statement, index, self, Int32(utf8.count), transient)
    }
}

extension UUID: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) { uuidString.bind(to: statement, at: index) }
}

extension Data: Storable {
    func bind(to statement: OpaquePointer, at index: Int32) {
        withUnsafeBytes { bytes in
            // 空的也要是“空内容”，不是“没有”。
            _ = bytes.count == 0
                ? sqlite3_bind_zeroblob(statement, index, 0)
                : sqlite3_bind_blob(statement, index, bytes.baseAddress, Int32(bytes.count), transient)
        }
    }
}
