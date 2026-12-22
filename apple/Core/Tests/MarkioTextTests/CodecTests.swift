import Foundation
import Testing
@testable import MarkioText

private func isRefused(_ bytes: [UInt8]) -> Bool { (try? TextCodec.decode(Data(bytes))) == nil }

private func roundTrip(_ bytes: [UInt8]) throws -> DecodedText {
    let read = try TextCodec.decode(Data(bytes))
    #expect(try [UInt8](TextCodec.encode(read.text, as: read.encoding)) == bytes, "写回去要逐字节相同")
    return read
}

@Suite struct 编码识别 {
    @Test func 二进制文件认得出来() throws {
        for head in ["%PDF-1.7\nhello", "PK\u{3}\u{4}\u{14}\0", "text with \0 inside", "GIF89a\u{1}\0\u{1}\0", "RIFF$\u{8}\0\0WAVEfmt "] {
            #expect(throws: TextCodec.Failure.binary) { try TextCodec.decode(Data(head.utf8)) }
        }
        for note in ["GIF89a 是一种图片格式", "RIFF 文件的结构", "BZh 是 bzip2 的开头", "Rar! 开头的是压缩包"] {
            #expect(try roundTrip(Array(note.utf8)).text == note, "只是提到这些字，不是那种文件")
        }
        #expect(TextCodec.isBinary(Data([0x7F, 0x45, 0x4C, 0x46, 0])) && !TextCodec.isBinary(Data("茶".utf8)))
        #expect(!TextCodec.isBinary(Data([0xFF, 0xFE, 0x41, 0])))
    }

    @Test func 坏掉的编码不硬读() {
        #expect(isRefused([0xEF, 0xBB, 0xBF, 0xE8, 0x8C]), "截断的 UTF-8")
        #expect(isRefused(Array("茶经之源".utf8.prefix(10))))
        #expect(isRefused([0xFF, 0xFE, 0x41]), "奇数长度的 UTF-16")
        #expect(isRefused([0xFF, 0xFE, 0x00, 0xD8]), "落单的代理项")
        #expect(isRefused([0xFF, 0xFE, 0, 0, 0x41, 0, 0, 0]), "UTF-32")
    }

    @Test func 别的旧编码不当成中文() {
        let others: [(String, [UInt8])] = [
            ("西欧", [0xE9, 0x74, 0xE9, 0x20, 0xE0, 0x20, 0x6C, 0x61]), ("西欧", [0x63, 0x6F, 0x72, 0x61, 0xE7, 0xE3, 0x6F, 0x20, 0x65]),
            ("Big5", [0xA4, 0xA4, 0xB0, 0xEA, 0xA4, 0x48, 0xAA, 0xBA, 0xAF, 0xF9]),
            ("Big5", [0xA7, 0xDA, 0xAD, 0xCC, 0xA6, 0x62, 0xB3, 0x6F, 0xB8, 0xCC]),
            ("Shift_JIS", [0x82, 0xA8, 0x92, 0x83, 0x82, 0xCC, 0x8D, 0xEC, 0x82, 0xE8, 0x95, 0xFB]),
            ("EUC-JP", [0xA4, 0xAA, 0xC3, 0xE3, 0xA4, 0xCE, 0xBA, 0xEE, 0xA4, 0xEA, 0xCA, 0xFD]),
            ("KOI8-R", [0xD0, 0xD2, 0xC9, 0xD7, 0xC5, 0xD4, 0x2C, 0x20, 0xCD, 0xC9, 0xD2]),
        ]
        for (name, bytes) in others { #expect(isRefused(bytes), "\(name)") }
    }

    @Test func 能解开但写不回原样的字节只读() {
        #expect(isRefused([0xB2, 0xE8, 0x80]), "单字节 0x80 在旧 GBK 里是欧元，写回去会变成别的字节")
        #expect(isRefused([0xB2, 0xE8, 0xBE]), "末尾半个字")
    }

    @Test func 改过以后写进去再读出来还是它() throws {
        for encoding in TextCodec.Encoding.allCases {
            let text = "今天喝茶，明天写字。新加的字：𠮷🍵\r\n", data = try TextCodec.encode(text, as: encoding)
            #expect(try TextCodec.decode(data) == DecodedText(text: text, encoding: encoding, newline: .crlf))
        }
        #expect(try roundTrip([0x84, 0x31, 0x95, 0x33, 0xB2, 0xE8]).encoding == .gb18030, "带 BOM 的 GB18030")
    }

    /// 几个私用区的字和别的字共用一个位置，写进去就变了。各家系统的对照表不完全一样，所以只要求不悄悄变。
    @Test func 写不进去的字要报错() {
        for code in 0x80...0xFFFF {
            guard let letter = Unicode.Scalar(code).map(String.init) else { continue }
            guard let data = try? TextCodec.encode(letter, as: .gb18030) else { continue }
            #expect(String(data: data, encoding: String.Encoding(rawValue: 0x8000_0632))?.utf8.elementsEqual(letter.utf8) == true)
        }
        #expect(throws: TextCodec.Failure.unencodable) { try TextCodec.encode("\u{E5E5}", as: .gb18030) }
    }

    @Test func 换行() throws {
        for (text, want) in [("", TextCodec.Newline.lf), ("a", .lf), ("a\n", .lf), ("a\r\nb\r\n", .crlf), ("a\rb", .mixed), ("a\r\nb\n", .mixed), ("\r\r\n", .mixed)] {
            #expect(try TextCodec.decode(Data(text.utf8)).newline == want, "\(text.debugDescription)")
        }
    }
}
