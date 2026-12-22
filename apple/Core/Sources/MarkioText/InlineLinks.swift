import Foundation

/// 各种写法的链接。
extension InlineParser {
    // MARK: 方括号

    mutating func openBracket(isImage: Bool) {
        if !brackets.isEmpty { brackets[brackets.count - 1].hasInner = true }
        let start = at
        at += isImage ? 2 : 1
        brackets.append(Bracket(isImage: isImage, start: start, from: at, signs: signs.count))
    }

    private mutating func dropBracket() {
        brackets.removeLast()
        deadBrackets = min(deadBrackets, brackets.count)
    }

    mutating func closeBracket() {
        let close = at
        at += 1
        guard let open = brackets.last else { return }
        // 链接里不能再套链接。
        if !open.isImage, brackets.count <= deadBrackets { return dropBracket() }
        if let place = destination() {
            let url = Entity.unescape(text, place.from, place.to)
            let range = Target.place(in: text, place.from, place.to, url: url)
            at = place.end
            return addLink(open, close, LinkNode(kind: open.isImage ? .image : .markdown, target: Target(url), place: origin(range)))
        }
        // `[文字][名字]`、`[名字][]`、`[名字]`。
        var key = "", end = at
        if let label = LinkScan.label(text, at) {
            key = LinkScan.key(text, at + 1, label - 1)
            end = label
        }
        if key.isEmpty, !open.hasInner { key = LinkScan.key(text, open.from, close) }
        if !key.isEmpty, let target = link(named: key) {
            at = end
            return addLink(open, close, LinkNode(kind: open.isImage ? .image : .markdown, target: target, definition: key))
        }
        if !open.hasInner, !open.isImage, text[open.from] == u("^"), close > open.from + 1 {
            let name = LinkScan.key(text, open.from + 1, close)
            chunk.asked.insert("^" + name)
            if names.notes.contains(name) {
                pieces.removeAll { $0.start > open.start }
                entities.removeAll { $0.start > open.start }
                forgetSigns(from: open.signs)
                pieces.append(Piece(kind: .footnoteMark, start: open.start, end: at, from: chunk.names.count, to: 0))
                chunk.names.append(text.string(open.from + 1, close))
            }
        }
        dropBracket()
    }

    private mutating func link(named key: String) -> Target? {
        chunk.asked.insert(key)
        return names.links[key]
    }

    /// `(目标 "标题")`，从 `(` 开始。
    private func destination() -> (from: Int, to: Int, end: Int)? {
        guard text[at] == u("(") else { return nil }
        guard let place = LinkScan.destination(text, LinkScan.skipSpaces(text, at + 1)) else { return nil }
        var end = LinkScan.skipSpaces(text, place.end)
        if end > place.end, let title = LinkScan.title(text, end) { end = LinkScan.skipSpaces(text, title) }
        guard text[end] == u(")") else { return nil }
        let (from, to) = text.trim(place.from, place.to)
        return (from, to, end + 1)
    }

    private mutating func addLink(_ open: Bracket, _ close: Int, _ link: LinkNode) {
        marks.append(Mark(kind: .link, start: open.start, from: open.from, to: close, end: at, link: chunk.links.count))
        chunk.links.append(link)
        dropBracket()
        pairSigns(from: open.signs)
        forgetSigns(from: open.signs)
        if !open.isImage { deadBrackets = brackets.count }
    }

    private mutating func forgetSigns(from bottom: Int) {
        while lastSign >= bottom { lastSign = signs[lastSign].before }
        if lastSign >= 0 { signs[lastSign].after = -1 }
        signs.removeLast(signs.count - bottom)
    }

    private mutating func addLeaf(_ link: LinkNode, _ start: Int, words: (Int, Int)? = nil) {
        // 裸网址显示出来的就是地址自己，里面不再认别的。
        pieces.append(Piece(kind: .link, start: start, end: at, from: words?.0 ?? 0, to: words?.1 ?? 0, link: chunk.links.count))
        chunk.links.append(link)
    }

    // MARK: 双链

    /// `[[目标#标题|显示]]`。跨行的、目标和标题都空着的，不是双链。
    mutating func wiki(isEmbed: Bool) -> Bool {
        let start = at, from = at + (isEmbed ? 3 : 2)
        var end = from, bar: Int?
        while end < text.count, end - from <= 2000 {
            let unit = text.base[end]
            if unit == u("]") || unit == u("[") || unit == 10 { break }
            if unit == u("|"), bar == nil { bar = end }
            if unit == u("\\"), isPunctuation(text[end + 1]) {
                if text[end + 1] == u("|"), bar == nil { bar = end + 1 }
                end += 1
            }
            end += 1
        }
        guard text[end] == u("]"), text[end + 1] == u("]") else { return false }
        var stop = bar ?? end
        if bar != nil, stop > from, text.base[stop - 1] == u("\\") { stop -= 1 }
        let hash = text.first(u("#"), from: from, to: stop)
        let (nameFrom, nameTo) = text.trimWhite(from, hash ?? stop)
        let (anchorFrom, anchorTo) = hash.map { text.trimWhite($0 + 1, stop) } ?? (stop, stop)
        guard nameFrom < nameTo || anchorFrom < anchorTo else { return false }
        let place = nameFrom < nameTo ? nameFrom..<nameTo : from..<from
        var label = bar.map { bar in let (from, to) = text.trimWhite(bar + 1, end); return text.string(from, to) }
        if label?.contains("\\|") == true { label = label?.replacingOccurrences(of: "\\|", with: "|") }
        at = end + 2
        let target = Target(
            name: text.string(nameFrom, nameTo), anchor: anchorFrom < anchorTo ? text.string(anchorFrom, anchorTo) : nil)
        addLeaf(
            LinkNode(kind: isEmbed ? .embed : .wiki, target: target, label: label?.isEmpty == true ? nil : label, place: origin(place)),
            start)
        deadBrackets = brackets.count
        return true
    }

