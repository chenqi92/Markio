import Foundation

/// 对面传来的一包东西。边来边解：原样的字节落在磁盘上，内存里只有“哪一样在哪里”的单子，几百 MB 的仓库也拿得下。
///
/// 编号是照内容算的，对不上就找不到，所以找得到的一定是对的。喂完要 `finish`，之后几个人可以一起读。
final class GitPack: @unchecked Sendable {
    /// 单独一样最多这么大，读出来是要放进内存的。
    private static let largest = 512 << 20
    /// 解开以后加起来最多这么大。几 KB 的改动拼得出几个 GB。
    static let most = 2 << 30
    /// 一包里最多这么多样，每一样在内存里都要记一笔。
    private static let mostEntries = 1_000_000

    private struct Entry {
        /// 在包里从哪里起，压缩过的内容又从哪里起。
        var start: Int
        var body = 0
        var size = 0
        /// 照着改的，拼出来才知道。
        var kind: GitKind?
        /// 照着哪一样改的：包里的第几个。包外面的写负数。
        var base = -1
    }

    private enum Step { case head, object, size(shift: Int), back, id, body, tail, done }

    private let format: GitFormat
    private let spool: Spool
    private var room: Int

    // 喂的时候用的。
    private var step = Step.head
    private var sum: Sum
    private var few = [UInt8]()
    private var position = 0
    private var left = 0
    private var number: UInt8 = 0
    private var back = 0
    private var made = 0
    private var own: Sum?
    private var inflater = Inflater()

    private var entries = [Entry]()
    private var places: [String: Int] = [:]
    /// 还没拼出来的：第几个，照着前面哪个位置，或者哪个编号。
    private var patches: [(at: Int, start: Int, id: String?)] = []
    private var outside: [(kind: GitKind, data: Data)] = []

    /// 刚拼好的留一小会儿，接着拼的多半就是照它改的。
    private let lock = NSLock()
    private var recent: [(at: Int, data: Data)] = []

    init(_ format: GitFormat, most: Int = GitPack.most) throws {
        (self.format, sum, room) = (format, format.sum, most)
        spool = try Spool()
    }

    private static func bad(_ why: String) -> Trouble { Trouble(.badServer, "服务器给的内容\(why)") }
    private static let tooLarge = Trouble(.tooLarge, "对面的东西太大，这台设备放不下")

    // MARK: 喂

    func add(_ bytes: UnsafeRawBufferPointer) throws {
        do { try eat(bytes) } catch is Garbled { throw Self.bad("读不通") }
    }

    private func eat(_ bytes: UnsafeRawBufferPointer) throws {
        // 末尾那个散列不算在里面。
        var at = 0, end = bytes.count
        if case .tail = step { end = 0 }
        while at < bytes.count {
            if case .body = step {
                let eaten = try unpack(UnsafeRawBufferPointer(rebasing: bytes[at...]))
                (at, position) = (at + eaten, position + eaten)
            } else {
                let unit = bytes[at]
                (at, position) = (at + 1, position + 1)
                try note(unit)
            }
            if case .tail = step, few.isEmpty { end = min(end, at) }
        }
        let own = UnsafeRawBufferPointer(rebasing: bytes.prefix(end))
        sum.add(own)
        try spool.add(own)
        if case .done = step, !few.isEmpty {
            guard sum.done() == few else { throw Self.bad("没有收全") }
            few = []
        }
    }

