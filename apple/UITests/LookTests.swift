import XCTest

/// 每一屏拍一张，换主题、换设备时对着看。
final class LookTests: XCTestCase {
    @MainActor
    func testShelf() {
        let app = XCUIApplication()
        app.launch()
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 10))
        let shot = XCTAttachment(screenshot: app.screenshot())
        (shot.name, shot.lifetime) = ("书架", .keepAlways)
        add(shot)
    }
}
