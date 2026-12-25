import Foundation

/// 网盘上的一样东西。
///
/// `id` 是对面给的编号，一直不变；Dropbox 按位置认，用的是全小写的位置。
/// `up` 是在哪个文件夹里，要同步的那个文件夹自己没有。
struct Thing: Equatable, Sendable {
    enum Sort: Int, Sendable { case folder = 0, file = 1, odd = 2 }

    var id: String
    var up: String?
    var name: String
    var kind: Sort
    /// 连名字、位置在内的一版，会自己长。
    var eTag: String?
    /// 只跟内容的一版。Dropbox 的 `rev` 也放在这里。
    var cTag: String?
    var hash: String?
    var size: Int = -1
    var modified: Date?
    /// 不碰它的原因。
    var why: String?

    var isFolder: Bool { kind == .folder }
    var isFile: Bool { kind == .file }

    /// 带条件写的时候用哪一个：只跟内容的那个稳一些。
    var tag: String? { cTag ?? eTag }
}

/// 对面那个文件夹里现在有什么，照编号记着。和“问到了哪里”的标记一起存在账本里，下次只问变了什么；记到一半断了，还是上次的样子和上次的标记。
final class Atlas: @unchecked Sendable {
    private let gate = NSLock()
    private var ledger: Ledger?
    /// 账本里现在记着的。
    private var saved: [String: Thing] = [:]
    private var items: [String: Thing] = [:]
    private var paths: [String: String] = [:]
    /// 按 NFC 规范化路径查找。
    private var exact: [String: Thing] = [:]
    /// 按不区分大小写规范化路径查找。
    private var blind: [String: Thing] = [:]
    /// 不看大小写、拼法时，不止一样东西叫这个的。
    private var shared: Set<String> = []
    /// 上次问到了哪里。没有就要从头问。
    private var currentMarker: String?

    let root: String

    init(_ root: String) { self.root = root }

    var marker: String? { gate.withLock { currentMarker } }

    private static func composed(_ path: String) -> String { path.precomposedStringWithCanonicalMapping }
    private static func key(_ path: String) -> String { composed(path).uppercased() }

    func use(_ ledger: Ledger) throws {
        try gate.withLock {
            if self.ledger === ledger { return }
            self.ledger = ledger
            currentMarker = try ledger.fact(Ledger.markerFact)
            saved = currentMarker == nil ? [:] : try ledger.things()
            reset(saved)
        }
    }

    /// 换成整整齐齐的一份新样子，和标记一起记下。
    func settle(_ all: some Sequence<Thing>, marker: String) throws {
        try gate.withLock {
            var now = [String: Thing]()
            for thing in all { now[thing.id] = thing }
            let changed = now.values.filter { saved[$0.id] != $0 }
            let gone = saved.keys.filter { now[$0] == nil }
            if let ledger, (!changed.isEmpty || !gone.isEmpty || marker != currentMarker) {
                try ledger.setThings(changed, gone: Array(gone), marker: marker)
            }
            (saved, currentMarker) = (now, marker)
            reset(now)
        }
    }

    /// 现在这份样子，照编号。
    var things: [String: Thing] { gate.withLock { items } }

    private func reset(_ all: [String: Thing]) {
        items = all
        paths = Dictionary(minimumCapacity: all.count)
        exact = Dictionary(minimumCapacity: all.count)
        blind = Dictionary(minimumCapacity: all.count)
        shared = []
        for thing in all.values { note(thing) }
    }

    private func note(_ thing: Thing) {
        guard thing.id != root, let path = pathOf(thing.id) else { return }
        let norm = Self.composed(path)
        if exact[norm] == nil { exact[norm] = thing }
        let blindKey = Self.key(path)
        if blind[blindKey] == nil {
            blind[blindKey] = thing
        } else {
            shared.insert(blindKey)
        }
    }

