import Foundation

/// 按名字找文件。参数都是 `Links.key` 算出来的。
protocol LinkLookup {
    func paths(at key: String) -> [String]
    func paths(named key: String) -> [String]
    func paths(alias key: String) -> [String]
}

extension Links.Catalog: LinkLookup {}

/// 目标按下面的顺序找，前一步找到了就不看后面的：
///
/// 1. 空的就是本文，例如 `[[#标题]]`。
/// 2. 以 `/` 开头的，只从根算起。
/// 3. 以 `./` 或 `../` 开头的，只按相对路径算，越过根就是找不到。
/// 4. 其余的，包括只写一个名字的：先当相对路径，再当从根算起的路径，再到全库里找结尾和它一样的路径，
///    最后找别名。
///
/// 每一步都先按写明的名字找，再试着补 Markdown 的扩展名。名字先要求一字不差，再放宽到重音的合写与拆写，
/// 最后才不分大小写。
struct LinkFinder {
    /// 是在哪一步找到的。排在前面的更可靠，别的软件也更可能认得。
    enum Route: Int { case relative, root, tail, alias }
    /// 名字差多少。
    enum Spelling: Int, CaseIterable { case exact, accents, letterCase }

    /// 一步里找到的，至少有一个。
    struct Hits {
        var paths: [String]
        var route: Route
        var spelling: Spelling

        var only: String? { paths.count == 1 ? paths[0] : nil }
    }

    static let extensions = ["md", "markdown", "mdown", "mkd"]

    let files: any LinkLookup

    func find(_ target: String, from path: String) -> Hits? {
        let target = target.trimmed
        if target.isEmpty { return Hits(paths: [path], route: .relative, spelling: .exact) }
        if let hits = findAsWritten(target, path) { return hits }
        // 双链不解码，但名字里有 `#`、`|` 时只能这样写。真有文件叫 `100%25` 的，上面已经找到。
        let decoded = Target.decode(target)
        return decoded == target ? nil : findAsWritten(decoded, path)
    }

    private func findAsWritten(_ target: String, _ path: String) -> Hits? {
        // 来源里的路径不会有反斜杠，写成这样的都是 Windows 上的习惯。
        let place = target.replacingOccurrences(of: "\\", with: "/")
        if place.hasPrefix("/") { return find(at: String(place.dropFirst()), from: "", .root) }
        let folder = Links.folder(of: path)
        if Links.isExplicitlyRelative(place) { return find(at: place, from: folder, .relative) }
        if let hits = find(at: place, from: folder, .relative) ?? find(at: place, from: "", .root) ?? findTail(place) { return hits }
        let paths = Links.unique(files.paths(alias: Links.key(target)).sorted())
        return paths.isEmpty ? nil : Hits(paths: paths, route: .alias, spelling: .exact)
    }

    private func find(at place: String, from folder: String, _ route: Route) -> Hits? {
        guard let path = Links.join(folder, place) else { return nil }
        for written in Self.withExtensions(path) {
            if let hits = Self.closest(files.paths(at: Links.key(written)), written, route) { return hits }
        }
        return nil
    }

    private func findTail(_ place: String) -> Hits? {
        guard !place.split(separator: "/").contains(".."), let tail = Links.join("", place) else { return nil }
        for written in Self.withExtensions(tail) {
            if let hits = Self.closest(files.paths(named: Links.key(Links.name(of: written))), written, .tail) { return hits }
        }
        return nil
    }

    /// 从名字相同的文件里挑写法最接近的一档。`written` 可以只是路径的结尾。
    private static func closest(_ found: [String], _ written: String, _ route: Route) -> Hits? {
        let count = written.split(separator: "/").count
        for spelling in Spelling.allCases {
            let paths = found.filter { path in
                let parts = path.split(separator: "/")
                guard parts.count >= count else { return false }
                let tail = parts.suffix(count).joined(separator: "/")
                return switch spelling {
                case .exact: tail.utf8.elementsEqual(written.utf8)
                // 字符串比较时，重音的合写和拆写算一样。
                case .accents: tail == written
                case .letterCase: Links.key(tail) == Links.key(written)
                }
            }
            if !paths.isEmpty { return Hits(paths: paths, route: route, spelling: spelling) }
        }
        return nil
    }

    private static func withExtensions(_ path: String) -> [String] {
        [path] + (Links.isDoc(path) ? [] : extensions.map { "\(path).\($0)" })
    }
}

extension Links {
    static func isExplicitlyRelative(_ place: String) -> Bool { place.hasPrefix("./") || place.hasPrefix("../") }

    static func name(of path: String) -> String { path.split(separator: "/").last.map(String.init) ?? path }

    static func folder(of path: String) -> String { path.split(separator: "/").dropLast().joined(separator: "/") }

    static func isDoc(_ path: String) -> Bool {
        guard let dot = path.lastIndex(of: ".") else { return false }
        return LinkFinder.extensions.contains(path[path.index(after: dot)...].lowercased())
    }

    /// 一字不差的才算重复。
    static func unique(_ paths: [String]) -> [String] {
        paths.reduce(into: []) { out, path in if !out.contains(where: { isSame($0, path) }) { out.append(path) } }
    }

    static func isSame(_ a: String, _ b: String) -> Bool { a.utf8.elementsEqual(b.utf8) }

    /// 去掉 `.` 和 `..`。越过了根、指的是文件夹、什么都不剩，都是空的。
    static func join(_ folder: String, _ place: String) -> String? {
        let steps = place.split(separator: "/", omittingEmptySubsequences: false)
        guard let last = steps.last, !["", ".", ".."].contains(last) else { return nil }
        var parts = folder.split(separator: "/")
        for step in steps where !step.isEmpty && step != "." {
            if step != ".." { parts.append(step) } else if parts.popLast() == nil { return nil }
        }
        return parts.joined(separator: "/")
    }
}
