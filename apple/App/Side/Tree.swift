import Foundation
import MarkioLibrary
import Observation

/// 一个文件或者文件夹在哪里。`path` 空的就是整个来源。
typealias Where = Session.Side.Folder

extension Where {
    var folder: String { path.split(separator: "/").dropLast().joined(separator: "/") }
    var name: String { path.split(separator: "/").last.map(String.init) ?? "" }
    /// 外面一层。来源自己没有。
    var above: Where? { path.isEmpty ? nil : Where(place: place, path: folder) }

    func appending(_ name: String) -> Where { Where(place: place, path: path.isEmpty ? name : path + "/" + name) }

    /// 在不在这个文件夹里面，不管隔几层。自己不算。
    func isInside(_ other: Where) -> Bool { place == other.place && path != other.path && (other.path.isEmpty || path.hasPrefix(other.path + "/")) }
}

/// 侧栏里的文件树：展开了哪些、选中了哪些、键盘停在哪一行。
@MainActor @Observable
final class Tree {
    enum Part: String, Hashable { case stars, recents, files }

    enum Row: Identifiable, Equatable {
        case head(Part)
        case star(Star)
        case recent(Recent)
        case place(Place, isOpen: Bool)
        case file(FileNode, Place.ID, depth: Int, isOpen: Bool)
        /// 正在起名字的新文件、新文件夹。
        case fresh(depth: Int)

        enum ID: Hashable { case head(Part), star(String), recent(DocID), file(Where), fresh }

        var id: ID {
            switch self {
            case let .head(part): .head(part)
            case let .star(star): .star(star.id)
            case let .recent(one): .recent(one.id)
            case let .place(place, _): .file(Where(place: place.id, path: ""))
            case let .file(node, place, _, _): .file(Where(place: place, path: node.path))
            case .fresh: .fresh
            }
        }

        /// 打字跳过去的时候比的名字。
        var name: String {
            switch self {
            case .head, .fresh: ""
            case let .star(star): star.name
            case let .recent(one): one.name
            case let .place(place, _): place.name
            case let .file(node, _, _, _): node.name
            }
        }

        fileprivate var depth: Int { if case let .file(_, _, depth, _) = self { depth } else { 0 } }
    }

    /// 就地起名：给已有的改名，或者给新的起名。
    enum Naming: Equatable {
        case old(Where)
        case new(in: Where, isFolder: Bool)
    }

    private(set) var rows: [Row] = []
    /// “最近”和收藏里名字一样的，后面要说在哪个文件夹。
    private(set) var twins: Set<String> = []
    /// 展开着的文件夹。全部来源一起看时，来源自己也在里面。
    private(set) var open: Set<Where> = []
    /// 只看这一处，空的是全部来源。
    var place: Place.ID? { didSet { if place != oldValue { (picked, lead, anchor) = ([], nil, nil) } } }
    private(set) var picked: Set<Row.ID> = [] { didSet { gathered = nil } }
    /// 键盘停在哪一行。
    private(set) var lead: Row.ID?
    /// 按住 Shift 从哪一行选起。
    @ObservationIgnored private var anchor: Row.ID?
    private(set) var goal: RowGoal<Row.ID>?
    /// 要翻到的那一行还没摆出来，摆出来了再翻一次。
    @ObservationIgnored private var isWaiting = false
    var naming: Naming? {
        didSet {
            guard naming != oldValue else { return }
            build()
            switch naming {
            case let .old(own): aim(.file(own))
            case .new: aim(.fresh)
            case nil: break
            }
        }
    }

    var order = FileTree.Order.name
    var showsExtras = false
    var shut: Set<Part> = []

    @ObservationIgnored private var source = Source()

    struct Source {
        var places: [Place] = []
        var trees: [Place.ID: FileTree] = [:]
        var stars: [Star] = []
        var recents: [Recent] = []
    }

    static let mostRecents = 5

    func use(_ source: Source) {
        let at = lead.flatMap(index)
        self.source = source
        build()
        settle()
        // 停着的那一行没了，停在顶上来的那一行，接着按上下键不从头来。
        if let at, let lead, index(lead) == nil, rows.indices.contains(at), case .file = rows[at].id, !isWaiting { self.lead = rows[at].id }
    }

