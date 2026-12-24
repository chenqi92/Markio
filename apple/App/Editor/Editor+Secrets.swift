import CoreTransferable
import Foundation
import MarkioText

/// 账号块只给自己看：念出来的、分享的、拖到别处的、交给系统改写的，里面都没有它。自己选中了拷贝不管。
extension Editor {
    /// 现在哪几段是账号块。同一份文字只找一次。
    var secrets: [Range<Int>] {
        guard isDoc else { return [] }
        let text = draft.text
        if found.text != text {
            let isFenced = text.contains("```") || text.contains("~~~")
            found = (text, isFenced ? analyze(text).blocks.filter { $0.kind == .credential }.map(\.range) : [])
        }
        return found.ranges
    }

    func holdsSecret(_ range: NSRange) -> Bool { Range(range).map { range in secrets.contains { $0.overlaps(range) } } ?? false }

    /// 给别人的那一份原文。
    var handed: String { Secrets.strip(draft.text).text }

    /// 选中的那几段，没选就是整篇。碰到账号块就不带，只选了半块也一样。
    var picked: String {
        let units = draft.units, select = selection.flatMap { Range($0) }?.clamped(to: 0..<units.count) ?? 0..<0
        let range = select.isEmpty ? 0..<units.count : select
        var out: [UInt16] = [], at = range.lowerBound
        for secret in secrets where secret.overlaps(range) {
            out += units[at..<max(at, secret.lowerBound)]
            at = max(at, min(secret.upperBound, range.upperBound))
        }
        return String(decoding: out + units[at..<range.upperBound], as: UTF16.self)
    }

    /// 换成一样长的点，念到第几个字还对得上。
    static func masked(_ words: String, _ hidden: [NSRange]) -> String {
        let out = NSMutableString(string: words)
        for range in hidden { out.replaceOccurrences(of: "[^\n]", with: "•", options: .regularExpression, range: NSIntersectionRange(range, NSRange(location: 0, length: out.length))) }
        return out as String
    }
}

/// 分享出去的原文。真要给的时候才去取，取到的是最新的。
struct Handed: Transferable {
    let editor: Editor
    static var transferRepresentation: some TransferRepresentation { ProxyRepresentation { one in await one.editor.handed } }
}

extension CodeView {
    /// 旁白念的。光标在里面的才照原文念，和排版那一面一样。没有要遮的就是空的。
    var spoken: String? {
        guard let editor, !isRetired else { return nil }
        let hidden = editor.secrets.map { NSRange(shown($0.lowerBound)..<shown($0.upperBound)) }.filter { !(selection.location >= $0.location && NSMaxRange(selection) <= NSMaxRange($0)) }
        return hidden.isEmpty ? nil : Editor.masked(raw as String, hidden)
    }
}