    private func note(_ unit: UInt8) throws {
        switch step {
        case .head:
            few.append(unit)
            guard few.count == 12 else { return }
            guard few.starts(with: Array("PACK".utf8) + [0, 0, 0, 2]) else { throw Self.bad("不是 git 的包") }
            left = few[8...].reduce(0) { $0 << 8 | Int($1) }
            guard left <= Self.mostEntries else { throw Self.tooLarge }
            next()
        case .object:
            number = unit >> 4 & 7
            entries.append(Entry(start: position - 1, size: Int(unit & 15)))
            unit & 128 == 0 ? try name() : (step = .size(shift: 4))
        case let .size(shift):
            guard shift <= 39 else { throw Garbled() }
            entries[entries.count - 1].size |= Int(unit & 127) << shift
            unit & 128 == 0 ? try name() : (step = .size(shift: shift + 7))
        case .back:
            back = few.isEmpty ? Int(unit & 127) : (back + 1) << 7 | Int(unit & 127)
            few = [unit]
            guard back <= position else { throw Garbled() }
            if unit & 128 == 0 {
                patches.append((entries.count - 1, entries[entries.count - 1].start - back, nil))
                try open()
            }
        case .id:
            few.append(unit)
            guard few.count == format.size else { return }
            patches.append((entries.count - 1, 0, Digest.hex(few)))
            try open()
        case .tail:
            few.append(unit)
            if few.count == format.size { step = .done }
        case .body, .done: throw Garbled()
        }
    }

    private func next() {
        few = []
        step = left == 0 ? .tail : .object
    }

    /// 知道有多大了，看是哪一种。
    private func name() throws {
        few = []
        switch number {
        case 6: step = .back
        case 7: step = .id
        default:
            guard let kind = GitKind.numbered(number) else { throw Garbled() }
            entries[entries.count - 1].kind = kind
            try open()
        }
    }

    private func open() throws {
        let at = entries.count - 1, size = entries[at].size
        try reserve(size)
        entries[at].body = position
        (made, few, step) = (0, [], .body)
        own = entries[at].kind.map { format.opening($0, size) }
        inflater.reset()
    }

    private func reserve(_ size: Int) throws {
        guard size <= Self.largest, size <= room else { throw Self.tooLarge }
        room -= size
    }

    private func unpack(_ bytes: UnsafeRawBufferPointer) throws -> Int {
        try withUnsafeTemporaryAllocation(byteCount: 1 << 15, alignment: 16) { output in
            let at = entries.count - 1
            var used = 0
            while true {
                let (eaten, got, isEnded) = try inflater.step(UnsafeRawBufferPointer(rebasing: bytes[used...]), into: output)
                (used, made) = (used + eaten, made + got)
                guard made <= entries[at].size else { throw Garbled() }
                // 光吃不吐的也要有个头，不然能把盘占满：压得再差，也不会比原来还大一倍。
                guard position + used - entries[at].body <= 2 * entries[at].size + 4_096 else { throw Garbled() }
                own?.add(UnsafeRawBufferPointer(rebasing: output.prefix(got)))
                if isEnded {
                    guard made == entries[at].size else { throw Garbled() }
                    if let own { places[Digest.hex(own.done())] = at }
                    (own, left) = (nil, left - 1)
                    next()
                    return used
                }
                // 吐满了的可能还有，没吐满的就是等着吃。
                if got < output.count, used == bytes.count { return used }
                if eaten == 0, got == 0 { throw Garbled() }
            }
        }
    }

    // MARK: 拼

    /// 照着包外面的改的，去哪里找。平常不需要：请求里说好了不要这样给。
    typealias Elsewhere = @Sendable (_ id: String) -> (kind: GitKind, data: Data)?

    /// 都喂完了。照着别的改的拼出来，算出编号。
    func finish(_ elsewhere: Elsewhere = { _ in nil }) throws {
        guard case .done = step else { throw Self.bad("没有收全") }
        try spool.settle()
        do { try mend(elsewhere) } catch is Garbled { throw Self.bad("拼不齐") }
        recent = []
    }

