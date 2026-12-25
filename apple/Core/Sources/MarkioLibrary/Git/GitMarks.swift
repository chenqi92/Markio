import Foundation

/// 大文件换成的那张条子：真的内容在 LFS 里，仓库里只有它的编号和大小。
enum GitPointer {
    /// 条子上写的大小。不是条子就是空的。
    static func size(_ data: Data) -> Int? {
        guard data.count < 1_024, data.starts(with: "version https://git-lfs.github.com/spec/v1\n".utf8) else { return nil }
        let lines = String(decoding: data, as: UTF8.self).split(separator: "\n")
        guard lines.contains(where: { $0.hasPrefix("oid sha256:") }), let size = lines.first(where: { $0.hasPrefix("size ") }) else { return nil }
        return Int(size.dropFirst(5)).flatMap { $0 >= 0 ? $0 : nil }
    }
}

/// `.gitattributes` 里只看一样：哪些文件要放进 LFS。直接推原文会绕过它。
struct GitMarks: Sendable {
    private var rules: [(rule: Ignoring.Rule, isLFS: Bool)] = []

    init(_ text: String = "") {
        for line in Ignoring.lines(text) {
            let words = Self.words(line.trimmingCharacters(in: .whitespacesAndNewlines))
            guard words.count > 1, !words[0].hasPrefix("#"), !words[0].hasPrefix("[") else { continue }
            // 后写的说了算，`-filter`、`!filter` 是又不要了。
            guard let filter = words.last(where: { ["filter", "-filter", "!filter"].contains($0) || $0.hasPrefix("filter=") }) else { continue }
            if let rule = Ignoring.Rule(words[0]), !rule.isBack { rules.append((rule, filter == "filter=lfs")) }
        }
    }

    /// 名字里有空格的写在双引号里。
    private static func words(_ line: String) -> [String] {
        guard line.hasPrefix("\""), let end = line.dropFirst().firstIndex(of: "\"") else { return line.split { $0 == " " || $0 == "\t" }.map(String.init) }
        return [String(line[line.index(after: line.startIndex)..<end])] + line[line.index(after: end)...].split { $0 == " " || $0 == "\t" }.map(String.init)
    }

    func isLFS(_ path: String) -> Bool {
        if rules.isEmpty { return false }
        let levels = Ignoring.levels(path)
        return rules.last { $0.rule.holds(levels[...]) }?.isLFS ?? false
    }
}
