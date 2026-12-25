import Foundation

/// 来源里的相对路径：`/` 隔开，开头没有斜杠。两种拼法的重音字母按同一个算，`String` 本来就这么比。
package enum Paths {
    package static func isDoc(_ path: String) -> Bool { docs.contains(ext(path).lowercased()) }

    static let docs: Set<String> = ["md", "markdown", "mkd", "mdown"]

    package static func name(_ path: String) -> String { path.utf8.lastIndex(of: slash).map { String(path[path.utf8.index(after: $0)...]) } ?? path }

    package static func folder(_ path: String) -> String { path.utf8.lastIndex(of: slash).map { String(path[..<$0]) } ?? "" }

    private static let slash = UInt8(ascii: "/")

    static func join(_ folder: String, _ name: String) -> String { folder.isEmpty ? name : folder + "/" + name }

    /// 不带点。
    static func ext(_ path: String) -> String {
        let name = path.utf8.lastIndex(of: slash).map { path.utf8[path.utf8.index(after: $0)...] } ?? path.utf8[...]
        guard let dot = name.lastIndex(of: UInt8(ascii: ".")), dot > name.startIndex else { return "" }
        return String(name[name.index(after: dot)...]) ?? ""
    }

    package static func stem(_ path: String) -> String {
        let (name, ext) = (name(path), ext(path))
        return ext.isEmpty ? name : String(name.dropLast(ext.count + 1))
    }

    /// 是不是正经的相对路径。点开头的归系统和同步用，不许碰。
    package static func isSound(_ path: String) -> Bool {
        if path.isEmpty { return false }
        return path.split(separator: "/", omittingEmptySubsequences: false).allSatisfy { part in
            !part.isEmpty && !Skipped.hides(String(part)) && part.utf8.count <= 255 && !part.unicodeScalars.contains { $0.value < 32 || $0.value == 127 }
        }
    }

    package static func check(_ path: String) throws(Trouble) -> String {
        let parts = path.split(separator: "/", omittingEmptySubsequences: false)
        let isSound = parts.allSatisfy { part in
            !part.isEmpty && !part.hasPrefix(".") && part.utf8.count <= 255 && !part.unicodeScalars.contains { $0.value < 32 || $0.value == 127 }
        }
        guard isSound, !path.isEmpty else { throw Trouble(.invalidName, "“\(path)”不能当文件名") }
        return path
    }

    /// 文件名最长 255 个字节，编号和扩展名要占掉一些。
    static let longest = 240

    /// 用户起的名字变成哪里都放得下的文件名。
    static func clean(_ name: String) -> String {
        var out = String(String.UnicodeScalarView(name.unicodeScalars.map { scalar in
            scalar.value < 32 || scalar.value == 127 || #"/\:*?"<>|"#.unicodeScalars.contains(scalar) ? " " : scalar
        }))
        out = out.split(separator: " ").joined(separator: " ")
        while out.hasPrefix(".") { out.removeFirst() }
        while out.utf8.count > longest { out.removeLast() }
        return out.trimmingCharacters(in: .whitespaces)
    }

    /// 新建以后一直没起名字的。
    static func isUnnamed(_ path: String) -> Bool {
        let stem = stem(path)
        return stem == unnamed || stem.hasPrefix(unnamed + " ") && stem.dropFirst(unnamed.count + 1).allSatisfy { $0.isASCII && $0.isNumber }
    }

    static let unnamed = "未命名"

    /// `茶.md`、`茶 2.md`、`茶 3.md`……
    static func numbered(_ path: String) -> some Sequence<String> {
        let (ext, stem) = (ext(path), stem(path))
        let end = ext.isEmpty ? "" : "." + ext
        return (1...).lazy.map { $0 == 1 ? path : join(folder(path), "\(stem) \($0)\(end)") }
    }
}

// MARK: 冲突副本

extension Library {
    /// 合不上时另一份的名字，不带文件夹和扩展名：`原名（冲突 设备名 2026-12-22 1405）`。
    public static func clashName(for path: String, device: String, date: Date = .now) -> String {
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.dateFormat = "yyyy-MM-dd HHmm"
        var label = Paths.clean(String(device.filter { !"（）".contains($0) }))
        while label.utf8.count > 48 { label.removeLast() }
        // 副本自己又冲突时，不要一层套一层。
        var stem = Paths.stem(clashOriginal(of: path) ?? path)
        let mark = "（冲突 \(label.isEmpty ? "另一台设备" : label) \(format.string(from: date))）"
        while stem.utf8.count + mark.utf8.count > Paths.longest { stem.removeLast() }
        return stem + mark
    }

    /// 冲突副本是从哪一篇分出来的。不是副本就是空的。只看名字，这样别的设备同步过去也认得。
    static func clashOriginal(of path: String) -> String? {
        let stem = Paths.stem(path)
        // 几万个名字都要问一遍，先看最后一个字，多数到这里就知道不是了。
        guard stem.last(where: { $0 != " " && !$0.isNumber }) == "）", let mark = stem.range(of: "（冲突 ", options: .backwards), mark.lowerBound > stem.startIndex,
              let end = stem.range(of: "）", options: .backwards), mark.upperBound <= end.lowerBound,
              stem[end.upperBound...].allSatisfy({ $0 == " " || $0.isNumber })
        else { return nil }
        let ext = Paths.ext(path)
        return Paths.join(Paths.folder(path), stem[..<mark.lowerBound] + (ext.isEmpty ? "" : "." + ext))
    }
}
