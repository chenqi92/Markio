import Foundation
import MarkioLibrary

/// 书架上的一本：来源里最外层的一个文件夹。没放进文件夹的那些，合成一本，用来源的名字。
struct Book: Identifiable, Hashable {
    typealias ID = String

    let id: ID
    let place: Place.ID
    let folder: String
    let name: String
    let count: Int
    /// 用第几种封皮颜色。定下来就不变，加了新的也不会让别的跟着换颜色。
    let color: Int

    /// 真的是一个文件夹，能改名、能整个删掉。
    var isFolder: Bool { !folder.isEmpty }

    /// 封面上的大字。
    var glyph: String { String(name.first { $0.isLetter || $0.isNumber } ?? "记") }

    /// 印在封面上分几行。几行差不多长，“帮助中心”分成两个两个，不把最后一个字单独留下。`room` 是一行放得下几个汉字。
    func lines(room: Double) -> String {
        // 汉字一个一个断，西文整个词断。
        var words: [(text: String, width: Double)] = []
        for letter in name {
            let isWide = (letter.unicodeScalars.first?.value ?? 0) >= 0x2E80
            if let last = words.last, !isWide, let end = last.text.last, end != " ", (end.unicodeScalars.first?.value ?? 0) < 0x2E80 {
                words[words.count - 1] = (last.text + String(letter), last.width + 0.6)
            } else {
                words.append((String(letter), isWide ? 1 : 0.6))
            }
        }
        func wrap(_ room: Double) -> [String] {
            var lines = [""], used = 0.0
            for word in words {
                if used > 0, used + word.width > room + 0.001 { (lines, used) = (lines + [""], 0) }
                lines[lines.count - 1] += word.text
                used += word.width
            }
            return lines.map { $0.trimmingCharacters(in: .whitespaces) }
        }
        var best = wrap(room), narrower = room - 0.25
        guard best.count > 1 else { return name }
        while narrower >= 1, case let next = wrap(narrower), next.count == best.count { (best, narrower) = (next, narrower - 0.25) }
        return best.joined(separator: "\n")
    }

    static func id(of card: DocCard) -> ID { "\(card.place)/\(top(card))" }

    private static func top(_ card: DocCard) -> String {
        card.path.firstIndex(of: "/").map { String(card.path[..<$0]) } ?? ""
    }

    /// 常写的排在前面。
    @MainActor
    static func sort(_ docs: [DocCard], places: [Place], empty: [(place: Place.ID, folder: String)] = []) -> [Book] {
        var counts: [ID: Int] = [:], order: [DocCard] = []
        for card in docs {
            let id = id(of: card)
            if counts[id] == nil { order.append(card) }
            counts[id, default: 0] += 1
        }
        // 刚建的、还空着的，放在最前面，马上就要往里写。
        let fresh = empty.map { (id: "\($0.place)/\($0.folder)", $0.place, $0.folder) }.filter { counts[$0.id] == nil }
        let colors = colors(for: order.map(id(of:)) + fresh.map(\.id))
        return fresh.map { Book(id: $0.id, place: $0.1, folder: $0.2, name: $0.2, count: 0, color: colors[$0.id] ?? 0) } + order.map { card in
            let id = id(of: card), folder = top(card)
            let name = folder.isEmpty ? places.first { $0.id == card.place }?.name ?? "随手记" : folder
            return Book(id: id, place: card.place, folder: folder, name: name, count: counts[id] ?? 0, color: colors[id] ?? 0)
        }
    }

    @MainActor
    private static func colors(for ids: [ID]) -> [ID: Int] {
        let key = "bookColors"
        var known = UserDefaults.standard.dictionary(forKey: key) as? [ID: Int] ?? [:]
        let fresh = ids.filter { known[$0] == nil }
        guard !fresh.isEmpty else { return known }
        for id in fresh { known[id] = (known.values.max() ?? -1) + 1 }
        UserDefaults.standard.set(known, forKey: key)
        return known
    }
}
