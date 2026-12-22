import Foundation

public struct DecodedText: Equatable, Sendable {
    /// 不含 BOM，换行符保持原样。
    public var text: String
    public var encoding: TextCodec.Encoding
    public var newline: TextCodec.Newline

    public init(text: String, encoding: TextCodec.Encoding, newline: TextCodec.Newline) {
        (self.text, self.encoding, self.newline) = (text, encoding, newline)
    }
}

/// 字节和文字之间的转换。没改过的内容读成文字再写回去，逐字节相同；做不到的一律不当文字打开。
public enum TextCodec {
    public enum Encoding: String, Codable, Equatable, Sendable, CaseIterable {
        case utf8, utf8BOM = "utf8_bom", utf16LE = "utf16_le", utf16BE = "utf16_be", gb18030
    }

    /// 原文用的换行符。文字里保留着原来的，这里只说明新加的行该用哪种。
    public enum Newline: String, Codable, Equatable, Sendable {
        case lf, crlf = "cr_lf"
        /// 两种都有，或者有单独的回车。
        case mixed

        public var text: String { self == .crlf ? "\r\n" : "\n" }
    }

    public enum Failure: Error, Equatable, Sendable {
        /// 二进制文件。
        case binary
        /// 认不出是什么编码，猜错会写坏，只能只读。
        case unknownEncoding
        /// 有的字写不进这种编码，要改存成 UTF-8。
        case unencodable
    }

    /// 带 BOM 的按 BOM 来；没有 BOM 又不是 UTF-8 的，只有确实像中文的 GB18030 才认，其余不猜。
    public static func decode(_ data: Data) throws(Failure) -> DecodedText {
        func decoded(_ text: String?, _ encoding: Encoding) throws(Failure) -> DecodedText {
            guard let text else { throw .unknownEncoding }
            return DecodedText(text: text, encoding: encoding, newline: newline(of: text))
        }
        if data.starts(with: [0xFF, 0xFE, 0, 0]) { throw .unknownEncoding }
        for encoding in [Encoding.utf8BOM, .utf16LE, .utf16BE] where data.starts(with: encoding.mark) {
            let rest = data.dropFirst(encoding.mark.count)
            let text = encoding == .utf8BOM ? String(validating: rest, as: UTF8.self) : utf16(rest, isLittle: encoding == .utf16LE)
            return try decoded(text, encoding)
        }
        if isBinary(data) { throw .binary }
        if let text = String(validating: data, as: UTF8.self) { return try decoded(text, .utf8) }
        guard data.starts(with: chineseMark) || Census(data).isChinese else { throw .unknownEncoding }
        // 有几个字节组合解得开、写回去却是另一种写法，所以必须真的写一遍来比。
        guard let text = chinese(data), chinese(text) == data else { throw .unknownEncoding }
        return try decoded(text, .gb18030)
    }

    /// 换行符原样写出，不做转换。
    public static func encode(_ text: String, as encoding: Encoding) throws(Failure) -> Data {
        switch encoding {
        case .utf8, .utf8BOM: return Data(encoding.mark) + Data(text.utf8)
        case .utf16LE: return Data(encoding.mark) + Data(text.utf16.flatMap { [UInt8(truncatingIfNeeded: $0), UInt8($0 >> 8)] })
        case .utf16BE: return Data(encoding.mark) + Data(text.utf16.flatMap { [UInt8($0 >> 8), UInt8(truncatingIfNeeded: $0)] })
        case .gb18030:
            guard let data = chinese(text), chinese(data)?.utf8.elementsEqual(text.utf8) == true
            else { throw .unencodable }
            return data
        }
    }

    /// 苹果的系统会把开头的 BOM 悄悄去掉，写回去就少了四个字节，所以 BOM 自己管。
    private static func chinese(_ data: Data) -> String? {
        guard data.starts(with: chineseMark) else { return String(data: data, encoding: .gb18030) }
        return String(data: data.dropFirst(chineseMark.count), encoding: .gb18030).map { "\u{FEFF}" + $0 }
    }

    private static func chinese(_ text: String) -> Data? {
        guard text.unicodeScalars.first == "\u{FEFF}" else { return text.data(using: .gb18030) }
        return String(text.unicodeScalars.dropFirst()).data(using: .gb18030).map { Data(chineseMark) + $0 }
    }

    private static let chineseMark: [UInt8] = [0x84, 0x31, 0x95, 0x33]

