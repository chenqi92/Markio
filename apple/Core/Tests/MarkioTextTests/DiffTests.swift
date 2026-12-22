import MarkioText
import Testing

@Suite struct DiffTests {
    private static func spots(_ old: String, _ new: String) -> [String] {
        Diff.changes(Array(old), Array(new)).map { "\($0.old.lowerBound)-\($0.old.upperBound):\($0.new.lowerBound)-\($0.new.upperBound)" }
    }

    /// 一样短的改法有好几种，每台设备要挑同一种，不然合出来的不一样。这几组换过算法的标准库新旧两版挑得就不同。
    @Test(arguments: [
        ("aaba", "bba", ["0-2:0-1"]), ("ba", "aaa", ["0-1:0-2"]), ("b", "cbeab", ["0-0:0-4"]), ("fcc", "bbc", ["0-2:0-2"]), ("bbea", "eea", ["0-2:0-1"]),
    ])
    func 一样短的改法总挑同一种(_ old: String, _ new: String, _ spots: [String]) { #expect(Self.spots(old, new) == spots) }

    @Test func 照着改得到新的那一份() {
        var dice = Dice(13)
        for _ in 0..<3_000 {
            let old = (0..<dice.roll(0...12)).map { _ in dice.roll(0...3) }
            let new = (0..<dice.roll(0...12)).map { _ in dice.roll(0...3) }
            var (out, at) = ([Int](), 0)
            for change in Diff.changes(old, new) {
                out += old[at..<change.old.lowerBound] + new[change.new]
                at = change.old.upperBound
            }
            #expect(out + old[at...] == new)
        }
    }
}
