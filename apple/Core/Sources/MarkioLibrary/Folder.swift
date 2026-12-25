import Foundation
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// 一个文件夹里的文件：列、读、写、回收站。写之前都先核对，写到一半断了也不会坏掉原来的。
///
/// 这里的方法都会等磁盘，云盘里的还要等下载，从 `async` 里来的走 `run`。
final class Folder: Sendable {
    struct Item: Equatable, Sendable {
        var path: String
        var size: Int
        /// 大小、时间和文件编号拼在一起，没变就不用重读。
        var stamp: String
        var modified: Date
        /// 云盘里的，还没下载到这台设备上。
        var isAway = false
        /// 对面有、说好了先不取的附件。磁盘上没有它，读不到。
        var isLater = false
    }

    struct Listing: Equatable, Sendable {
        var items: [Item] = []
        /// 看过的文件夹，空的也在里面。
        var folders: [String] = []
        /// 没列成的文件夹。里面的文件不能当成没有了。
        var unseen: [String] = []

        func hides(_ path: String) -> Bool { unseen.contains { $0.isEmpty || path == $0 || path.hasPrefix($0 + "/") } }
    }

    enum Expect: Equatable, Sendable {
        case absent
        /// 内容还是这一版。
        case version(String)
        /// 内容还是刚读到的这一份。大文件一个字节一个字节地比，比再算一遍快。
        case same(Data)
    }

    /// 要写的位置已经不是说好的样子。
    struct Changed: Error {
        /// 现在在那里的内容，没有就是空的。
        var now: Data?
    }

    static let trashName = ".markio/回收站"
    private static let draftPrefix = ".markio-tmp-"

    let root: URL
    /// 从系统选择器来的，每次用之前要说一声，用完要还。
    let isScoped: Bool
    private let writing = NSRecursiveLock()
    private let queue = DispatchQueue(label: "folder", attributes: .concurrent)
    private let reservedLock = NSLock()
    nonisolated(unsafe) private var reservedCheck: (@Sendable (String) -> Bool)?

    /// 磁盘上没有、名字却占着的：附件还没取下来。新放进来的不能叫这个名字。
    var reserved: (@Sendable (String) -> Bool)? {
        get { reservedLock.withLock { reservedCheck } }
        set { reservedLock.withLock { reservedCheck = newValue } }
    }

    private func isReserved(_ path: String) -> Bool {
        reserved?(path) == true
    }

    /// 测试时在 Linux 上装成 Mac 的磁盘。
    private let actsBlind: Bool

    init(_ root: URL, isScoped: Bool = false, actsBlind: Bool = false) { (self.root, self.isScoped, self.actsBlind) = (root, isScoped, actsBlind) }

    /// 挪到别的线程上做，不占着并发用的那几个。
    func run<T: Sendable>(_ work: @escaping @Sendable (Folder) throws -> T) async throws -> T {
        try await withCheckedThrowingContinuation { done in
            queue.async { done.resume(with: Result { try self.reaching { try work(self) } }) }
        }
    }

    private func reaching<T>(_ work: () throws -> T) throws -> T {
        #if canImport(Darwin)
        let opened = isScoped && root.startAccessingSecurityScopedResource()
        defer { if opened { root.stopAccessingSecurityScopedResource() } }
        #endif
        return try work()
    }

    func url(_ path: String) -> URL { root.appending(path: actsBlind ? spelled(path) : path, directoryHint: .notDirectory) }

    /// 磁盘上已经有只差大小写的，用的就是它。
    private func spelled(_ path: String) -> String {
        path.split(separator: "/").reduce("") { folder, part in
            let names = (try? FileManager.default.contentsOfDirectory(atPath: root.appending(path: folder).path(percentEncoded: false))) ?? []
            return Paths.join(folder, names.contains { $0.utf8.elementsEqual(part.utf8) } ? String(part) : names.first { $0.uppercased() == part.uppercased() } ?? String(part))
        }
    }

    // MARK: 看

