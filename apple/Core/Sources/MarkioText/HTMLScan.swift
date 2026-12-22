import Foundation

/// 原样写在 Markdown 里的 HTML：只认标签的边界和属性，不建树。
enum HTMLScan {
    // MARK: 块

    private static let blocks: Set<String> = Set(
        """
        address article aside base basefont blockquote body caption center col colgroup dd details dialog dir div dl dt \
        fieldset figcaption figure footer form frame frameset h1 h2 h3 h4 h5 h6 head header hr html iframe legend li link \
        main menu menuitem nav noframes ol optgroup option p param search section summary table tbody td tfoot th thead \
        title tr track ul
        """.split(separator: " ").map(String.init))

    /// CommonMark 的七类 HTML 块。返回是第几类。
    static func blockStart(_ text: Units, _ at: Int, to end: Int, inParagraph: Bool) -> Int? {
        let next = text[at + 1]
        if next == u("?") { return 3 }
        if next == u("!") {
            if text.has("--", at: at + 2) { return 2 }
            if text.has("[cdata[", at: at + 2) { return 5 }
            return isLetter(text[at + 2]) ? 4 : nil
        }
        let isClosing = next == u("/")
        let name = tagName(text, at + (isClosing ? 2 : 1), to: end)
        guard name.end > at + 1 else { return nil }
        let after = name.end < end ? text.base[name.end] : 10
        if !isClosing, isRaw(name.name), isSpace(after) || after == u(">") { return 1 }
        if blocks.contains(name.name), isSpace(after) || after == u(">") || after == u("/") && text[name.end + 1] == u(">") {
            return 6
        }
        // 别的标签要自己占一整行，而且不能打断一段。
        guard !inParagraph, let close = tag(text, at, to: end), text.trim(close, end).0 == end else { return nil }
        return 7
    }

    private static func isRaw(_ name: String) -> Bool {
        name == "script" || name == "pre" || name == "textarea" || name == "style"
    }

    /// 第 `type` 类的块在这一行有没有结束。
    static func closes(_ type: Int, _ text: Units, _ from: Int, to end: Int) -> Bool {
        func has(_ word: StaticString) -> Bool {
            (from..<max(from, end - word.utf8CodeUnitCount + 1)).contains { text.has(word, at: $0) }
        }
        return switch type {
        case 1: has("</script>") || has("</pre>") || has("</textarea>") || has("</style>")
        case 2: has("-->")
        case 3: has("?>")
        case 4: has(">")
        case 5: has("]]>")
        default: false
        }
    }

    // MARK: 行内

    private static func tagName(_ text: Units, _ from: Int, to end: Int) -> (name: String, end: Int) {
        guard from < end, isLetter(text.base[from]) else { return ("", from) }
        var at = from
        while at < end, isAlphanumeric(text.base[at]) || text.base[at] == u("-") { at += 1 }
        return (at - from > 12 ? "" : text.string(from, at).lowercased(), at)
    }

    /// 从 `<` 开始的一个完整的标签，返回 `>` 后面的位置。
    static func tag(_ text: Units, _ at: Int, to end: Int) -> Int? {
        let isClosing = text[at + 1] == u("/")
        let from = at + (isClosing ? 2 : 1)
        var at = tagName(text, from, to: end).end
        guard at > from else { return nil }
        while true {
            let start = at
            while at < end, isSpace(text.base[at]) { at += 1 }
            guard at < end else { return nil }
            if text.base[at] == u(">") { return at + 1 }
            guard !isClosing else { return nil }
            if text.base[at] == u("/") { return at + 1 < end && text.base[at + 1] == u(">") ? at + 2 : nil }
            guard at > start, isLetter(text.base[at]) || text.base[at] == u("_") || text.base[at] == u(":") else { return nil }
            while at < end, isAlphanumeric(text.base[at]) || [u("_"), u(":"), u("."), u("-")].contains(text.base[at]) { at += 1 }
            var value = at
            while value < end, isSpace(text.base[value]) { value += 1 }
            guard value < end, text.base[value] == u("=") else { continue }
            value += 1
            while value < end, isSpace(text.base[value]) { value += 1 }
            guard value < end else { return nil }
            let quote = text.base[value]
            if quote == u("\"") || quote == u("'") {
                guard let close = text.first(quote, from: value + 1, to: end) else { return nil }
                at = close + 1
            } else {
                at = value
                while at < end, !isSpace(text.base[at]), !"\"'=<>`".utf16.contains(text.base[at]) { at += 1 }
                guard at > value else { return nil }
            }
        }
    }

    // MARK: 看得见的字和链接

    /// 一个标签，属性的位置按整段算。
    struct Tag {
        var name: String
        var isClosing: Bool
        var from: Int
        var to: Int
    }

    /// 这些标签里面是别的语言，或者内容不该显示，连同内容一起略过。
    private static let opaque: Set<String> = [
        "script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes", "noscript", "template", "plaintext",
    ]

    /// 断行的标签，取纯文字时换成空白，免得前后两个词连起来。
    private static let breaking: Set<String> = Set(
        """
        br p div li tr td th h1 h2 h3 h4 h5 h6 blockquote summary section article table ul ol dl dt dd hr pre figcaption
        """.split(separator: " ").map(String.init))

