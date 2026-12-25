import Foundation
@testable import MarkioText

/// 用例里的一个值。
enum JSON: Equatable, Decodable, Sendable, CustomStringConvertible {
    case null, bool(Bool), number(Double), text(String), list([JSON]), fields([String: JSON])

    init(from decoder: any Decoder) throws {
        let box = try decoder.singleValueContainer()
        if box.decodeNil() {
            self = .null
        } else if let value = try? box.decode(Bool.self) {
            self = .bool(value)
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

    init(_ text: String?) { self = text.map(JSON.text) ?? .null }

    subscript(key: String) -> JSON? { if case .fields(let fields) = self { fields[key] } else { nil } }

    var string: String? { if case .text(let value) = self { value } else { nil } }
    var int: Int? { if case .number(let value) = self { Int(value) } else { nil } }
    var flag: Bool? { if case .bool(let value) = self { value } else { nil } }
    var strings: [String]? { if case .list(let items) = self { items.compactMap(\.string) } else { nil } }

    var description: String {
        switch self {
        case .null: "null"
        case .bool(let value): "\(value)"
        case .number(let value): "\(value)"
        case .text(let value): value.debugDescription
        case .list(let items): "\(items)"
        case .fields(let fields): "{" + fields.sorted { $0.key < $1.key }.map { "\($0): \($1)" }.joined(separator: ", ") + "}"
        }
    }

    /// `want` 写了的都要相等，没写的不管。列表的个数也要一样。对不上时说清楚是哪一处。
    func mismatch(_ want: JSON, at path: String = "") -> String? {
        switch (self, want) {
        case (.fields(let mine), .fields(let theirs)):
            for (key, value) in theirs.sorted(by: { $0.key < $1.key }) {
                guard let own = mine[key] else { return "\(path)：没有 \(key) 这一项" }
                if let found = own.mismatch(value, at: "\(path).\(key)") { return found }
            }
            return nil
        case (.list(let mine), .list(let theirs)):
            if mine.count != theirs.count { return "\(path)：有 \(mine.count) 个，应该是 \(theirs.count) 个\n\(self)\n\(want)" }
            return zip(mine, theirs).enumerated().lazy.compactMap { $1.0.mismatch($1.1, at: "\(path)[\($0)]") }.first
        default: return self == want ? nil : "\(path)：\(self)，应该是 \(want)"
        }
    }
}

/// `dialect/` 里的一个文件。几端的实现读的是同一份。
struct Cases {
    let all: [JSON]

    static let folder = (0..<5).reduce(URL(filePath: #filePath)) { path, _ in path.deletingLastPathComponent() }.appending(path: "dialect")

    /// `keys` 是认识的字段。多出来的多半是名字写错了，其实没检查，所以要报错。
    init(_ name: String, _ keys: Set<String>) throws {
        let data = try Data(contentsOf: Self.folder.appending(path: name))
        guard case .fields(let file) = try JSONDecoder().decode(JSON.self, from: data), case .list(let cases)? = file["cases"],
            file.keys.allSatisfy(["about", "cases"].contains)
        else { throw Problem(text: "\(name) 的样子不对") }
        for item in cases {
            guard case .fields(let fields) = item, fields["name"]?.string != nil else { throw Problem(text: "\(name) 里有一条没有名字") }
            let strange = fields.keys.filter { !keys.contains($0) && $0 != "name" }
            if !strange.isEmpty { throw Problem(text: "\(name) 的“\(item.name)”里有不认识的 \(strange)") }
        }
        all = cases
    }
}

struct Problem: Error, CustomStringConvertible {
    var text: String
    var description: String { text }
}

extension JSON {
    var name: String { self["name"]?.string ?? "" }

    func text(_ key: String) throws -> String {
        guard let value = self[key]?.string else { throw Problem(text: "“\(name)”里没有 \(key)") }
        return value
    }

    /// 属性的值，写法和 `FrontMatter.Value` 对应。
    func value(_ key: String) throws -> FrontMatter.Value {
        switch self[key] {
        case .bool(let flag)?: return .bool(flag)
        case .number(let number)?: return .number(number)
        case .text(let text)?: return .text(text)
        case .list?: return .list(self[key]?.strings ?? [])
        case .fields(let fields)?: if let raw = fields["raw"]?.string { return .raw(raw) }
        default: break
        }
        throw Problem(text: "“\(name)”的 \(key) 不是属性的值")
    }
}

extension Analysis {
    /// 写成用例的样子：字段名照用例，位置换成从原文切出来的文字。
    func json(_ text: String) -> JSON {
        let units = text.units
        func cut(_ range: Range<Int>) -> JSON { .text(String(units: units[range])) }
        func value(_ value: FrontMatter.Value) -> JSON {
            switch value {
            case .bool(let flag): .bool(flag)
            case .number(let number): .number(number)
            case .text(let text): .text(text)
            case .list(let items): .list(items.map(JSON.text))
            case .raw(let raw): .fields(["raw": .text(raw)])
            }
        }
        return .fields([
            "title": JSON(title),
            "front": front.map { front in
                .fields([
                    "span": cut(front.range),
                    "fields": .list(front.fields.map { .fields(["key": .text($0.key), "value": value($0.value), "span": cut($0.range)]) }),
                ])
            } ?? .null,
            "headings": .list(headings.map {
                .fields(["level": .number(Double($0.level)), "text": .text($0.text), "anchor": .text($0.anchor), "span": cut($0.range)])
            }),
            "links": .list(links.map {
                .fields([
                    "kind": .text($0.kind.rawValue), "target": .text($0.target), "anchor": JSON($0.anchor), "label": JSON($0.label),
                    "span": cut($0.range), "target_span": cut($0.targetRange), "external": .bool($0.isExternal),
                ])
            }),
            "tags": .list(tags.map { .fields(["name": .text($0.name), "span": cut($0.range)]) }),
            "tasks": .list(tasks.map { .fields(["done": .bool($0.isDone), "text": .text($0.text), "span": cut($0.range), "mark": cut($0.mark)]) }),
            "blocks": .list(blocks.map {
                .fields([
                    "kind": .text($0.kind.rawValue), "text": .text($0.text), "section": $0.section.map { .number(Double($0)) } ?? .null,
                    "span": cut($0.range), "id": JSON($0.id),
                ])
            }),
        ])
    }
}