    /// 看起来是不是二进制文件。带 UTF-16 BOM 的文本不算。
    public static func isBinary(_ data: Data) -> Bool {
        if data.starts(with: Encoding.utf16LE.mark) || data.starts(with: Encoding.utf16BE.mark) { return false }
        // 和 Git 一样，只在前面找空字节。
        return data.prefix(8000).contains(0) || heads.contains { data.starts(with: $0) }
    }

    /// 开头几个字节就能认出来的常见二进制文件，补上可能不含空字节的。`GIF89a` 这种全是字母的不放进来：
    /// 它们的文件头里总有空字节，而笔记可能正好以这几个字开头。
    private static let heads: [[UInt8]] = [
        Array("%PDF-".utf8), Array("PK\u{3}\u{4}".utf8), [0x1F, 0x8B], [0xFF, 0xD8, 0xFF], [0x89, 0x50, 0x4E, 0x47],
        [0x37, 0x7A, 0xBC, 0xAF], Array("Rar!\u{1A}\u{7}".utf8), Array("BZh91AY&SY".utf8), [0xD0, 0xCF, 0x11, 0xE0],
    ]

    /// 落单的代理项存不进文件，读进来就写不回去了，所以整篇拒绝。
    private static func utf16(_ data: Data, isLittle: Bool) -> String? {
        guard data.count % 2 == 0 else { return nil }
        let bytes = [UInt8](data)
        let units = stride(from: 0, to: bytes.count, by: 2).map { at in
            isLittle ? UInt16(bytes[at]) | UInt16(bytes[at + 1]) << 8 : UInt16(bytes[at]) << 8 | UInt16(bytes[at + 1])
        }
        return units.contains(0) ? nil : String(validating: units, as: UTF16.self)
    }

    /// 一处换行都没有时按 LF 算。
    private static func newline(of text: String) -> Newline {
        var (hasLF, hasCRLF, hasCR, isAfterCR) = (false, false, false, false)
        for unit in text.utf8 {
            if unit == 10 { if isAfterCR { hasCRLF = true } else { hasLF = true } } else if isAfterCR { hasCR = true }
            isAfterCR = unit == 13
        }
        if !hasCRLF, !hasCR, !isAfterCR { return .lf }
        return hasLF || hasCR || isAfterCR ? .mixed : .crlf
    }
}

extension TextCodec.Encoding {
    fileprivate var mark: [UInt8] {
        switch self {
        case .utf8BOM: [0xEF, 0xBB, 0xBF]
        case .utf16LE: [0xFF, 0xFE]
        case .utf16BE: [0xFE, 0xFF]
        case .utf8, .gb18030: []
        }
    }
}

extension String.Encoding {
    /// 系统没有给名字，这个数是从 CoreFoundation 的编号换算来的。
    fileprivate static let gb18030 = String.Encoding(rawValue: 0x8000_0632)
}

/// 解得开不等于就是 GB18030：西欧、韩文、日文、繁体旧编码的字节多半也解得开，只是变成一堆生僻字。
/// 这里按 GB2312 的分区数一数，像中文才认。
private struct Census {
    private var (total, symbols, common, rare, late) = (0, 0, 0, 0, 0)
    private var isBroken = false

    init(_ data: Data) {
        let bytes = [UInt8](data)
        var at = 0
        while at < bytes.count {
            let lead = bytes[at]
            if lead < 0x80 {
                // 有控制字符的不是文字。
                if lead < 0x20, ![9, 10, 12, 13].contains(lead) { isBroken = true }
                at += 1
                continue
            }
            guard at + 1 < bytes.count else { isBroken = true; return }
            let trail = bytes[at + 1]
            if (0x30...0x39).contains(trail) { at += 4; continue }
            total += 1
            at += 2
            guard trail >= 0xA1 else { continue }
            switch lead {
            case 0xA1...0xA3: symbols += 1
            // 一级汉字：最常用的 3755 个，按拼音排。拼音从 S 往后的单独数，韩文音节的编码全在这之前。
            case 0xB0...0xD7:
                common += 1
                if lead >= 0xC9 { late += 1 }
            case 0xD8...0xF7: rare += 1
            default: break
            }
        }
    }

    var isChinese: Bool {
        let words = common + rare
        return !isBroken && words > 0 && (words + symbols) * 10 >= total * 9 && common * 10 >= words * 7
            && (words < 20 || late * 10 >= words)
    }
}