    private func mend(_ elsewhere: Elsewhere) throws {
        if patches.isEmpty { return }
        var above: [Int: [Int]] = [:], named: [String: [Int]] = [:], ready = [(at: Int, base: Int)]()
        let starts = Dictionary(uniqueKeysWithValues: entries.enumerated().map { ($1.start, $0) })
        for (at, start, id) in patches {
            if let id { named[id, default: []].append(at) } else {
                guard let base = starts[start], base < at else { throw Garbled() }
                above[base, default: []].append(at)
            }
        }
        var waiting = patches.count
        func follow(_ at: Int, _ id: String?) {
            for one in (above.removeValue(forKey: at) ?? []) + (id.flatMap { named.removeValue(forKey: $0) } ?? []) { ready.append((one, at)) }
        }
        for (id, at) in places { follow(at, id) }
        while true {
            // 一样拼好了，接着拼照它改的，底下的那份还热着。
            while let (at, base) = ready.popLast() {
                entries[at].base = base
                entries[at].kind = base >= 0 ? entries[base].kind : outside[-2 - base].kind
                guard let kind = entries[at].kind else { throw Garbled() }
                let data = try data(at: at, isNew: true)
                entries[at].size = data.count
                let id = format.id(kind, data)
                places[id] = at
                waiting -= 1
                follow(at, id)
            }
            guard let id = named.keys.first(where: { elsewhere($0) != nil }), let found = elsewhere(id) else { break }
            outside.append(found)
            ready += (named.removeValue(forKey: id) ?? []).map { ($0, -1 - outside.count) }
        }
        guard waiting == 0 else { throw Garbled() }
        patches = []
    }

    /// 解出第几样。照着改的，从最底下那一样一层一层往上拼，手上最多留两份。
    private func data(at index: Int, isNew: Bool = false) throws -> Data {
        var chain = [Int](), at = index, data: Data?
        while data == nil {
            if at < -1 { data = outside[-2 - at].data } else if let ready = lock.withLock({ recent.first { $0.at == at }?.data }) { data = ready } else if entries[at].base == -1 {
                data = try inflated(at, entries[at].size)
            } else {
                chain.append(at)
                at = entries[at].base
            }
        }
        for one in chain.reversed() {
            // 照着改的，自己那一段有多大只有解开才知道，先按最大的给。
            let patch = try inflated(one, nil)
            data = try Self.patched(data!, patch) { size in if isNew, one == index { try reserve(size) } else if size > Self.largest { throw Self.tooLarge } }
            keep(one, data!)
        }
        return data!
    }

    private func keep(_ at: Int, _ data: Data) {
        lock.withLock {
            if data.count > 4 << 20 { return }
            recent.removeAll { $0.at == at }
            recent.append((at, data))
            var total = recent.reduce(0) { $0 + $1.data.count }
            while total > 8 << 20 { total -= recent.removeFirst().data.count }
        }
    }

    /// `size` 空着的是还不知道多大。
    private func inflated(_ at: Int, _ size: Int?) throws -> Data {
        let inflater = Inflater()
        var out = Data(capacity: size ?? 4_096), start = entries[at].body
        try withUnsafeTemporaryAllocation(byteCount: 1 << 16, alignment: 16) { buffer in
            let (input, output) = (UnsafeMutableRawBufferPointer(rebasing: buffer[..<(1 << 15)]), UnsafeMutableRawBufferPointer(rebasing: buffer[(1 << 15)...]))
            while true {
                let got = try spool.read(at: start, into: input)
                guard got > 0 else { throw Garbled() }
                start += got
                var used = 0
                while true {
                    let (eaten, made, isEnded) = try inflater.step(UnsafeRawBufferPointer(rebasing: input[used..<got]), into: output)
                    used += eaten
                    out.add(UnsafeRawBufferPointer(rebasing: output.prefix(made)))
                    if isEnded { return }
                    if made < output.count, used == got { break }
                }
            }
        }
        return out
    }

