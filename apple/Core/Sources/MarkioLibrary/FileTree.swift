import Foundation
import MarkioText

/// 文件树里的一行：一个文件夹，或者一个文件。
public struct FileNode: Identifiable, Hashable, Sendable {
    public enum Kind: String, Hashable, Sendable { case folder, doc, text, picture, other }

    /// 在来源里的位置，用 `/` 隔开。
    public var path: String
    /// 显示的名字。`.md` 不带扩展名，别的带。
    public var name: String
    public var kind: Kind
    public var size: Int
    /// 文件夹的说不准，都是很久以前。
    public var modified: Date
    /// 是哪一篇文档。文件夹、别的文件、还没读到的没有。
    public var doc: DocID?
    /// 云盘里的，还没下载到这台设备上。
    public var isAway: Bool
    /// 同步的来源里有、还没取到这台设备上的附件，用 `Library.fetch` 取。大小说不上来的是负的。
    public var isLater: Bool
    /// 代码工程里的依赖和产物：在树里，不进书架和搜索。
    public internal(set) var isAside = false

    public var id: String { path }

    init(_ path: String, _ kind: Kind? = nil, size: Int = 0, modified: Date = .distantPast, doc: DocID? = nil, isAway: Bool = false, isLater: Bool = false) {
        let file = Paths.name(path)
        (self.path, self.kind, self.size, self.modified, self.doc, self.isAway, self.isLater) = (path, kind ?? Kind(file: file), size, modified, doc, isAway, isLater)
        name = self.kind == .doc && Paths.ext(file).utf8.count == 2 ? Paths.stem(file) : file
    }

    init(_ item: Folder.Item) { self.init(item.path, size: item.size, modified: item.modified, isAway: item.isAway, isLater: item.isLater) }
}

extension FileNode.Kind {
    /// 看名字分。规则和用例在 `dialect/tree.json`，几端一样。
    init(file name: String) {
        let ext = Paths.ext(name).lowercased()
        self = Paths.docs.contains(ext) ? .doc : Self.pictures.contains(ext) ? .picture : Self.words.contains(ext) || Self.names.contains(name.lowercased()) ? .text : .other
    }

    private static let pictures: Set<String> = [
        "png", "jpg", "jpeg", "jpe", "gif", "webp", "heic", "heif", "avif", "bmp", "tif", "tiff", "svg", "ico", "icns", "jxl",
    ]
    private static let words: Set<String> = [
        "txt", "text", "log", "json", "jsonc", "json5", "jsonl", "ndjson", "yaml", "yml", "toml", "ini", "cfg", "conf", "config", "cnf", "properties", "env",
        "csv", "tsv", "xml", "xsd", "xsl", "xslt", "html", "htm", "xhtml", "css", "scss", "sass", "less", "js", "mjs", "cjs", "jsx", "ts", "mts", "cts",
        "tsx", "vue", "svelte", "astro", "py", "pyi", "ipynb", "rb", "php", "go", "mod", "sum", "swift", "kt", "kts", "cs", "java", "scala", "groovy",
        "gradle", "c", "h", "cc", "cpp", "cxx", "hh", "hpp", "hxx", "inl", "m", "mm", "rs", "zig", "sh", "bash", "zsh", "fish", "bat", "cmd", "ps1",
        "psm1", "sql", "r", "jl", "lua", "pl", "pm", "dart", "ex", "exs", "erl", "hrl", "hs", "ml", "mli", "fs", "fsx", "vb", "clj", "cljs", "lisp", "el",
        "scm", "vim", "asm", "s", "tex", "sty", "cls", "bib", "rst", "adoc", "asciidoc", "org", "textile", "opml", "srt", "vtt", "ass", "lrc", "diff",
        "patch", "proto", "graphql", "gql", "tf", "tfvars", "hcl", "nix", "cmake", "mk", "make", "dockerfile", "example", "sample", "template", "tmpl",
        "lock", "plist", "strings", "entitlements", "storyboard", "xib", "pbxproj", "xcconfig", "sln", "csproj", "props", "targets", "resx", "xaml", "reg",
        "inf", "desktop", "service", "ics", "vcf", "po", "pot",
    ]
    private static let names: Set<String> = [
        "makefile", "dockerfile", "containerfile", "jenkinsfile", "vagrantfile", "procfile", "rakefile", "gemfile", "podfile", "cartfile", "fastfile",
        "appfile", "brewfile", "justfile", "caddyfile", "license", "licence", "copying", "notice", "readme", "changelog", "authors", "contributors",
        "todo", "news", "install", "version", "codeowners", "hosts",
    ]
}

