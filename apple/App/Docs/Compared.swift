import MarkioText
import SwiftUI

/// 一份原文，和 `other` 不一样的字垫着荧光。
struct Compared: View {
    let text: String
    let other: String
    @Environment(\.skin) private var skin
    @State private var marks = [Range<Int>]()

    var body: some View {
        Text(marked).themed(.text, 15).lineSpacing(6).textSelection(.enabled)
            .frame(maxWidth: .infinity, alignment: .leading)
            .task(id: [text, other]) {
                let (text, other) = (text, other)
                marks = await Task.detached { Compare.marks(from: other, to: text) }.value
            }
    }

    private var marked: AttributedString {
        var (out, at, from) = (AttributedString(), 0, text.startIndex)
        // 顺着往后走，长文也只走一遍。
        func piece(to end: Int, isMarked: Bool) {
            guard let next = text.utf16.index(from, offsetBy: end - at, limitedBy: text.endIndex), next > from else { return }
            var part = AttributedString(text[from..<next])
            if isMarked { (part.backgroundColor, part.foregroundColor) = (skin.color(.mark), skin.color(.ink)) }
            out += part
            (at, from) = (end, next)
        }
        for mark in marks {
            piece(to: mark.lowerBound, isMarked: false)
            piece(to: mark.upperBound, isMarked: true)
        }
        if from < text.endIndex { out += AttributedString(text[from...]) }
        return out
    }
}
