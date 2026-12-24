import MarkioLibrary
import Observation

/// 一个窗口里开着的几篇，电脑和平板上排成一排标签。
@MainActor @Observable
final class Tabs {
    struct Tab: Identifiable, Equatable {
        let id: DocID
        var place: Place.ID
        var path: String
        /// 只是看一眼，再点另一篇就换掉它。
        var isPassing = false
        /// 固定在最前面。
        var isPinned = false

        init(_ card: DocCard, isPassing: Bool = false) { (id, place, path, self.isPassing) = (card.id, card.place, card.path, isPassing) }

        init(_ saved: Session.Tab) { (id, place, path, isPassing, isPinned) = (saved.doc, saved.place ?? saved.doc, saved.path, saved.isTemporary, saved.isPinned) }

        /// 单独打开的一个文件，不在哪个来源里。
        var isLoose: Bool { place == id }

        var file: String { path.split(separator: "/").last.map(String.init) ?? path }
        var name: String { file.lowercased().hasSuffix(".md") ? String(file.dropLast(3)) : file }
    }

    private(set) var list: [Tab] = []
    /// 最近用过的在前。
    private(set) var used: [DocID] = []
    /// 关掉的，最近的在后。
    private(set) var closed: [(tab: Tab, at: Int)] = []
    /// 每一篇上次停在哪里、用哪种看法。没点到的、关掉了的都在这里。
    @ObservationIgnored var views: [DocID: Session.Tab] = [:]
    /// 正按住 control 挨个换，先不改先后。
    private(set) var cycling: Int?
    /// 关掉了哪一篇，让拿着它的编辑器收好。
    @ObservationIgnored var onClose: (DocID) -> Void = { _ in }

    private static let mostClosed = 20

    subscript(_ id: DocID) -> Tab? { list.first { $0.id == id } }

    /// 换到这一篇，没有就在 `last` 后面添一个。
    func open(_ card: DocCard, after last: DocID?, isPassing: Bool = false) {
        use(card.id)
        if let at = index(card.id) {
            if !isPassing { list[at].isPassing = false }
            return
        }
        closed.removeAll { $0.tab.id == card.id }
        if isPassing, let at = list.firstIndex(where: \.isPassing) {
            let old = list[at].id
            list[at] = Tab(card, isPassing: true)
            used.removeAll { $0 == old }
            return onClose(old)
        }
        let next = last.flatMap(index).map { $0 + 1 } ?? list.count
        list.insert(Tab(card, isPassing: isPassing), at: max(next, pinned))
    }

    func use(_ id: DocID) {
        guard cycling == nil else { return }
        used.removeAll { $0 == id }
        used.insert(id, at: 0)
    }

    /// 开始改了、双击了、拖动了，就不再是看一眼。
    func keep(_ id: DocID) { if let at = index(id), list[at].isPassing { list[at].isPassing = false } }

    func pin(_ id: DocID, _ isPinned: Bool) {
        guard let at = index(id), list[at].isPinned != isPinned else { return }
        var tab = list.remove(at: at)
        (tab.isPinned, tab.isPassing) = (isPinned, false)
        list.insert(tab, at: pinned)
    }

    /// 固定的几个有多少。
    private var pinned: Int { list.count(where: \.isPinned) }

    private func index(_ id: DocID) -> Int? { list.firstIndex { $0.id == id } }

    /// 同名的几个，名字后面跟上在哪里：先说所在的文件夹，还分不清就多说一层。`rooms` 给的是从最外面到它这里经过的每一层。
    func notes(_ rooms: (Tab) -> [String]) -> [DocID: String] {
        var out: [DocID: String] = [:]
        for (_, some) in Dictionary(grouping: list, by: { $0.name.lowercased() }) where some.count > 1 {
            let all = some.map { ($0.id, rooms($0)) }, most = all.map(\.1.count).max() ?? 0
            var layers = 1
            func notes() -> [String] { all.map { $0.1.suffix(layers).joined(separator: "/") } }
            while layers < most, Set(notes()).count < all.count { layers += 1 }
            for (one, note) in zip(all, notes()) { out[one.0] = note }
        }
        return out
    }

    // MARK: 关

    func close(_ ids: Set<DocID>) {
        // 从右往左关，倒着恢复时每一个都回得到原来的位置。
        for at in list.indices.reversed() where ids.contains(list[at].id) {
            let id = list[at].id
            closed.append((list.remove(at: at), at))
            used.removeAll { $0 == id }
            onClose(id)
        }
        closed.removeFirst(max(0, closed.count - Self.mostClosed))
    }

