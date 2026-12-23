import Foundation
import MarkioText

/// 直接打开的一个文件：在访达里双击的、从“文件”里点进来的。
///
/// 不算哪个来源里的，不去看它旁边有什么，也不在旁边留下东西。以前的版本照样留着。
struct Loose: Sendable {
    struct Entry: Codable, Sendable {
        var id: DocID
        var name: String
        var date: Date
        var bookmark: Data?
        var path: String?
    }

    static let most = 20

    var entry: Entry
    var url: URL
    /// 上次看的时候是哪一版。
    var version = ""

    static func list(_ home: URL) -> URL { home.appending(path: "loose.json") }

    static func load(_ home: URL) -> [Entry] {
        (try? Data(contentsOf: list(home))).flatMap { try? JSONDecoder().decode([Entry].self, from: $0) } ?? []
    }

    /// 上次记下的，现在在哪里。
    static func find(_ entry: Entry) -> URL? {
        if let path = entry.path { return URL(filePath: path, directoryHint: .notDirectory) }
        #if canImport(Darwin)
        var isStale = false
        #if os(macOS)
        let options: URL.BookmarkResolutionOptions = .withSecurityScope
        #else
        let options: URL.BookmarkResolutionOptions = []
        #endif
        return entry.bookmark.flatMap { try? URL(resolvingBookmarkData: $0, options: options, bookmarkDataIsStale: &isStale) }
        #else
        return nil
        #endif
    }

    static func entry(_ url: URL, id: DocID) -> Entry {
        var entry = Entry(id: id, name: Paths.stem(url.lastPathComponent), date: .now)
        #if canImport(Darwin)
        #if os(macOS)
        let options: URL.BookmarkCreationOptions = .withSecurityScope
        #else
        let options: URL.BookmarkCreationOptions = []
        #endif
        entry.bookmark = try? url.bookmarkData(options: options)
        #endif
        if entry.bookmark == nil { entry.path = url.path(percentEncoded: false) }
        return entry
    }
}

extension Loose {
    private func reaching<T>(_ work: () throws -> T) throws -> T {
        #if canImport(Darwin)
        let opened = url.startAccessingSecurityScopedResource()
        defer { if opened { url.stopAccessingSecurityScopedResource() } }
        #endif
        do { return try work() } catch { throw Trouble.of(error, "“\(url.lastPathComponent)”") }
    }

    func read() throws -> Data {
        try reaching {
            #if canImport(Darwin)
            try Coordinated.reading(url) { try Data(contentsOf: $0) }
            #else
            try Data(contentsOf: url)
            #endif
        }
    }

    /// 只能动这一个文件，旁边写不了草稿，所以草稿放在系统给的地方，写好了再换上去。
    func write(_ data: Data) throws {
        try reaching {
            #if canImport(Darwin)
            try Coordinated.writing(url, moving: nil) { url in
                let files = FileManager.default
                guard files.fileExists(atPath: url.path(percentEncoded: false)),
                      let room = try? files.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: url, create: true)
                else { return try data.write(to: url) }
                defer { try? files.removeItem(at: room) }
                let draft = room.appending(path: url.lastPathComponent)
                try data.write(to: draft)
                do { _ = try files.replaceItemAt(url, withItemAt: draft) } catch { try data.write(to: url) }
            }
            #else
            try data.write(to: url, options: .atomic)
            #endif
        }
    }

    /// 旁边的一个文件：文档里引用的图。不一定看得到，系统只给了这一个文件的权限。
    func beside(_ path: String) -> URL { url.deletingLastPathComponent().appending(path: path, directoryHint: .notDirectory) }

    func card(_ text: String) -> DocCard {
        let reading = Reading(Data(text.utf8))
        return DocCard(id: entry.id, place: entry.id, path: url.lastPathComponent, name: reading.title ?? Paths.stem(url.lastPathComponent), excerpt: reading.excerpt, modified: entry.date, words: reading.words)
    }
}

/// 最近直接打开过的一个文件。
public struct RecentFile: Identifiable, Hashable, Sendable {
    public var id: DocID
    public var name: String
}

extension Library {
    /// 这个文件是哪个来源里的哪一篇。都不是就是空的。
    public func find(_ url: URL) async -> DocID? {
        let parts = Self.parts(url)
        for place in places {
            guard let root = folder(of: place.id).map(Self.parts), parts.count > root.count, parts.starts(with: root) else { continue }
            let path = parts.dropFirst(root.count).joined(separator: "/")
            if records.catalog.row(at: path, in: place.id) == nil { try? await survey(place.id) }
            if let row = records.catalog.row(at: path, in: place.id) { return row.id }
        }
        return nil
    }