    /// 照展开的样子排成一行一行。
    func build() {
        var rows: [Row] = []
        let isMine = { [place] (own: Place.ID?) in place == nil || own == nil || own == place }
        let stars = source.stars.filter { isMine($0.place) }, recents = source.recents.filter { isMine($0.place) }.prefix(Self.mostRecents)
        let names = stars.map(\.name) + recents.map(\.name), twins = Set(Dictionary(grouping: names) { $0 }.filter { $1.count > 1 }.keys)
        if twins != self.twins { self.twins = twins }
        if !stars.isEmpty {
            rows.append(.head(.stars))
            if !shut.contains(.stars) { rows += stars.map(Row.star) }
        }
        if !recents.isEmpty {
            rows.append(.head(.recents))
            if !shut.contains(.recents) { rows += recents.map(Row.recent) }
        }
        if !rows.isEmpty { rows.append(.head(.files)) }
        if rows.isEmpty || !shut.contains(.files) {
            if let place {
                add(Where(place: place, path: ""), 0, &rows)
            } else {
                for place in source.places {
                    let own = Where(place: place.id, path: ""), isOpen = open.contains(own)
                    rows.append(.place(place, isOpen: isOpen))
                    if isOpen { add(own, 1, &rows) }
                }
            }
        }
        if rows != self.rows { self.rows = rows }
        if isWaiting, let goal { aim(goal.id) }
    }

    private func add(_ folder: Where, _ depth: Int, _ rows: inout [Row]) {
        if case .new(folder, _) = naming { rows.append(.fresh(depth: depth)) }
        guard let tree = source.trees[folder.place] else { return }
        for node in tree.children(of: folder.path, order: order, showsExtras: showsExtras) {
            let own = Where(place: folder.place, path: node.path), isOpen = node.kind == .folder && open.contains(own)
            rows.append(.file(node, folder.place, depth: depth, isOpen: isOpen))
            if isOpen { add(own, depth + 1, &rows) }
        }
    }

    func node(_ own: Where) -> FileNode? { source.trees[own.place]?.node(at: own.path) }

    // MARK: 展开

    func toggle(_ own: Where) { set(own, !open.contains(own)) }

    func set(_ own: Where, _ isOpen: Bool) {
        guard open.contains(own) != isOpen else { return }
        if isOpen { open.insert(own) } else { open.remove(own) }
        build()
        if !isOpen { settle() }
    }

    func toggle(_ part: Part) {
        if shut.remove(part) == nil { shut.insert(part) }
        build()
        settle()
    }

    func shutAll() {
        open = []
        build()
        settle()
    }

    /// 让这个文件夹里面的都看得见：正看着别的来源就换过去，上面几层都展开。
    func expose(_ folder: Where) {
        if let place, place != folder.place { self.place = folder.place }
        unfold(folder)
        build()
    }

    private func unfold(_ folder: Where) {
        shut.remove(.files)
        var next = Where?.some(folder)
        while let own = next {
            // 只看一处的时候，来源自己不占一行，也不用展开。
            if !(own.path.isEmpty && place != nil) { open.insert(own) }
            next = own.above
        }
    }

    func restore(_ open: Set<Where>, place: Place.ID?) {
        (self.open, self.place) = (open, place)
        build()
    }

    /// 展开到这一个，选中它，翻到看得见。
    func reveal(_ own: Where) {
        if let place, place != own.place { return }
        if let above = own.above { unfold(above) }
        build()
        pick(.file(own))
    }

    /// 改了名、挪了位置，展开着的和选中的跟着走。
    func follow(_ old: Where, to new: Where) {
        let moved = { (own: Where) -> Where in
            if own == old { return new }
            return own.isInside(old) ? Where(place: new.place, path: new.path + own.path.dropFirst(old.path.count)) : own
        }
        let moveRow = { (id: Row.ID) -> Row.ID in if case let .file(own) = id { .file(moved(own)) } else { id } }
        open = Set(open.map(moved))
        (picked, lead, anchor) = (Set(picked.map(moveRow)), lead.map(moveRow), anchor.map(moveRow))
        build()
    }

    // MARK: 选

    enum Reach { case only, toggle, extend }