/// 一处来源的全部文件，按文件夹分好，不排序。用到哪个文件夹才排哪个，排过的记着。
public struct FileTree: Sendable {
    public enum Order: String, Codable, Hashable, Sendable, CaseIterable {
        case name, nameDown = "name_down"
        /// 新改的在前。文件夹还照名字。
        case modified
    }

    public let place: Place.ID
    /// 还没看过磁盘，只有上次记得的文档。看完了会说一声 `.docs`，再来要一份就全了。
    public let isPartial: Bool
    let folders: [String: Group]

    /// 一个文件夹里依次显示什么。`showsExtras` 是连附件一起。
    public func children(of folder: String = "", order: Order = .name, showsExtras: Bool = false) -> [FileNode] {
        guard let group = folders[folder] else { return [] }
        let all = group.sorted(order)
        return showsExtras ? all : all.filter(isPlain)
    }

    /// 在不在，是什么。
    public func node(at path: String) -> FileNode? { folders[Paths.folder(path)]?.nodes[Paths.name(path)] }

    /// 一个文件夹下面的全部文件，不管多深，先后不定。
    public func files(under folder: String = "") -> [FileNode] {
        var (out, rest) = ([FileNode](), [folder])
        while let next = rest.popLast(), let nodes = folders[next]?.nodes.values {
            for node in nodes { if node.kind == .folder { rest.append(node.path) } else { out.append(node) } }
        }
        return out
    }

    /// 一个文件夹里全是代码工程的依赖和产物。
    func isAside(_ folder: String) -> Bool {
        if folder.isEmpty { return false }
        let all = files(under: folder)
        return !all.isEmpty && all.allSatisfy(\.isAside)
    }

    /// 不看附件的时候要不要显示。文件夹要往下看：一层层下去有能看的，或者什么都没有，才显示。
    private func isPlain(_ node: FileNode) -> Bool {
        switch node.kind {
        case .doc, .text: true
        case .picture, .other: false
        case .folder: folders[node.path].map { $0.hasWords || $0.nodes.isEmpty || $0.folders.contains(where: isPlain) } ?? true
        }
    }

    /// 一个文件夹里的，按文件名放着。
    final class Group: @unchecked Sendable {
        let nodes: [String: FileNode]
        let folders: [FileNode]
        let hasWords: Bool
        private let lock = NSLock()
        private var ready: [Order: [FileNode]] = [:]

        /// `old` 是变之前的。只变了几个的话，原来排好的接着用，不从头排。
        init(_ nodes: [String: FileNode], after old: Group? = nil) {
            self.nodes = nodes
            folders = nodes.values.filter { $0.kind == .folder }
            hasWords = nodes.values.contains { $0.kind == .doc || $0.kind == .text }
            guard let old, case let sorted = old.lock.withLock({ old.ready }), !sorted.isEmpty else { return }
            let new = nodes.filter { old.nodes[$0.key] != $0.value }.values, gone = old.nodes.filter { nodes[$0.key] != $0.value }
            guard new.count + gone.count <= 64 else { return }
            for (order, list) in sorted {
                var list = gone.isEmpty ? list : list.filter { gone[Paths.name($0.path)] == nil }
                for node in new { list.insert(node, at: list.place { order.isBefore($0, node) }) }
                ready[order] = list
            }
        }

        func sorted(_ order: Order) -> [FileNode] {
            lock.withLock {
                if let done = ready[order] { return done }
                let list = nodes.values.sorted(by: order.isBefore)
                ready[order] = list
                return list
            }
        }
    }
}