    /// `start` 下面的全部，不写就是整个。
    func list(_ start: String = "") throws -> Listing {
        var (out, folders) = (Listing(), [start])
        while let folder = folders.popLast() {
            if !folder.isEmpty { out.folders.append(folder) }
            let names: [String]
            do {
                names = try FileManager.default.contentsOfDirectory(atPath: file(folder))
            } catch {
                // 最外面都看不到，说明整个文件夹这会儿够不着。
                if folder == start { throw Trouble.of(error, "这个文件夹") }
                out.unseen.append(folder)
                continue
            }
            for name in names {
                let path = Paths.join(folder, name)
                if Skipped.hides(name) {
                    if name.hasPrefix(Self.draftPrefix) { sweep(path) }
                    // 旧系统里没下载的叫 `.名字.md.icloud`。
                    guard name.hasSuffix(".icloud"), name.utf8.count > 8, let about = Self.look(file(path)) else { continue }
                    let real = Paths.join(folder, String(name.dropFirst().dropLast(7)))
                    out.items.append(Item(path: real, size: 0, stamp: "", modified: Self.item(path, about).modified, isAway: true))
                    continue
                }
                guard let about = Self.look(file(path)) else { continue }
                switch about.st_mode & S_IFMT {
                case S_IFDIR: folders.append(path)
                case S_IFREG: out.items.append(Self.item(path, about))
                // 软链接可能指到外面，或者绕成一圈。
                default: continue
                }
            }
        }
        return out
    }

    /// 写到一半被关掉留下的，放了一天的就清掉。
    private func sweep(_ path: String) {
        guard let about = Self.look(file(path)), Self.item(path, about).modified.timeIntervalSinceNow < -86_400 else { return }
        unlink(file(path))
    }

    func names(in folder: String) -> [String] { (try? FileManager.default.contentsOfDirectory(atPath: file(folder))) ?? [] }

    func item(_ path: String) -> Item? {
        guard let about = Self.look(file(path)), about.st_mode & S_IFMT == S_IFREG else { return nil }
        return Self.item(path, about)
    }

    /// 真的有，而且就叫这个名字，大小写也一样。只改了大小写的，在不分大小写的磁盘上用 `item` 分不出来。
    func has(_ path: String) -> Bool {
        guard item(path) != nil else { return false }
        var folder = ""
        for part in path.split(separator: "/").map(String.init) {
            guard names(in: folder).contains(part) else { return false }
            folder = Paths.join(folder, part)
        }
        return true
    }

    /// 名字只差大小写的，这个磁盘上放不下两个。
    var isCaseBlind: Bool {
        #if canImport(Darwin)
        pathconf(file(""), _PC_CASE_SENSITIVE) == 0
        #else
        actsBlind
        #endif
    }

    private func file(_ path: String) -> String {
        let path = actsBlind ? spelled(path) : path
        let base = root.path(percentEncoded: false)
        return path.isEmpty ? base : (base.hasSuffix("/") ? base : base + "/") + path
    }

    private static func look(_ file: String) -> stat? {
        var about = stat()
        return lstat(file, &about) == 0 ? about : nil
    }

    private static func item(_ path: String, _ about: stat) -> Item {
        #if canImport(Darwin)
        let (written, changed) = (about.st_mtimespec, about.st_ctimespec)
        let isAway = about.st_flags & UInt32(SF_DATALESS) != 0
        #else
        let (written, changed) = (about.st_mtim, about.st_ctim)
        let isAway = false
        #endif
        let stamp = "\(about.st_size)-\(written.tv_sec).\(written.tv_nsec)-\(changed.tv_sec).\(changed.tv_nsec)-\(about.st_ino)"
        let modified = Date(timeIntervalSince1970: Double(written.tv_sec) + Double(written.tv_nsec) / 1e9)
        return Item(path: path, size: Int(about.st_size), stamp: stamp, modified: modified, isAway: isAway)
    }