    /// 从头到尾看一遍，分别给出文字和标签。注释、声明、脚本的内容都不给。
    static func walk(_ text: Units, _ from: Int, _ end: Int, words: (Int, Int) -> Void = { _, _ in }, tag: (Tag) -> Void) {
        var at = from
        while at < end {
            guard text.base[at] == u("<") else {
                let next = text.first(u("<"), from: at, to: end) ?? end
                words(at, next)
                at = next
                continue
            }
            if text.has("<!--", at: at) {
                at = comment(text, at, to: end)
                continue
            }
            if text[at + 1] == u("!") || text[at + 1] == u("?") {
                at = text.first(u(">"), from: at, to: end).map { $0 + 1 } ?? end
                continue
            }
            let isClosing = text[at + 1] == u("/")
            let name = tagName(text, at + (isClosing ? 2 : 1), to: end)
            guard name.end > at + (isClosing ? 2 : 1) else {
                words(at, at + 1)
                at += 1
                continue
            }
            guard let close = tagEnd(text, name.end, to: end) else { return }
            tag(Tag(name: name.name, isClosing: isClosing, from: at, to: close))
            at = close
            if !isClosing, opaque.contains(name.name) { at = closing(name.name, text, at, to: end) }
        }
    }

    private static func comment(_ text: Units, _ at: Int, to end: Int) -> Int {
        if text[at + 4] == u(">") { return at + 5 }
        if text.has("->", at: at + 4) { return at + 6 }
        return (at + 4..<max(at + 4, end - 2)).first { text.has("-->", at: $0) }.map { $0 + 3 } ?? end
    }

    /// 标签到哪个 `>` 为止，引号里的不算。
    private static func tagEnd(_ text: Units, _ from: Int, to end: Int) -> Int? {
        var quote: UInt16 = 0, isValue = false
        for at in from..<end {
            let unit = text.base[at]
            if quote != 0 {
                if unit == quote { quote = 0 }
            } else if unit == u(">") {
                return at + 1
            } else if isValue, unit == u("\"") || unit == u("'") {
                quote = unit
            }
            isValue = unit == u("=") || isValue && isSpace(unit)
        }
        return nil
    }

    private static func closing(_ name: String, _ text: Units, _ from: Int, to end: Int) -> Int {
        var at = from
        while let sign = text.first(u("<"), from: at, to: end) {
            if text[sign + 1] == u("/"), tagName(text, sign + 2, to: end).name == name { return sign }
            at = sign + 1
        }
        return end
    }

    /// 属性的值在哪里，不含引号。重复的以第一个为准。
    static func attribute(_ name: String, of tag: Tag, in text: Units) -> (from: Int, to: Int)? {
        var at = tag.from + 1
        while at < tag.to, isAlphanumeric(text.base[at]) || text.base[at] == u("-") { at += 1 }
        while at < tag.to {
            let unit = text.base[at]
            if isSpace(unit) || unit == u("/") || unit == u(">") { at += 1; continue }
            let from = at
            at += 1
            while at < tag.to, !isSpace(text.base[at]), text.base[at] != u("="), text.base[at] != u("/"), text.base[at] != u(">") { at += 1 }
            let isFound = text.string(from, at).lowercased() == name
            var value = at
            while value < tag.to, isSpace(text.base[value]) { value += 1 }
            guard text[value] == u("="), value < tag.to else {
                if isFound { return (at, at) }
                continue
            }
            value += 1
            while value < tag.to, isSpace(text.base[value]) { value += 1 }
            let quote = text[value]
            if quote == u("\"") || quote == u("'") {
                let close = text.first(quote, from: value + 1, to: tag.to) ?? tag.to
                if isFound { return (value + 1, close) }
                at = close + 1
            } else {
                at = value
                while at < tag.to, !isSpace(text.base[at]), text.base[at] != u(">") { at += 1 }
                if isFound { return (value, at) }
            }
        }
        return nil
    }

    /// 去掉标签以后看得见的文字，给搜索用。
    static func words(_ text: Units, _ from: Int, _ to: Int) -> String {
        var out = ""
        walk(text, from, to) { out += Entity.decode(text, $0, $1) } tag: { if breaking.contains($0.name) { out += " " } }
        return out.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }

    /// 直接写的 `<a href>` 和 `<img src>` 也是链接：改名时不跟着改，图就断了。位置按 `text` 算。
    static func links(_ text: Units, _ from: Int, _ to: Int, found: (Link) -> Void) {
        walk(text, from, to) { tag in
            guard !tag.isClosing, tag.name == "a" || tag.name == "img" else { return }
            let isImage = tag.name == "img"
            guard let value = attribute(isImage ? "src" : "href", of: tag, in: text) else { return }
            let (from, to) = text.trim(value.from, value.to)
            guard from < to else { return }
            let url = Entity.decode(text, from, to)
            let target = Target(url)
            let alt = attribute("alt", of: tag, in: text).map { Entity.decode(text, $0.from, $0.to) }
            found(
                Link(
                    kind: isImage ? .image : .markdown, target: target.path, anchor: target.anchor,
                    label: alt.flatMap { $0.trimmed.isEmpty ? nil : $0 }, range: tag.from..<tag.to,
                    targetRange: Target.place(in: text, from, to, url: url), isExternal: target.isExternal))
        }
    }
}
