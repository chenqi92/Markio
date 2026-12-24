import Foundation

/// 写 `u("*")` 比写 42 好认。
@inline(__always) func u(_ scalar: Unicode.Scalar) -> UInt16 { UInt16(truncatingIfNeeded: scalar.value) }

/// 一段 UTF-16 文字。越过末尾读到 0，不用处处先看长度。
struct Units {
    let base: UnsafePointer<UInt16>
    let count: Int

    init(_ base: UnsafePointer<UInt16>, count: Int) { (self.base, self.count) = (base, count) }

    @inline(__always) subscript(at: Int) -> UInt16 { at < count ? base[at] : 0 }

    func string(_ from: Int, _ to: Int) -> String {
        from < to ? String(decoding: UnsafeBufferPointer(start: base + from, count: to - from), as: UTF16.self) : ""
    }

    /// 从 `at` 开始的一个字。落单的半个字算作 U+FFFD。
    func scalar(at: Int) -> (Unicode.Scalar, width: Int) {
        let first = self[at]
        guard first & 0xF800 == 0xD800 else { return (Unicode.Scalar(first) ?? "\0", 1) }
        let second = self[at + 1]
        guard first < 0xDC00, second & 0xFC00 == 0xDC00 else { return ("\u{FFFD}", 1) }
        let value = 0x10000 + (UInt32(first & 0x3FF) << 10 | UInt32(second & 0x3FF))
        return (Unicode.Scalar(value) ?? "\u{FFFD}", 2)
    }

    /// 到 `at` 为止的一个字，`at` 要大于 0。
    func scalar(before at: Int) -> (Unicode.Scalar, width: Int) {
        let last = self[at - 1]
        guard last & 0xF800 == 0xD800 else { return (Unicode.Scalar(last) ?? "\0", 1) }
        guard last >= 0xDC00, at > 1, base[at - 2] & 0xFC00 == 0xD800 else { return ("\u{FFFD}", 1) }
        return scalar(at: at - 2)
    }

    /// 从 `at` 开始是不是 `word`，不分大小写。`word` 只能是小写的 ASCII。
    func has(_ word: StaticString, at: Int) -> Bool {
        guard at + word.utf8CodeUnitCount <= count else { return false }
        for index in 0..<word.utf8CodeUnitCount where lower(base[at + index]) != UInt16(word.utf8Start[index]) { return false }
        return true
    }

    func run(of unit: UInt16, at: Int) -> Int {
        var end = at
        while end < count, base[end] == unit { end += 1 }
        return end - at
    }

    /// 跳过空格和制表符。
    func skipBlanks(_ at: Int, to end: Int) -> Int {
        var at = at
        while at < end, isBlank(base[at]) { at += 1 }
        return at
    }

    /// 去掉两头的空白。
    func trim(_ from: Int, _ to: Int) -> (Int, Int) {
        var (from, to) = (from, to)
        while from < to, isSpace(base[from]) { from += 1 }
        while to > from, isSpace(base[to - 1]) { to -= 1 }
        return (from, to)
    }

    /// 去掉两头的空白，全角空格这些也算。
    func trimWhite(_ from: Int, _ to: Int) -> (Int, Int) {
        var (from, to) = (from, to)
        while from < to, scalar(at: from).0.isWhite { from += 1 }
        while to > from, scalar(before: to).0.isWhite { to -= 1 }
        return (from, to)
    }

    func isWhite(_ from: Int, _ to: Int) -> Bool { let (from, to) = trimWhite(from, to); return from == to }

    func first(_ unit: UInt16, from: Int, to end: Int) -> Int? {
        var at = from
        while at < end { if base[at] == unit { return at }; at += 1 }
        return nil
    }

    /// 换行符照这一篇原来的写法。
    var newline: String {
        guard let first = first(10, from: 0, to: count) else { return first(13, from: 0, to: count) == nil ? "\n" : "\r" }
        return first > 0 && base[first - 1] == 13 ? "\r\n" : "\n"
    }
}

