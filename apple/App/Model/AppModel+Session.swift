import Foundation
import MarkioLibrary

/// 标签怎么换，和关掉应用再打开时照原样放回来。
extension AppModel {
    /// 侧栏换到这一样看。窄的地方没有侧栏，去那一页。
    func look(_ view: Session.Side.View) {
        if isDesk { side.show(view) } else {
            switch view {
            case .files: go(to: .all)
            case .search, .tags: go(to: .search)
            case .todos: go(to: .todos)
            }
        }
        if view == .search { side.searching += 1 }
    }

    /// 按最近用过的先后换。按住 control 的时候接着往下数，松开才算定下来。
    func cycle(_ step: Int) {
        let isFirst = tabs.cycling == nil
        guard isDesk, let next = tabs.cycle(step, from: doc) else { return }
        // 按着接着数的那几下，中间路过的不算看过。
        if isFirst { turn(to: next) } else { (isBrowsing, doc) = (false, next) }
        // 从菜单里点的，没有松开 control 这回事，点一下就算定下来。
        if !Keys.down.contains(.control) { tabs.settle(on: next) }
    }

    /// 左右隔壁的那一个。
    func step(_ step: Int) { if isDesk, let next = tabs.beside(doc, step) { turn(to: next) } }

    // MARK: 重开

    /// 上次开着的放回来。只有管着记的那个窗口这么做，另外开的从书架开始。
    func restore() async {
        guard !isAlone, !isRestored else { return }
        isRestored = true
        guard store.keeper == nil else { return await talk.restore() }
        store.keeper = self
        defer { store.isRestored = true }
        // 先放好助手带着什么，再打开上次那一篇，点掉过的不会又带上。
        await talk.restore(isKeeper: true)
        guard let last = await library.lastSession() else {
            // 头一回用，来源不多就先展开。
            if places.count <= 3 { for place in places { side.tree.set(Where(place: place.id, path: ""), true) } }
            return
        }
        // 手机上没有标签页，只记得看过的停在哪里。
        for one in last.tabs + last.closed where tabs.views[one.doc] == nil { tabs.views[one.doc] = one }
        let closed = last.closed.map(Tabs.Tab.init)
        guard isDesk else { return tabs.restore(tabs.list, used: tabs.used, closed: last.tabs.map(Tabs.Tab.init) + closed) }
        side.view = last.side.view
        side.isShown = last.side.isShown
        side.tree.restore(last.side.open, place: last.side.place.flatMap { place($0) == nil ? nil : $0 })
        var list: [Tabs.Tab] = []
        for one in last.tabs {
            guard let card = try? await find(one.doc) else { continue }
            remember(card)
            var tab = Tabs.Tab(card, isPassing: one.isTemporary)
            tab.isPinned = one.isPinned
            list.append(tab)
        }
        // 等的时候已经打开了别的，就排在后面，不把它顶掉。
        let mine = tabs.list.filter { own in !list.contains { $0.id == own.id } }
        tabs.restore(list + mine, used: [last.current].compactMap(\.self) + list.map(\.id).filter { $0 != last.current } + mine.map(\.id), closed: closed)
        if doc == nil, let current = last.current, tabs[current] != nil { doc = current }
    }

    /// 开着的变了，停一下就记下来。
    func touched() {
        guard isRestored, noting == nil else { return }
        noting = Task {
            try? await Task.sleep(for: .milliseconds(500))
            noting = nil
            await note()
        }
    }

    /// 开着几个窗口时只由一个来记，后开的不把它的盖掉。它关了，由还开着的接过去。
    func note() async {
        guard isRestored, !isAlone, store.keeper == nil || store.keeper === self else { return }
        store.keeper = self
        for tab in tabs.list { keepView(tab.id) }
        let saved = { [tabs] (tab: Tabs.Tab) in
            var one = tabs.views[tab.id] ?? Session.Tab(doc: tab.id, place: nil, path: tab.path)
            (one.path, one.isPinned, one.isTemporary) = (tab.path, tab.isPinned, tab.isPassing)
            one.place = tab.isLoose ? nil : tab.place
            return one
        }
        var now = Session()
        (now.tabs, now.closed, now.current) = (tabs.list.map(saved), tabs.closed.map { saved($0.tab) }, doc)
        (now.side.view, now.side.isShown, now.side.open, now.side.place) = (side.view, side.isShown, side.tree.open, side.tree.place)
        await library.remember(now)
    }
}

extension ViewMode {
    var saved: Session.View {
        switch self {
        case .code: .source
        case .both: .both
        case .page: .page
        }
    }

    init(_ saved: Session.View) {
        self = switch saved {
        case .source: .code
        case .both: .both
        case .page: .page
        }
    }
}