extension FileTree.Order {
    fileprivate func isBefore(_ a: FileNode, _ b: FileNode) -> Bool {
        if (a.kind == .folder) != (b.kind == .folder) { return a.kind == .folder }
        if self == .modified, a.kind != .folder {
            let (one, other) = (a.modified.timeIntervalSinceReferenceDate, b.modified.timeIntervalSinceReferenceDate)
            if one != other { return one > other }
        }
        let (a, b) = self == .nameDown ? (b, a) : (a, b)
        switch Natural.compare(a.name, b.name) {
        case .orderedAscending: return true
        case .orderedDescending: return false
        case .orderedSame: return a.path < b.path
        }
    }
}

extension Array {
    /// 从哪里起不再满足。前面的都要满足。
    fileprivate func place(_ isBefore: (Element) -> Bool) -> Int {
        var (low, high) = (0, count)
        while low < high {
            let middle = (low + high) / 2
            if isBefore(self[middle]) { low = middle + 1 } else { high = middle }
        }
        return low
    }
}

/// 一处来源里有哪些文件。应用自己动了哪个就改哪个，看过磁盘再整个换上。
struct Files: Sendable {
    /// 看过磁盘了，是全的。
    var isWhole = false
    private var folders: [String: [String: FileNode]] = ["": [:]]
    /// 上次给出去的，和那以后变过的文件夹。
    private var given: [String: FileTree.Group] = [:]
    private var stale: Set<String> = [""]

    /// 上面几层没有的也补上。原来就有的文件夹不动。
    mutating func put(_ node: FileNode) {
        let (above, name) = (Paths.folder(node.path), Paths.name(node.path))
        if folders[above] == nil { put(FileNode(above, .folder)) }
        if node.kind == .folder {
            if folders[node.path] != nil { return }
            folders[node.path] = [:]
            stale.insert(node.path)
        }
        folders[above]?[name] = node
        stale.insert(above)
    }

    /// 一下子放很多文件。同一个文件夹里的挨在一起时最快，已经有的不换。
    mutating func fill(_ nodes: some Sequence<FileNode>) {
        var (here, group) = ("", folders.removeValue(forKey: "") ?? [:])
        for node in nodes {
            let above = Paths.folder(node.path)
            if above != here {
                (folders[here], group) = (group, [:])
                stale.insert(here)
                if folders[above] == nil { put(FileNode(above, .folder)) }
                (here, group) = (above, folders.removeValue(forKey: above) ?? [:])
            }
            let name = Paths.name(node.path)
            if group[name] == nil { group[name] = node }
        }
        folders[here] = group
        stale.insert(here)
    }

    /// 一个文件，或者整个文件夹。
    mutating func drop(_ path: String) {
        let above = Paths.folder(path)
        guard let node = folders[above]?.removeValue(forKey: Paths.name(path)) else { return }
        stale.insert(above)
        guard node.kind == .folder else { return }
        var rest = [path]
        while let next = rest.popLast() {
            rest += folders.removeValue(forKey: next)?.values.filter { $0.kind == .folder }.map(\.path) ?? []
            stale.insert(next)
        }
    }

    func node(at path: String) -> FileNode? { folders[Paths.folder(path)]?[Paths.name(path)] }

    /// 下面的全部，文件夹也在里面，外面的在前。
    func all(under folder: String = "") -> [FileNode] {
        var (out, rest) = ([FileNode](), [folder])
        while let next = rest.popLast() {
            for node in folders[next]?.values ?? [:].values {
                out.append(node)
                if node.kind == .folder { rest.append(node.path) }
            }
        }
        return out
    }

    /// 换成新看到的。和原来一样的文件夹不算变过。
    mutating func replace(with new: Files) -> Bool {
        let changed = Set(new.folders.filter { folders[$0.key] != $0.value }.keys).union(folders.keys.filter { new.folders[$0] == nil })
        stale.formUnion(changed)
        defer { (folders, isWhole) = (new.folders, new.isWhole) }
        return !changed.isEmpty || isWhole != new.isWhole
    }

    mutating func tree(_ place: Place.ID) -> FileTree {
        for path in stale { given[path] = folders[path].map { FileTree.Group($0, after: given[path]) } }
        stale = []
        return FileTree(place: place, isPartial: !isWhole, folders: given)
    }
}
