import Foundation

/// 链接指到哪里，改名以后怎么写。
///
/// 路径都是来源里的相对路径，`/` 分隔，开头没有斜杠。网址不归这里管，先用 `Link.isExternal` 分开。
public enum Links {
    /// 全部文件的名单。文档和附件都要放进来才找得到。
    public struct Catalog: Sendable {
        private var paths: [String: [String]] = [:]
        private var names: [String: [String]] = [:]
        private var aliases: [String: [String]] = [:]

        public init() {}

        public init(_ paths: some Sequence<String>) {
            for path in paths { add(path) }
        }

        public mutating func add(_ path: String) {
            let key = Links.key(path)
            guard !paths[key, default: []].contains(where: { Links.isSame($0, path) }) else { return }
            paths[key, default: []].append(path)
            names[Links.key(Links.name(of: path)), default: []].append(path)
        }

        /// 给已经在名单里的一篇加一个别名，来自 `FrontMatter.aliases`。
        public mutating func add(alias: String, for path: String) { aliases[Links.key(alias.trimmed), default: []].append(path) }

        /// 连同它的别名一起拿掉。
        public mutating func remove(_ path: String) {
            let isOther = { (other: String) in !Links.isSame(other, path) }
            let key = Links.key(path), name = Links.key(Links.name(of: path))
            paths[key] = paths[key]?.filter(isOther).nonEmpty
            names[name] = names[name]?.filter(isOther).nonEmpty
            aliases = aliases.compactMapValues { $0.filter(isOther).nonEmpty }
        }

        func paths(at key: String) -> [String] { paths[key] ?? [] }
        func paths(named key: String) -> [String] { names[key] ?? [] }
        func paths(alias key: String) -> [String] { aliases[key] ?? [] }
    }

    /// 目标对应哪几个文件：一个是唯一，几个是有歧义（近的在前），空的是找不到。
    ///
    /// `target` 是解码后的目标，不含 `#` 后面的部分；空的就是本文。`from` 是链接所在的文档。
    public static func resolve(_ target: String, from path: String, in files: Catalog) -> [String] {
        guard let hits = LinkFinder(files: files).find(target, from: path) else { return [] }
        guard hits.paths.count > 1 else { return hits.paths }
        return hits.paths.map { (distance(path, $0), $0) }.sorted { $0 < $1 }.map(\.1)
    }

    /// 从一篇走到另一篇要进出几层文件夹。
    private static func distance(_ path: String, _ other: String) -> Int {
        let (from, to) = (path.split(separator: "/"), other.split(separator: "/"))
        return from.count + to.count - 2 * zip(from, to).prefix { $0 == $1 }.count
    }

    /// 光看写法就知道要去的几个位置，在前的优先。不用名单，直接去磁盘上看一眼时用。
    public static func places(_ target: String, from path: String) -> [String] {
        let folder = folder(of: path), target = target.trimmed
        let found = [target, Target.decode(target)].flatMap { written -> [String?] in
            let place = written.replacingOccurrences(of: "\\", with: "/")
            if place.hasPrefix("/") { return [join("", place)] }
            return isExplicitlyRelative(place) ? [join(folder, place)] : [join(folder, place), join("", place)]
        }
        return unique(found.compactMap(\.self))
    }

    /// 一个文件或文件夹从 `old` 挪到 `new` 以后，原来在 `path` 的这一篇要改成什么样。不用改就是空的。
    ///
    /// `text`、`path`、`files` 都是挪之前的。被挪的那篇自己写的相对路径会变，别人指过来的也会变，
    /// 两种都用它。没受影响的也可以问，结果是空的。
    ///
    /// 原来就找不到或有歧义的不动，猜错了比断着更糟。
    public static func retarget(_ text: String, at path: String, moving old: String, to new: String, in files: Catalog) -> String? {
        Retarget(files: files, old: old, new: new).rewrite(text, at: path)
    }

    /// `path` 在 `old` 挪到 `new` 以后去了哪里。没受影响的原样返回。
    public static func moved(_ path: String, moving old: String, to new: String) -> String {
        if isSame(path, old) { return new }
        guard path.utf8.starts(with: "\(old)/".utf8) else { return path }
        return new + String(decoding: path.utf8.dropFirst(old.utf8.count), as: UTF8.self)
    }

