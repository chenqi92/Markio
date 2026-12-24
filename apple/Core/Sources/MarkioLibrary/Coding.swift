import Foundation
import MarkioText

/// 一个文件是什么编码、怎么换行。
public struct Coding: Hashable, Codable, Sendable {
    public var encoding: TextCodec.Encoding
    public var newline: TextCodec.Newline

    public init(_ encoding: TextCodec.Encoding = .utf8, _ newline: TextCodec.Newline = .lf) { (self.encoding, self.newline) = (encoding, newline) }

    /// 全篇的换行都换成这一种。“混着”的原样不动。
    public func unify(_ text: String) -> String {
        guard newline != .mixed, newline == .crlf || text.utf8.contains(13) else { return text }
        var (out, isAfterReturn) = ([UInt8](), false)
        out.reserveCapacity(text.utf8.count)
        for byte in text.utf8 {
            defer { isAfterReturn = byte == 13 }
            guard byte == 10 || byte == 13 else { out.append(byte); continue }
            if byte == 10, isAfterReturn { continue }
            if newline == .crlf { out.append(13) }
            out.append(10)
        }
        return String(decoding: out, as: UTF8.self)
    }

    /// 存成字节。有字存不下就说清楚是哪一个，不换成问号，也不悄悄换编码。
    func data(_ text: String) throws(Trouble) -> Data {
        let text = unify(text)
        do { return try TextCodec.encode(text, as: encoding) } catch {
            throw Trouble(.unencodable, "\(misfit(text) ?? "有的字")存不进 \(encoding.name)，改存成 UTF-8 就行")
        }
    }

    /// 头一个存不下的字：`第 3 行的“☃”`。
    private func misfit(_ text: String) -> String? {
        var known = Set<Unicode.Scalar>(), line = 1
        for letter in text {
            if letter == "\n" || letter == "\r\n" || letter == "\r" { line += 1 }
            for scalar in letter.unicodeScalars where !scalar.isASCII && known.insert(scalar).inserted {
                if (try? TextCodec.encode(String(scalar), as: encoding)) == nil { return "第 \(line) 行的“\(letter)”" }
            }
        }
        return nil
    }

    /// 自己认是什么编码，或者照 `encoding` 读。照它读不通的、再存回去就不是原样的，都不硬来。
    static func read(_ data: Data, as encoding: TextCodec.Encoding? = nil, _ path: String) throws(Trouble) -> (text: String, coding: Coding) {
        let name = Paths.name(path)
        guard let encoding else {
            do {
                let found = try TextCodec.decode(data)
                return (found.text, Coding(found.encoding, found.newline))
            } catch { throw Trouble(.unreadable, "“\(name)”\(error == .binary ? "不是文字文件" : "认不出是什么编码，硬打开会写坏")") }
        }
        if let found = try? TextCodec.decode(data), found.encoding == encoding { return (found.text, Coding(encoding, found.newline)) }
        // 开头的标记可有可无，别的都要一字不差。
        let mark = (try? TextCodec.encode("", as: encoding == .utf8 ? .utf8BOM : encoding)) ?? Data(), body = data.starts(with: mark) ? data.dropFirst(mark.count) : data
        guard let text = plain(Data(body), encoding), let back = try? TextCodec.encode(text, as: encoding == .utf8BOM ? .utf8 : encoding),
              (encoding == .utf16LE || encoding == .utf16BE ? back.dropFirst(mark.count) : back).elementsEqual(body)
        else { throw Trouble(.unreadable, "“\(name)”照 \(encoding.name) 读不通") }
        return (text, Coding(encoding, (try? TextCodec.decode(Data(text.utf8)))?.newline ?? .mixed))
    }

    /// 以前指定过照 `hint` 读的先照它，读不通了再自己认。
    static func read(_ data: Data, hint: TextCodec.Encoding?, _ path: String) throws(Trouble) -> (text: String, coding: Coding) {
        if let hint, let done = try? read(data, as: hint, path) { return done }
        return try read(data, path)
    }

    private static func plain(_ data: Data, _ encoding: TextCodec.Encoding) -> String? {
        switch encoding {
        case .utf8, .utf8BOM: return String(validating: data, as: UTF8.self)
        case .gb18030: return String(data: data, encoding: String.Encoding(rawValue: 0x8000_0632))
        case .utf16LE, .utf16BE:
            guard data.count % 2 == 0 else { return nil }
            let bytes = [UInt8](data), low = encoding == .utf16LE ? 0 : 1
            return String(validating: stride(from: 0, to: bytes.count, by: 2).map { UInt16(bytes[$0 + low]) | UInt16(bytes[$0 + 1 - low]) << 8 }, as: UTF16.self)
        }
    }
}

extension TextCodec.Encoding {
    /// 给人看的名字。
    public var name: String {
        switch self {
        case .utf8: "UTF-8"
        case .utf8BOM: "UTF-8 带 BOM"
        case .utf16LE: "UTF-16 LE"
        case .utf16BE: "UTF-16 BE"
        case .gb18030: "GB18030"
        }
    }
}