    /// 把一个文件从它原来的位置上拿下来。那个名字不止它一个用的办不到，要从头排。
    private func lift(_ id: String) -> Bool {
        guard let path = paths.removeValue(forKey: id) else { return true }
        let blindKey = Self.key(path)
        if shared.contains(blindKey) { return false }
        exact.removeValue(forKey: Self.composed(path))
        blind.removeValue(forKey: blindKey)
        return true
    }

    /// 在不在来源里面。
    func holds(_ id: String) -> Bool {
        gate.withLock { items[id] != nil && pathOf(id) != nil }
    }

    /// 在来源里的位置。不在里面的是空值。锁内调用。
    private func pathOf(_ id: String) -> String? {
        if id == root { return "" }
        if let ready = paths[id] { return ready }
        var chain = [Thing]()
        var seen = Set<String>()
        var start: String?
        var at = id
        while true {
            if at == root { start = "" }
            else if let known = paths[at] { start = known }
            if start != nil { break }
            guard seen.insert(at).inserted, let thing = items[at], let up = thing.up else { return nil }
            chain.append(thing)
            at = up
        }
        var path = start!
        for thing in chain.reversed() {
            path = Paths.join(path, thing.name)
            paths[thing.id] = path
        }
        return path
    }

    /// 里面的每一样，和它的位置。
    var all: [(path: String, thing: Thing)] {
        gate.withLock {
            items.values.compactMap { thing in
                guard thing.id != root, let path = pathOf(thing.id) else { return nil }
                return (path, thing)
            }
        }
    }

    /// 就叫这个名字的。
    func find(_ path: String) -> Thing? {
        gate.withLock { exact[Self.composed(path)] }
    }

    /// 名字只差大小写、只差重音拼法的也算，和它真正的位置。
    func near(_ path: String) -> (path: String, thing: Thing)? {
        gate.withLock {
            guard let thing = exact[Self.composed(path)] ?? blind[Self.key(path)],
                  let realPath = pathOf(thing.id)
            else { return nil }
            return (realPath, thing)
        }
    }

    /// 这个位置上的文件夹，空的是最外面。
    func folderAt(_ path: String) -> String? {
        if path.isEmpty { return root }
        return gate.withLock {
            guard let thing = blind[Self.key(path)], thing.isFolder else { return nil }
            return thing.id
        }
    }

    /// 文件夹那一段照对面的大小写写，对面没有的那几级原样留着。
    func spell(_ path: String) -> String {
        gate.withLock {
            let norm = Self.composed(path)
            var folder = Paths.folder(norm)
            while !folder.isEmpty {
                if let thing = blind[Self.key(folder)], thing.isFolder, let real = pathOf(thing.id) {
                    let tail = String(norm.dropFirst(folder.count))
                    return real + tail
                }
                folder = Paths.folder(folder)
            }
            return path
        }
    }

    /// 自己刚写好的，不等下次问就先记上。记进账本要等下次问完：在那以前断了，从旧标记问起，它也会出来。
    func put(_ thing: Thing) {
        gate.withLock {
            let old = items[thing.id]
            let isMoved = old.map { $0.up != thing.up || $0.name != thing.name } ?? false
            items[thing.id] = thing
            if isMoved, !(old?.isFile == true && thing.isFile && lift(thing.id)) {
                reset(items)
                return
            }
            guard let path = pathOf(thing.id) else { return }
            let norm = Self.composed(path), blindKey = Self.key(path)
            if let there = blind[blindKey], there.id != thing.id { shared.insert(blindKey) }
            exact[norm] = thing
            blind[blindKey] = thing
        }
    }

    /// 拿掉一样，文件夹连里面的一起。
    func drop(_ id: String) {
        gate.withLock {
            guard let thing = items.removeValue(forKey: id) else { return }
            if thing.isFile, lift(id) { return }
            let current = items
            func hasWay(_ start: String) -> Bool {
                var at = start
                var seen = Set<String>()
                while at != root {
                    guard seen.insert(at).inserted, let item = current[at], let up = item.up else { return false }
                    at = up
                }
                return true
            }
            reset(current.filter { hasWay($0.key) })
        }
    }
}