    /// 从 `path` 这一篇走到 `goal` 怎么写，没有转义。
    public static func relative(to goal: String, from path: String) -> String {
        let folder = path.split(separator: "/").dropLast(), goal = goal.split(separator: "/")
        let shared = zip(folder, goal.dropLast()).prefix { $0 == $1 }.count
        return (repeatElement("..", count: folder.count - shared) + goal.dropFirst(shared)).joined(separator: "/")
    }

    /// 放进 `[…](…)` 里的写法：空格、括号这些转义过，中文照写。
    public static func destination(to goal: String, from path: String) -> String {
        let place = relative(to: goal, from: path)
        // `说明:1.md` 会被当成网址。
        return LinkPlace.bare.write(Target.hasScheme(place) ? "./" + place : place, like: "", isCareful: false)
    }

    /// 一张图片的引用：`![说明](相对路径)`。
    public static func picture(_ goal: String, from path: String, label: String = "") -> String {
        "![\(caption(label))](\(destination(to: goal, from: path)))"
    }

    /// `path` 这一篇里引用 `goal` 那张图的，说明都换成 `words`。
    ///
    /// 说明是空的、或者还是上回写进去的 `last` 才换，人自己写的不动。没有要换的就返回空的。
    public static func describe(_ goal: String, in text: String, at path: String, as words: String, was last: String) -> String? {
        let known = Set(["", oneLine(last)]), fresh = oneLine(words)
        var units = Array(text.utf16), isChanged = false
        for link in analyze(text).links.reversed() where link.kind == .image && !link.isExternal {
            guard known.contains(oneLine(link.label ?? "")), oneLine(link.label ?? "") != fresh, link.range.contains(link.targetRange.lowerBound),
                  places(link.target, from: path).contains(where: { isSame($0, goal) }) else { continue }
            let start = link.range.lowerBound + 2
            guard let end = (start..<link.targetRange.lowerBound).last(where: { units[$0] == 0x5D && units[$0 + 1] == 0x28 }) else { continue }
            units.replaceSubrange(start..<end, with: Array(caption(words).utf16))
            isChanged = true
        }
        return isChanged ? String(decoding: units, as: UTF16.self) : nil
    }

    private static func oneLine(_ text: String) -> String { text.split(whereSeparator: \.isWhitespace).joined(separator: " ") }

    /// 说明里的记号照样显示，不当成写法。
    private static func caption(_ label: String) -> String {
        // 一个码位一个码位地看：记号后面紧跟组合重音时，合起来是另一个字，记号却还是记号。
        label.trimmed.reduce(into: "") { out, letter in
            if letter.isNewline { return out += " " }
            for one in letter.unicodeScalars {
                if "\\[]`*_$<".unicodeScalars.contains(one) { out += "\\" }
                out.unicodeScalars.append(one)
            }
        }
    }

    /// 比较名字用的键：不分大小写，也不分重音的合写与拆写。
    public static func key(_ name: String) -> String {
        name.utf8.allSatisfy { $0 < 128 } ? name.lowercased() : name.precomposedStringWithCanonicalMapping.lowercased()
    }

    /// `#` 后面的部分指哪个标题，返回下标。锚点和标题的原文都认，`二章#小结` 是“二章”后面的“小结”。
    public static func heading(_ anchor: String, in headings: [Heading]) -> Int? { HeadingIndex(headings).find(anchor) }
}

extension Array {
    fileprivate var nonEmpty: Self? { isEmpty ? nil : self }
}

extension FrontMatter {
    /// `aliases` 或 `alias` 里写的别名，可以是列表，也可以是逗号隔开的一行。
    public var aliases: [String] {
        let names = fields.filter { ["aliases", "alias"].contains($0.key.lowercased()) }.flatMap { field -> [String] in
            switch field.value {
            case .list(let items): items
            case .text(let line): line.split { $0 == "," || $0 == "，" }.map(String.init)
            default: []
            }
        }
        return names.map(\.trimmed).filter { !$0.isEmpty }
    }
}