    /// 标记里改了名也不变的那一半：大小、写的时间和文件编号。
    static func lasting(_ stamp: String) -> String {
        let parts = stamp.split(separator: "-")
        return parts.count == 4 ? "\(parts[0])-\(parts[1])-\(parts[3])" : stamp
    }

    func read(_ path: String) throws -> Data {
        try guardLinks(path)
        return try coordinate(reading: url(path)) { url in
            do { return try Data(contentsOf: url) } catch { throw Trouble.of(error, "“\(Paths.name(path))”") }
        }
    }

    /// 抄一份到外面去。大的也不整个读进来，指到别处去的链接不跟。
    func copy(_ path: String, to goal: URL) throws {
        try guardLinks(path)
        try coordinate(reading: url(path)) { url in
            do { try FileManager.default.copyItem(at: url, to: goal) } catch { throw Trouble.of(error, "“\(Paths.name(path))”") }
        }
    }

    /// 找东西时用，几万个文件一个接一个，不去和别的应用打招呼。`most` 是只要开头这么多。
    func glance(_ path: String, most: Int? = nil) throws -> Data {
        try reaching {
            do {
                guard let most else { return try Data(contentsOf: url(path)) }
                let handle = try FileHandle(forReadingFrom: url(path))
                defer { try? handle.close() }
                return try handle.read(upToCount: most) ?? Data()
            } catch { throw Trouble.of(error, "“\(Paths.name(path))”") }
        }
    }

    /// 内容相同就是同一版，不看时间。
    static func version(_ data: Data) -> String { Digest.hex(data) }

    /// 中间哪一级是软链接，就会写到文件夹外面去。
    private func guardLinks(_ path: String) throws {
        var at = ""
        for part in path.split(separator: "/") {
            at = Paths.join(at, String(part))
            if let about = Self.look(file(at)), about.st_mode & S_IFMT == S_IFLNK {
                throw Trouble(.noPermission, "“\(at)”是个链接，指到别处去了，不跟过去")
            }
        }
    }

    // MARK: 写

    /// 先写到旁边再换上去。返回换下来的那一份。
    @discardableResult
    func write(_ data: Data, to path: String, expect: Expect, allowReserved: Bool = false) throws -> Data? {
        try change(path) { url in
            let now = try contents(url, path)
            if expect == .absent, !allowReserved, isReserved(path) { throw Changed(now: nil) }
            if expect == .absent, let twin = twin(path) { throw Changed(now: try? read(twin)) }
            switch (expect, now) {
            case (.absent, nil): break
            case let (.version(version), now?) where Self.version(now) == version: break
            case let (.same(old), now?) where now == old: break
            default: throw Changed(now: now)
            }
            try put(data, at: url, over: now)
            return now
        }
    }

    /// 只差重音字母拼法的另一个文件。苹果的磁盘自己会认成同一个，别处要自己看。
    private func twin(_ path: String) -> String? {
        [path.precomposedStringWithCanonicalMapping, path.decomposedStringWithCanonicalMapping].first { other in
            !other.utf8.elementsEqual(path.utf8) && Self.look(file(other)) != nil
        }
    }