extension String {
    /// 数组版的 UTF-16，解析、查找都在它上面做。
    package var units: [UInt16] { units(spare: 0) }

    /// 自己拆比 `Array(utf16)` 快好几倍，几十兆的文件差得出来。`spare` 是后面多留多少地方。
    func units(spare: Int) -> [UInt16] {
        let units = utf8.withContiguousStorageIfAvailable { bytes in
            [UInt16](unsafeUninitializedCapacity: bytes.count + spare) { out, count in
                if let from = bytes.baseAddress, let to = out.baseAddress { count = Self.widen(from, bytes.count, to) }
            }
        }
        guard units == nil else { return units! }
        var slow = Array(utf16)
        slow.reserveCapacity(slow.count + spare)
        return slow
    }

    /// 字节一定是对的：`String` 里存不进坏的 UTF-8。
    private static func widen(_ from: UnsafePointer<UInt8>, _ count: Int, _ to: UnsafeMutablePointer<UInt16>) -> Int {
        var (at, end) = (0, 0)
        func rest(_ step: Int) -> UInt32 { UInt32(from[at + step] & 0x3F) }
        while at < count {
            // 连着八个都是 ASCII 的一次放进去。
            while at + 8 <= count, UnsafeRawPointer(from + at).loadUnaligned(as: UInt64.self) & 0x8080_8080_8080_8080 == 0 {
                for step in 0..<8 { to[end + step] = UInt16(from[at + step]) }
                (at, end) = (at + 8, end + 8)
            }
            guard at < count else { break }
            let byte = UInt32(from[at])
            if byte < 0x80 {
                to[end] = UInt16(byte)
                at += 1
            } else if byte < 0xE0 {
                to[end] = UInt16(byte & 0x1F) << 6 | UInt16(rest(1))
                at += 2
            } else if byte < 0xF0 {
                to[end] = UInt16(truncatingIfNeeded: (byte & 0x0F) << 12 | rest(1) << 6 | rest(2))
                at += 3
            } else {
                let value = (byte & 0x07) << 18 | rest(1) << 12 | rest(2) << 6 | rest(3) - 0x10000
                (to[end], to[end + 1]) = (0xD800 | UInt16(value >> 10), 0xDC00 | UInt16(value & 0x3FF))
                (at, end) = (at + 4, end + 1)
            }
            end += 1
        }
        return end
    }

    init(units: some Collection<UInt16>) { self.init(decoding: units, as: UTF16.self) }

    /// 不管是哪种换行，都写成 `\n`。
    var evenLines: String { replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n") }
}

extension StringProtocol {
    /// 去掉两头的空白。零宽字符不算空白，去掉就和原文对不上了。
    var trimmed: String {
        let scalars = unicodeScalars
        guard let first = scalars.firstIndex(where: { !$0.isWhite }), let last = scalars.lastIndex(where: { !$0.isWhite }) else { return "" }
        return String(String.UnicodeScalarView(scalars[first...last]))
    }
}

// MARK: ASCII

@inline(__always) func isBlank(_ c: UInt16) -> Bool { c == 32 || c == 9 }
@inline(__always) func isNewline(_ c: UInt16) -> Bool { c == 10 || c == 13 }
/// ASCII 的空白，含换行。
@inline(__always) func isSpace(_ c: UInt16) -> Bool { c == 32 || (c >= 9 && c <= 13) }
@inline(__always) func isDigit(_ c: UInt16) -> Bool { c >= 48 && c <= 57 }
@inline(__always) func lower(_ c: UInt16) -> UInt16 { c >= 65 && c <= 90 ? c + 32 : c }
@inline(__always) func isLetter(_ c: UInt16) -> Bool { let c = lower(c); return c >= 97 && c <= 122 }
@inline(__always) func isAlphanumeric(_ c: UInt16) -> Bool { isLetter(c) || isDigit(c) }
/// 能用反斜杠转义的标点。
@inline(__always) func isPunctuation(_ c: UInt16) -> Bool { c > 32 && c < 127 && !isAlphanumeric(c) }

// MARK: Unicode

extension Unicode.Scalar {
    /// 汉字、假名、注音。写的时候词和词之间不加空格。
    var isHanOrKana: Bool {
        switch value {
        case 0x3005...0x3007, 0x3021...0x3029, 0x3040...0x30FF, 0x3100...0x312F, 0x31A0...0x31BF, 0x31F0...0x31FF,
            0x3400...0x4DBF, 0x4E00...0x9FFF, 0xF900...0xFAFF, 0xFF66...0xFF9F, 0x20000...0x3FFFD: true
        default: false
        }
    }

