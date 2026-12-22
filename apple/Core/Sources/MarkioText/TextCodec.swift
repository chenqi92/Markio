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

    public static func decode(_ data: Data) throws(Failure) -> DecodedText { fatalError("待写") }

    /// 换行符原样写出，不做转换。
    public static func encode(_ text: String, as encoding: Encoding) throws(Failure) -> Data { fatalError("待写") }

    /// 看起来是不是二进制文件。带 UTF-16 BOM 的文本不算。
    public static func isBinary(_ data: Data) -> Bool { fatalError("待写") }
}