    // MARK: 尖括号

    /// `<https://…>`、`<a@b.com>`、HTML 标签和注释。
    mutating func angle() -> Bool {
        let start = at
        if let (close, isMail) = address(start + 1) {
            at = close + 1
            let url = (isMail ? "mailto:" : "") + Entity.unescape(text, start + 1, close)
            let place = Target.place(in: text, start + 1, close, url: url)
            addLeaf(LinkNode(kind: .auto, target: Target(url), place: origin(place)), start, words: (start + 1, close))
            return true
        }
        guard let end = markup(start) else { return false }
        at = end
        pieces.append(Piece(kind: .htmlSpan, start: start, end: end, from: start, to: end))
        return true
    }

    private func address(_ from: Int) -> (close: Int, isMail: Bool)? {
        guard isAlphanumeric(text[from]) || isPunctuation(text[from]) else { return nil }
        var end = from
        while end < text.count, text.base[end] > 32, text.base[end] != u("<"), text.base[end] != u(">") { end += 1 }
        guard text[end] == u(">") else { return nil }
        if let colon = text.first(u(":"), from: from, to: min(end, from + 33)), colon - from >= 2, isLetter(text.base[from]) {
            let isScheme = (from..<colon).allSatisfy {
                isAlphanumeric(text.base[$0]) || [u("+"), u("-"), u(".")].contains(text.base[$0])
            }
            if isScheme { return (end, false) }
        }
        guard let sign = text.first(u("@"), from: from, to: end), sign > from else { return nil }
        let isName = (from..<sign).allSatisfy {
            isAlphanumeric(text.base[$0]) || ".!#$%&'*+/=?^_`{|}~-".utf16.contains(text.base[$0])
        }
        let hosts = text.string(sign + 1, end).split(separator: ".", omittingEmptySubsequences: false)
        let isHost = hosts.allSatisfy { part in
            !part.isEmpty && part.utf8.count <= 63 && part.first != "-" && part.last != "-"
                && part.utf8.allSatisfy { isAlphanumeric(UInt16($0)) || $0 == 45 }
        }
        return isName && isHost ? (end, true) : nil
    }

    private mutating func markup(_ start: Int) -> Int? {
        switch text[start + 1] {
        case u("?"): return find("?>", from: start + 2, kind: u("?"))
        case u("!"):
            if text.has("--", at: start + 2) {
                if text[start + 4] == u(">") { return start + 5 }
                if text.has("->", at: start + 4) { return start + 6 }
                return find("-->", from: start + 4, kind: u("-"))
            }
            if text.has("[cdata[", at: start + 2) { return find("]]>", from: start + 9, kind: u("[")) }
            return isLetter(text[start + 2]) ? find(">", from: start + 3, kind: u("!")) : nil
        default: return HTMLScan.tag(text, start, to: text.count)
        }
    }

    /// 没有结尾的只找一次，一长串没写完的注释不会越来越慢。
    private mutating func find(_ close: StaticString, from: Int, kind: UInt16) -> Int? {
        guard !unclosed.contains(kind) else { return nil }
        var at = from
        while at < text.count {
            if text.has(close, at: at) { return at + close.utf8CodeUnitCount }
            at += 1
        }
        unclosed.insert(kind)
        return nil
    }

    // MARK: 裸网址

    /// 停在 `:` 或 `w` 上，看看是不是网址。
    mutating func bareLink() -> Bool {
        guard brackets.isEmpty else { return false }
        var start = at
        if text.base[at] == u(":") {
            guard text[at + 1] == u("/"), text[at + 2] == u("/") else { return false }
            let floor = max(pieces.last?.end ?? 0, entities.last?.end ?? 0)
            while start > floor, at - start < 6, isLetter(text.base[start - 1]) { start -= 1 }
        } else {
            guard text.has("www.", at: at), text.base[at] == u("w") else { return false }
            if at > 0, !isSpace(text.base[at - 1]), !"*_~([".utf16.contains(text.base[at - 1]) { return false }
        }
        guard var length = BareLink.length(text, start) else { return false }
        if length > 2, text.base[start + length - 1] == u("="), text.base[start + length - 2] == u("="), isInHighlight {
            length -= 2
        }
        guard BareLink.hasHost(text, start, start + length) else { return false }
        at = start + length
        let shown = text.string(start, at)
        let url = text.base[start] == u("w") || text.base[start] == u("W") ? "http://" + shown : shown
        let place = Target.place(in: text, start, at, url: url)
        addLeaf(LinkNode(kind: .auto, target: Target(url), place: origin(place)), start, words: (start, at))
        return true
    }

