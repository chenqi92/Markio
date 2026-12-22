import Foundation

/// 属性里一个值的读和写。写出来的必须能被别的 YAML 工具读懂，也必须能被自己读回同样的值。
enum YAMLScalar {
    enum Quote { case none, single, double }

    /// 引号里的内容，和引号后面的位置。没有在 `end` 之前结束时是空的。
    static func unquote(_ text: Units, _ from: Int, to end: Int) -> (text: String, end: Int)? {
        guard from < end else { return nil }
        let quote = text.base[from]
        guard quote == u("'") || quote == u("\"") else { return nil }
        var out: [UInt16] = [], at = from + 1
        while at < end {
            let unit = text.base[at]
            at += 1
            if unit == quote {
                guard quote == u("'"), at < end, text.base[at] == quote else { return (String(units: out), at) }
                out.append(quote)
                at += 1
            } else if unit == u("\\"), quote == u("\"") {
                guard at < end else { return nil }
                let escape = text.base[at]
                at += 1
                let digits = escape == u("x") ? 2 : escape == u("u") ? 4 : escape == u("U") ? 8 : 0
                guard digits > 0 else { out.append(simple[escape] ?? escape); continue }
                guard at + digits <= end, let code = UInt32(text.string(at, at + digits), radix: 16) else { return nil }
                guard let scalar = Unicode.Scalar(code) else { return nil }
                out += String(scalar).utf16
                at += digits
            } else {
                out.append(unit)
            }
        }
        return nil
    }

    private static let simple: [UInt16: UInt16] = [
        u("n"): 10, u("t"): 9, u("r"): 13, u("0"): 0, u("e"): 27, u("a"): 7, u("b"): 8,
    ]

    /// 不带引号的值是什么类型。
    ///
    /// 数字只认写回去还是同一串字的：`1.10`、`007`、`1e3` 都当文字，否则版本号和编号一显示就变样。
    static func typed(_ plain: String) -> FrontMatter.Value {
        switch plain {
        case "true", "True", "TRUE": return .bool(true)
        case "false", "False", "FALSE": return .bool(false)
        case "~", "null", "Null", "NULL": return .raw(plain)
        default:
            let isNumeric = plain.utf8.allSatisfy { isDigit(UInt16($0)) || $0 == 45 || $0 == 46 }
            if isNumeric, let number = Double(plain), write(number) == plain { return .number(number) }
            return .text(plain)
        }
    }

    /// 写一个数字，不用科学记数法。写不了的返回空的。
    static func write(_ number: Double) -> String? {
        guard number.isFinite else { return nil }
        if let whole = Int64(exactly: number) { return String(whole) }
        let short = number.description
        return short.contains("e") ? Decimal(string: short)?.description : short
    }

    /// 写一段文字。能照原来的引号写就照着写，写不了才换。`inList` 是写在 `[…]` 里，多几个字要避开。
    static func write(_ text: String, _ quote: Quote, inList: Bool) -> String {
        switch quote {
        case .none where isPlainSafe(text, inList: inList): return text
        case .single where !text.unicodeScalars.contains(where: isControl):
            return "'" + text.replacingOccurrences(of: "'", with: "''") + "'"
        default: break
        }
        var out = "\""
        for scalar in text.unicodeScalars {
            switch scalar {
            case "\"": out += "\\\""
            case "\\": out += "\\\\"
            case "\n": out += "\\n"
            case "\r": out += "\\r"
            case "\t": out += "\\t"
            case _ where isRisky(scalar):
                let code = String(scalar.value, radix: 16, uppercase: true)
                out += "\\u" + String(repeating: "0", count: 4 - code.count) + code
            default: out.unicodeScalars.append(scalar)
            }
        }
        return out + "\""
    }

    static func isControl(_ scalar: Unicode.Scalar) -> Bool { scalar.value < 32 || (127..<160).contains(scalar.value) }

    /// 控制字符，和有的工具当成换行的几个字。
    private static func isRisky(_ scalar: Unicode.Scalar) -> Bool {
        isControl(scalar) || scalar.value == 0xFEFF || scalar.value == 0x2028 || scalar.value == 0x2029
    }

    /// 不加引号会不会被读成别的东西。
    private static func isPlainSafe(_ text: String, inList: Bool) -> Bool {
        let scalars = Array(text.unicodeScalars)
        guard let first = scalars.first, let last = scalars.last else { return false }
        if first.isWhite || last.isWhite || last == ":" || "-?:,[]{}#&*!|>'\"%@`=".unicodeScalars.contains(first) { return false }
        for (index, scalar) in scalars.enumerated() {
            if isRisky(scalar) || inList && ",[]{}".unicodeScalars.contains(scalar) { return false }
            guard index > 0 else { continue }
            let before = scalars[index - 1]
            if before == ":" && scalar == " " || (before == " " || before == "\t") && scalar == "#" { return false }
        }
        // 看起来像布尔、空值、数字的文字要加引号，不然读回来就变类型了。
        guard case .text = typed(text), Double(text) == nil else { return false }
        return !["yes", "no", "on", "off", "y", "n"].contains(text.lowercased())
    }
}
