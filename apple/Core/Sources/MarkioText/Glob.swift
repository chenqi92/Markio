/// 只看哪些文件：`*.md, 日记/**, !归档/**`。
///
/// 用逗号隔开，`!` 开头的是不要。`*` 和 `?` 不跨文件夹，`**` 是随便几层。不带斜杠的管每一层，带了就从最外层算起；
/// 对上一个文件夹就是它里面的全部。不分大小写。
public struct Glob: Equatable, Sendable {
    private struct Rule: Equatable, Sendable {
        /// 每一层一段。
        var parts: [[UInt16]]
        /// 写着 `归档/` 的只能是文件夹。
        var isFolder: Bool
    }

    private var wanted: [Rule] = []
    private var unwanted: [Rule] = []

    public init(_ words: String) {
        for word in words.split(whereSeparator: { ",，\n".contains($0) }).map(\.trimmed) where !word.isEmpty {
            let isUnwanted = word.hasPrefix("!") || word.hasPrefix("！")
            let path = (isUnwanted ? String(word.dropFirst()) : word).trimmed
            var parts = path.split(separator: "/").map { Self.small(String($0)) }
            guard !parts.isEmpty else { continue }
            // 只有末尾一个斜杠的也算不带。
            if parts.count == 1, !path.hasPrefix("/") { parts.insert(Self.any, at: 0) }
            let rule = Rule(parts: parts, isFolder: path.hasSuffix("/"))
            if isUnwanted { unwanted.append(rule) } else { wanted.append(rule) }
        }
    }

    /// 什么都没写就是全部。
    public var isEmpty: Bool { wanted.isEmpty && unwanted.isEmpty }

    /// `path` 是从来源的最外层算起的路径，用斜杠隔开。
    public func holds(_ path: String) -> Bool {
        if isEmpty { return true }
        let parts = path.split(separator: "/").map { Self.small(String($0)) }
        func isHeld(_ rule: Rule) -> Bool { Self.matches(rule.parts[...], parts[...], isFolder: rule.isFolder) }
        return (wanted.isEmpty || wanted.contains(where: isHeld)) && !unwanted.contains(where: isHeld)
    }

    private static let any = "**".units

    private static func small(_ text: String) -> [UInt16] { text.utf16.map { LetterCase.small[Int($0)] } }

    /// `rule` 对完了，`path` 还剩几层，对上的就是一个文件夹。
    private static func matches(_ rule: ArraySlice<[UInt16]>, _ path: ArraySlice<[UInt16]>, isFolder: Bool) -> Bool {
        guard let part = rule.first else { return !isFolder || !path.isEmpty }
        if part == any {
            // 末尾的 `**` 是里面的东西，文件夹自己不算。
            if rule.count == 1 { return !path.isEmpty }
            return path.indices.contains { matches(rule.dropFirst(), path[$0...], isFolder: isFolder) }
        }
        guard let name = path.first, matches(part, name) else { return false }
        return matches(rule.dropFirst(), path.dropFirst(), isFolder: isFolder)
    }

    private static func matches(_ part: [UInt16], _ name: [UInt16]) -> Bool {
        var (at, to) = (0, 0)
        /// 最近一个星号后面是哪里，和它吞到了哪里。对不上就让它多吞一个字。
        var star: (at: Int, to: Int)?
        while to < name.count {
            if at < part.count, part[at] == u("*") {
                at += 1
                star = (at, to)
            } else if at < part.count, part[at] == u("?") || part[at] == name[to] {
                // 问号是一个字，占两个位置的也是。
                let isPair = part[at] == u("?") && name[to] & 0xFC00 == 0xD800 && to + 1 < name.count
                (at, to) = (at + 1, to + (isPair ? 2 : 1))
            } else if let last = star {
                star = (last.at, last.to + 1)
                (at, to) = (last.at, last.to + 1)
            } else {
                return false
            }
        }
        return part[at...].allSatisfy { $0 == u("*") }
    }
}
