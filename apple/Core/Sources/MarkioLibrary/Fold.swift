import Foundation

/// 把文字切成索引里的词。写入、查询、标出命中用的是同一套切法，结果才对得上。改了切法要把索引的 `layout` 加一。
///
/// 汉字之间没有空格，切成重叠的两字组，每一段最后一个字再单独算一个：“中文检索”是 中文、文检、检索、索。
/// 查两个字以上时，挨着的两字组正好拼出原来的字；查一个字时找以它开头的词，段末的字也找得到。
/// 英文和数字按词切。不分大小写、全角半角、有没有重音。
struct Fold {
    private struct Letter {
        /// 折叠以后的字。零是断开的地方。
        var scalar: UInt32
        /// 原文里的 UTF-16 位置。
        var start: Int
        var end: Int
    }

    private var letters: [Letter] = []

    init(_ text: String) {
        letters.reserveCapacity(text.utf8.count / 3)
        var (at, last) = (0, Script.none)
        for scalar in text.unicodeScalars {
            let end = at + (scalar.value > 0xffff ? 2 : 1)
            defer { at = end }
            for folded in Self.fold(scalar) {
                let script = Script(folded)
                // 重音符号跟着前面的字，不打断它。
                if script == .mark { continue }
                if script != last, last != .none { letters.append(Letter(scalar: 0, start: at, end: at)) }
                if script != .none { letters.append(Letter(scalar: folded.value, start: at, end: end)) }
                last = script
            }
        }
        if letters.last?.scalar == 0 { letters.removeLast() }
    }

    var isEmpty: Bool { letters.isEmpty }

    /// 索引里存的样子：词和词用空格隔开。
    var words: String { tokens(isQuery: false).joined(separator: " ") }

    /// 查的时候要连着出现的那几个词，最后一个只要开头对得上。
    var phrase: String { "\"\(tokens(isQuery: true).joined(separator: " "))\" *" }

    private func tokens(isQuery: Bool) -> [String] {
        var out = [String]()
        let runs = letters.split { $0.scalar == 0 }
        for (at, run) in runs.enumerated() {
            let text = run.compactMap { Unicode.Scalar($0.scalar) }
            guard let first = text.first, Script(first) == .dense else {
                // 粘进来的密钥、编码过的图片会连成几万个字母，整个存下来没有用处。
                out.append(String(String.UnicodeScalarView(text.prefix(64))))
                continue
            }
            let isLast = isQuery && at == runs.count - 1
            for i in text.indices where i + 1 < text.count || !isLast || text.count == 1 {
                out.append(String(String.UnicodeScalarView(text[i..<min(i + 2, text.count)])))
            }
        }
        return out
    }

    /// `query` 在这段文字里的每一处，给的是原文的 UTF-16 位置。
    func ranges(of query: Fold) -> [Range<Int>] {
        guard let head = query.letters.first, letters.count >= query.letters.count else { return [] }
        let isDense = Unicode.Scalar(head.scalar).map(Script.init) == .dense
        var (out, at) = ([Range<Int>](), 0)
        while at + query.letters.count <= letters.count {
            // 英文要从词头对起，和索引的认法一致。
            let begins = isDense || at == 0 || letters[at - 1].scalar == 0
            if begins, letters[at].scalar == head.scalar, zip(letters[at...], query.letters).allSatisfy({ $0.scalar == $1.scalar }) {
                out.append(letters[at].start..<letters[at + query.letters.count - 1].end)
                at += query.letters.count
            } else {
                at += 1
            }
        }
        return out
    }

    /// 两段文字折叠以后是不是一样。
    static func same(_ a: Fold, _ b: Fold) -> Bool { a.letters.map(\.scalar) == b.letters.map(\.scalar) }

    private static func fold(_ scalar: Unicode.Scalar) -> [Unicode.Scalar] {
        switch scalar.value {
        case 0x41...0x5a: return [Unicode.Scalar(scalar.value + 32)!]
        case ..<0x80, 0x3040...0x30ff, 0x3400...0x9fff, 0xac00...0xd7a3: return [scalar]
        // 全角的字母、数字、标点。
        case 0xff01...0xff5e: return fold(Unicode.Scalar(scalar.value - 0xfee0)!)
        default:
            let plain = String(scalar).decomposedStringWithCompatibilityMapping.unicodeScalars
            return plain.flatMap { $0.properties.lowercaseMapping.unicodeScalars }
        }
    }

    private enum Script {
        /// 词和词之间不打空格的：汉字、假名、韩文、泰文这些。
        case dense
        case spaced, mark, none

        init(_ scalar: Unicode.Scalar) {
            switch scalar.value {
            case 0x30...0x39, 0x61...0x7a: self = .spaced
            case ..<0x80: self = .none
            case 0x3005...0x3007, 0x3041...0x3096, 0x309d...0x309f, 0x30a1...0x30fa, 0x30fc...0x30ff, 0x3400...0x4dbf, 0x4e00...0x9fff,
                 0xac00...0xd7a3, 0xf900...0xfaff, 0x20000...0x3ffff, 0x0e01...0x0e7f, 0x0e81...0x0eff, 0x1000...0x109f, 0x1780...0x17d3:
                self = .dense
            default:
                let about = scalar.properties
                switch about.generalCategory {
                case .nonspacingMark, .enclosingMark, .spacingMark: self = .mark
                case _ where about.isAlphabetic || about.numericType != nil: self = .spaced
                default: self = .none
                }
            }
        }
    }
}