    /// 来源断开了、文件没了，不留着让人恢复。
    func forget(_ ids: Set<DocID>) {
        close(ids)
        closed.removeAll { ids.contains($0.tab.id) }
    }

    /// 不留标签的那几篇（手机上），看完离开也算关掉，下次还回到原处。
    func leave(_ card: DocCard) {
        if index(card.id) != nil { return }
        closed.removeAll { $0.tab.id == card.id }
        closed.append((Tab(card), Int.max))
        closed.removeFirst(max(0, closed.count - Self.mostClosed))
    }

    /// 刚关掉的那一个，放回原处。`card` 是它现在叫什么、在哪里，空的是已经没了。
    func reopen(as card: DocCard?) {
        guard let (old, at) = closed.popLast(), let card else { return }
        // 只看一眼的只有一个，已经有了就不再添。
        var tab = Tab(card, isPassing: old.isPassing && !list.contains(where: \.isPassing))
        tab.isPinned = old.isPinned
        if index(tab.id) == nil { list.insert(tab, at: tab.isPinned ? min(at, pinned) : min(max(at, pinned), list.count)) }
        use(tab.id)
    }

    enum Others { case all, rest, left, right }

    /// 相对于这一个，要关哪几个。固定着的不跟着关。
    func ids(_ which: Others, of id: DocID? = nil) -> Set<DocID> {
        guard let at = which == .all ? 0 : id.flatMap(index) else { return [] }
        let some = switch which {
        case .all: list[...]
        case .rest: ArraySlice(list.filter { $0.id != id })
        case .left: list[..<at]
        case .right: list[(at + 1)...]
        }
        return Set(some.filter { !$0.isPinned }.map(\.id))
    }

    // MARK: 换地方

    func move(_ id: DocID, to goal: Int) {
        guard let at = index(id) else { return }
        var tab = list.remove(at: at)
        tab.isPassing = false
        list.insert(tab, at: tab.isPinned ? min(goal, pinned) : min(max(goal, pinned), list.count))
    }

    /// 左右隔壁，到头了绕回去。
    func beside(_ id: DocID?, _ step: Int) -> DocID? {
        guard !list.isEmpty else { return nil }
        guard let at = id.flatMap(index) else { return step > 0 ? list.first?.id : list.last?.id }
        return list[(at + step + list.count) % list.count].id
    }

    func cycle(_ step: Int, from id: DocID?) -> DocID? {
        guard !used.isEmpty else { return nil }
        // 停在书架上的时候，头一下回到最近看的那一篇。
        let at = cycling ?? id.flatMap { used.firstIndex(of: $0) } ?? -1
        let next = (at + step + used.count) % used.count
        cycling = next
        return used[next]
    }

    /// 松开了 control。
    func settle(on id: DocID?) {
        guard cycling != nil else { return }
        cycling = nil
        if let id { use(id) }
    }

    /// 改了名、挪了位置的跟着变，找不到的留着原来的名字。
    func follow(_ card: (DocID) -> DocCard?) {
        for at in list.indices {
            guard let card = card(list[at].id), (card.place, card.path) != (list[at].place, list[at].path) else { continue }
            (list[at].place, list[at].path) = (card.place, card.path)
        }
    }

    /// 重开应用时放回来。关掉的不知道原来在第几个，恢复时放最后。
    func restore(_ list: [Tab], used: [DocID], closed: [Tab]) { (self.list, self.used, self.closed) = (list, used, closed.map { ($0, Int.max) } + self.closed) }
}

/// 看过的地方，前进后退用。
struct Trail {
    struct Step: Equatable {
        var doc: DocID?
        var place = 0
    }

    private var back: [Step] = []
    private var ahead: [Step] = []

    private static let most = 100

    var canGoBack: Bool { !back.isEmpty }
    var canGoAhead: Bool { !ahead.isEmpty }

    /// 要离开 `here` 去别处了。
    mutating func leave(_ here: Step) {
        ahead = []
        if back.last != here { back.append(here) }
        if back.count > Self.most { back.removeFirst() }
    }

    /// 退一步或者进一步。`isThere` 说那里还去不去得了，去不了的跳过去。
    mutating func go(back isBack: Bool, from here: Step, isThere: (Step) -> Bool) -> Step? {
        while let next = isBack ? back.popLast() : ahead.popLast() {
            // 就是现在这里的，退了等于没退。
            guard next != here, isThere(next) else { continue }
            if isBack { ahead.append(here) } else { back.append(here) }
            return next
        }
        return nil
    }
}
