import XCTest

/// 用手指写一张，放进文档，再点开接着写。
@MainActor
final class InkTests: XCTestCase {
    func testWriteAndContinue() {
        continueAfterFailure = false
        let app = XCUIApplication()
        app.launchEnvironment["MARKIO_HOME"] = NSTemporaryDirectory() + "markio-\(UUID().uuidString)"
        app.launchArguments += ["-skin", "native", "-shade", "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 15))
        app.buttons["新建"].firstMatch.tap()
        let page = app.textViews["page"]
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        page.tap()
        page.typeText("写一张")
        app.buttons["手写"].firstMatch.tap()

        let paper = app.scrollViews["paper"].firstMatch
        XCTAssertTrue(paper.waitForExistence(timeout: 8))
        XCTAssertFalse(app.buttons["完成"].isEnabled)
        let at = { (x: Double, y: Double) in paper.coordinate(withNormalizedOffset: CGVector(dx: x, dy: y)) }
        at(0.2, 0.3).press(forDuration: 0.05, thenDragTo: at(0.75, 0.3))
        at(0.48, 0.22).press(forDuration: 0.05, thenDragTo: at(0.48, 0.5))
        at(0.48, 0.36).press(forDuration: 0.05, thenDragTo: at(0.25, 0.5))
        shoot("画布")
        app.buttons["完成"].tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        sleep(2)
        XCTAssertTrue((page.value as? String ?? "").contains(".svg"), page.value as? String ?? "")
        shoot("放进文档")

        // 点一下图，接着写。
        page.coordinate(withNormalizedOffset: .zero).withOffset(CGVector(dx: 160, dy: 260)).tap()
        XCTAssertTrue(paper.waitForExistence(timeout: 8))
        sleep(1)
        shoot("接着写")
    }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }
}
