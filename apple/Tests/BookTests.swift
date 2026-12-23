import XCTest

@testable import Markio

final class BookTests: XCTestCase {
    /// 几行差不多长，不把最后一个字单独留下。
    func testCoverTitleBreaksEvenly() {
        let wants = ["帮助中心": "帮助\n中心", "茶与水": "茶与水", "家里的网络": "家里的\n网络", "Travel notes": "Travel\nnotes", "记": "记", "": ""]
        for (name, want) in wants {
            let book = Book(id: "a", place: UUID(), folder: "", name: name, count: 1, color: 0)
            XCTAssertEqual(book.lines(room: 74 / 19), want)
        }
    }
}
