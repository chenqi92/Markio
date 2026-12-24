import Foundation
import MarkioText

/// 收藏的一个文件或文件夹。
public struct Star: Identifiable, Hashable, Codable, Sendable {
    public var place: Place.ID
    public var path: String
    public var isFolder: Bool
    /// 文件有编号，在别处改了名也找得到。文件夹没有。
    var doc: DocID?

    public var id: String { "\(place)/\(path)" }
    /// 和树里显示的一样。
    public var name: String { FileNode(path, isFolder ? .folder : nil).name }
}

/// 最近打开过的一个，来源里的和直接打开的都算。
public struct Recent: Identifiable, Hashable, Sendable {
    public var id: DocID
    /// 直接打开的文件没有。
    public var place: Place.ID?
    /// 在来源里的位置，直接打开的是整个路径。
    public var path: String
    public var name: String
    public var date: Date
}

/// 最近直接打开过的一个文件。
public struct RecentFile: Identifiable, Hashable, Sendable {
    public var id: DocID
    public var name: String
}

/// 收藏和最近打开，各存一个小文件。先写在旁边再换名，写到一半断了还是上次的。
struct Marks: Sendable {
    var stars: [Star] = []
    /// 新的在前。
    var recent: [Loose.Entry] = []

    private static func url(_ name: String, _ home: URL) -> URL { home.appending(path: "\(name).json") }

    private static func read<T: Decodable>(_ name: String, _ home: URL) -> T? { (try? Data(contentsOf: url(name, home))).flatMap { try? JSONDecoder().decode(T.self, from: $0) } }

    /// 以前只记直接打开的文件，在 `loose.json` 里。
    static func load(_ home: URL) -> Marks { Marks(stars: read("stars", home) ?? [], recent: read("recents", home) ?? read("loose", home) ?? []) }

    func save(_ home: URL) {
        func write(_ value: some Encodable, _ name: String) {
            try? FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
            try? JSONEncoder().encode(value).write(to: Self.url(name, home), options: .atomic)
        }
        write(stars, "stars")
        write(recent, "recents")
        try? FileManager.default.removeItem(at: Self.url("loose", home))
    }
}

extension Library {
    // MARK: 收藏

    /// 收藏的，先收藏的在前。不在了的不列，回来了还在。
    public var stars: [Star] {
        marks.stars.compactMap { star in
            guard sites[star.place] != nil else { return nil }
            var star = star
            if let known = star.doc.flatMap(records.catalog.known) {
                if known.isGone { return nil }
                star.path = known.path
            }
            return records.catalog.isMissing(star.path, in: star.place) ? nil : star
        }
    }

    public func setStar(_ isOn: Bool, path: String, in place: Place.ID) async throws {
        let path = try Paths.check(path), folder = try folder(place)
        let isFolder = try await folder.run { $0.isFolder(path) }
        let star = Star(place: place, path: path, isFolder: isFolder, doc: isFolder ? nil : try await id(of: path, in: place))
        marks.stars.removeAll { $0.place == place && ($0.path == path || $0.doc != nil && $0.doc == star.doc) }
        if isOn { marks.stars.append(star) }
        marks.save(home)
        hub.docsChanged(place)
    }

    // MARK: 最近打开

    /// 最近打开的在前，最多五十个。打开的时候不另外说一声，自己来取。
    public var recents: [Recent] {
        marks.recent.compactMap { one in
            guard let place = one.place else { return Recent(id: one.id, place: nil, path: one.path ?? one.shown ?? one.name, name: one.name, date: one.date) }
            guard sites[place] != nil, let known = records.catalog.known(one.id), !known.isGone, !records.catalog.isMissing(known.path, in: place) else { return nil }
            return Recent(id: one.id, place: place, path: known.path, name: FileNode(known.path).name, date: one.date)
        }.prefix(Loose.most).map(\.self)
    }

    public func forgetRecent(_ id: DocID) {
        marks.recent.removeAll { $0.id == id }
        marks.save(home)
    }

    public func forgetRecents() {
        marks.recent = []
        marks.save(home)
    }

    /// 只有直接打开的。
    public var recentFiles: [RecentFile] { marks.recent.filter { $0.place == nil }.prefix(20).map { RecentFile(id: $0.id, name: $0.name) } }

    public func forgetRecentFiles() {
        marks.recent.removeAll { $0.place == nil }
        marks.save(home)
    }

    func visit(_ card: DocCard) {
        if card.isLoose { return loose[card.id].map { visit($0.entry) } ?? () }
        records.catalog.open(card.id)
        visit(Loose.Entry(id: card.id, name: card.stem, date: .now, path: card.path, place: card.place))
    }

    func visit(_ entry: Loose.Entry) {
        var entry = entry, room = [true: Loose.most, false: Loose.most]
        entry.date = .now
        marks.recent = ([entry] + marks.recent.filter { $0.id != entry.id }).filter { one in
            room[one.place == nil, default: 0] -= 1
            return room[one.place == nil, default: 0] >= 0
        }
        marks.save(home)
    }

    /// 应用里挪了一个文件或文件夹，记着的位置跟上。
    func follow(_ old: String, to new: String, in place: Place.ID) {
        var next = marks
        for at in next.stars.indices where next.stars[at].place == place { next.stars[at].path = Links.moved(next.stars[at].path, moving: old, to: new) }
        for at in next.recent.indices where next.recent[at].place == place { next.recent[at].path = next.recent[at].path.map { Links.moved($0, moving: old, to: new) } }
        marks = next
        marks.save(home)
    }
}
