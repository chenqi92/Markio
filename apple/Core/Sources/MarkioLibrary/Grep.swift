import Foundation
import MarkioText

/// 在哪些文件里找。
public enum Scope: Hashable, Sendable, Codable {
    case all
    case place(Place.ID)
    /// 一个文件夹，连里面几层。
    case folder(String, in: Place.ID)
    /// 几个开着的标签。
    case docs([DocID])
}

/// 一个文件里找到的。
public struct FileHits: Identifiable, Hashable, Sendable {
    public struct Hit: Hashable, Sendable {
        /// 在整篇里的位置，按 UTF-16 算。
        public var range: Range<Int>
        /// 在第几行、这一行的第几个字，都从 1 数起。
        public var line: Int
        public var column: Int
        /// 命中的那一行。太长的只有前后一段，断掉的那头是 `…`。
        public var text: String
        /// 命中的字在 `text` 里的哪里。
        public var marks: [Range<Int>]
        /// 正则里的 `$0`、`$1`……各是什么。没有组的是空的。
        var parts: [String?] = []

        /// 换完是什么样，给“全部替换”之前看的。
        public func replaced(for query: Query, with words: String) -> String {
            guard query.isRegex, let finder = try? Finder(query) else { return words }
            let whole = marks.first.map { String(decoding: Array(text.utf16)[$0], as: UTF16.self) }
            var (units, groups) = ([UInt16](), [Range<Int>?]())
            for part in parts.isEmpty ? [whole] : parts {
                groups.append(part.map { units.count..<units.count + $0.utf16.count })
                units += Array((part ?? "").utf16)
            }
            return finder.replacement(of: MarkioText.Hit(range: groups[0] ?? 0..<0, groups: Array(groups.dropFirst())), in: units, with: words)
        }
    }

    public var place: Place.ID
    public var path: String
    /// 是哪一篇文档，或者以前打开过的文字文件。没打开过的没有编号，用 `open(path:in:)`。
    public var doc: DocID?
    public var hits: [Hit]
    /// 没能找成的，说为什么：没下载到这台设备上、太大。
    public var skipped: String?

    public var id: String { "\(place)/\(path)" }
}

/// 要找的一个文件。
struct Target: Sendable {
    var place: Place.ID
    var path: String
    var doc: DocID?
    var size = 0
    var isAway = false
    var folder: Folder?
    /// 直接打开的文件，不在哪个来源里。
    var loose: Loose?

    /// 只在开头看一眼就知道不是文字的，不用整个读进来。
    private static let peek = 8_000

    enum Content { case data(Data), skipped(String), nothing }

    /// 等磁盘。
    func read() -> Content {
        if isAway { return .skipped("还没下载到这台设备上") }
        let isText = [.doc, .text].contains(FileNode.Kind(file: Paths.name(path)))
        do {
            if let loose { return .data(try loose.read()) }
            guard let folder else { return .nothing }
            if !isText || size > 1 << 20, TextCodec.isBinary(try folder.glance(path, most: Self.peek)) { return .nothing }
            if size > History.most { return .skipped("太大了") }
            return .data(try folder.glance(path))
        } catch let trouble as Trouble { return trouble.code == .notFound ? .nothing : .skipped(trouble.message) } catch { return .nothing }
    }

    /// 在读到的里面找。算得久，放在能取消的任务里。
    func find(_ finder: Finder, _ content: Content) throws -> FileHits? {
        var out = FileHits(place: place, path: path, doc: doc, hits: [])
        switch content {
        case .nothing: return nil
        case let .skipped(why):
            out.skipped = why
            return out
        case let .data(data):
            let text: String
            if let plain = Self.plain(data) { text = plain } else {
                do { text = try TextCodec.decode(data).text } catch {
                    guard error == .unknownEncoding, [.doc, .text].contains(FileNode.Kind(file: Paths.name(path))) else { return nil }
                    out.skipped = "认不出是什么编码"
                    return out
                }
            }
            let units = Array(text.utf16)
            let hits = Self.open(try finder.all(in: units), in: text, units, path)
            if hits.isEmpty || TextCodec.isBinary(data) { return nil }
            out.hits = Lines.show(hits, in: units)
            return out
        }
    }

    /// 多数是没有标记的 UTF-8，直接读，不去问换行、像不像别的文件：几万个里只有几个找得到，那几个再问。
    private static func plain(_ data: Data) -> String? {
        if data.first ?? 0 >= 0xEF || data.withUnsafeBytes({ $0.prefix(peek).contains(0) }) { return nil }
        return String(validating: data, as: UTF8.self)
    }

    /// 账号块不进搜索，这里也一样，去掉落在里面的。没有围栏的不用分析。
    static func open(_ hits: [Hit], in text: String, _ units: [UInt16], _ path: String) -> [Hit] {
        guard !hits.isEmpty, Paths.isDoc(path), units.count <= Reading.mostBytes, hasFence(units) else { return hits }
        let secret = analyze(text).blocks.filter { $0.kind == .credential }.map(\.range)
        return secret.isEmpty ? hits : hits.filter { hit in !secret.contains { hit.range.lowerBound < $0.upperBound && $0.lowerBound < hit.range.upperBound } }
    }

