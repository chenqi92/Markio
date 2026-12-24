import Foundation
@testable import MarkioText
import Testing

/// 快的那条路和老老实实做的一样。
@Suite struct TermsTests {
    private static let bits = ["茶", "水温", "能不能", "是不是什么", "how", "to", " ", "怎么", "会议", "要点", "的", "15", "分钟", ".", "3.5", "ed", "ing", "Water", "waters", "，", "\n", "请问一下", "can", "i", "可以", "可不可以", "v2", "-", "度", "%", "太烫了", "你好", "Ｈ", "ß", "é"]

    private func text(_ dice: inout some RandomNumberGenerator, _ count: Int) -> String { (0..<count).map { _ in Self.bits.randomElement(using: &dice)! }.joined() }

    /// 一个词一个词地换，后面的看得见前面留下的空格。
    private func plain(_ text: [Unicode.Scalar]) -> [Unicode.Scalar] {
        var text = String(String.UnicodeScalarView(text))
        for word in Terms.askingWords { text = text.replacingOccurrences(of: String(String.UnicodeScalarView(word)), with: " ", options: .literal) }
        return Array(text.unicodeScalars)
    }

    @Test func 去掉问话的词() {
        var dice = Dice(11)
        for _ in 0..<3000 {
            let own = Terms.fold(text(&dice, 12))
            #expect(Terms.asked(own) == plain(own), "\(String(String.UnicodeScalarView(own)))")
        }
        #expect(String(String.UnicodeScalarView(Terms.asked(Array("how怎么to去".unicodeScalars)))) == " 去")
    }

    @Test func 只找那几个() {
        var dice = Dice(7)
        for _ in 0..<3000 {
            let some = Terms.of(text(&dice, 6)), own = text(&dice, 24)
            #expect(Terms.of(own, among: .init(some)) == Terms.of(own).intersection(some), "\(own) \(some)")
        }
    }
}
