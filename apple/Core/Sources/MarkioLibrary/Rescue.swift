import Foundation

/// 没存进去的一篇：盘拔了、满了、不让写。先放在应用自己这里，下次打开它时接着写。
public struct Rescue: Codable, Identifiable, Hashable, Sendable {
    public var id: DocID
    public var place: Place.ID
    public var path: String
    public var name: String
    public var text: String
    /// 从哪一版开始写的，和那一版的文字。磁盘上的后来又变过，靠它合到一起。
    public var base: String
    public var version: String
    public var date: Date

    public init(_ card: DocCard, text: String, base: String, version: String, date: Date = .now) {
        (id, place, path, name) = (card.id, card.place, card.path, card.name)
        (self.text, self.base, self.version, self.date) = (text, base, version, date)
    }

    fileprivate static func folder(_ home: URL) -> URL { home.appending(path: "drafts", directoryHint: .isDirectory) }
    fileprivate func url(_ home: URL) -> URL { Self.url(id, home) }
    fileprivate static func url(_ id: DocID, _ home: URL) -> URL { folder(home).appending(path: "\(id.uuidString).json") }

    static func load(_ home: URL) -> [DocID: Rescue] {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder(home), includingPropertiesForKeys: nil)) ?? []
        let all = files.compactMap { url in (try? Data(contentsOf: url)).flatMap { try? JSONDecoder().decode(Rescue.self, from: $0) } }
        return Dictionary(all.map { ($0.id, $0) }) { $1 }
    }
}

extension Library {
    /// 还没存进去的，最近写的在前。
    public var rescues: [Rescue] {
        rescued.values.sorted { ($1.date.timeIntervalSinceReferenceDate, $0.path) < ($0.date.timeIntervalSinceReferenceDate, $1.path) }
    }

    public func rescue(_ one: Rescue) throws {
        if let last = rescued[one.id], last.text == one.text, last.version == one.version { return }
        do {
            try FileManager.default.createDirectory(at: Rescue.folder(home), withIntermediateDirectories: true)
            try JSONEncoder().encode(one).write(to: one.url(home), options: .atomic)
        } catch { throw Trouble.of(error, "这台设备") }
        rescued[one.id] = one
        hub.docsChanged(one.place)
    }

    /// 存进去了，或者不要了。
    public func forgetRescue(_ id: DocID) {
        guard let old = rescued.removeValue(forKey: id) else { return }
        try? FileManager.default.removeItem(at: Rescue.url(id, home))
        hub.docsChanged(old.place)
    }

    /// 原来那一篇已经打不开了：照原来的名字另写一篇，字不能丢。
    public func rebuild(_ one: Rescue, in place: Place.ID) async throws -> DocCard {
        let card = try await create(in: place, folder: "", name: Paths.stem(one.path), text: one.text)
        forgetRescue(one.id)
        return card
    }
}
