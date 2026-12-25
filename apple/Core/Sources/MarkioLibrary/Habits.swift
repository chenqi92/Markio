import Foundation

/// 往哪边同步。
public enum Direction: String, Codable, Hashable, Sendable, CaseIterable {
    /// 两边都同步。
    case both
    /// 只收：对面的拿过来，这里改的不往外传。
    case receive
    /// 只发：这里改的传过去。对面多出来的、改过的不拿，也不盖。
    case send
}

/// 附件什么时候取。文档总是取的。
public enum Attaching: String, Codable, Hashable, Sendable, CaseIterable {
    /// 按流量算钱的时候，`Habits.big` 以上的先不取。
    case thrifty
    /// 都取。
    case all
    /// 点开再取。
    case asked
}

/// 多久看一次。
public enum Rhythm: String, Codable, Hashable, Sendable, CaseIterable {
    /// 自己隔一会儿看一次。
    case steady
    /// 只在点了“现在同步”以后。
    case asked
}

/// 一处来源在这台设备上怎么同步。只管这台设备，不跟着同步。改了它，两边的文件都不动。
public struct Habits: Codable, Hashable, Sendable {
    /// 超过这么多字节的附件算大的。
    public static let big = 5 << 20

    public var direction: Direction
    /// 同步哪些文件夹。
    public var folders: FolderTicks
    /// 不同步哪些，一行一条，写法和 `.gitignore` 一样，从来源最外面算起。
    public var ignored: String
    public var attachments: Attaching
    public var rhythm: Rhythm

    public init(
        direction: Direction = .both, folders: FolderTicks = .all, ignored: String = "",
        attachments: Attaching = .thrifty, rhythm: Rhythm = .steady
    ) {
        (self.direction, self.folders, self.ignored, self.attachments, self.rhythm) = (direction, folders, ignored, attachments, rhythm)
    }

    public init(from decoder: any Decoder) throws {
        let box = try decoder.container(keyedBy: CodingKeys.self)
        direction = try box.decodeIfPresent(Direction.self, forKey: .direction) ?? .both
        folders = try box.decodeIfPresent(FolderTicks.self, forKey: .folders) ?? .all
        ignored = try box.decodeIfPresent(String.self, forKey: .ignored) ?? ""
        attachments = try box.decodeIfPresent(Attaching.self, forKey: .attachments) ?? .thrifty
        rhythm = try box.decodeIfPresent(Rhythm.self, forKey: .rhythm) ?? .steady
    }

    /// 这个文件管不管。`isBlind` 是名字不分大小写。
    public func holds(_ path: String, isBlind: Bool = false) -> Bool {
        Realm(self, isBlind: isBlind).holds(path)
    }
}

/// 同步哪些文件夹：勾上、去掉都能在任何一层。没写到的跟着上面一层，最外面没写就是勾上的。不在文件夹里的文件跟着最外面。
public struct FolderTicks: Codable, Hashable, Sendable, CustomStringConvertible {
    /// `folder` 空着的是最外面。
    public struct Mark: Hashable, Sendable {
        public var folder: String
        public var isOn: Bool

        public init(_ folder: String, isOn: Bool) {
            (self.folder, self.isOn) = (folder, isOn)
        }
    }

    /// 三种勾。
    public enum Tick: String, Hashable, Sendable {
        case off
        case on
        /// 自己或者下面有几个和别的不一样。
        case some
    }

    public static let all = FolderTicks([])

    /// 写明了的几处，外面的在前，没有多余的。
    public let marks: [Mark]

    private init(_ marks: [Mark]) { self.marks = marks }

    public var isAll: Bool { marks.isEmpty }

    /// 照记下来的几处拼，多余的去掉。
    public static func of(_ marks: some Sequence<Mark>) -> FolderTicks {
        let ordered = marks.sorted { a, b in
            let da = a.folder.isEmpty ? 0 : a.folder.utf8.count(where: { $0 == 47 }) + 1
            let db = b.folder.isEmpty ? 0 : b.folder.utf8.count(where: { $0 == 47 }) + 1
            return da != db ? da < db : Paths.precedes(a.folder, b.folder)
        }
        var kept = [Mark]()
        for mark in ordered {
            let norm = mark.folder.precomposedStringWithCanonicalMapping
            if kept.contains(where: { $0.folder == norm }) || nearest(in: kept, for: norm) == mark.isOn { continue }
            kept.append(Mark(norm, isOn: mark.isOn))
        }
        return kept.isEmpty ? .all : FolderTicks(kept)
    }

    private static func nearest(in marks: [Mark], for folder: String) -> Bool {
        marks.filter { isAbove($0.folder, folder) }.max { $0.folder.utf8.count < $1.folder.utf8.count }?.isOn ?? true
    }

    private static func isAbove(_ outer: String, _ folder: String) -> Bool {
        outer.isEmpty || Paths.isInside(folder, outer)
    }

