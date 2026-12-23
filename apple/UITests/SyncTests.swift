import XCTest

/// 连一台真的 WebDAV，写一篇传上去，再把别处写的读回来。没给服务器地址就跳过。
@MainActor
final class SyncTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() async throws {
        let environment = ProcessInfo.processInfo.environment
        guard let server = environment["DAV"] else { throw XCTSkip("没给服务器地址") }
        continueAfterFailure = false
        app = XCUIApplication()
        app.launchEnvironment["MARKIO_HOME"] = NSTemporaryDirectory() + "markio-\(UUID().uuidString)"
        app.launchArguments += ["-skin", "native", "-shade", "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].waitForExistence(timeout: 15))

        app.buttons["更多"].firstMatch.tap()
        app.buttons["添加来源"].firstMatch.tap()
        app.buttons["WebDAV"].firstMatch.tap()
        fill(app.textFields["名字"], "家里 NAS")
        fill(app.textFields.matching(NSPredicate(format: "placeholderValue BEGINSWITH '地址'")).firstMatch, server)
        fill(app.textFields["用户名"], environment["DAV_USER"] ?? "markio")
        fill(app.secureTextFields["密码"], environment["DAV_PASSWORD"] ?? "secret")
        shoot("填好")
        app.buttons["连接"].firstMatch.tap()
        XCTAssertTrue(app.buttons["新建"].firstMatch.waitForExistence(timeout: 20))
    }

    private func fill(_ field: XCUIElement, _ text: String) {
        XCTAssertTrue(field.waitForExistence(timeout: 5), "没有这一栏：\(field)")
        field.tap()
        field.typeText(text)
    }

    /// 系统会问要不要存密码，早晚不一定，正好挡住就关掉它再点一次。
    private func until(_ goal: XCUIElement, _ tap: () -> Void) {
        for _ in 0..<3 {
            tap()
            if goal.waitForExistence(timeout: 5) { return }
            for owner in [XCUIApplication(bundleIdentifier: "com.apple.springboard"), app!] {
                let button = owner.buttons.matching(NSPredicate(format: "label IN {'Not Now', '以后', '以后再说'}")).firstMatch
                if button.exists { button.tap() }
            }
        }
        XCTFail("点了三次还没出来：\(goal)")
    }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    /// 服务器上原来就有“运维/备份.md”。
    func testReadsAndWritesBack() {
        let old = app.staticTexts["备份"]
        XCTAssertTrue(old.waitForExistence(timeout: 30))
        shoot("书架")
        let page = app.textViews["page"]
        until(page) { old.tap() }
        XCTAssertTrue((page.value as? String ?? "").contains("先停写"))
        until(app.keyboards.firstMatch) { page.tap() }
        let line = "手机写的 \(UUID().uuidString.prefix(6))。"
        page.typeText(line)
        sleep(6)
        shoot("写完")
    }
}
