import MarkioLibrary
import SwiftUI

/// 打的像一句问话，先找两三句最像在说这件事的原文，不用模型。
@MainActor @Observable
final class Quotes {
    private(set) var found: [Cited] = []
    private(set) var asked = ""

    /// 不像问话、找得不准的都不摆。跟着 `task` 走，问的变了就作废。
    func look(_ words: String, in scope: Scope, _ model: AppModel) async {
        let words = words.trimmingCharacters(in: .whitespacesAndNewlines)
        guard Library.isQuestion(words) else { return found = [] }
        try? await Task.sleep(for: .milliseconds(200))
        guard !Task.isCancelled, let answer = try? await model.library.answers(words, in: scope, most: 3), !Task.isCancelled else { return }
        (found, asked) = (answer.match == .nothing ? [] : answer.found, words)
    }
}

/// 一句原文，和它出自哪里。
struct QuoteRow: View {
    let cited: Cited
    let question: String
    var size: CGFloat = 14
    var lines = 3
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(words).themed(.text, size, .ink).lineLimit(lines).lineSpacing(3)
            Text(source).themed(.ui, size - 2, .ink2).lineLimit(1).truncationMode(.middle)
        }
        .frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
        .accessibilityElement(children: .combine).accessibilityIdentifier("quote")
    }

    private var source: String { cited.section.isEmpty || cited.section == cited.card.name ? cited.card.name : cited.card.name + " · " + cited.section }

    private var words: AttributedString {
        cited.quote(for: question).parts.reduce(into: AttributedString()) { all, part in
            var one = AttributedString(part.text.replacing("\n", with: " "))
            if part.isHit { (one.backgroundColor, one.foregroundColor) = (skin.color(.mark), skin.color(.ink)) }
            all += one
        }
    }
}