    var isHangul: Bool {
        switch value {
        case 0x1100...0x11FF, 0x3130...0x318F, 0xAC00...0xD7AF: true
        default: false
        }
    }

    /// 中文标点，含全角符号和排版用的引号、破折号、省略号。
    var isCJKPunctuation: Bool {
        switch value {
        case 0x3000...0x3004, 0x3008...0x3020, 0x302A...0x303F, 0xFF01...0xFF0F, 0xFF1A...0xFF20, 0xFF3B...0xFF40,
            0xFF5B...0xFF65, 0xFFE0...0xFFE6, 0xFE30...0xFE4F, 0x2014, 0x2018...0x201F, 0x2026: true
        default: false
        }
    }

    /// 两行接起来时中间不该有空格的字。韩文按词分写，不算。
    var joinsWithoutSpace: Bool { isHanOrKana || isCJKPunctuation }

    /// 全角的字母和数字。
    var isFullwidthAlphanumeric: Bool {
        switch value {
        case 0xFF10...0xFF19, 0xFF21...0xFF3A, 0xFF41...0xFF5A: true
        default: false
        }
    }

    var isWhite: Bool { value < 128 ? isSpace(UInt16(value)) : properties.isWhitespace }

    var isAlphabet: Bool {
        if value < 128 { return isLetter(UInt16(value)) }
        return (0x4E00...0x9FFF).contains(value) || properties.isAlphabetic
    }

    var isNumeric: Bool {
        if value < 128 { return isDigit(UInt16(value)) }
        return switch properties.generalCategory {
        case .decimalNumber, .letterNumber, .otherNumber: true
        default: false
        }
    }

    var isAlphabetOrNumber: Bool { isAlphabet || isNumeric }

    /// 写在别的字上面的附标。
    var isMark: Bool {
        guard value >= 0x300 else { return false }
        return switch properties.generalCategory {
        case .nonspacingMark, .spacingMark, .enclosingMark: true
        default: false
        }
    }

    /// 标点和符号，判断强调从哪里开始用。
    var isSign: Bool {
        if value < 128 { return isPunctuation(UInt16(value)) }
        if (0x4E00...0x9FFF).contains(value) { return false }
        return switch properties.generalCategory {
        case .connectorPunctuation, .dashPunctuation, .openPunctuation, .closePunctuation, .initialPunctuation,
            .finalPunctuation, .otherPunctuation, .mathSymbol, .currencySymbol, .modifierSymbol, .otherSymbol: true
        default: false
        }
    }

    /// 中日韩的字和标点，挨着它们时强调的规则放宽。
    var isWide: Bool {
        guard value >= 0x1100 else { return false }
        return switch value {
        case 0x1100...0x11FF, 0x20A9, 0x2329...0x232A, 0x2630...0x2637, 0x268A...0x268F, 0x2E80...0x303E, 0x3041...0xA4C6,
            0xA960...0xA97C, 0xAC00...0xD7FB, 0xF900...0xFAFF, 0xFE10...0xFE19, 0xFE30...0xFE6B, 0xFF01...0xFFEE,
            0x16FE0...0x18DF2, 0x1AFF0...0x1B2FB, 0x1D300...0x1D376, 0x1F200...0x1F265, 0x20000...0x3FFFD: true
        default: false
        }
    }
}
