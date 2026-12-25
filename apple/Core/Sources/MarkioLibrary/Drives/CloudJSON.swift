import Foundation

/// 对面回的、要给对面写的 JSON。看不懂的一律当成服务器回坏了，绝不当成里面没有东西。
struct CloudJSON: @unchecked Sendable {
    let raw: Any

    static var broken: Trouble { Trouble(.badServer, "服务器的回应不完整") }

    /// 整个是一个对象，不是就报错。
    static func read(_ body: Data) throws -> CloudJSON {
        guard let page = maybe(body) else { throw broken }
        return page
    }

    /// 不是对象就是空的。报错的原因常常不是 JSON，用这个看。
    static func maybe(_ body: Data) -> CloudJSON? {
        guard !body.isEmpty,
              let object = try? JSONSerialization.jsonObject(with: body) as? [String: Any]
        else { return nil }
        return CloudJSON(raw: object)
    }

    var object: [String: Any]? { raw as? [String: Any] }

    /// 没有、是 `null`、自己不是对象的，都是空的。
    func get(_ name: String) -> CloudJSON? {
        guard let dict = object, let value = dict[name], !(value is NSNull) else { return nil }
        return CloudJSON(raw: value)
    }

    func text(_ name: String) -> String? { get(name)?.raw as? String }

    static func isBool(_ value: Any) -> Bool {
        #if canImport(ObjectiveC)
        guard let number = value as? NSNumber else { return false }
        let kind = number.objCType.pointee
        return kind == 99 || kind == 66
        #else
        return value is Bool
        #endif
    }

    func number(_ name: String) -> Int? {
        guard let raw = get(name)?.raw, !Self.isBool(raw), let num = raw as? NSNumber else { return nil }
        let value = num.doubleValue
        guard value.isFinite, value >= Double(Int.min), value <= Double(Int.max), value.rounded(.towardZero) == value else { return nil }
        return num.intValue
    }

    func double(_ name: String) -> Double? {
        guard let raw = get(name)?.raw, !Self.isBool(raw), let num = raw as? NSNumber else { return nil }
        let value = num.doubleValue
        return value.isFinite ? value : nil
    }

    func flag(_ name: String) -> Bool? {
        guard let raw = get(name)?.raw, Self.isBool(raw) else { return nil }
        return (raw as? Bool) ?? (raw as? NSNumber)?.boolValue
    }

    /// 一串元素。不是一串就报错：少了这一项和里面是空的，是两回事。
    func array(_ name: String) throws -> [Any] {
        guard let list = get(name)?.raw as? [Any] else { throw Self.broken }
        return list
    }

    func list(_ name: String) throws -> [CloudJSON] {
        try array(name).map(CloudJSON.init(raw:))
    }

    func date(_ name: String) -> Date? {
        guard let value = text(name) else { return nil }
        return ISO8601.read(value)
    }

    /// 写成带引号的一段。`isPlain` 只用 ASCII，放在头里的才要：别的字写成 `\u` 加四位，四个字节的写成两截。
    static func quote(_ text: String, isPlain: Bool = false) -> String {
        var out = "\""
        out.reserveCapacity(text.utf16.count + 2)
        for unit in text.utf16 {
            if unit == 0x22 { out += "\\\"" }
            else if unit == 0x5c { out += "\\\\" }
            else if unit < 0x20 || (isPlain && unit >= 0x7f) { out += String(format: "\\u%04x", unit) }
            else if let scalar = UnicodeScalar(unit) { out.unicodeScalars.append(scalar) }
            else { out += String(format: "\\u%04x", unit) }
        }
        out += "\""
        return out
    }
}

enum ISO8601 {
    static func read(_ text: String) -> Date? {
        let fractional = ISO8601DateFormatter()
        fractional.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let date = fractional.date(from: text) { return date }
        let plain = ISO8601DateFormatter()
        plain.formatOptions = [.withInternetDateTime]
        return plain.date(from: text)
    }
}

/// 已经编好码的网址，一个字都不许系统再改：签过名的，改了对面就不认；名字也可能变成另一个。看不懂就是空的。
func percentExact(_ text: String) -> URL? {
    guard !text.isEmpty,
          let url = URL(string: text, encodingInvalidCharacters: false),
          url.scheme == "http" || url.scheme == "https",
          let host = url.host(percentEncoded: false), !host.isEmpty
    else { return nil }
    return url
}

/// 连斜杠也编码，百分号十六进制用大写。
func percentEncodeAll(_ text: String) -> String {
    let digits = Array("0123456789ABCDEF".utf8)
    var out = [UInt8]()
    out.reserveCapacity(text.utf8.count * 3)
    for byte in text.utf8 {
        let isUnreserved = (0x30...0x39 ~= byte) || (0x41...0x5a ~= byte) || (0x61...0x7a ~= byte)
            || byte == 0x2d || byte == 0x2e || byte == 0x5f || byte == 0x7e
        if isUnreserved {
            out.append(byte)
        } else {
            out.append(0x25) // %
            out.append(digits[Int(byte >> 4)])
            out.append(digits[Int(byte & 0x0f)])
        }
    }
    return String(decoding: out, as: UTF8.self)
}