    /// 这个文件夹自己要不要。
    public func holds(_ folder: String) -> Bool {
        Self.nearest(in: marks, for: folder.precomposedStringWithCanonicalMapping)
    }

    /// 勾上或者去掉这一夹，里面以前单独勾过的都不算了。
    public func with(_ folder: String, isOn: Bool) -> FolderTicks {
        let norm = folder.precomposedStringWithCanonicalMapping
        return Self.of(marks.filter { !Self.isAbove(norm, $0.folder) } + [Mark(norm, isOn: isOn)])
    }

    public func state(_ folder: String) -> Tick {
        let norm = folder.precomposedStringWithCanonicalMapping
        let isOn = holds(norm)
        for mark in marks where Self.isAbove(norm, mark.folder) && mark.isOn != isOn { return .some }
        return isOn ? .on : .off
    }

    /// 文件夹改了名、挪了地方：勾过、去掉过的还是它。去掉的那几处不会跟着到对面去改名，原来的名字也接着不要，不然对面那一夹就取过来了。
    func moved(from old: String, to now: String, isBlind: Bool = false) -> FolderTicks {
        let nowNorm = now.precomposedStringWithCanonicalMapping
        func spelled(_ path: String) -> String {
            let norm = path.precomposedStringWithCanonicalMapping
            return isBlind ? norm.uppercased() : norm
        }
        let from = spelled(old)
        func isIt(_ mark: Mark) -> Bool {
            guard !mark.folder.isEmpty else { return false }
            let folder = spelled(mark.folder)
            guard folder.hasPrefix(from) else { return false }
            return folder.count == from.count || folder[folder.index(folder.startIndex, offsetBy: from.count)] == "/"
        }
        guard marks.contains(where: isIt) else { return self }
        var shifted = [Mark]()
        for mark in marks {
            if !isIt(mark) || !mark.isOn { shifted.append(mark) }
            if isIt(mark) {
                let norm = mark.folder.precomposedStringWithCanonicalMapping
                let suffix = norm[norm.index(norm.startIndex, offsetBy: old.precomposedStringWithCanonicalMapping.count)...]
                shifted.append(Mark(nowNorm + suffix, isOn: mark.isOn))
            }
        }
        return Self.of(shifted)
    }

    public var description: String {
        marks.map { "\($0.isOn ? "+" : "-")\($0.folder)" }.joined(separator: "\n")
    }

    public init(from decoder: any Decoder) throws {
        let list = try decoder.singleValueContainer().decode([String].self)
        self = Self.of(list.compactMap { text in
            guard let first = text.first else { return nil }
            return Mark(String(text.dropFirst()), isOn: first == "+")
        })
    }

    public func encode(to encoder: any Encoder) throws {
        var box = encoder.singleValueContainer()
        try box.encode(marks.map { "\($0.isOn ? "+" : "-")\($0.folder)" })
    }
}

/// 勾文件夹的那一页上的一行。`files` 是直接在里面的有几个，说不上来的是空的。
public struct FolderChoice: Hashable, Sendable, Identifiable {
    /// 这个文件夹现在在哪里。
    public enum Spot: String, Hashable, Sendable {
        case both
        /// 只在这台设备上。
        case here
        /// 只在对面，还没有取过来，或者说好了不同步。
        case there
        /// 对面有没有、里面有什么，这会儿说不上来：还没有列过，或者上次没让看。
        case unknown
    }

    public var path: String
    public var tick: FolderTicks.Tick
    public var spot: Spot
    public var files: Int?

    public var id: String { path }

    public init(path: String, tick: FolderTicks.Tick, spot: Spot, files: Int?) {
        (self.path, self.tick, self.spot, self.files) = (path, tick, spot, files)
    }
}

/// `folders` 上面的在前，照名字排；`isKnown` 为假时只有这台设备上的，不能当成对面没有别的。
public struct FolderChoices: Hashable, Sendable {
    public var folders: [FolderChoice]
    public var isKnown: Bool

    public init(folders: [FolderChoice], isKnown: Bool) {
        (self.folders, self.isKnown) = (folders, isKnown)
    }

