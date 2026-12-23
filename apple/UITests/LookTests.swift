import XCTest

/// 每一屏走一遍、拍一张，换主题、换设备时对着看。
///
/// 用 `TEST_RUNNER_SKIN`、`TEST_RUNNER_SHADE` 换主题和明暗。
@MainActor
final class LookTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        continueAfterFailure = false
        app = XCUIApplication()
        let environment = ProcessInfo.processInfo.environment
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light"]
        app.launch()
    }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    func testWalk() {
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 15))
        shoot("书架")
        app.buttons["更多"].firstMatch.tap()
        shoot("书架菜单")
        app.buttons["设置"].firstMatch.tap()
        XCTAssertTrue(app.staticTexts["主题"].waitForExistence(timeout: 5))
        shoot("设置")
        app.buttons["完成"].firstMatch.tap()

        app.buttons.matching(NSPredicate(format: "label MATCHES '.*，[0-9]+ 篇'")).firstMatch.tap()
        shoot("文集")
    }

    /// 打开一篇，写几个字。
    func testWrite() {
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 15))
        app.buttons.matching(NSPredicate(format: "label CONTAINS '前' OR label CONTAINS '从这里开始'")).firstMatch.tap()
        let page = app.textViews["page"]
        XCTAssertTrue(page.waitForExistence(timeout: 10))
        shoot("打开")
        page.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.3)).tap()
        XCTAssertTrue(app.buttons["加粗"].waitForExistence(timeout: 5))
        shoot("在写")
        app.buttons["手写"].firstMatch.tap()
        XCTAssertTrue(app.buttons["完成"].waitForExistence(timeout: 5))
        shoot("手写")
    }
}