    /// 打开来源以外的一个文件。以后照平常的文档读和存。
    public func open(file url: URL) async throws -> DocCard {
        let parts = Self.parts(url)
        var all = Loose.load(home)
        let old = all.first { entry in loose[entry.id].map { Self.parts($0.url) == parts } ?? Loose.find(entry).map { Self.parts($0) == parts } ?? false }
        var file = Loose(entry: Loose.entry(url, id: old?.id ?? UUID()), url: url)
        let data = try file.read(), text = try Self.text(data, url.lastPathComponent)
        file.version = Folder.version(data)
        loose[file.entry.id] = file
        all.removeAll { $0.id == file.entry.id }
        try? keep([file.entry] + all)
        return file.card(text)
    }

    /// 把别处的一篇抄进来，撞名就编号。
    @discardableResult
    public func bring(_ url: URL, to place: Place.ID, folder: String) async throws -> DocCard {
        let file = Loose(entry: Loose.Entry(id: UUID(), name: "", date: .now), url: url), data = try file.read()
        return try await create(in: place, folder: folder, name: Paths.stem(url.lastPathComponent), text: try Self.text(data, url.lastPathComponent))
    }

    public var recentFiles: [RecentFile] { Loose.load(home).map { RecentFile(id: $0.id, name: $0.name) } }

    public func forgetRecentFiles() { try? keep([]) }

    public nonisolated static func isDoc(_ url: URL) -> Bool { Paths.isDoc(url.lastPathComponent) || url.pathExtension.lowercased() == "txt" }

    private func keep(_ entries: [Loose.Entry]) throws {
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        try JSONEncoder().encode(Array(entries.prefix(Loose.most))).write(to: Loose.list(home), options: .atomic)
    }

    /// 上次打开过、这次还没碰的，照记下的位置找回来。
    func file(_ id: DocID) -> Loose? {
        if let ready = loose[id] { return ready }
        guard records.catalog.last(id) == nil, let entry = Loose.load(home).first(where: { $0.id == id }), let url = Loose.find(entry) else { return nil }
        let file = Loose(entry: entry, url: url)
        loose[id] = file
        return file
    }

    /// 别的软件可能改过，回到这里时看一眼。
    public func lookAgain() async {
        for (id, file) in loose where !file.version.isEmpty {
            guard let data = try? file.read(), Folder.version(data) != file.version else { continue }
            loose[id]?.version = Folder.version(data)
            hub.tell(.incoming(doc: id))
        }
    }

    func open(_ file: Loose) throws -> OpenedDoc {
        let data = try file.read(), text = try Self.text(data, file.url.lastPathComponent), version = Folder.version(data)
        loose[file.entry.id]?.version = version
        return OpenedDoc(card: file.card(text), text: text, version: version)
    }

    func save(_ file: Loose, text: String, from version: String) throws -> SaveResult {
        guard let old = try? file.read() else {
            // 文件挪走了，字不能丢，照原来的位置再写一份。
            let data = Data(text.utf8)
            try file.write(data)
            return .written(version: Folder.version(data))
        }
        if Folder.version(old) != version { return .changedOnDisk(text: try Self.text(old, file.url.lastPathComponent), version: Folder.version(old)) }
        let coding = (try? TextCodec.decode(old))?.encoding ?? .utf8, data = (try? TextCodec.encode(text, as: coding)) ?? Data(text.utf8)
        if data == old { return .written(version: version) }
        records.keep(old, of: file.entry.id)
        try file.write(data)
        loose[file.entry.id]?.version = Folder.version(data)
        return .written(version: Folder.version(data))
    }

    func attach(_ data: Data, name: String, folder: String, to file: Loose) throws -> String {
        for path in Paths.numbered(Paths.join(folder, name)).prefix(999) {
            let url = file.beside(path)
            if FileManager.default.fileExists(atPath: url.path(percentEncoded: false)) { continue }
            do {
                try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
                try data.write(to: url)
                return path
            } catch { throw Trouble(.noPermission, "图片没有地方放：先把“\(file.url.deletingLastPathComponent().lastPathComponent)”这个文件夹添加进来") }
        }
        throw Trouble(.exists, "“\(name)”放不进去")
    }
}