    /// `==见 https://a.com==`：结尾的等号是高亮的，不是网址的。
    private var isInHighlight: Bool {
        var at = lastSign
        while at >= 0 {
            if signs[at].unit == u("=") { return signs[at].canOpen }
            at = signs[at].before
        }
        return false
    }
}

/// 裸网址到哪里为止。
enum BareLink {
    /// 从网址开头算起的长度，一个字都不剩时是空的。
    ///
    /// 遇到汉字、假名、韩文或中文标点就结束：网址本来只有 ASCII，中文后面又不打空格，不停下来
    /// 会把整句话都算进去。只有域名本身就是中文时例外，那时到中文标点才结束。
    static func length(_ text: Units, _ start: Int) -> Int? {
        let heads: [StaticString] = ["https://", "http://", "ftp://", "www."]
        guard let head = heads.first(where: { text.has($0, at: start) })?.utf8CodeUnitCount else { return nil }
        func isNative(_ scalar: Unicode.Scalar) -> Bool {
            scalar.isHanOrKana || scalar.isHangul || scalar.isFullwidthAlphanumeric
        }
        var end = start + head
        let isNativeHost = isNative(text.scalar(at: end).0)
        while end < text.count {
            let unit = text.base[end]
            if unit < 128 {
                if isSpace(unit) || unit == u("<") { break }
                end += 1
                continue
            }
            let (scalar, width) = text.scalar(at: end)
            if scalar.isWhite || scalar.isCJKPunctuation || !isNativeHost && isNative(scalar) { break }
            end += width
        }
        end = trimTail(text, start, end)
        return end > start + head ? end - start : nil
    }

    /// 结尾的标点不算网址：句末标点去掉，多出来的右括号去掉，像 `&amp;` 这样的整个去掉。
    private static func trimTail(_ text: Units, _ start: Int, _ end: Int) -> Int {
        var end = end, open = 0, closed = 0
        for at in start..<end {
            if text.base[at] == u("(") { open += 1 } else if text.base[at] == u(")") { closed += 1 }
        }
        while end > start {
            switch text.base[end - 1] {
            case u("?"), u("!"), u("."), u(","), u(":"), u("*"), u("_"), u("~"), u("'"), u("\""): end -= 1
            case u(")") where closed > open: (closed, end) = (closed - 1, end - 1)
            case u(";"):
                var name = end - 1
                while name > start, isAlphanumeric(text.base[name - 1]) { name -= 1 }
                end = name < end - 1 && name > start && text.base[name - 1] == u("&") ? name - 1 : end - 1
            default: return end
            }
        }
        return end
    }

    /// 域名的样子对不对：开头不是标点，最后两段没有下划线，`www.` 后面还要有一个点。
    static func hasHost(_ text: Units, _ start: Int, _ end: Int) -> Bool {
        let isWWW = lower(text.base[start]) == u("w")
        guard let slash = isWWW ? start + 3 : text.first(u(":"), from: start, to: end).map({ $0 + 2 }) else { return false }
        var at = slash + 1
        guard at < end, !text.scalar(at: at).0.isSign else { return false }
        var dots = 0, bars = 0, lastBars = 0
        while at < end {
            let (scalar, width) = text.scalar(at: at)
            if scalar == "." {
                (lastBars, bars, dots) = (bars, 0, dots + 1)
            } else if scalar == "_" {
                bars += 1
            } else if scalar.isSign, scalar != "-" {
                break
            }
            at += width
        }
        return dots > 10 || bars == 0 && lastBars == 0 && (dots > 0 || !isWWW)
    }

    /// 从 `@` 往两边找出一个邮箱。
    static func mail(_ text: Units, _ sign: Int, from: Int, to: Int) -> Range<Int>? {
        var start = sign, end = sign + 1, dots = 0
        while start > from, isAlphanumeric(text.base[start - 1]) || ".+-_".utf16.contains(text.base[start - 1]) { start -= 1 }
        guard start < sign else { return nil }
        guard end < to, isAlphanumeric(text.base[end]) else { return nil }
        let head = start - 7
        if head >= from, text.has("mailto:", at: head), head == 0 || !isAlphanumeric(text.base[head - 1]) { start = head }
        while end < to {
            let unit = text.base[end]
            if unit == u("@") { return nil }
            if unit == u("."), end + 1 < to, isAlphanumeric(text.base[end + 1]) {
                dots += 1
            } else if !isAlphanumeric(unit), unit != u("-"), unit != u("_") {
                break
            }
            end += 1
        }
        guard dots > 0, isLetter(text.base[end - 1]) else { return nil }
        return start..<end
    }
}
