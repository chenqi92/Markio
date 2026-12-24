import XCTest

/// 写的时候列出来挑的、文集自己管、换着看和导出。
@MainActor
final class HandyTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        continueAfterFailure = false
        app = XCUIApplication()
        app.launchEnvironment["MARKIO_HOME"] = NSTemporaryDirectory() + "markio-\(UUID().uuidString)"
        let env = ProcessInfo.processInfo.environment
        app.launchArguments += ["-skin", env["SKIN"] ?? "native", "-shade", env["SHADE"] ?? "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 15))
    }

    private var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }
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
        wait(for: [expectation(for: NSPredicate(format: "hasKeyboardFocus == true"), evaluatedWith: page)], timeout: 5)
    }

    func testSlashMenu() {
        newDoc()
        page.typeText("# 周会\n/")
        XCTAssertTrue(app.buttons["表格"].waitForExistence(timeout: 4))
        shoot("斜杠")
        page.typeText("tsk")
        XCTAssertTrue(app.buttons["提示块"].waitForExistence(timeout: 4))
        app.buttons["提示块"].firstMatch.tap()
        XCTAssertTrue(text.hasPrefix("# 周会\n\n> [!"), text)
        page.typeText("明天把方案发出来")
        shoot("提示块")
    }

    func testLinkChoices() {
        newDoc()
        page.typeText("先看 [[从")
        XCTAssertTrue(app.buttons["从这里开始"].firstMatch.waitForExistence(timeout: 4))
        shoot("双链")
        app.buttons["从这里开始"].firstMatch.tap()
        XCTAssertEqual(text, "先看 [[从这里开始]]")
    }

    func testSourceAndExport() {
        app.staticTexts["从这里开始"].firstMatch.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        // 平板上三种看法摆在外面，手机上收在菜单里。
        for name in ["源码", "排版"] {
            if !isPad { app.buttons["更多"].firstMatch.tap() }
            XCTAssertTrue(app.buttons[name].firstMatch.waitForExistence(timeout: 4))
            if name == "源码" { shoot("菜单") }
            // 顶栏上那一排，模拟出来的一碰就放有时不算数，照手指点一下的长短来。
            app.buttons[name].firstMatch.press(forDuration: 0.1)
            sleep(1)
            shoot(name)
            XCTAssertTrue(app.textViews[name == "源码" ? "code" : "page"].waitForExistence(timeout: 4))
        }
        app.buttons["更多"].firstMatch.tap()
        app.buttons["导出"].firstMatch.tap()
        XCTAssertTrue(app.buttons["PDF…"].waitForExistence(timeout: 4))
        shoot("导出菜单")
        app.buttons["PDF…"].tap()
        XCTAssertTrue(app.otherElements["ActivityListView"].waitForExistence(timeout: 20) || app.cells["存储到“文件”"].exists || app.cells["Save to Files"].exists)
        sleep(1)
        shoot("分享")
    }

    func testMakesABook() throws {
        if isPad { throw XCTSkip("平板上在文件树里新建文件夹") }
        app.buttons["更多"].firstMatch.tap()
        app.buttons["新建文集"].firstMatch.tap()
        let field = app.alerts.textFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.typeText("川西")
        shoot("新文集")
        app.alerts.buttons["新建"].tap()
        XCTAssertTrue(app.navigationBars["川西"].waitForExistence(timeout: 8))
        // 页面还在滑过来，这时候点什么都不算。
        sleep(1)
        newDoc()
        page.typeText("第一天到新都桥")
        app.navigationBars.buttons.firstMatch.tap()
        sleep(2)
        shoot("新文集里一篇")
        XCTAssertTrue(app.staticTexts["川西"].firstMatch.exists)
    }
}
