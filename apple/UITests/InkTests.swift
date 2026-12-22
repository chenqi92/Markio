import XCTest

final class InkTests: XCTestCase {
    @MainActor
    func test写几笔擦一笔再撤销() {
        let app = XCUIApplication()
        app.launch()
        let paper = app.otherElements["paper"]
        XCTAssertTrue(paper.waitForExistence(timeout: 10))
        for row in 0..<4 {
            let y = 0.2 + Double(row) * 0.12
            let from = paper.coordinate(withNormalizedOffset: CGVector(dx: 0.15, dy: y))
            let to = paper.coordinate(withNormalizedOffset: CGVector(dx: 0.7, dy: y + 0.05))
            from.press(forDuration: 0.01, thenDragTo: to, withVelocity: .fast, thenHoldForDuration: 0)
        }
        attach("写了四笔")
        app.buttons["橡皮"].tap()
        paper.coordinate(withNormalizedOffset: CGVector(dx: 0.4, dy: 0.12))
            .press(forDuration: 0.01, thenDragTo: paper.coordinate(withNormalizedOffset: CGVector(dx: 0.45, dy: 0.75)))
        attach("竖着擦过去")
        app.buttons["撤销"].tap()
        attach("撤销以后")
    }

    @MainActor
    private func attach(_ name: String) {
        let picture = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        picture.name = name
        picture.lifetime = .keepAlways
        add(picture)
    }
}