    /// 照改动从 `old` 拼出新的：从旧的里抄一段，或者把新写的放进去。动手之前先用 `reserve` 报有多大。
    private static func patched(_ old: Data, _ patch: Data, _ reserve: (Int) throws -> Void) throws -> Data {
        try old.withUnsafeBytes { old in
            try patch.withUnsafeBytes { patch in
                var at = 0
                func unit() throws -> Int {
                    guard at < patch.count else { throw Garbled() }
                    defer { at += 1 }
                    return Int(patch[at])
                }
                func size() throws -> Int {
                    var (value, shift) = (0, 0)
                    while true {
                        guard shift <= 42 else { throw Garbled() }
                        let unit = try unit()
                        value |= (unit & 127) << shift
                        shift += 7
                        if unit & 128 == 0 { return value }
                    }
                }
                guard try size() == old.count else { throw Garbled() }
                let whole = try size()
                try reserve(whole)
                var out = Data(capacity: whole)
                while at < patch.count {
                    let head = try unit()
                    if head & 128 == 0 {
                        guard head > 0, head <= patch.count - at, head <= whole - out.count else { throw Garbled() }
                        out.add(UnsafeRawBufferPointer(rebasing: patch[at..<at + head]))
                        at += head
                        continue
                    }
                    var (from, length) = (0, 0)
                    for part in 0..<4 where head >> part & 1 != 0 { from |= try unit() << (8 * part) }
                    for part in 0..<3 where head >> (4 + part) & 1 != 0 { length |= try unit() << (8 * part) }
                    if length == 0 { length = 0x1_0000 }
                    guard from + length <= old.count, length <= whole - out.count else { throw Garbled() }
                    out.add(UnsafeRawBufferPointer(rebasing: old[from..<from + length]))
                }
                guard out.count == whole else { throw Garbled() }
                return out
            }
        }
    }

    // MARK: 用

    /// 里面有哪些，各是什么。
    var kinds: [String: GitKind] { places.compactMapValues { entries[$0].kind } }

    func kind(of id: String) -> GitKind? { places[id].flatMap { entries[$0].kind } }

    /// 解开以后有多大。
    func size(of id: String) -> Int? { places[id].map { entries[$0].size } }

    /// 没有就是空的。
    func data(_ id: String) throws -> Data? {
        guard let at = places[id] else { return nil }
        do { return try data(at: at) } catch is Garbled { throw Self.bad("读不通") }
    }

    /// 一整份已经在手上的。
    static func read(_ bytes: Data, _ format: GitFormat, most: Int = GitPack.most, _ elsewhere: Elsewhere = { _ in nil }) throws -> GitPack {
        let pack = try GitPack(format, most: most)
        try bytes.withUnsafeBytes { try pack.add($0) }
        try pack.finish(elsewhere)
        return pack
    }
}

extension Data {
    /// 整块抄过来，不是一个字节一个字节地来。
    mutating func add(_ bytes: UnsafeRawBufferPointer) { append(bytes.bindMemory(to: UInt8.self)) }
}

/// 装一包东西推过去。一样一样压好落在磁盘上，不做“照哪一样改几处”。
struct GitPacking {
    /// 单独一样，前面写着是什么、解开有多大。
    static func entry(_ kind: GitKind, _ data: Data, _ give: (UnsafeRawBufferPointer) throws -> Void) throws {
        var head = [UInt8](), first = Int(kind.number) << 4 | data.count & 15, left = data.count >> 4
        while left > 0 {
            head.append(UInt8(first | 128))
            (first, left) = (left & 127, left >> 7)
        }
        head.append(UInt8(first))
        try head.withUnsafeBytes(give)
        try Deflater.run(data, give)
    }

    private let out: Spool
    private var sum: Sum

    /// 接在 `out` 已经有的后面写。
    init(_ count: Int, _ format: GitFormat, into out: Spool) throws {
        (self.out, sum) = (out, format.sum)
        try write(Array("PACK".utf8) + [0, 0, 0, 2] + (0..<4).map { UInt8(truncatingIfNeeded: count >> (24 - 8 * $0)) })
    }

    private mutating func write(_ bytes: [UInt8]) throws { try bytes.withUnsafeBytes { try give($0) } }

    private mutating func give(_ bytes: UnsafeRawBufferPointer) throws {
        sum.add(bytes)
        try out.add(bytes)
    }

    mutating func add(_ kind: GitKind, _ data: Data) throws { try Self.entry(kind, data) { try give($0) } }

    /// 早就压好放在别处的。
    mutating func add(_ range: Range<Int>, of other: Spool) throws { try other.each(range) { try give($0) } }

    func finish() throws { try sum.done().withUnsafeBytes { try out.add($0) } }
}
