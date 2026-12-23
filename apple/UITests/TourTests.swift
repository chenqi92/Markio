import XCTest

/// 平板横过来走一遍，删掉的放得回来。
@MainActor
final class TourTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        continueAfterFailure = false
        app = XCUIApplication()
        let environment = ProcessInfo.processInfo.environment
        app.launchEnvironment["MARKIO_HOME"] = NSTemporaryDirectory() + "markio-\(UUID().uuidString)"
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 15))
    }

    override func tearDown() async throws { XCUIDevice.shared.orientation = .portrait }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    private var page: XCUIElement { app.textViews["page"] }

    private func write(_ text: String) {
        app.buttons["新建"].firstMatch.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        page.tap()
        page.typeText(text)
        sleep(2)
    }

    /// 去某一栏。平板的侧栏收着就先打开，手机上在“更多”里。
    private func go(_ name: String) {
        let entry = app.buttons[name].firstMatch
        if !entry.waitForExistence(timeout: 2) || !entry.isHittable {
            if UIDevice.current.userInterfaceIdiom == .pad { app.navigationBars.buttons.firstMatch.tap() } else { app.buttons["更多"].firstMatch.tap() }
        }
        XCTAssertTrue(entry.waitForExistence(timeout: 5), app.debugDescription)
        entry.tap()
        sleep(1)
    }

    func testBin() {
        write("要删的一篇")
        shoot("在写")
        app.buttons["更多"].firstMatch.tap()
        app.buttons["删除"].firstMatch.tap()
        go("回收站")
        let back = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '放回：'")).firstMatch
        XCTAssertTrue(back.waitForExistence(timeout: 5))
        shoot("回收站")
        back.tap()
        XCTAssertTrue(app.staticTexts["回收站是空的"].waitForExistence(timeout: 5))
        shoot("放回以后")
    }

    /// 平板横过来，列表和正文并排。
    func testLandscape() throws {
        guard UIDevice.current.userInterfaceIdiom == .pad else { throw XCTSkip("只在平板上看") }
        write("横过来也还在")
        XCUIDevice.shared.orientation = .landscapeLeft
        sleep(2)
        XCTAssertTrue((page.value as? String ?? "").contains("横过来也还在"))
        shoot("横屏-写")
        app.buttons["大纲和链接"].firstMatch.tap()
        sleep(1)
        shoot("横屏-大纲")
        app.buttons["大纲和链接"].firstMatch.tap()
        go("文档")
        shoot("横屏-并排")
        go("书架")
        shoot("横屏-书架")
    }
}
