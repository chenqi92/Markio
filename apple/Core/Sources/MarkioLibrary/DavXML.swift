import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

/// PROPFIND 的回应。
enum DavXML {
    struct Entry: Equatable {
        var href = ""
        var isFolder = false
        var size: Int?
        var tag: String?
        var modified: String?
        /// 对面单独给这一条的状态，没说就是正常。
        var status = 200
    }

    static let ask = Data("""
    <?xml version="1.0" encoding="utf-8"?>\
    <propfind xmlns="DAV:"><prop><resourcetype/><getcontentlength/><getlastmodified/><getetag/></prop></propfind>
    """.utf8)

    /// 只认写完整的 multistatus。登录页、断在半路的、空的都是读不懂。
    static func read(_ body: Data) -> [Entry]? {
        let reader = Reader()
        guard XMLReading.run(body, reader), reader.isAnswer, reader.isWhole, !reader.entries.isEmpty else { return nil }
        return reader.entries
    }

    private final class Reader: NSObject, XMLParserDelegate {
        var isAnswer = false
        /// 最外面那一层收了尾。断在半截的，有的系统照样说读通了。
        var isWhole = false
        var entries: [Entry] = []
        private var path: [String] = []
        private var text = ""
        private var entry = Entry()
        /// 一组属性先收着，等看到这一组的状态是 200 才算数。
        private var props = Entry()

        func parser(_: XMLParser, didStartElement name: String, namespaceURI uri: String?, qualifiedName _: String?, attributes _: [String: String] = [:]) {
            if path.isEmpty { isAnswer = name == "multistatus" && uri == "DAV:" }
            let name = uri == "DAV:" ? name : "?"
            path.append(name)
            text = ""
            switch name {
            case "response": entry = Entry()
            case "propstat": (props, props.status) = (Entry(), 200)
            case "collection" where path.dropLast().last == "resourcetype": props.isFolder = true
            default: break
            }
        }

        func parser(_: XMLParser, foundCharacters more: String) { text += more }
        func parser(_: XMLParser, foundCDATA more: Data) { text += String(decoding: more, as: UTF8.self) }

        func parser(_: XMLParser, didEndElement _: String, namespaceURI _: String?, qualifiedName _: String?) {
            let (name, parent) = (path.removeLast(), path.last)
            isWhole = path.isEmpty
            let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
            switch (name, parent) {
            case ("href", "response"): entry.href = value
            case ("status", "response"): entry.status = Self.code(value)
            case ("status", "propstat"): props.status = Self.code(value)
            case ("getcontentlength", "prop"): props.size = Int(value)
            case ("getetag", "prop"): props.tag = value.isEmpty ? nil : value
            case ("getlastmodified", "prop"): props.modified = value.isEmpty ? nil : value
            case ("propstat", _) where 200..<300 ~= props.status:
                entry.isFolder = entry.isFolder || props.isFolder
                entry.size = entry.size ?? props.size
                entry.tag = entry.tag ?? props.tag
                entry.modified = entry.modified ?? props.modified
            case ("response", _): entries.append(entry)
            default: break
            }
            text = ""
        }

        private static func code(_ line: String) -> Int { line.split(separator: " ").compactMap { Int($0) }.first ?? 0 }
    }
}

enum XMLReading {
    /// 读不通就是假。读通了还要看最外面那一层有没有收尾。
    static func run(_ body: Data, _ delegate: any XMLParserDelegate) -> Bool {
        let parser = XMLParser(data: body)
        parser.shouldProcessNamespaces = true
        parser.shouldResolveExternalEntities = false
        parser.delegate = delegate
        return parser.parse()
    }
}