    private func put(_ data: Data, at url: URL, over now: Data?) throws {
        if now == data { return }
        let draft = url.deletingLastPathComponent().appending(path: Self.draftPrefix + UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: draft) }
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: draft)
        try Self.sync(draft)
        if now == nil {
            try place(draft, at: url)
        } else {
            try replace(url, with: draft)
        }
    }

    /// 不管原来有没有，直接换。
    @discardableResult
    func overwrite(_ data: Data, at path: String) throws -> Data? {
        try change(path) { url in
            let now = try contents(url, path)
            try put(data, at: url, over: now)
            return now
        }
    }

    /// 名字撞了就往后编号，返回最后用的那个。
    func add(_ data: Data, at path: String) throws -> String {
        for name in Paths.numbered(path) {
            if isReserved(name) { continue }
            do {
                try write(data, to: name, expect: .absent)
                return name
            } catch is Changed {}
        }
        throw Trouble(.exists, "“\(path)”放不进去")
    }

    /// `to` 已经有东西就不动。只改大小写的不算撞名。
    func move(_ from: String, to: String, isForced: Bool = false) throws {
        try guardLinks(from)
        try change(to, from: from) { url in
            if !isForced, isReserved(to) { throw Changed(now: nil) }
            let (old, new) = (Self.look(file(from)), Self.look(file(to)))
            guard let old else { throw Trouble(.notFound, "“\(Paths.name(from))”不在了") }
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            if let new {
                guard new.st_ino == old.st_ino, new.st_dev == old.st_dev, from != to else { throw Changed(now: nil) }
                try check(rename(file(from), Paths.join(file(Paths.folder(to)), Paths.name(to))))
            } else {
                if let twin = twin(to), twin.utf8.elementsEqual(from.utf8) == false { throw Changed(now: nil) }
                try place(self.url(from), at: url)
            }
        }
    }

    /// 建一个文件夹，上面几层没有的一起建。那里已经有东西就不动。
    func makeFolder(_ path: String) throws {
        try change(path) { url in
            if isTaken(path) || isReserved(path) { throw Changed(now: nil) }
            try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        }
    }

    /// 整个文件夹挪过去，那里已经有东西就不动。只改大小写的不算。
    func moveFolder(_ from: String, to: String) throws {
        try guardLinks(from)
        try change(to, from: from) { url in
            guard isFolder(from) else { throw Trouble(.notFound, "“\(Paths.name(from))”不在了") }
            // 那里要是有个空文件夹，正好换掉。
            if isTaken(to, by: from), !isFolder(to) || !names(in: to).isEmpty { throw Changed(now: nil) }
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try check(rename(file(from), Paths.join(file(Paths.folder(to)), Paths.name(to))))
        }
    }

    /// 这个名字有没有人用了，只差大小写的也算：换台电脑也许就放不下。`own` 是正要挪过来的那个，它不算。
    func isTaken(_ path: String, by own: String? = nil) -> Bool {
        let (folder, name) = (Paths.folder(path), Paths.name(path).lowercased()), mine = own.flatMap { Self.look(file($0)) }
        return names(in: folder).contains { other in
            guard other.lowercased() == name else { return false }
            let there = Self.look(file(Paths.join(folder, other)))
            return mine == nil || there?.st_ino != mine?.st_ino || there?.st_dev != mine?.st_dev
        }
    }

    /// 真的删掉。只给内容别处已经有了的用，对不上就不删。
    func remove(_ path: String, version: String) throws {
        try change(path, from: path) { url in
            guard let now = try contents(url, path) else { return }
            guard Self.version(now) == version else { throw Changed(now: now) }
            try FileManager.default.removeItem(at: url)
        }
    }

    /// 里面的刚被拿走。空了的文件夹一级一级往上收掉，还有东西的不动。
    func tidy(_ path: String) {
        writing.withLock {
            var path = path
            while !path.isEmpty, drop(path) { path = Paths.folder(path) }
        }
    }

    /// 连里面的空文件夹一起收掉。
    func sweep(folder path: String) {
        writing.withLock {
            for name in names(in: path) where isFolder(Paths.join(path, name)) { sweep(folder: Paths.join(path, name)) }
            _ = drop(path)
        }
    }

    /// 空的才删得掉：看不清里面有什么的时候，系统也不会让删。
    private func drop(_ path: String) -> Bool {
        let rest = names(in: path)
        guard rest.allSatisfy(Skipped.isLitter) else { return false }
        for name in rest { unlink(file(Paths.join(path, name))) }
        return rmdir(file(path)) == 0
    }

    func isFolder(_ path: String) -> Bool { Self.look(file(path)).map { $0.st_mode & S_IFMT == S_IFDIR } ?? false }

    // MARK: 回收站

    /// 放进 `.markio/回收站/<时间>/<原来的位置>`。
    func trash(_ path: String, version: String? = nil, date: Date = .now) throws {
        try change(path, from: path) { url in
            guard let now = try contents(url, path) else { return }
            if let version, Self.version(now) != version { throw Changed(now: now) }
            let goal = trashSlot(path, date)
            try FileManager.default.createDirectory(at: goal.deletingLastPathComponent(), withIntermediateDirectories: true)
            try place(url, at: goal)
        }
    }

    /// 原件还要留着的，存一份进去。
    func trash(copy data: Data, of path: String, date: Date = .now) throws {
        try writing.withLock {
            let goal = trashSlot(path, date)
            try FileManager.default.createDirectory(at: goal.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: goal, options: .atomic)
        }
    }

    private func trashSlot(_ path: String, _ date: Date) -> URL {
        for step in 0... {
            let name = Self.trashName(date + Double(step))
            let goal = root.appending(path: "\(Self.trashName)/\(name)/\(path)")
            if !FileManager.default.fileExists(atPath: goal.path(percentEncoded: false)) { return goal }
        }
        fatalError("时间不会用完")
    }

    private static func trashName(_ date: Date) -> String {
        let (day, time) = Calendar.utc.digits(date)
        return "\(day)-\(time)"
    }

    private static func trashDate(_ name: String) -> Date? {
        let digits = name.compactMap(\.wholeNumberValue)
        guard name.count == 15, digits.count == 14 else { return nil }
        let at = { (range: Range<Int>) in digits[range].reduce(0) { $0 * 10 + $1 } }
        return DateComponents(calendar: .utc, year: at(0..<4), month: at(4..<6), day: at(6..<8), hour: at(8..<10), minute: at(10..<12), second: at(12..<14)).date
    }

    /// 最近扔的在前。
    func trashed() throws -> [(path: String, date: Date)] {
        let home = root.appending(path: Self.trashName)
        let days = (try? FileManager.default.contentsOfDirectory(atPath: home.path(percentEncoded: false))) ?? []
        return try days.compactMap { day in Self.trashDate(day).map { (day, $0) } }
            .sorted { $0.0 > $1.0 }
            .flatMap { day, date in
                try Folder(home.appending(path: day)).list().items.map { ($0.path, date) }.sorted { $0.0 < $1.0 }
            }
    }

    /// 扔掉的那篇里写的标题。
    func trashedTitle(_ path: String, date: Date) -> String? {
        guard Paths.isDoc(path), let data = try? Data(contentsOf: root.appending(path: "\(Self.trashName)/\(Self.trashName(date))/\(path)")) else { return nil }
        return Reading(data).title
    }

    /// 同一个位置扔过几次的，没说哪一次就还最近的。原来的位置有别的了就编号。返回放回了哪里。
    func restore(_ path: String, date: Date? = nil) throws -> String {
        guard let found = try trashed().first(where: { $0.path == path && (date == nil || $0.date == date) }) else { throw Trouble(.notFound, "回收站里没有“\(path)”") }
        let source = root.appending(path: "\(Self.trashName)/\(Self.trashName(found.date))/\(path)")
        return try writing.withLock {
            for name in Paths.numbered(path) where Self.look(file(name)) == nil {
                try change(name) { url in
                    try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
                    try place(source, at: url)
                }
                return name
            }
            throw Trouble(.exists, "“\(path)”放不回去")
        }
    }

    /// 回收站里的全部真的删掉。
    func emptyTrash() throws {
        try change(Self.trashName) { home in
            let days = (try? FileManager.default.contentsOfDirectory(atPath: home.path(percentEncoded: false))) ?? []
            for day in days where Self.trashDate(day) != nil { try FileManager.default.removeItem(at: home.appending(path: day)) }
        }
    }

    // MARK: 底下的几步

    /// `from` 是要挪走的那个。
    private func change<T>(_ path: String, from: String? = nil, _ work: (URL) throws -> T) throws -> T {
        try writing.withLock {
            try guardLinks(path)
            do {
                #if canImport(Darwin)
                return try Coordinated.writing(url(path), moving: from.map(url), work)
                #else
                return try work(url(path))
                #endif
            } catch let error as Changed {
                throw error
            } catch {
                throw Trouble.of(error, "“\(Paths.name(path))”")
            }
        }
    }

    private func contents(_ url: URL, _ path: String) throws -> Data? {
        guard let about = Self.look(url.path(percentEncoded: false)) else { return nil }
        guard about.st_mode & S_IFMT == S_IFREG else { throw Trouble(.exists, "“\(Paths.name(path))”是个文件夹") }
        return try Data(contentsOf: url)
    }

    /// 落到盘上再换名字，断电也不会换上去一个空的。
    private static func sync(_ url: URL) throws {
        let handle = try FileHandle(forUpdating: url)
        defer { try? handle.close() }
        try handle.synchronize()
    }

    private func check(_ code: Int32) throws {
        if code != 0 { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
    }

    private func replace(_ url: URL, with draft: URL) throws {
        #if canImport(Darwin)
        // 标签、创建时间这些跟着原来的走。
        _ = try FileManager.default.replaceItemAt(url, withItemAt: draft)
        #else
        try check(rename(draft.path(percentEncoded: false), url.path(percentEncoded: false)))
        #endif
    }

    /// 挪过去，那里已经有东西就不动。
    private func place(_ from: URL, at url: URL) throws {
        let (old, new) = (from.path(percentEncoded: false), url.path(percentEncoded: false))
        #if canImport(Darwin)
        if renamex_np(old, new, UInt32(RENAME_EXCL)) == 0 { return }
        guard errno == ENOTSUP || errno == EINVAL else { try taken(); return }
        // 有的外接盘不支持，只能先看一眼。
        if Self.look(new) != nil { throw Changed(now: try? Data(contentsOf: url)) }
        try check(rename(old, new))
        #else
        if link(old, new) == 0 { return try check(unlink(old)) }
        try taken()
        #endif
        func taken() throws {
            if errno == EEXIST { throw Changed(now: try? Data(contentsOf: url)) }
            try check(-1)
        }
    }

    private func coordinate<T>(reading url: URL, _ work: (URL) throws -> T) throws -> T {
        #if canImport(Darwin)
        return try Coordinated.reading(url, work)
        #else
        return try work(url)
        #endif
    }
}

