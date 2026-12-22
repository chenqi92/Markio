import Foundation

/// 链接的目标，拆成路径和标题两段。
struct Target: Equatable {
    /// 站内的已经解码；站外的保持原样，解码会改变网址的意思。
    var path: String
    var anchor: String?
    var isExternal: Bool
    /// 站外的完整地址。
    var url: String

    /// `url` 是去掉 Markdown 转义以后的完整地址。
    init(_ url: String) {
        self.url = url
        isExternal = Self.hasScheme(url)
        let hash = Self.isMail(url) ? nil : url.utf8.firstIndex(of: 35)
        let place = hash.map { url[..<$0] } ?? url[...]
        let rest = hash.map { url[url.utf8.index(after: $0)...] } ?? ""
        if isExternal {
            (path, anchor) = (String(place), rest.isEmpty ? nil : String(rest))
            return
        }
        path = Self.decode(place.utf8.firstIndex(of: 63).map { place[..<$0] } ?? place)
        // `a%3Ab.md` 解码以后像是有协议名，补上 `./` 才不会被当成站外地址。
        if Self.hasScheme(path) { path = "./" + path }
        anchor = rest.isEmpty ? nil : Self.decode(rest)
    }

    init(name: String, anchor: String?) {
        (path, self.anchor, url) = (name, anchor, name)
        isExternal = Self.scheme(name).map { name.dropFirst($0.count).hasPrefix("://") } ?? false
    }

    /// 解出来不是 UTF-8 就保持原样。
    static func decode(_ text: some StringProtocol) -> String {
        guard text.utf8.contains(37) else { return String(text) }
        let source = Array(text.utf8)
        var bytes: [UInt8] = [], at = 0
        while at < source.count {
            if source[at] == 37, at + 2 < source.count, let high = hex(source[at + 1]), let low = hex(source[at + 2]) {
                bytes.append(high << 4 | low)
                at += 3
            } else {
                bytes.append(source[at])
                at += 1
            }
        }
        return String(validating: bytes, as: UTF8.self) ?? String(text)
    }

    private static func hex(_ byte: UInt8) -> UInt8? {
        switch byte {
        case 48...57: byte - 48
        case 65...70: byte - 55
        case 97...102: byte - 87
        default: nil
        }
    }

    /// 有协议名，或者以 `//` 开头：这样的地址不归链接规则管。
    static func hasScheme(_ url: String) -> Bool { url.hasPrefix("//") || scheme(url) != nil }

    /// 协议名。只有一个字母的不算，那多半是 Windows 的盘符。
    static func scheme(_ url: String) -> Substring? {
        guard let colon = url.utf8.firstIndex(of: 58) else { return nil }
        let name = url[..<colon]
        guard name.utf8.count > 1, let first = name.utf8.first, isLetter(UInt16(first)) else { return nil }
        let isName = name.utf8.allSatisfy { isAlphanumeric(UInt16($0)) || $0 == 43 || $0 == 45 || $0 == 46 }
        return isName ? name : nil
    }

    /// 邮箱里的 `#` 是名字的一部分，不是标题。
    private static func isMail(_ url: String) -> Bool { scheme(url)?.lowercased() == "mailto" }

    /// 原文 `from` 到 `to` 里能替换的那一段：站内链接到 `?` 或 `#` 为止，站外链接只去掉 `#` 以后的。
    static func place(in text: Units, _ from: Int, _ to: Int, url: String) -> Range<Int> {
        guard !isMail(url) else { return from..<to }
        let isExternal = hasScheme(url)
        var at = from
        while at < to {
            var (unit, width) = (text.base[at], 1)
            // `\#` 和 `&#35;` 解码后就是 `#`，也是路径的结尾。
            if unit == u("\\"), at + 1 < to, isPunctuation(text.base[at + 1]) {
                (unit, width) = (text.base[at + 1], 2)
            } else if unit == u("&"), let entity = Entity.scan(text, at, to: to) {
                (unit, width) = (entity.text.utf16.first ?? 0, entity.length)
            }
            if unit == u("#") || unit == u("?") && !isExternal { break }
            at += width
        }
        return from..<at
    }
}
