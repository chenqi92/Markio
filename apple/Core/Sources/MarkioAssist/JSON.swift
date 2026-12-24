import Foundation

/// 对面来的、要原样带回去的一段数据。认不得的也留得住。
public enum JSON: Hashable, Sendable {
    case null, bool(Bool), int(Int), number(Double), text(String), list([JSON]), fields([String: JSON])

    public subscript(key: String) -> JSON? { if case let .fields(all) = self { all[key] } else { nil } }

    public var string: String? { if case let .text(value) = self { value } else { nil } }
    public var list: [JSON]? { if case let .list(items) = self { items } else { nil } }
    public var fields: [String: JSON]? { if case let .fields(all) = self { all } else { nil } }
    public var flag: Bool? { if case let .bool(value) = self { value } else { nil } }

    public var int: Int? {
        switch self {
        case let .int(value): value
        case let .number(value): Int(exactly: value.rounded())
        default: nil
        }
    }

    /// 写成字：编号、错误码这些，有的家给数字，有的家给字。
    var plain: String? { string ?? int.map(String.init) }

    /// 看不懂的就是空的。
    public init?(_ data: Data) {
        guard let value = try? JSONDecoder().decode(JSON.self, from: data) else { return nil }
        self = value
    }

    public init?(_ text: String) { self.init(Data(text.utf8)) }

    /// 名字按顺序写，同一段数据每次写出来都一样，对面的缓存才用得上。
    public var data: Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return (try? encoder.encode(self)) ?? Data("null".utf8)
    }

    public var written: String { String(decoding: data, as: UTF8.self) }
}

extension JSON: Codable {
    public init(from decoder: any Decoder) throws {
        let box = try decoder.singleValueContainer()
        if box.decodeNil() {
            self = .null
        } else if let value = try? box.decode(Bool.self) {
            self = .bool(value)
        } else if let value = try? box.decode(Int.self) {
            self = .int(value)
        } else if let value = try? box.decode(Double.self) {
            self = .number(value)
        } else if let value = try? box.decode(String.self) {
            self = .text(value)
        } else if let value = try? box.decode([JSON].self) {
            self = .list(value)
        } else {
            self = .fields(try box.decode([String: JSON].self))
        }
    }

    public func encode(to encoder: any Encoder) throws {
        var box = encoder.singleValueContainer()
        switch self {
        case .null: try box.encodeNil()
        case let .bool(value): try box.encode(value)
        case let .int(value): try box.encode(value)
        case let .number(value): try box.encode(value)
        case let .text(value): try box.encode(value)
        case let .list(items): try box.encode(items)
        case let .fields(all): try box.encode(all)
        }
    }
}

extension JSON: ExpressibleByStringLiteral, ExpressibleByIntegerLiteral, ExpressibleByBooleanLiteral, ExpressibleByArrayLiteral, ExpressibleByDictionaryLiteral {
    public init(stringLiteral value: String) { self = .text(value) }
    public init(integerLiteral value: Int) { self = .int(value) }
    public init(booleanLiteral value: Bool) { self = .bool(value) }
    public init(arrayLiteral items: JSON...) { self = .list(items) }
    public init(dictionaryLiteral items: (String, JSON)...) { self = .fields(Dictionary(items) { $1 }) }
}
