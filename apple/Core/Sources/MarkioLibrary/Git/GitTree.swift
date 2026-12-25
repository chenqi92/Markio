import Foundation

/// 树上的一项。看不懂的名字留着原样的字节，要一字不差地带回去。
struct GitEntry: Sendable {
    static let plain = "100644", folder = "40000", link = "120000", module = "160000"

    /// 照原样留着，写回去还是它。
    var mode: String
    /// 不是 UTF-8 写的，`odd` 里是真的样子。
    var name: String
    var odd: [UInt8]?
    var id: String

    init(_ mode: String, _ name: String, _ id: String) { (self.mode, self.name, self.id) = (mode, name, id) }

    init(_ mode: String, bytes: some DataProtocol, _ id: String) {
        (self.mode, self.id) = (mode, id)
        let text = String(decoding: bytes, as: UTF8.self)
        name = text
        if !text.utf8.elementsEqual(bytes) { odd = Array(bytes) }
    }

    var isFolder: Bool { mode == Self.folder || mode == "040000" }
    var isFile: Bool { mode.hasPrefix("100") }

    fileprivate var raw: [UInt8] { odd ?? Array(name.utf8) }

    /// git 排文件夹的时候，当它名字末尾有一道斜杠。
    fileprivate var order: [UInt8] { isFolder ? raw + [47] : raw }

    fileprivate func isCalled(_ name: String) -> Bool { odd == nil && self.name.utf8.elementsEqual(name.utf8) }
}

/// 一个文件夹在仓库里的样子。
enum GitTree {
    static func read(_ data: Data, _ format: GitFormat) throws -> [GitEntry] {
        try data.withUnsafeBytes { bytes in
            var (all, at) = ([GitEntry](), 0)
            while at < bytes.count {
                guard let end = bytes[at...].firstIndex(of: 0), end + format.size < bytes.count, let space = bytes[at..<end].firstIndex(of: 32), space > at, space + 1 < end else {
                    throw Trouble(.badServer, "服务器给的目录读不通")
                }
                let id = Digest.hex(Array(bytes[end + 1...end + format.size]))
                all.append(GitEntry(String(decoding: bytes[at..<space], as: UTF8.self), bytes: UnsafeRawBufferPointer(rebasing: bytes[space + 1..<end]), id))
                at = end + 1 + format.size
            }
            return all
        }
    }

    /// 排好先后再写，排错了有的服务器不收。
    static func write(_ entries: [GitEntry]) -> Data {
        var out = Data()
        for (_, entry) in entries.map({ ($0.order, $0) }).sorted(by: { $0.0.lexicographicallyPrecedes($1.0) }) {
            out.append(contentsOf: entry.mode.utf8)
            out.append(32)
            out.append(contentsOf: entry.raw)
            out.append(0)
            out.append(contentsOf: Digest.bytes(entry.id) ?? [])
        }
        return out
    }
}

/// 一个提交：哪一棵树、接着哪一个、谁写的、说了什么。
struct GitCommit {
    var tree: String
    /// 头一个提交没有。
    var parent: String?
    var name: String
    var mail: String
    var date: Date
    /// 离格林尼治差几秒。
    var gap: Int
    var message: String

    var bytes: Data {
        let who = "\(Self.clean(name) ?? "Markio") <\(Self.clean(mail) ?? "markio@localhost")>"
        let zone = String(format: "%@%02d%02d", gap < 0 ? "-" : "+", abs(gap) / 3_600, abs(gap) / 60 % 60)
        let about = "\(who) \(Int(date.timeIntervalSince1970)) \(zone)"
        var said = message
        while said.hasSuffix("\n") { said.removeLast() }
        return Data("tree \(tree)\n\(parent.map { "parent \($0)\n" } ?? "")author \(about)\ncommitter \(about)\n\n\(said)\n".utf8)
    }

    /// 名字里有尖括号、换行，写进去就读不回来了。
    private static func clean(_ text: String) -> String? {
        let kept = String(String.UnicodeScalarView(text.unicodeScalars.filter { !"<>".unicodeScalars.contains($0) && $0.properties.generalCategory != .control }))
        let out = kept.trimmingCharacters(in: CharacterSet(charactersIn: " .,:;\"'\\"))
        return out.isEmpty ? nil : out
    }

    /// 提交里写着的那棵树。
    static func tree(of commit: Data) throws -> String {
        let first = String(decoding: commit.prefix(80), as: UTF8.self).split(separator: "\n", omittingEmptySubsequences: false).first ?? ""
        guard first.hasPrefix("tree ") else { throw Trouble(.badServer, "服务器给的提交读不通") }
        return String(first.dropFirst(5))
    }
}

/// 仓库在某一个提交上的样子。
final class GitSight: @unchecked Sendable {
    let format: GitFormat
    /// 空的是一个提交都还没有。
    let commit: String?
    let root: String?
    /// 手上有的几棵树，照编号放。
    let trees: [String: Data]
    private let lock = NSRecursiveLock()
    private var known: [String: [GitEntry]] = [:]
    private var named: [String: [Exact: GitEntry]] = [:]
    private var files: Set<String>?

    init(_ format: GitFormat, commit: String? = nil, root: String? = nil, trees: [String: Data] = [:]) {
        (self.format, self.commit, self.root, self.trees) = (format, commit, root, trees)
    }

