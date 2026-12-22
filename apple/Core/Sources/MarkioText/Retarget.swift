import Foundation

/// 改名、移动以后，一篇里的链接要跟着怎么改。
///
/// 新写法照原来的风格：相对还是从根算起、带不带扩展名、有没有编码。照原来的风格会指错时，才加长路径，
/// 最后退到 `/` 开头的完整路径。
struct Retarget {
    let files: Links.Catalog
    let old: String
    let new: String

    func rewrite(_ text: String, at path: String) -> String? {
        let units = text.units, links = analyze(text).links
        let (before, after) = (LinkFinder(files: files), LinkFinder(files: self))
        var wanted: [Range<Int>: String] = [:]
        for link in links where !link.isExternal && !link.targetRange.isEmpty && wanted[link.targetRange] == nil {
            guard let hits = before.find(link.target, from: path), let goal = hits.only else { continue }
            let job = Job(link: link, old: hits, path: goal, want: moved(goal), from: moved(path), files: after)
            if !job.reaches(link.target) { wanted[link.targetRange] = job.rewrite() }
        }
        guard !wanted.isEmpty else { return nil }
        if let edits = try? LinkWriter.edits(units, links, wanted) { return edits.isEmpty ? nil : Edits.put(edits, in: units) }
        // 有一处写进去就不成链接了，那就从后往前一处处来，能改的都改。
        var now = units
        for (range, target) in wanted.sorted(by: { $0.key.lowerBound > $1.key.lowerBound }) {
            let links = analyze(String(units: now)).links
            if let edits = try? LinkWriter.edits(now, links, [range: target]) { now = Edits.put(edits, in: now).units }
        }
        return now == units ? nil : String(units: now)
    }

    private func moved(_ path: String) -> String { Links.moved(path, moving: old, to: new) }
}

/// 改名以后的文件名单，从改名之前的推出来。
extension Retarget: LinkLookup {
    func paths(at key: String) -> [String] {
        var found = files.paths(at: key).filter { Links.isSame(moved($0), $0) }
        // 新位置上的文件，要到老位置去查。
        let place = Links.key(new)
        if key == place || key.hasPrefix(place + "/") {
            let from = Links.key(old) + key.dropFirst(place.count)
            found += files.paths(at: from).filter { !Links.isSame(moved($0), $0) }.map(moved)
        }
        return Links.unique(found)
    }

    func paths(named key: String) -> [String] {
        // 文件自己改了名字：按老名字查到的已经不叫这个，按新名字查又查不到。
        var found = files.paths(named: key).map(moved).filter { Links.key(Links.name(of: $0)) == key }
        if Links.key(Links.name(of: new)) == key, files.paths(at: Links.key(old)).contains(where: { Links.isSame($0, old) }) { found.append(new) }
        return Links.unique(found)
    }

    func paths(alias key: String) -> [String] { files.paths(alias: key).map(moved) }
}

/// 一个链接怎么改。
private struct Job {
    let link: Link
    /// 改名之前是怎么找到的。
    let old: LinkFinder.Hits
    let path: String
    /// 改名以后应当指向这里。
    let want: String
    /// 链接所在的文档改名以后的位置。
    let from: String
    let files: LinkFinder

    private var isWiki: Bool { link.kind == .wiki || link.kind == .embed }

    /// 改名以后写成 `target` 还能不能找到同一个文件，而且不比原来找得更勉强。
    ///
    /// `[文字](图/1.png)` 是按相对路径找到的，文档搬走以后靠全库搜索也许还找得到，但别的软件里图已经断了，
    /// 所以要改。双链本来就是按名字找，不计较这个。
    func reaches(_ target: String) -> Bool {
        guard let hits = files.find(target, from: from), let only = hits.only else { return false }
        return Links.isSame(only, want) && hits.spelling.rawValue <= old.spelling.rawValue
            && (isWiki || hits.route.rawValue <= old.route.rawValue)
    }

    func rewrite() -> String {
        for target in places.flatMap(withOrWithoutExtension) {
            // `[x](说明:1.md)` 会被当成网址。
            if isWiki || !Target.hasScheme(target), reaches(target) { return target }
        }
        return "/" + want
    }

    /// 照原来的风格可以写成什么，最像的在前面。
    private var places: [String] {
        let written = link.target.replacingOccurrences(of: "\\", with: "/")
        if written.hasPrefix("/") { return ["/" + want] }
        let relative = Links.relative(to: want, from: from)
        if Links.isExplicitlyRelative(written) {
            return [written.hasPrefix("./") && !relative.hasPrefix("../") ? "./" + relative : relative]
        }
        let count = written.split(separator: "/", omittingEmptySubsequences: false).count
        if old.route == .relative {
            if !isWiki { return [relative] }
            // 双链里的 `../` 别的软件不认，写成从根算起的。
            if count > 1, !relative.hasPrefix("../") { return [relative, want] }
        }
        if old.route == .relative || old.route == .root, count > 1 || !isWiki { return [want] }
        let parts = want.split(separator: "/")
        return (min(count, parts.count)...parts.count).map { parts.suffix($0).joined(separator: "/") }
    }

    private func withOrWithoutExtension(_ place: String) -> [String] {
        let written = link.target.split { $0 == "/" || $0 == "\\" }.last.map(String.init) ?? ""
        guard Links.isDoc(want), Links.key(written) != Links.key(Links.name(of: path)), let dot = place.lastIndex(of: ".") else { return [place] }
        return [String(place[..<dot]), place]
    }
}
