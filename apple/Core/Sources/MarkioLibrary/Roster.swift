import Foundation

/// 连着哪些来源，存成 `home` 里的一个小文件。
struct Roster: Codable, Sendable {
    struct Entry: Codable, Sendable {
        var place: Place
        /// 应用自己建的，在 `files` 下面叫什么。只记名字：应用每次更新，前面那一截都会变。
        var name: String?
        /// 用户选的文件夹。换了设备位置、改了名，书签还找得到。
        var bookmark: Data?
        /// 没有书签的平台上记位置。
        var path: String?

        var isPicked: Bool { bookmark != nil || path != nil }
    }

    var entries: [Entry] = []
    /// 断开了的。文件还在原处，再连上时接着用，没同步出去的字也就回来了。
    var left: [Entry] = []

    static func url(_ home: URL) -> URL { home.appending(path: "places.json") }

    /// 远端来源在这台设备上的那一份，按编号放在这下面。
    static func copies(_ home: URL) -> URL { home.appending(path: "Files", directoryHint: .isDirectory) }

    static func load(_ home: URL, _ files: URL) throws -> Roster {
        let url = url(home)
        do {
            return try JSONDecoder().decode(Roster.self, from: Data(contentsOf: url))
        } catch let error as CocoaError where error.code == .fileReadNoSuchFile || error.code == .fileNoSuchFile {
            return recover(home, files)
        } catch is DecodingError {
            try FileManager.default.moveItem(at: url, to: home.appending(path: "places.坏的-\(UUID().uuidString.prefix(8)).json"))
            return recover(home, files)
        }
    }

    /// 名单没了，写过的东西还在：把剩下的文件夹都找回来。
    private static func recover(_ home: URL, _ files: URL) -> Roster {
        let copies = names(in: copies(home)).compactMap(UUID.init(uuidString:)).map { Entry(place: Place(id: $0, name: "找回来的资料", origin: .folder)) }
        var seen = Set(copies.map(\.place.id))
        // 没有编号的是用户自己的文件夹，不去碰它。整个复制过一份的会有两个一样的编号，只认一个。
        let own = names(in: files).compactMap { name -> Entry? in
            guard let id = mark(files.appending(path: name)), seen.insert(id).inserted else { return nil }
            return Entry(place: Place(id: id, name: name, origin: .folder), name: name)
        }
        return Roster(entries: own + copies)
    }

    fileprivate static func names(in folder: URL) -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: folder.path(percentEncoded: false))) ?? []).filter { !$0.hasPrefix(".") }.sorted()
    }

    /// 应用自己建的文件夹里放着它的编号。用户在“文件”里给它改了名，也还认得是哪一处。
    private static func markURL(_ folder: URL) -> URL { folder.appending(path: ".markio/编号") }

    fileprivate static func mark(_ folder: URL) -> UUID? {
        (try? Data(contentsOf: markURL(folder))).flatMap { UUID(uuidString: String(decoding: $0, as: UTF8.self)) }
    }

    fileprivate static func setMark(_ id: UUID, _ folder: URL) throws {
        let url = markURL(folder)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(id.uuidString.utf8).write(to: url, options: .atomic)
    }

    func save(_ home: URL) throws {
        let coder = JSONEncoder()
        coder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        try coder.encode(self).write(to: Self.url(home), options: .atomic)
    }
}

extension Roster.Entry {
    #if os(macOS)
    private static let making: URL.BookmarkCreationOptions = .withSecurityScope
    private static let finding: URL.BookmarkResolutionOptions = .withSecurityScope
    #elseif canImport(Darwin)
    private static let making: URL.BookmarkCreationOptions = []
    private static let finding: URL.BookmarkResolutionOptions = []
    #endif

    /// 记住用户选的文件夹。
    init(place: Place, picked url: URL) throws {
        self.place = place
        #if canImport(Darwin)
        let opened = url.startAccessingSecurityScopedResource()
        defer { if opened { url.stopAccessingSecurityScopedResource() } }
        do {
            bookmark = try url.bookmarkData(options: Self.making)
        } catch {
            throw Trouble(.noPermission, "记不住“\(url.lastPathComponent)”，系统没有给权限，请重新选一次")
        }
        #else
        path = url.path(percentEncoded: false)
        #endif
    }

    /// 文件夹在哪里。书签旧了、改过名的换成新的，这时 `isStale` 是真的。
    mutating func folder(_ home: URL, _ files: URL, isStale: inout Bool) throws -> Folder {
        if let path { return Folder(URL(filePath: path, directoryHint: .isDirectory)) }
        #if canImport(Darwin)
        if let bookmark {
            var isOld = false
            guard let url = try? URL(resolvingBookmarkData: bookmark, options: Self.finding, bookmarkDataIsStale: &isOld) else {
                throw Trouble(.notFound, "找不到“\(place.name)”的文件夹了，请断开以后重新选一次")
            }
            if isOld, let fresh = try? Self(place: place, picked: url) { (self, isStale) = (fresh, true) }
            return Folder(url, isScoped: true)
        }
        #endif
        if let name {
            let now = try settle(name, in: files)
            if now != name { (self.name, isStale) = (now, true) }
            return Folder(files.appending(path: now, directoryHint: .isDirectory))
        }
        let url = Roster.copies(home).appending(path: place.id.uuidString, directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return Folder(url)
    }

    /// 自己建的那个文件夹现在叫什么，没有就建一个。
    private func settle(_ name: String, in files: URL) throws -> String {
        let at = { (name: String) in files.appending(path: name, directoryHint: .isDirectory) }
        if Roster.mark(at(name)) == place.id { return name }
        if let moved = Roster.names(in: files).first(where: { Roster.mark(at($0)) == place.id }) { return moved }
        try FileManager.default.createDirectory(at: files, withIntermediateDirectories: true)
        for step in 1... {
            let name = step == 1 ? name : "\(name) \(step)"
            do {
                try FileManager.default.createDirectory(at: at(name), withIntermediateDirectories: false)
            } catch let error as CocoaError where error.code == .fileWriteFileExists { continue }
            try Roster.setMark(place.id, at(name))
            return name
        }
        fatalError("编号不会用完")
    }
}
