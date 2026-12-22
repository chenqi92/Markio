import Foundation

/// 正文里的 `#标签`。只在普通文字里找，代码、公式、网址、转义过的井号在语法树里是别的节点。
enum Tags {
    /// 在 `from` 到 `to` 这段普通文字里找，前一个字到这一段外面去看。
    static func scan(_ text: Units, _ from: Int, _ to: Int, found: (Range<Int>) -> Void) {
        var at = from
        while let hash = text.first(u("#"), from: at, to: to) {
            at = hash + 1
            guard mayStart(text, hash) else { continue }
            let end = nameEnd(text, hash + 1, to)
            guard isName(text, hash + 1, end) else { continue }
            found(hash..<end)
            at = end
        }
    }

    /// 属性里写的标签：去掉可能带着的井号和多余的斜杠。
    static func normalize(_ text: String) -> String? {
        let name = text.trimmed.drop { $0 == "#" }
        let clean = name.trimmingCharacters(in: CharacterSet(charactersIn: "/")).trimmed
        return clean.isEmpty ? nil : clean
    }

    /// 前面得是空白、标点或行首。跟在字、数字、`/`、`=`、`&` 后面的井号多半是网址锚点、颜色、
    /// 编号，`{#…}` 是别的软件给标题指定锚点的写法。
    private static func mayStart(_ text: Units, _ hash: Int) -> Bool {
        guard hash > 0 else { return true }
        let last = text.base[hash - 1]
        if isPunctuation(last) {
            // `==#标签==` 是高亮里的标签，单个等号是 `color=#…`。
            if last == u("=") { return hash > 1 && text.base[hash - 2] == u("=") }
            return "([<>\"',;:!|*_~`)]}".utf16.contains(last)
        }
        let scalar = text.scalar(before: hash).0
        return !scalar.isAlphabetOrNumber && !scalar.isMark
    }

    private static func nameEnd(_ text: Units, _ from: Int, _ to: Int) -> Int {
        var at = from, isAfterSlash = true
        while at < to {
            let (scalar, width) = text.scalar(at: at)
            let isSlash = scalar == "/"
            guard isSlash ? !isAfterSlash : scalar == "_" || scalar == "-" || scalar.isAlphabetOrNumber || scalar.isMark else { break }
            isAfterSlash = isSlash
            at += width
        }
        while at > from, text.base[at - 1] == u("/") || text.base[at - 1] == u("-") { at -= 1 }
        return at
    }

    /// 以数字开头的是编号，`#fff`、`#ff8800` 是颜色，`#___` 是留着填的空。
    private static func isName(_ text: Units, _ from: Int, _ end: Int) -> Bool {
        guard from < end, !text.scalar(at: from).0.isNumeric else { return false }
        var at = from, hasLetter = false, isHex = true
        while at < end {
            let (scalar, width) = text.scalar(at: at)
            hasLetter = hasLetter || scalar.isAlphabet
            isHex = isHex && scalar.isASCII && scalar.properties.isASCIIHexDigit
            at += width
        }
        return hasLetter && !(isHex && [3, 4, 6, 8].contains(end - from))
    }
}