    private static func hasFence(_ text: [UInt16]) -> Bool {
        text.withUnsafeBufferPointer { text in
            text.indices.dropFirst(2).contains { text[$0] == text[$0 - 1] && text[$0] == text[$0 - 2] && (text[$0] == 96 || text[$0] == 126) }
        }
    }
}

/// 命中的地方各在哪一行。
enum Lines {
    /// 前后各留这么多字。
    private static let side = 120

    static func show(_ hits: [Hit], in text: [UInt16]) -> [FileHits.Hit] {
        // 从前往后只数一遍。
        var (line, start, at) = (1, 0, 0)
        return hits.map { hit in
            while at < hit.range.lowerBound {
                let unit = text[at]
                at += 1
                guard isBreak(unit), !(unit == 13 && at < text.count && text[at] == 10) else { continue }
                (line, start) = (line + 1, at)
            }
            var end = hit.range.lowerBound
            while end < text.count, end < hit.range.upperBound + side, !isBreak(text[end]) { end += 1 }
            let isCutBehind = end < text.count && !isBreak(text[end])
            var from = max(start, hit.range.lowerBound - side)
            // 别把一个字从中间切开。
            if from > start, UTF16.isTrailSurrogate(text[from]) { from += 1 }
            if isCutBehind, UTF16.isTrailSurrogate(text[end]) { end -= 1 }
            let lead = from > start ? 1 : 0, last = max(end, hit.range.lowerBound), stop = min(hit.range.upperBound, last)
            return FileHits.Hit(
                range: hit.range, line: line, column: hit.range.lowerBound - start + 1,
                text: (lead > 0 ? "…" : "") + String(decoding: text[from..<last], as: UTF16.self) + (isCutBehind ? "…" : ""),
                marks: [hit.range.lowerBound - from + lead..<stop - from + lead],
                parts: hit.groups.isEmpty ? [] : ([hit.range] + hit.groups).map { $0.map { String(decoding: text[$0], as: UTF16.self) } })
        }
    }

    private static func isBreak(_ unit: UInt16) -> Bool { unit == 10 || unit == 13 }
}

/// 要找的都有哪些，一个个给。
struct Targets: Sendable {
    let glob: Glob
    /// 代码工程里的依赖和产物平时不找，指明了就在那里面找才找。
    var seesAside = false
    /// 已经知道是哪几个的，倒着放。
    var ready: [Target] = []
    var walks: [(place: Place.ID, folder: Folder, walk: FileTree.Walk)] = []

    init(_ glob: Glob) { self.glob = glob }

    mutating func next() -> Target? {
        while let one = ready.popLast() { if glob.holds(one.path) { return one } }
        while !walks.isEmpty {
            while let node = walks[0].walk.next() {
                if node.kind == .picture || node.isAside && !seesAside || !glob.holds(node.path) { continue }
                return Target(place: walks[0].place, path: node.path, doc: node.doc, size: node.size, isAway: node.isAway, folder: walks[0].folder)
            }
            walks.removeFirst()
        }
        return nil
    }
}

/// 一个接一个地给。几批一起读，但不会跑到取的人前面太远：没人要了就停在那里。
actor Sweep {
    private static let width = max(2, min(ProcessInfo.processInfo.activeProcessorCount, 6))
    private static let (most, heavy) = (32, 4 << 20)

    private let finder: Finder
    private var targets: Targets
    private var running: [Task<[FileHits], any Error>] = []
    private var ready: [FileHits] = []
    private var isDone = false

    init(_ finder: Finder, _ targets: Targets) { (self.finder, self.targets) = (finder, targets) }

    deinit { running.forEach { $0.cancel() } }

    func take() async throws -> FileHits? {
        while true {
            if let first = ready.first {
                ready.removeFirst()
                return first
            }
            while running.count < Self.width, let batch = batch() { running.append(Task { [finder] in try await Self.look(batch, finder) }) }
            guard !running.isEmpty else { return nil }
            let all = running, first = running.removeFirst()
            do {
                ready = try await withTaskCancellationHandler { try await first.value } onCancel: { all.forEach { $0.cancel() } }
            } catch {
                running.forEach { $0.cancel() }
                (running, isDone) = ([], true)
                throw error
            }
        }
    }

    private func batch() -> [Target]? {
        var (out, size) = ([Target](), 0)
        while !isDone, out.count < Self.most, size < Self.heavy {
            guard let one = targets.next() else { isDone = true; break }
            out.append(one)
            size += one.size
        }
        return out.isEmpty ? nil : out
    }

    private static func look(_ batch: [Target], _ finder: Finder) async throws -> [FileHits] {
        let contents = await withCheckedContinuation { done in
            DispatchQueue.global(qos: .userInitiated).async { done.resume(returning: batch.map { $0.read() }) }
        }
        return try zip(batch, contents).compactMap { target, content in
            try Task.checkCancellation()
            return try target.find(finder, content)
        }
    }
}

extension FileTree {
    /// 照树里从上到下的样子一个个给。走到哪个文件夹才排哪个。
    struct Walk: Sendable {
        let tree: FileTree
        private var rest: [FileNode]

        init(_ tree: FileTree, under folder: String) { (self.tree, rest) = (tree, tree.children(of: folder, showsExtras: true).reversed()) }

        mutating func next() -> FileNode? {
            while let node = rest.popLast() {
                if node.kind != .folder { return node }
                rest += tree.children(of: node.path, showsExtras: true).reversed()
            }
            return nil
        }
    }
}
