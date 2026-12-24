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
        // 前一条测试也许停在源码，这里都从排好的那一面看起。
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light", "-opensIn", "page"]
        app.launchEnvironment["MARKIO_HOME"] = environment["LIBRARY"]
        app.launchEnvironment["MARKIO_PAUSE"] = "8"
        app.launch()
    }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    func testWalk() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上是侧栏") }
        home()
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

    /// 从书架开始。平板重开会回到上次那一篇，先点一下书架。
    private func home() {
        XCTAssertTrue(app.buttons["书架"].firstMatch.waitForExistence(timeout: 15))
        if UIDevice.current.userInterfaceIdiom == .pad { app.buttons["书架"].firstMatch.tap() }
        XCTAssertTrue(app.staticTexts["最近"].waitForExistence(timeout: 15))
    }

    private func press(_ name: String) {
        let button = app.buttons[name].firstMatch
        // 平板的侧栏收着，先打开。
        if UIDevice.current.userInterfaceIdiom == .pad, !button.waitForExistence(timeout: 3) || !button.isHittable { app.navigationBars.buttons.firstMatch.tap() }
        XCTAssertTrue(button.waitForExistence(timeout: 5), "没有“\(name)”")
        button.tap()
        sleep(1)
    }

    /// 换看法。一碰就放的假点击，顶上这一排偶尔不认，按住一小会儿，和人点的差不多。
    private func choose(_ name: String) {
        let button = app.buttons[name].firstMatch
        XCTAssertTrue(button.waitForExistence(timeout: 5), "没有“\(name)”")
        button.press(forDuration: 0.1)
        sleep(1)
    }

    /// 从侧栏的“茶与水”里打开一篇。前一条测试也许已经把文件夹展开了。
    private func open(_ name: String) -> Bool {
        press("文件")
        let doc = app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", name)).firstMatch
        if !doc.waitForExistence(timeout: 2) {
            let folder = app.buttons["茶与水"].firstMatch
            guard folder.waitForExistence(timeout: 5) else { return false }
            folder.tap()
        }
        guard doc.waitForExistence(timeout: 5) else { return false }
        doc.tap()
        return true
    }

    /// 等排好的那一面。上次停在源码的，照上次的来是对的，这里自己换过去。
    private func laidOut(_ line: UInt = #line) {
        if !app.textViews["page"].waitForExistence(timeout: 5) {
            XCTAssertTrue(app.textViews["code"].exists, "两面都没有", line: line)
            choose("排版")
        }
        XCTAssertTrue(app.textViews["page"].waitForExistence(timeout: 8), line: line)
    }

    /// 手机上下面那几个标签，还有从“更多”进去的。
    func testEveryPlace() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上是侧栏") }
        home()
        press("文件")
        shoot("文件")
        // 一层一层点进去，长按是和电脑上一样的菜单。
        let folder = app.buttons["茶与水"].firstMatch
        if !folder.exists { app.cells.containing(.button, identifier: nil).element(boundBy: app.cells.count - 1).tap() }
        if folder.waitForExistence(timeout: 5) {
            folder.press(forDuration: 1.2)
            sleep(1)
            shoot("文件菜单")
            app.coordinate(withNormalizedOffset: CGVector(dx: 0.9, dy: 0.9)).tap()
            sleep(1)
            folder.tap()
            XCTAssertTrue(app.buttons.matching(NSPredicate(format: "label BEGINSWITH '冲泡温度怎么算'")).firstMatch.waitForExistence(timeout: 5))
            sleep(1)
            shoot("文件夹里")
            app.navigationBars.buttons.firstMatch.tap()
        }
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

    /// 手机上没有标签页，靠“最近”切回刚才的那一篇，字和位置都在。
    func testSwitching() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上是标签") }
        home()
        press("新建")
        let page = app.textViews["page"]
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        page.typeText("# 临时想到的\n\n先记一句")
        sleep(2)
        app.navigationBars.buttons.firstMatch.tap()
        press("文件")
        press("茶与水")
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH '冲泡温度怎么算'")).firstMatch.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        // 退回来还在刚才那个文件夹里，再退一层是“最近”。
        app.navigationBars.buttons.firstMatch.tap()
        XCTAssertTrue(app.buttons.matching(NSPredicate(format: "label BEGINSWITH '冲泡温度怎么算'")).firstMatch.waitForExistence(timeout: 5))
        app.navigationBars.buttons.firstMatch.tap()
        sleep(1)
        shoot("最近切换")
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH '临时想到的'")).firstMatch.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        XCTAssertTrue((page.value as? String ?? "").contains("先记一句"))
        shoot("切回来")
    }

    /// 一层一层进去以后改名、新建，只弹一个框，改完列表跟着变。
    func testNaming() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上在树里起名") }
        home()
        press("文件")
        press("茶与水")
        app.buttons["新建"].firstMatch.tap()
        app.buttons["新建文件夹"].firstMatch.tap()
        let field = app.alerts.textFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        XCTAssertEqual(app.alerts.count, 1)
        field.typeText("山泉")
        shoot("起名字")
        app.alerts.buttons["好"].tap()
        let folder = app.buttons["山泉"].firstMatch
        XCTAssertTrue(folder.waitForExistence(timeout: 5))
        folder.press(forDuration: 1.2)
        app.buttons["改名"].firstMatch.tap()
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.typeText("水")
        app.alerts.buttons["好"].tap()
        XCTAssertTrue(app.buttons["山泉水"].firstMatch.waitForExistence(timeout: 5))
        XCTAssertFalse(app.alerts.firstMatch.exists)
        sleep(1)
        shoot("改好名字")
    }

    /// 勾了先划掉，停一下才走，这时候再点就是反悔。
    func testTick() throws {
        guard UIDevice.current.userInterfaceIdiom == .phone else { throw XCTSkip("平板上在侧栏") }
        home()
        press("待办")
        let boxes = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '做完了：'"))
        XCTAssertTrue(boxes.firstMatch.waitForExistence(timeout: 8))
        let first = boxes.firstMatch.label.replacingOccurrences(of: "做完了：", with: "")
        app.buttons["做完了：\(first)"].firstMatch.tap()
        let back = app.buttons["还没做完：\(first)"].firstMatch
        XCTAssertTrue(back.waitForExistence(timeout: 5))
        shoot("划掉")
        back.tap()
        // 过了该写的时候，它还在，还是没做完。
        sleep(10)
        XCTAssertTrue(app.buttons["做完了：\(first)"].firstMatch.exists)
        app.buttons["做完了：\(first)"].firstMatch.tap()
        XCTAssertTrue(app.buttons["还没做完：\(first)"].firstMatch.waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["还没做完：\(first)"].firstMatch.waitForNonExistence(timeout: 20))
        sleep(1)
        XCTAssertFalse(app.buttons["做完了：\(first)"].exists)
    }

    /// 平板竖着：侧栏先收着，叫出来能点，收起来还在写。
    func testUpright() throws {
        guard UIDevice.current.userInterfaceIdiom == .pad else { throw XCTSkip("只在平板上看") }
        XCUIDevice.shared.orientation = .portrait
        home()
        shoot("竖着-书架")
        press("搜索")
        shoot("竖着-搜索")
        XCTAssertTrue(open("冲泡温度怎么算"))
        laidOut()
        XCTAssertFalse(app.keyboards.firstMatch.waitForExistence(timeout: 2), "只是打开看看，键盘不该自己出来")
        shoot("竖着-写")
    }

    /// 平板横着，侧栏里的每一栏。
    func testDesk() throws {
        guard UIDevice.current.userInterfaceIdiom == .pad else { throw XCTSkip("只在平板上看") }
        XCUIDevice.shared.orientation = .landscapeLeft
        home()
        shoot("书架")
        let all = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '全部 '")).firstMatch
        if all.exists {
            all.tap()
            sleep(1)
            shoot("书架-全部")
        }
        press("文件")
        shoot("文件")
        let folder = app.buttons["茶与水"].firstMatch
        if folder.waitForExistence(timeout: 5) {
            folder.tap()
            sleep(1)
            shoot("展开")
        }
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH '冲泡温度怎么算'")).firstMatch.tap()
        XCTAssertTrue(app.textViews["page"].waitForExistence(timeout: 8))
        shoot("标签页")
        choose("对照")
        shoot("按了对照")
        XCTAssertTrue(app.textViews["code"].waitForExistence(timeout: 5))
        sleep(1)
        shoot("对照")
        choose("源码")
        shoot("源码")
        for name in ["搜索", "标签", "待办"] {
            press(name)
            shoot(name)
        }
        XCUIDevice.shared.orientation = .portrait
        sleep(2)
        shoot("竖着")
    }

    /// 打开一篇，写几个字。
    func testWrite() {
        home()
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
        laidOut()
        sleep(3)
        shoot("公式图表")
        app.textViews["page"].swipeUp()
        sleep(1)
        shoot("代码表格")
    }

    /// 从大纲里给标题换个说法，指着它的链接跟着改；再看看带走一份有些什么。资料里没有那两篇就不看。
    func testRetitle() throws {
        let title = app.staticTexts["试改标题"].firstMatch
        if title.waitForExistence(timeout: 12) { title.tap() } else {
            guard UIDevice.current.userInterfaceIdiom == .pad else { throw XCTSkip("没有这一篇") }
            guard open("试改标题") else { throw XCTSkip("没有这一篇") }
        }
        laidOut()
        app.buttons["大纲和链接"].firstMatch.tap()
        let heading = app.buttons["旧名字"].firstMatch
        XCTAssertTrue(heading.waitForExistence(timeout: 5))
        heading.press(forDuration: 1.2)
        app.buttons["改标题，链接跟着改…"].firstMatch.tap()
        let name = app.textFields["retitle.name"]
        XCTAssertTrue(name.waitForExistence(timeout: 5))
        name.tap()
        name.typeText("2")
        let change = app.buttons["改，连同 1 处链接"]
        XCTAssertTrue(change.waitForExistence(timeout: 8))
        shoot("改标题")
        change.tap()
        XCTAssertTrue(app.staticTexts["改了 2 个文件里的 2 处"].waitForExistence(timeout: 8))
        shoot("改好了")
        app.buttons["好"].firstMatch.tap()
        app.buttons["更多"].firstMatch.tap()
        app.buttons["带走一份…"].firstMatch.tap()
        XCTAssertTrue(app.navigationBars["带走"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts["试改标题.md"].waitForExistence(timeout: 5))
        shoot("带走")
    }
}