extension Trouble {
    /// 系统的错误换成能给人看的一句。
    static func of(_ error: any Error, _ what: String) -> Trouble {
        if let trouble = error as? Trouble { return trouble }
        if let refused = error as? Refused { return refused.trouble }
        let ns = error as NSError
        let below = ns.userInfo[NSUnderlyingErrorKey] as? NSError
        let posix = [ns, below].compactMap { $0 }.first { $0.domain == NSPOSIXErrorDomain }.map { Int32($0.code) }
        let cocoa = ns.domain == NSCocoaErrorDomain ? CocoaError.Code(rawValue: ns.code) : nil
        switch (posix, cocoa) {
        case (ENOENT, _), (_, .fileNoSuchFile), (_, .fileReadNoSuchFile): return Trouble(.notFound, "\(what)不在了")
        case (EACCES, _), (EPERM, _), (_, .fileReadNoPermission), (_, .fileWriteNoPermission): return Trouble(.noPermission, "没有权限动\(what)")
        case (EROFS, _), (_, .fileWriteVolumeReadOnly): return Trouble(.readOnly, "\(what)所在的地方只能看，不能写")
        case (ENOSPC, _), (EDQUOT, _), (_, .fileWriteOutOfSpace): return Trouble(.other, "没有空间了，\(what)没存进去")
        case (ENAMETOOLONG, _), (_, .fileWriteInvalidFileName), (_, .fileReadInvalidFileName): return Trouble(.invalidName, "\(what)的名字太长或者有不能用的字")
        case (EEXIST, _), (_, .fileWriteFileExists): return Trouble(.exists, "\(what)已经有了")
        default: return Trouble(.other, "\(what)没弄成：\(ns.localizedDescription)")
        }
    }
}
