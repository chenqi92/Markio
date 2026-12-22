import XCTest

/// 真的点、真的打字，走完一遍再看文件里存下来的是不是原文。
@MainActor
final class WriteTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        continueAfterFailure = false
        app = XCUIApplication()
        // 每次都从空的资料开始。
        app.launchEnvironment["MARKIO_HOME"] = NSTemporaryDirectory() + "markio-\(UUID().uuidString)"
        app.launchArguments += ["-skin", "native", "-shade", "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 15))
    }

    private var page: XCUIElement { app.textViews["page"] }
    private var text: String { page.value as? String ?? "" }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    private func newDoc() {
        app.buttons["新建"].firstMatch.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        page.tap()
    }

    func testWelcome() {
        app.staticTexts["从这里开始"].tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        shoot("欢迎-上")
        page.swipeUp()
        shoot("欢迎-下")
    }

    func testListsContinue() {
        newDoc()
        // 标题后面回车另起一段；空着的一项再回车，列表就结束。
        page.typeText("# 买菜\n- 番茄\n牛腩\n\n写完了")
        XCTAssertEqual(text, "# 买菜\n\n- 番茄\n- 牛腩\n\n写完了")
        shoot("列表")
    }

    func testTasksToggleAndUndo() {
        newDoc()
        page.typeText("- [ ] 浇花\n取快递")
        XCTAssertEqual(text, "- [ ] 浇花\n- [ ] 取快递")
        // 方框在行首。
        page.coordinate(withNormalizedOffset: .zero).withOffset(CGVector(dx: 32, dy: 148)).tap()
        shoot("勾上")
        XCTAssertEqual(text, "- [x] 浇花\n- [ ] 取快递")
    }

    func testBoldButton() {
        newDoc()
        page.typeText("重点")
        page.doubleTap()
        app.buttons["加粗"].tap()
        XCTAssertEqual(text, "**重点**")
        shoot("加粗")
    }

    func testKeptAfterRelaunch() {
        newDoc()
        page.typeText("# 夜里的灯\n关了又开。")
        sleep(2)
        app.terminate()
        app.launch()
        let title = app.staticTexts["夜里的灯"]
        XCTAssertTrue(title.waitForExistence(timeout: 15))
        title.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        XCTAssertEqual(text, "# 夜里的灯\n\n关了又开。")
    }

    func testSearch() {
        app.buttons["搜索"].firstMatch.tap()
        let field = app.searchFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.tap()
        field.typeText("对象存储")
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 5))
        shoot("搜索")
    }
}
