import Foundation
@testable import MarkioText

/// 用例里带记号的文字：`‹…›` 是一段，`|` 是光标。
struct Marked: Equatable {
    var text = ""
    var ranges: [Range<Int>] = []
    var carets: [Carets.Caret] = []

    /// 只有 `‹…›` 的，竖线是普通的字。
    init(_ marked: String) {
        var units: [UInt16] = [], open: Int?
        for scalar in marked.unicodeScalars {
            switch scalar {
            case "‹": open = units.count
            case "›":
                ranges.append((open ?? units.count)..<units.count)
                open = nil
            default: units += Array(String(scalar).utf16)
            }
        }
        text = String(units: units)
    }

    /// `|` 是光标，选中的一段里贴着哪一头，光标就在哪一头。
    init(carets marked: String) {
        var units: [UInt16] = [], open: Int?, isBackward = false
        for scalar in marked.unicodeScalars {
            switch scalar {
            case "‹": (open, isBackward) = (units.count, false)
            case "|":
                if let open { isBackward = open == units.count } else { carets.append(Carets.Caret(anchor: units.count, head: units.count)) }
            case "›":
                let start = open ?? units.count
                carets.append(isBackward ? Carets.Caret(anchor: units.count, head: start) : Carets.Caret(anchor: start, head: units.count))
                open = nil
            default: units += Array(String(scalar).utf16)
            }
        }
        (text, ranges) = (String(units: units), carets.map(\.range))
    }

    static func put(_ carets: [Carets.Caret], in text: String) -> String {
        var units = text.units
        for caret in carets.reversed() {
            let range = caret.range, isBackward = caret.head < caret.anchor
            guard !range.isEmpty else { units.insert(u("|"), at: caret.head); continue }
            units.insert(contentsOf: (isBackward ? "›" : "|›").utf16, at: range.upperBound)
            units.insert(contentsOf: (isBackward ? "‹|" : "‹").utf16, at: range.lowerBound)
        }
        return String(units: units)
    }

    static func put(_ ranges: [Range<Int>], in text: String) -> String {
        var units = text.units
        for range in ranges.reversed() {
            units.insert(contentsOf: "›".utf16, at: range.upperBound)
            units.insert(contentsOf: "‹".utf16, at: range.lowerBound)
        }
        return String(units: units)
    }
}
