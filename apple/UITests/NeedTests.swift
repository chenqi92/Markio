import XCTest

/// 书架上“需要你”的几样：没存进去的一篇，断了的来源。
@MainActor
final class NeedTests: XCTestCase {
    private var app: XCUIApplication!
    private let own = UUID().uuidString, lost = UUID().uuidString, nas = UUID().uuidString

    override func setUp() async throws {
        continueAfterFailure = false
        let root = URL(filePath: NSTemporaryDirectory() + "markio-\(UUID().uuidString)")
        func write(_ text: String, _ path: String) throws {
            let url = root.appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(text.utf8).write(to: url)
        }
        try write(own, "files/随手记/.markio/编号")
        try write("# 冬至\n\n吃饺子，晚上包了三种馅。\n", "files/随手记/日记/冬至.md")
        try write("# 茶经\n\n茶者，南方之嘉木也。\n", "files/随手记/读书/茶经.md")
        try write("""
        {"entries": [
          {"name": "随手记", "place": {"id": "\(own)", "name": "随手记", "isReadOnly": false, "origin": {"folder": {}}}},
          {"place": {"id": "\(nas)", "name": "家里 NAS", "isReadOnly": false, "origin": {"webdav": {"address": "http://127.0.0.1:9/dav/", "user": "小陈"}}}}
        ], "left": []}
        """, "home/places.json")
        try write("""
        {"id": "\(UUID().uuidString)", "place": "\(lost)", "path": "工作/会议纪要.md", "name": "会议纪要", "text": "# 会议纪要\\n\\n周五之前把方案发出来。\\n", "base": "", "version": "", "date": 788000000}
        """, "home/drafts/一.json")
        app = XCUIApplication()
        let environment = ProcessInfo.processInfo.environment
        app.launchEnvironment["MARKIO_HOME"] = root.path
        app.launchArguments += ["-skin", environment["SKIN"] ?? "native", "-shade", environment["SHADE"] ?? "light"]
        app.launch()
        XCTAssertTrue(app.staticTexts["需要你"].waitForExistence(timeout: 15))
    }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = (name, .keepAlways)
        add(shot)
    }

    /// 原来的来源都没了，字还在：点了另写一篇，那一行就没有了。
    func testUnsavedWordsAreRebuilt() {
        let row = app.staticTexts["“会议纪要”还没存进去"]
        XCTAssertTrue(row.waitForExistence(timeout: 5))
        shoot("需要你")
        row.tap()
        let page = app.textViews["page"]
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        XCTAssertEqual(page.value as? String, "# 会议纪要\n\n周五之前把方案发出来。\n")
        app.navigationBars.buttons.firstMatch.tap()
        XCTAssertTrue(row.waitForNonExistence(timeout: 5))
    }

    /// 密码没了：点了直接填，地址和账号都摆好了。
    func testBrokenPlaceOpensItsForm() {
        let row = app.staticTexts.matching(NSPredicate(format: "label CONTAINS '家里 NAS'")).firstMatch
        XCTAssertTrue(row.waitForExistence(timeout: 15))
        row.tap()
        XCTAssertTrue(app.navigationBars["家里 NAS"].waitForExistence(timeout: 5))
        XCTAssertEqual(app.textFields["用户名"].value as? String, "小陈")
        XCTAssertTrue((app.textFields.element(boundBy: 0).value as? String ?? "").contains("127.0.0.1"))
        shoot("改密码")
        app.secureTextFields.firstMatch.tap()
        // 密码框里打不进中文。
        app.secureTextFields.firstMatch.typeText("spring")
        app.buttons["连接"].firstMatch.tap()
        // 连不上就说清楚，还停在这里。
        XCTAssertTrue(app.staticTexts["连不上这台服务器"].waitForExistence(timeout: 20))
        shoot("连不上")
    }
}