    func pick(_ id: Row.ID, _ reach: Reach = .only) {
        switch reach {
        case .only: (picked, anchor) = ([id], id)
        case .toggle:
            if picked.remove(id) == nil { picked.insert(id) }
            anchor = id
        case .extend:
            guard let from = anchor.flatMap(index), let to = index(id) else { return pick(id) }
            picked = Set(rows[min(from, to)...max(from, to)].compactMap { if case .head = $0 { nil } else { $0.id } })
        }
        lead = id
        aim(id)
    }

    /// 翻到这一行。改完名、刚建好的，要等名单换过才有它。
    private func aim(_ id: Row.ID) {
        isWaiting = index(id) == nil
        goal = RowGoal(id: id, turn: (goal?.turn ?? 0) + 1)
    }

    /// 没了的、收起来看不见的，不再算选中。不然按一下删除，删掉的是看不见的那几个。
    private func settle() {
        guard !picked.isEmpty else { return }
        let left = picked.filter { if case let .file(own) = $0 { isSeen(own) } else { true } }
        if left.count != picked.count { picked = left }
    }

    private func isSeen(_ own: Where) -> Bool {
        if shut.contains(.files) { return false }
        // 名单还没来的先不管。
        if !own.path.isEmpty, let tree = source.trees[own.place], tree.node(at: own.path) == nil, !tree.isPartial { return false }
        var above = own.above
        while let next = above, !(next.path.isEmpty && place != nil) {
            guard open.contains(next) else { return false }
            above = next.above
        }
        return true
    }

    private func index(_ id: Row.ID) -> Int? { rows.firstIndex { $0.id == id } }
    var leadRow: Row? { lead.flatMap(index).map { rows[$0] } }

    /// 上下移动，分段的标题跳过去。
    func move(_ step: Int, isExtending: Bool = false) {
        var at = lead.flatMap(index) ?? (step > 0 ? -1 : rows.count)
        repeat { at += step } while rows.indices.contains(at) && { if case .head = rows[at] { true } else { false } }()
        if rows.indices.contains(at) { pick(rows[at].id, isExtending ? .extend : .only) }
    }

    func moveToEnd(_ isBottom: Bool) {
        lead = nil
        move(isBottom ? -1 : 1)
    }

    /// 右键：没展开的展开，展开了的进到里面第一个。
    func goIn() {
        guard let row = leadRow else { return }
        switch row {
        case let .place(place, isOpen): isOpen ? move(1) : set(Where(place: place.id, path: ""), true)
        case let .file(node, place, _, isOpen) where node.kind == .folder: isOpen ? move(1) : set(Where(place: place, path: node.path), true)
        default: break
        }
    }

    /// 左键：展开着的收起来，不然回到外面一层。
    func goOut() {
        guard let row = leadRow, case let .file(own) = row.id else { return }
        if open.contains(own) { return set(own, false) }
        if let above = own.above, index(.file(above)) != nil { pick(.file(above)) }
    }

    /// 连着打几个字，跳到名字以它开头的下一个。
    func jump(_ letters: String) {
        let from = lead.flatMap(index) ?? -1
        // 只打了一个字的时候往下一个找，接着打的停在原处也算。
        let start = letters.count > 1 ? max(from, 0) : from + 1
        let order = Array(rows.indices.dropFirst(start)) + Array(rows.indices.prefix(start))
        let found = order.first { rows[$0].name.range(of: letters, options: [.anchored, .caseInsensitive, .diacriticInsensitive, .widthInsensitive]) != nil }
        if let found { pick(rows[found].id) }
    }

    /// 选中的文件和文件夹。选中的文件夹里面的不再单独算。
    var files: [Where] {
        // 每一行都要来问，选了几千个的时候不能每次重算。
        let picked = picked
        if let gathered { return gathered }
        let all = Set(picked.compactMap { if case let .file(own) = $0, !own.path.isEmpty { own } else { nil } })
        let out = all.filter { own in
            var above = own.above
            while let next = above {
                if all.contains(next) { return false }
                above = next.above
            }
            return true
        }.sorted { ($0.place.uuidString, $0.path) < ($1.place.uuidString, $1.path) }
        gathered = out
        return out
    }
    @ObservationIgnored private var gathered: [Where]?

    /// 新的放在哪个文件夹里：选中的文件夹里面，或者选中的文件旁边。
    var room: Where? {
        guard case let .file(own) = lead else { return place.map { Where(place: $0, path: "") } }
        if own.path.isEmpty || node(own)?.kind == .folder { return own }
        return own.above
    }
}
