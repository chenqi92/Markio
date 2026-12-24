import Foundation

/// 名字的自然顺序：`第2节` 在 `第10节` 前面，不分大小写，汉字按拼音。
public enum Natural {
    public static func isBefore(_ one: String, _ other: String) -> Bool { compare(one, other) == .orderedAscending }

    /// 一个字一个字地比，头一个不一样的说了算；数字一整串当一个数。
    public static func compare(_ one: String, _ other: String) -> ComparisonResult {
        let (a, b) = (Array(one.unicodeScalars), Array(other.unicodeScalars))
        var (i, j) = (0, 0)
        while i < a.count, j < b.count {
            if isNumber(a[i]), isNumber(b[j]) {
                let (m, n) = (number(a, &i), number(b, &j))
                if m.count != n.count { return m.count < n.count ? .orderedAscending : .orderedDescending }
                if m != n { return m.lexicographicallyPrecedes(n) ? .orderedAscending : .orderedDescending }
                continue
            }
            if a[i] != b[j] {
                let order = LetterOrder.compare(a[i], b[j])
                if order != .orderedSame { return order }
            }
            (i, j) = (i + 1, j + 1)
        }
        if i < a.count || j < b.count { return i < a.count ? .orderedDescending : .orderedAscending }
        // 只差大小写、前面补的零，也要有个定下来的先后。
        return one == other ? .orderedSame : one.unicodeScalars.lexicographicallyPrecedes(other.unicodeScalars) ? .orderedAscending : .orderedDescending
    }

    /// 一次排好许多个，和用 `isBefore` 排出来的一样，上万个也快。
    public static func sorted<T>(_ items: [T], by name: (T) -> String) -> [T] {
        let names = items.map { name($0).units }, order = LetterOrder(names)
        let keys = names.map { key($0, order) }
        return items.indices.sorted { one, other in
            if keys[one] != keys[other] { return keys[one].lexicographicallyPrecedes(keys[other]) }
            return names[one] == names[other] ? one < other : names[one].lexicographicallyPrecedes(names[other])
        }.map { items[$0] }
    }

    /// 每个字换成它排在第几。一整串数字写成“数字、几位、每一位”，一个个比下去就是比大小。
    private static func key(_ name: [UInt16], _ order: LetterOrder) -> [UInt32] {
        var out: [UInt32] = [], at = 0
        out.reserveCapacity(name.count + 4)
        while at < name.count {
            guard isDigit(name[at]) else {
                out.append(order[name[at]])
                at += 1
                continue
            }
            out.append(order[u("0")])
            while at < name.count, name[at] == u("0") { at += 1 }
            let start = at
            while at < name.count, isDigit(name[at]) { at += 1 }
            out.append(UInt32(at - start))
            out += name[start..<at].map(UInt32.init)
        }
        return out
    }

    private static func isNumber(_ scalar: Unicode.Scalar) -> Bool { scalar >= "0" && scalar <= "9" }

    /// 一整串数字，去掉前面补的零。位数多的就大，再长也不会算错。
    private static func number(_ text: [Unicode.Scalar], _ at: inout Int) -> ArraySlice<Unicode.Scalar> {
        while at < text.count, text[at] == "0" { at += 1 }
        let start = at
        while at < text.count, isNumber(text[at]) { at += 1 }
        return text[start..<at]
    }
}

/// 字和字之间的先后：标点、数字、字母，不分大小写；别的照系统的中文排序规则，汉字按拼音。
struct LetterOrder {
    /// 出现过的每个字排在第几，一样先后的是同一个数。
    private var ranks = [UInt32](repeating: 0, count: 1 << 16)

    subscript(unit: UInt16) -> UInt32 { ranks[Int(unit)] }

    /// 先把用到的字排好，后面比的时候查表就行。
    init(_ texts: some Sequence<some Sequence<UInt16>>) {
        var isUsed = [Bool](repeating: false, count: 1 << 16)
        for text in texts { for unit in text { isUsed[Int(unit)] = true } }
        // 表情这些要两个位置的排在最后，按编号。
        for unit in 0xD800...0xDFFF { ranks[unit] = UInt32(unit + 1 << 16) }
        let used = isUsed.indices.filter { isUsed[$0] || $0 == 48 }.compactMap { Unicode.Scalar(UInt16($0)) }.sorted { Self.compare($0, $1) == .orderedAscending }
        for (index, scalar) in used.enumerated() {
            let isSame = index > 0 && Self.compare(used[index - 1], scalar) == .orderedSame
            ranks[Int(scalar.value)] = isSame ? ranks[Int(used[index - 1].value)] : UInt32(index + 1)
        }
    }

    static func compare(_ one: Unicode.Scalar, _ other: Unicode.Scalar) -> ComparisonResult {
        if one.isASCII, other.isASCII { return order(ascii[Int(one.value)], ascii[Int(other.value)]) }
        if one.value > 0xFFFF || other.value > 0xFFFF { return order(one.value, other.value) }
        return String(one).compare(String(other), options: .caseInsensitive, locale: chinese)
    }

    private static func order<T: Comparable>(_ one: T, _ other: T) -> ComparisonResult { one == other ? .orderedSame : one < other ? .orderedAscending : .orderedDescending }

    /// 半角字符自己排，比问系统快得多。先后和系统的一样，两种混着比才不会打架。
    private static let ascii: [UInt8] = {
        var ranks = [UInt8](0..<128)
        for (index, unit) in "_-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$0123456789abcdefghijklmnopqrstuvwxyz".utf8.enumerated() { ranks[Int(unit)] = UInt8(index + 33) }
        for unit in 65...90 { ranks[unit] = ranks[unit + 32] }
        return ranks
    }()

    /// 系统的排序规则里，只有中文的才按拼音。
    private static let chinese = Locale(identifier: "zh-Hans")
}
