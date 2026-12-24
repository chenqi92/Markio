import MarkioText
import Testing

/// 旧字新字放在一篇里看。
@Suite struct MixedTests {
    private static func shown(_ old: String, _ new: String) -> String {
        Compare.mixed(from: old, to: new).map { piece in
            switch piece.sort {
            case .kept: piece.text
            case .gone: "(-\(piece.text))"
            case .new: "(+\(piece.text))"
            }
        }.joined()
    }

    @Test(arguments: [
        ("今天天气不错", "今天天气很好", "今天天气(-不错)(+很好)"),
        ("一样的", "一样的", "一样的"),
        ("", "全是新的", "(+全是新的)"),
        ("全删了", "", "(-全删了)"),
        ("头一行\n第二行要改一下\n末行", "头一行\n第二行改了一下\n末行", "头一行\n第二行(-要)改(+了)一下\n末行"),
        ("这一段完全重写", "换成另外几个字吧", "(-这一段完全重写\n)(+换成另外几个字吧)"),
        ("- 甲\n- 乙", "- 甲\n- 乙\n- 丙", "- 甲\n- 乙\n(+- 丙)"),
    ])
    func 改动小的只标改过的词(_ old: String, _ new: String, _ shown: String) { #expect(Self.shown(old, new) == shown) }

    @Test func 去掉划掉的就是新的() {
        var dice = Dice(5)
        func text() -> String { (0..<dice.roll(0...14)).map { _ in ["甲", "乙", "ab", " ", "\n", "，"][dice.roll(0...5)] }.joined() }
        for _ in 0..<2_000 {
            let (old, new) = (text(), text()), pieces = Compare.mixed(from: old, to: new)
            #expect(pieces.filter { $0.sort != .gone }.map(\.text).joined().filter { $0 != "\n" } == new.filter { $0 != "\n" })
            #expect(pieces.filter { $0.sort != .new }.map(\.text).joined().filter { $0 != "\n" } == old.filter { $0 != "\n" })
        }
    }
}