    static func of(_ choice: FolderTicks, _ tree: FileTree, _ there: [String: Int?]?) -> FolderChoices {
        var all = [String: (isHere: Bool, files: Int)]()
        var rest = [""]
        while let folder = rest.popLast() {
            var count = 0
            for node in tree.children(of: folder, showsExtras: true) {
                if node.kind == .folder { rest.append(node.path) } else { count += 1 }
            }
            if !folder.isEmpty { all[folder.precomposedStringWithCanonicalMapping] = (true, count) }
        }
        // 单独勾过的，这会儿两边都看不到也要列出来，不然去不掉。
        let extra = Array((there ?? [:]).keys) + choice.marks.map(\.folder)
        for raw in extra where !raw.isEmpty {
            let norm = raw.precomposedStringWithCanonicalMapping
            if all[norm] == nil { all[norm] = (false, 0) }
        }
        let normThere: [String: Int?]? = there.map { dict in
            Dictionary(dict.map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) }) { $1 }
        }
        let list = all.keys.sorted(by: Paths.precedes).map { path -> FolderChoice in
            let (isHere, files) = all[path]!
            let entry = normThere?[path]
            let isThere = entry != nil
            let count = entry ?? nil
            let spot: FolderChoice.Spot = if normThere == nil || (isThere && count == nil) {
                .unknown
            } else if isThere {
                isHere ? .both : .there
            } else if isHere {
                .here
            } else {
                .unknown
            }
            return FolderChoice(path: path, tick: choice.state(path), spot: spot, files: count ?? (isHere ? files : nil))
        }
        return FolderChoices(folders: list, isKnown: normThere != nil)
    }
}

/// 哪些归这台设备管：在勾上的文件夹里，也没有写明不要。
final class Realm: @unchecked Sendable {
    private let isBlind: Bool
    private let marks: [String: Bool]
    private let rules: Ignoring
    private let lock = NSLock()
    private var known: [String: Bool] = [:]
    private var outs: [String: Bool] = [:]

    /// `isBlind` 是有一边不分大小写，写的是哪一种都算。和 git 的 `core.ignorecase` 一样，规矩也不分。
    init(_ habits: Habits, isBlind: Bool = false) {
        self.isBlind = isBlind
        let trimmed = habits.ignored.trimmingCharacters(in: .whitespacesAndNewlines)
        rules = trimmed.isEmpty ? Ignoring() : Ignoring(isBlind ? habits.ignored.lowercased() : habits.ignored)
        var table = [String: Bool]()
        for mark in habits.folders.marks {
            let norm = mark.folder.precomposedStringWithCanonicalMapping
            table[isBlind ? norm.uppercased() : norm] = mark.isOn
        }
        marks = table
    }

    /// 全都管。
    var isWhole: Bool { marks.isEmpty && rules.isEmpty }

    private func spelled(_ path: String) -> String {
        let norm = path.precomposedStringWithCanonicalMapping
        return isBlind ? norm.uppercased() : norm
    }

    private func ruled(_ path: String) -> String {
        let norm = path.precomposedStringWithCanonicalMapping
        return isBlind ? norm.lowercased() : norm
    }

    func holds(_ path: String) -> Bool {
        if isWhole { return true }
        let norm = path.precomposedStringWithCanonicalMapping
        let folder = Paths.folder(norm)
        let folderAllowed = lock.withLock { chosen(spelled(folder)) && !isOut(folder) }
        guard folderAllowed else { return false }
        return rules.isEmpty || !rules.hits(ruled(norm), isFolder: false)
    }

    private func isOut(_ folder: String) -> Bool {
        if rules.isEmpty || folder.isEmpty { return false }
        let key = spelled(folder)
        if let ready = outs[key] { return ready }
        let hit = isOut(Paths.folder(folder)) || rules.hits(ruled(folder), isFolder: true)
        outs[key] = hit
        return hit
    }

    private func chosen(_ folder: String) -> Bool {
        if let ready = known[folder] { return ready }
        let value = marks[folder] ?? (folder.isEmpty || chosen(Paths.folder(folder)))
        known[folder] = value
        return value
    }

    /// 这个位置所在的、因为它自己才不管的那个文件夹：去掉了勾的，或者规矩里写明的。管着的、单独一个文件不要的，是空的。
    func root(_ path: String) -> String? {
        var folders = [String]()
        var at = Paths.folder(path.precomposedStringWithCanonicalMapping)
        while !at.isEmpty {
            folders.insert(at, at: 0)
            at = Paths.folder(at)
        }
        let ruledOut = lock.withLock { folders.first { isOut($0) } }
        if let ruledOut { return ruledOut }
        if let own = folders.last(where: { marks[spelled($0)] != nil }), marks[spelled(own)] == false {
            return own
        }
        return nil
    }
}

extension Paths {
    /// `path` 是不是就是 `folder`，或者在它里面。
    static func isInside(_ path: String, _ folder: String) -> Bool {
        let p = path.precomposedStringWithCanonicalMapping
        let f = folder.precomposedStringWithCanonicalMapping
        return p == f || (!f.isEmpty && p.hasPrefix(f + "/"))
    }

    static func same(_ a: String, _ b: String) -> Bool {
        a.precomposedStringWithCanonicalMapping == b.precomposedStringWithCanonicalMapping
    }

    static func precedes(_ a: String, _ b: String) -> Bool {
        a.precomposedStringWithCanonicalMapping.utf8.lexicographicallyPrecedes(b.precomposedStringWithCanonicalMapping.utf8)
    }
}
