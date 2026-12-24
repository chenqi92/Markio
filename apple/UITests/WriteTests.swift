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
        // 光标已经在里面了，不用再点一下。
        let isReady = expectation(for: NSPredicate(format: "hasKeyboardFocus == true"), evaluatedWith: page)
        wait(for: [isReady], timeout: 5)
    }

    private var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }

    /// 平板竖着的时候侧栏是收起来的。
    private func showSide(_ button: String) {
        if !app.buttons[button].firstMatch.waitForExistence(timeout: 2) || !app.buttons[button].firstMatch.isHittable { app.navigationBars.buttons.firstMatch.tap() }
        XCTAssertTrue(app.buttons[button].firstMatch.waitForExistence(timeout: 5))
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
        // 方框在行首。平板上字不铺满，离纸边远一些。
        if isPad { app.coordinate(withNormalizedOffset: .zero).withOffset(CGVector(dx: 96, dy: 177)).tap() } else { page.coordinate(withNormalizedOffset: .zero).withOffset(CGVector(dx: 32, dy: 148)).tap() }
        shoot("勾上")
        XCTAssertEqual(text, "- [x] 浇花\n- [ ] 取快递")
        // 光标还在后面那一行，接着写就是。
        page.typeText("！")
        XCTAssertEqual(text, "- [x] 浇花\n- [ ] 取快递！")
        sleep(1)
        shoot("勾完接着写")
    }

    func testBoldButton() {
        newDoc()
        page.typeText("重点")
        page.doubleTap()
        app.buttons["加粗"].tap()
        XCTAssertEqual(text, "**重点**")
        shoot("加粗")
    }

    /// 没起名字的，用第一句当名字；打开了没写的，不留下来。
    func testNamesItself() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上不用退出来") }
        newDoc()
        page.typeText("买点番茄回来。晚上做牛腩")
        app.navigationBars.buttons.firstMatch.tap()
        XCTAssertTrue(app.staticTexts["买点番茄回来"].waitForExistence(timeout: 8))
        newDoc()
        app.navigationBars.buttons.firstMatch.tap()
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 5))
        sleep(2)
        XCTAssertFalse(app.staticTexts["未命名"].exists)
        shoot("自己起名")
    }

    func testKeptAfterRelaunch() {
        newDoc()
        page.typeText("# 夜里的灯\n关了又开。")
        sleep(2)
        app.terminate()
        app.launch()
        // 平板上关之前开着的标签照样开着。
        if !isPad {
            let title = app.staticTexts["夜里的灯"]
            XCTAssertTrue(title.waitForExistence(timeout: 15))
            title.tap()
        }
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        XCTAssertEqual(text, "# 夜里的灯\n\n关了又开。")
    }

    func testSearch() {
        if isPad { showSide("搜索") }
        app.buttons["搜索"].firstMatch.tap()
        let field = isPad ? app.textFields.firstMatch : app.searchFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.tap()
        field.typeText("对象存储")
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 5))
        shoot("搜索")
    }
}
