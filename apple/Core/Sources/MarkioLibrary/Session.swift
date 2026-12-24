import Foundation

/// 上次开着什么：标签、光标、侧栏。存成 `session.json`，读到不认识的就当没有。
public struct Session: Codable, Equatable, Sendable {
    public enum View: String, Codable, Sendable { case source, both, page }

    public struct Tab: Codable, Equatable, Sendable {
        public var doc: DocID
        /// 直接打开的文件没有。
        public var place: Place.ID?
        public var path: String
        public var view: View
        /// 光标和选中的几段，按 UTF-16 算。
        public var select: [Range<Int>]
        /// 最上面露出来的是第几个字。
        public var top: Int
        /// 折叠着的几节，各从第几个字开始。
        public var folded: [Int]
        /// 固定在最前面。
        public var isPinned: Bool
        /// 点一下打开的，再点另一篇就换掉它。
        public var isTemporary: Bool

        public init(
            doc: DocID, place: Place.ID?, path: String, view: View = .page, select: [Range<Int>] = [], top: Int = 0, folded: [Int] = [],
            isPinned: Bool = false, isTemporary: Bool = false
        ) {
            (self.doc, self.place, self.path, self.view, self.select) = (doc, place, path, view, select)
            (self.top, self.folded, self.isPinned, self.isTemporary) = (top, folded, isPinned, isTemporary)
        }
    }

    public struct Side: Codable, Equatable, Sendable {
        public enum View: String, Codable, Sendable { case files, search, tags, todos }

        /// 展开着的一个文件夹。
        public struct Folder: Codable, Hashable, Sendable {
            public var place: Place.ID
            public var path: String
            public init(place: Place.ID, path: String) { (self.place, self.path) = (place, path) }
        }

        public var view = View.files
        public var width = 260.0
        public var isShown = true
        public var open: Set<Folder> = []
        /// 看的是哪一处，空的是全部来源。
        public var place: Place.ID?
        public init() {}
    }

    public var tabs: [Tab] = []
    /// 正看着哪一个，空的是停在书架。
    public var current: DocID?
    /// 刚关掉的，后关的在后。
    public var closed: [Tab] = []
    public var side = Side()

    public init() {}

    static func url(_ home: URL) -> URL { home.appending(path: "session.json") }
}

extension Library {
    /// 上次开着什么。改过名的换成现在的位置，不在了的去掉。
    public func lastSession() -> Session? {
        guard var last = session?.last ?? (try? Data(contentsOf: Session.url(home))).flatMap({ try? JSONDecoder().decode(Session.self, from: $0) }) else { return nil }
        let refresh = { [marks, records, sites] (tab: Session.Tab) -> Session.Tab? in
            guard let place = tab.place else { return marks.recent.contains { $0.id == tab.doc && $0.place == nil } ? tab : nil }
            guard sites[place] != nil, let known = records.catalog.known(tab.doc), !known.isGone else { return nil }
            var tab = tab
            tab.path = known.path
            return tab
        }
        (last.tabs, last.closed) = (last.tabs.compactMap(refresh), last.closed.compactMap(refresh))
        if let current = last.current, !last.tabs.contains(where: { $0.doc == current }) { last.current = last.tabs.last?.doc }
        return last
    }

    /// 记下现在开着什么。随便多勤都行，一秒里只写一次。
    public func remember(_ now: Session) {
        if session?.last == now { return }
        let writing = session?.writing ?? Task { [weak self] in
            try? await Task.sleep(for: .seconds(1))
            await self?.writeSession()
        }
        session = (now, writing)
    }

    func writeSession() {
        guard let (last, writing) = session, let writing else { return }
        writing.cancel()
        session = (last, nil)
        try? FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        try? JSONEncoder().encode(last).write(to: Session.url(home), options: .atomic)
    }
}
