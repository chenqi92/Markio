import Foundation
import MarkioText
import Testing

@Suite struct GuessTests {
    private struct Cases: Decodable {
        struct Match: Decodable {
            var name, words, file: String
            var path: String?
            var marks: [[Int]]?
        }

        struct Order: Decodable {
            var name, words: String
            var names: [String]
            var paths: [String]?
        }

        var match: [Match]
        var order: [Order]
    }

    @Test func 几端一样的用例() throws {
        let url = URL(filePath: #filePath).deletingLastPathComponent().appending(path: "../../../../dialect/quick.json")
        let cases = try JSONDecoder().decode(Cases.self, from: Data(contentsOf: url))
        for one in cases.match {
            let guess = Guess(one.words, name: one.file, path: one.path ?? "")
            #expect(guess?.marks == one.marks?.map { $0[0]..<$0[1] }, "\(one.name)")
        }
        for one in cases.order {
            let paths = one.paths ?? one.names, scores = zip(one.names, paths).map { Guess(one.words, name: $0, path: $1)?.score ?? .min }
            #expect(scores == scores.sorted(by: >) && Set(scores).count == scores.count && !scores.contains(.min), "\(one.name)：\(scores)")
        }
    }
}