    /// 一级里有什么。手上没有这棵树就是空值。
    func entries(_ id: String) throws -> [GitEntry]? {
        try lock.withLock {
            if let ready = known[id] { return ready }
            // 空的那一棵哪里都一样，有的服务器不会特地给。
            guard let data = trees[id] ?? (id == format.id(.tree, Data()) ? Data() : nil) else { return nil }
            let all = try GitTree.read(data, format)
            known[id] = all
            return all
        }
    }

    /// 只留用得着的树。手上有缺的是空的。
    func trimmed() throws -> GitSight? {
        var (reached, waiting) = (Set<String>(), root.map { [$0] } ?? [])
        while let id = waiting.popLast() {
            guard reached.insert(id).inserted else { continue }
            guard let entries = try entries(id) else { return nil }
            for entry in entries where entry.isFolder { waiting.append(entry.id) }
        }
        return GitSight(format, commit: commit, root: root, trees: trees.filter { reached.contains($0.key) })
    }

    /// 仓库里哪个位置上都行，有没有这样一份内容。
    func hasFile(_ id: String) -> Bool {
        lock.withLock {
            if files == nil { files = Set(trees.keys.flatMap { ((try? entries($0)) ?? [])?.filter(\.isFile).map(\.id) ?? [] }) }
            return files!.contains(id)
        }
    }

    /// 这个位置上的一项。
    func find(_ path: String) -> GitEntry? {
        var (at, parts) = (root, path.split(separator: "/", omittingEmptySubsequences: false)[...])
        while let id = at, let part = parts.popFirst() {
            guard let entry = called(String(part), in: id) else { return nil }
            if parts.isEmpty { return entry }
            at = entry.isFolder ? entry.id : nil
        }
        return nil
    }

    /// 一级里叫这个名字的。一个文件夹里可能有几万个，一个一个比太慢。
    private func called(_ name: String, in id: String) -> GitEntry? {
        lock.withLock {
            if let ready = named[id] { return ready[Exact(name)] }
            guard let entries = (try? entries(id)) ?? nil else { return nil }
            let table = Dictionary(entries.filter { $0.odd == nil }.map { (Exact($0.name), $0) }) { first, _ in first }
            named[id] = table
            return table[Exact(name)]
        }
    }

    // MARK: 改几处

    /// 一处要改的：放上这一份，`id` 空着的是拿掉。
    struct Change: Sendable {
        var id: String?
        var mode = GitEntry.plain
    }

    private final class Level {
        var folders: [Exact: Level] = [:]
        var files: [Exact: Change] = [:]
    }

    /// 照这几处改完，最上面那棵树是哪一个，和新做出来的树。别的一个字节都不动：子模块、链接、可执行的那一位、看不懂的名字都照旧。
    func with(_ changes: [Exact: Change]) throws -> (root: String, made: [String: Data]) {
        let top = Level()
        for (path, change) in changes {
            var (at, parts) = (top, path.text.split(separator: "/", omittingEmptySubsequences: false).map { Exact(String($0)) })
            let name = parts.removeLast()
            for part in parts {
                let next = at.folders[part] ?? Level()
                at.folders[part] = next
                at = next
            }
            at.files[name] = change
        }
        var made: [String: Data] = [:]
        if let root = try rebuilt(root, top, &made) { return (root, made) }
        return (keep([], &made), made)
    }

    private func keep(_ entries: [GitEntry], _ made: inout [String: Data]) -> String {
        let data = GitTree.write(entries), id = format.id(.tree, data)
        if trees[id] == nil { made[id] = data }
        return id
    }

    static func taken(_ path: String) -> Refused { .no(Trouble(.exists, "对面的“\(Paths.name(path))”已经是别的东西了，放不进去")) }

    /// 空了的文件夹不留，返回空的。
    private func rebuilt(_ id: String?, _ level: Level, _ made: inout [String: Data]) throws -> String? {
        var entries = [GitEntry]()
        if let id {
            guard let ready = try self.entries(id) else { throw Trouble(.badServer, "手上的目录不全，下次再来") }
            entries = ready
        }
        // 先拿掉，文件换成同名的文件夹才放得下。
        let gone = Set(level.files.filter { $0.value.id == nil }.keys)
        if !gone.isEmpty { entries.removeAll { !$0.isFolder && $0.odd == nil && gone.contains(Exact($0.name)) } }
        for (name, inside) in level.folders {
            let at = entries.firstIndex { $0.isCalled(name.text) }
            if let at, !entries[at].isFolder { throw Self.taken(name.text) }
            let now = try rebuilt(at.map { entries[$0].id }, inside, &made)
            if let at { entries.remove(at: at) }
            if let now { entries.append(GitEntry(GitEntry.folder, name.text, now)) }
        }
        var places: [Exact: Int] = [:]
        for (at, entry) in entries.enumerated() where entry.odd == nil { places[Exact(entry.name)] = at }
        for (name, change) in level.files {
            guard let fresh = change.id else { continue }
            guard let at = places[name] else {
                entries.append(GitEntry(change.mode, name.text, fresh))
                continue
            }
            guard entries[at].isFile else { throw Self.taken(name.text) }
            (entries[at].id, entries[at].mode) = (fresh, change.mode)
        }
        return entries.isEmpty ? nil : keep(entries, &made)
    }
}
