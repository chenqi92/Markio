import XCTest

/// 每一屏走一遍、拍一张，换主题、换设备时对着看。
///
/// 用 `TEST_RUNNER_SKIN`、`TEST_RUNNER_SHADE` 换主题和明暗，`TEST_RUNNER_LIBRARY` 指到一份准备好的资料。
@MainActor
final class LookTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        continueAfterFailure = false
        app = XCUIApplication()
        let environment = ProcessInfo.processInfo.environment
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light"]
        app.launchEnvironment["MARKIO_HOME"] = environment["LIBRARY"]
        app.launch()
    }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    func testWalk() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上是侧栏") }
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

    private func press(_ name: String) {
        let button = app.buttons[name].firstMatch
        // 平板的侧栏收着，先打开。
        if UIDevice.current.userInterfaceIdiom == .pad, !button.waitForExistence(timeout: 3) || !button.isHittable { app.navigationBars.buttons.firstMatch.tap() }
        XCTAssertTrue(button.waitForExistence(timeout: 5), "没有“\(name)”")
        button.tap()
        sleep(1)
    }

    /// 手机上下面那几个标签，还有从“更多”进去的。
    func testEveryPlace() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上是侧栏") }
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 15))
        press("文档")
        shoot("文档")
        press("待办")
        shoot("待办")
        press("搜索")
        shoot("搜索")
        let field = app.searchFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.tap()
        field.typeText("备份")
        sleep(2)
        shoot("搜到")
        if app.buttons["关闭"].exists { press("关闭") } else if app.buttons["Close"].exists { press("Close") }
        press("书架")
        press("更多")
        press("回收站")
        shoot("回收站")
        app.navigationBars.buttons.firstMatch.tap()
        press("新建")
        shoot("新建")
    }

    /// 平板横着，侧栏里的每一栏。
    func testDesk() throws {
        guard UIDevice.current.userInterfaceIdiom == .pad else { throw XCTSkip("只在平板上看") }
        XCUIDevice.shared.orientation = .landscapeLeft
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 15))
        shoot("书架")
        let all = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '全部 '")).firstMatch
        if all.exists {
            all.tap()
            sleep(1)
            shoot("书架-全部")
        }
        press("文档")
        XCTAssertTrue(app.textViews["page"].waitForExistence(timeout: 5), "选了一栏就摆出第一篇")
        shoot("文档")
        press("待办")
        shoot("待办")
        press("搜索")
        shoot("搜索")
        press("设置")
        shoot("设置")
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

    /// 有公式、流程图和代码的一篇。资料里没有就不看。
    func testDrawn() throws {
        let title = app.staticTexts["冲泡温度怎么算"].firstMatch
        guard title.waitForExistence(timeout: 12) else { throw XCTSkip("没有这一篇") }
        title.tap()
        XCTAssertTrue(app.textViews["page"].waitForExistence(timeout: 8))
        sleep(3)
        shoot("公式图表")
        app.textViews["page"].swipeUp()
        sleep(1)
        shoot("代码表格")
    }
}
