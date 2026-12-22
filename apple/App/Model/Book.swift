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

    /// 封面上的大字。
    var glyph: String { String(name.first { $0.isLetter || $0.isNumber } ?? "记") }

    static func id(of card: DocCard) -> ID { "\(card.place)/\(top(card))" }

    private static func top(_ card: DocCard) -> String {
        card.path.firstIndex(of: "/").map { String(card.path[..<$0]) } ?? ""
    }

    /// 常写的排在前面。
    @MainActor
    static func sort(_ docs: [DocCard], places: [Place]) -> [Book] {
        var counts: [ID: Int] = [:], order: [DocCard] = []
        for card in docs {
            let id = id(of: card)
            if counts[id] == nil { order.append(card) }
            counts[id, default: 0] += 1
        }
        let colors = colors(for: order.map(id(of:)))
        return order.map { card in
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
