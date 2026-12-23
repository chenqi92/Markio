import XCTest

/// 去哪一栏、只看不改、来源出了事能修。
@MainActor
final class PlaceTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        continueAfterFailure = false
        // 横着拿的平板两边并排，和竖着拿不是一回事。
        XCUIDevice.shared.orientation = .portrait
        app = XCUIApplication()
        let environment = ProcessInfo.processInfo.environment
        app.launchEnvironment["MARKIO_HOME"] = NSTemporaryDirectory() + "markio-\(UUID().uuidString)"
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light"]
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

    /// 平板竖着拿，侧栏收着就先打开。格式条上也有叫“待办”的，只认侧栏里的。
    private func side(_ name: String) throws {
        let named = app.buttons.matching(NSPredicate(format: "label == %@", name))
        var entry: XCUIElement? { named.allElementsBoundByIndex.first { $0.isHittable && $0.frame.minX < 60 } }
        if entry == nil {
            app.navigationBars.buttons.firstMatch.tap()
            sleep(1)
        }
        try XCTUnwrap(entry, app.debugDescription).tap()
        sleep(1)
    }

    /// 竖着拿的平板，开着一篇时点“待办”，画面真的过去。
    func testSidebarLeavesThePage() throws {
        guard isPad else { throw XCTSkip("只在平板上看") }
        newDoc()
        page.typeText("- [ ] 浇花")
        sleep(1)
        try side("待办")
        XCTAssertFalse(page.exists)
        XCTAssertTrue(app.staticTexts["浇花"].waitForExistence(timeout: 8))
        shoot("竖着点待办")
    }

    /// 手机上从搜索点标签，退出来还在搜索。
    func testTagGoesBackToSearch() throws {
        guard !isPad else { throw XCTSkip("平板上标签在侧栏") }
        newDoc()
        page.typeText("备份 #运维 每天看")
        app.navigationBars.buttons.firstMatch.tap()
        app.buttons["搜索"].firstMatch.tap()
        let tag = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '标签 运维'")).firstMatch
        XCTAssertTrue(tag.waitForExistence(timeout: 8))
        tag.tap()
        XCTAssertTrue(app.navigationBars["#运维"].waitForExistence(timeout: 5))
        sleep(1)
        shoot("标签")
        app.navigationBars.buttons.firstMatch.tap()
        XCTAssertTrue(tag.waitForExistence(timeout: 5))
        shoot("退回搜索")
    }

    /// 改成只看不改：标题那一排有锁，打不了字，新建也不出现；点锁能改回来。
    func testLockAndUnlock() throws {
        guard !isPad else { throw XCTSkip("在手机上走一遍就够") }
        app.buttons["更多"].firstMatch.tap()
        app.buttons["设置"].firstMatch.tap()
        // 书架上也有一个“随手记”，盖在设置后面，点不到的不是它。
        let named = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '随手记'"))
        var own: XCUIElement? { named.allElementsBoundByIndex.first(where: \.isHittable) }
        for _ in 0 ..< 5 where own == nil { app.swipeUp() }
        try XCTUnwrap(own, app.debugDescription).tap()
        XCTAssertTrue(app.buttons["断开"].waitForExistence(timeout: 5))
        shoot("来源菜单")
        app.buttons["只看不改"].firstMatch.tap()
        sleep(1)
        app.buttons["完成"].firstMatch.tap()
        app.staticTexts["从这里开始"].firstMatch.tap()
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        let lock = app.buttons["只看不改"].firstMatch
        XCTAssertTrue(lock.waitForExistence(timeout: 5))
        page.tap()
        XCTAssertFalse(app.keyboards.firstMatch.waitForExistence(timeout: 2))
        shoot("锁着")
        lock.tap()
        XCTAssertTrue(app.buttons["改成可以写"].waitForExistence(timeout: 5))
        shoot("锁的菜单")
        app.buttons["改成可以写"].tap()
        XCTAssertTrue(lock.waitForNonExistence(timeout: 5))
        page.tap()
        XCTAssertTrue(app.keyboards.firstMatch.waitForExistence(timeout: 5))
    }
}
