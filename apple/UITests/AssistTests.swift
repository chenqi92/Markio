import XCTest

/// 助手走一遍：改一段、问整个库、点编号、提议的改动、设置。模型是测试自己在本机开的假的，从不连真的。
@MainActor
final class AssistTests: XCTestCase {
    private var app: XCUIApplication!
    private var fake: FakeModel!
    private nonisolated static let answer = """
        泡绿茶的水**不要太烫**，八十度左右最合适 [1]。红茶正好反过来，要用刚烧开的水。

        | 茶 | 水温 | 时间 |
        | --- | --- | --- |
        | 绿茶 | 80° | 两分钟 |
        | 红茶 | 100° | 三分钟 |

        - 嫩芽再低一点，`75°` 就行
        - 绿茶开封以后一个月之内喝完
        """

    override func setUp() async throws {
        continueAfterFailure = false
        // 几篇有话可说的笔记，放在它自己的文件夹里，打开就有。
        let root = URL(filePath: NSTemporaryDirectory()).appending(path: "markio-\(UUID().uuidString)"), files = root.appending(path: "files/随手记"), own = files.appending(path: "茶与水"), id = UUID().uuidString
        try FileManager.default.createDirectory(at: own, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: root.appending(path: "home"), withIntermediateDirectories: true)
        let notes = [
            "绿茶": "# 绿茶\n\n绿茶不发酵，喝的是鲜。 #茶\n\n## 水温\n\n水温八十度左右最合适，太烫了会苦，太凉了泡不出香气。嫩芽再低一点，七十五度就行。\n\n## 存放\n\n绿茶怕热怕潮，要放在冰箱里，密封好。开封以后一个月之内喝完。\n",
            "红茶": "# 红茶\n\n红茶全发酵，要用刚烧开的水冲，闷三分钟。 #茶\n",
        ]
        for (name, text) in notes { try Data(text.utf8).write(to: own.appending(path: name + ".md")) }
        try Data("# 从这里开始\n\n写下来的每一篇都是一个文件。\n".utf8).write(to: files.appending(path: "从这里开始.md"))
        // 文件夹里要有它自己的编号，不然当成别人的，另起一个。
        try FileManager.default.createDirectory(at: files.appending(path: ".markio"), withIntermediateDirectories: true)
        try Data(id.utf8).write(to: files.appending(path: ".markio/编号"))
        try Data(#"{"entries": [{"name": "随手记", "place": {"id": "\#(id)", "name": "随手记", "isReadOnly": false, "origin": {"folder": {}}}}], "left": []}"#.utf8).write(to: root.appending(path: "home/places.json"))
        fake = try FakeModel { seen, _ in
            let body = String(decoding: seen.body, as: UTF8.self)
            if seen.path.hasSuffix("/models") { return FakeModel.roll(["小的模型", "大的模型"]) }
            if body.contains("改得更通顺") { return FakeModel.say("绿茶的水温以八十度左右为宜，太烫会苦，太凉泡不出香气。嫩芽再低一点，七十五度就行。", pause: 0.04) }
            if body.contains("\"tools\""), !body.contains("\"tool\"") { return FakeModel.call([("search_notes", ["query": "闷几分钟"]), ("edit_note", ["path": "茶与水/红茶.md", "old": "闷三分钟", "new": "闷两分半"])]) }
            if body.contains("\"tools\"") { return FakeModel.say("红茶闷三分钟偏浓，改成两分半。") }
            return FakeModel.say(Self.answer, thinking: "先看绿茶那一篇写了几度，再看红茶。", pause: 0.02)
        }
        let saved: [String: Any] = [
            "provider": "ollama", "bases": ["ollama": fake.base], "models": ["ollama": ["id": "小的模型", "name": "小的模型"]], "allowed": [String](), "language": "英文", "usesTools": false, "isGateOpen": false,
        ]
        try JSONSerialization.data(withJSONObject: saved).write(to: root.appending(path: "home/assist.json"))
        app = XCUIApplication()
        let env = ProcessInfo.processInfo.environment
        app.launchArguments += ["-skin", env["SKIN"] ?? "native", "-shade", env["SHADE"] ?? "light", "-opensIn", "page"]
        app.launchEnvironment["MARKIO_HOME"] = root.path(percentEncoded: false)
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].firstMatch.waitForExistence(timeout: 15))
    }

    override func tearDown() async throws {
        app.terminate()
        fake.stop()
    }

    private var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }
    private var page: XCUIElement { app.textViews["page"].firstMatch }

    private func shoot(_ name: String) {
        let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        (shot.name, shot.lifetime) = ("助手-" + name, .keepAlways)
        add(shot)
    }

    private func find(_ id: String) -> XCUIElement { app.descendants(matching: .any).matching(identifier: id).firstMatch }

    @discardableResult private func tap(_ name: String, _ line: UInt = #line) -> XCUIElement {
        let button = app.buttons[name].firstMatch
        XCTAssertTrue(button.waitForExistence(timeout: 6), "没有“\(name)”", line: line)
        button.tap()
        return button
    }

    /// 平板竖着的时候边栏是收起来的。
    private func showSide() {
        let show = app.buttons["显示边栏"].firstMatch
        if show.waitForExistence(timeout: 2) { show.tap() }
    }

    private func openGreen() {
        let doc = app.buttons.matching(NSPredicate(format: "label BEGINSWITH '绿茶'")).firstMatch, text = app.staticTexts["绿茶"].firstMatch
        if isPad, !doc.waitForExistence(timeout: 2), !text.exists {
            tap("文件")
            if app.buttons["茶与水"].firstMatch.waitForExistence(timeout: 4) { app.buttons["茶与水"].firstMatch.tap() }
        }
        if doc.waitForExistence(timeout: 4), doc.isHittable { doc.tap() } else { text.tap() }
        XCTAssertTrue(page.waitForExistence(timeout: 8))
        sleep(1)
    }

    private func openTalk() {
        if app.buttons["助手"].firstMatch.waitForExistence(timeout: 3) { return app.buttons["助手"].firstMatch.tap() }
        tap("更多")
        tap("助手")
    }

    func testWalk() throws {
        openGreen()
        openTalk()
        let say = find("say")
        XCTAssertTrue(say.waitForExistence(timeout: 6))
        sleep(1)
        shoot("空的")
        // 带上整个库，问一句。头一次要点头。
        find("carry").tap()
        tap("整个库")
        say.tap()
        say.typeText("泡绿茶和红茶，水温有什么不一样？")
        shoot("要问")
        tap("发")
        XCTAssertTrue(find("consent").waitForExistence(timeout: 5))
        shoot("点头")
        XCTAssertTrue(fake.seen.isEmpty, "没点头就不能发")
        find("consent").buttons["发"].firstMatch.tap()
        XCTAssertTrue(find("usage").waitForExistence(timeout: 15))
        sleep(1)
        // 排得和内容一样高，不能只露一行。
        XCTAssertGreaterThan(find("answer").frame.height, 200)
        shoot("回答")
        XCTAssertFalse(fake.seen.isEmpty)

        // 以前的对话。
        find("chat-title").tap()
        XCTAssertTrue(find("chat-search").waitForExistence(timeout: 5))
        shoot("以前的对话")
        find("chat-title").tap()
        tap("收起")
        XCTAssertTrue(page.waitForExistence(timeout: 5))
    }

    /// 选中一段叫它改，对着看，换上，再撤销。
    func testRewrite() throws {
        openGreen()
        // 点两下选中一个词，菜单里要有。
        let line = page.coordinate(withNormalizedOffset: CGVector(dx: 0, dy: 0)).withOffset(CGVector(dx: 120, dy: isPad ? 190 : 210))
        line.doubleTap()
        let help = app.menuItems["助手"].firstMatch, button = app.buttons["助手"].firstMatch
        if !help.waitForExistence(timeout: 3), !button.isHittable {
            app.menuItems.matching(NSPredicate(format: "label CONTAINS '更多' OR label CONTAINS 'More' OR label CONTAINS 'Show'")).firstMatch.tap()
        }
        shoot("选中的菜单")
        openTalk()
        if app.buttons["改写"].firstMatch.waitForExistence(timeout: 4) { app.buttons["改写"].firstMatch.tap() }
        let job = find("job")
        XCTAssertTrue(job.waitForExistence(timeout: 6))
        shoot("改写要点头")
        // 平板上旁边那一栏里也有一个“发”。
        if job.buttons["发"].firstMatch.exists { job.buttons["发"].firstMatch.tap() }
        XCTAssertTrue(job.buttons["换上"].firstMatch.waitForExistence(timeout: 15))
        sleep(1)
        shoot("改写")
        job.buttons["换上"].firstMatch.tap()
        XCTAssertTrue(job.waitForNonExistence(timeout: 5))
        XCTAssertTrue((page.value as? String ?? "").contains("为宜"))
        shoot("换上了")
    }

    /// 头一次要点头的，点了再往下走。
    private func grant(_ job: XCUIElement) { if job.buttons["发"].firstMatch.exists { job.buttons["发"].firstMatch.tap() } }

    private func openCard() -> XCUIElement {
        openGreen()
        // 点在哪一行都行，打几个字，光标就在有字的一段里。
        page.tap()
        page.typeText("水温要说得再清楚一点。")
        openTalk()
        tap("改写")
        let job = find("job")
        XCTAssertTrue(job.waitForExistence(timeout: 6))
        grant(job)
        XCTAssertTrue(job.buttons["换上"].firstMatch.waitForExistence(timeout: 15))
        sleep(1)
        return job
    }

    /// 写好了还没点，从边上一划、点返回，先收卡片，再点才退出去。
    func testBack() throws {
        guard !isPad else { throw XCTSkip("平板上有标签") }
        let job = openCard()
        XCTAssertEqual(app.keyboards.count, 0, "从那一页里叫它改，键盘不冒出来")
        shoot("返回-卡片")
        let edge = app.coordinate(withNormalizedOffset: CGVector(dx: 0.004, dy: 0.4))
        edge.press(forDuration: 0.05, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.9, dy: 0.4)))
        sleep(1)
        XCTAssertTrue(job.exists && page.exists, "一划不能把它划没了")
        tap("返回")
        XCTAssertTrue(job.waitForNonExistence(timeout: 5))
        XCTAssertTrue(page.exists)
        shoot("返回-收了卡片")
        app.navigationBars.buttons.element(boundBy: 0).tap()
        XCTAssertTrue(page.waitForNonExistence(timeout: 5))
    }

    /// 字调到最大，卡片底下几个钮上的字也看得全。
    func testLargest() throws {
        app.terminate()
        app.launchArguments += ["-UIPreferredContentSizeCategoryName", "UICTContentSizeCategoryAccessibilityXXXL"]
        app.launch()
        XCTAssertTrue(app.staticTexts["从这里开始"].firstMatch.waitForExistence(timeout: 15))
        let job = openCard()
        shoot("字最大-写好了")
        for name in ["换上", "放在后面", "重来", "不要"] {
            let button = job.buttons[name].firstMatch
            XCTAssertTrue(button.isHittable, name)
            XCTAssertGreaterThan(button.frame.width, CGFloat(name.count) * 30, name)
        }
    }

    /// 手机上存成新的一篇不跳走，说一声存在哪里；写好的卡片还在，要走先问一句。
    func testStored() throws {
        guard !isPad else { throw XCTSkip("平板上直接打开") }
        openGreen()
        openTalk()
        let say = find("say")
        XCTAssertTrue(say.waitForExistence(timeout: 6))
        say.tap()
        say.typeText("水温多少？")
        tap("发")
        if find("consent").waitForExistence(timeout: 3) { find("consent").buttons["发"].firstMatch.tap() }
        XCTAssertTrue(find("usage").waitForExistence(timeout: 15))
        tap("存成新的一篇")
        XCTAssertTrue(find("stored").waitForExistence(timeout: 5))
        shoot("存好了")
        tap("收起")
        XCTAssertTrue(page.waitForExistence(timeout: 5))
        XCTAssertTrue((page.value as? String ?? "").contains("绿茶不发酵"))
    }

    /// 那一栏开着，去正文里选几个字，回来“带上”里就有。
    func testCarrySelected() throws {
        guard isPad else { throw XCTSkip("手机上它盖着正文") }
        openGreen()
        openTalk()
        XCTAssertTrue(find("say").waitForExistence(timeout: 6))
        page.coordinate(withNormalizedOffset: CGVector(dx: 0, dy: 0)).withOffset(CGVector(dx: 120, dy: 190)).doubleTap()
        sleep(1)
        find("carry").tap()
        XCTAssertTrue(app.buttons["选中的"].firstMatch.waitForExistence(timeout: 5))
        shoot("带上选中的")
        app.buttons["选中的"].firstMatch.tap()
        XCTAssertTrue(app.buttons.matching(NSPredicate(format: "label BEGINSWITH '不带 选中的'")).firstMatch.waitForExistence(timeout: 5))
        shoot("带上了选中的")
    }

    /// 它自己翻笔记，提议改一处，看了再写。
    func testPropose() throws {
        openGreen()
        openTalk()
        find("carry").tap()
        tap("整个库")
        find("carry").tap()
        tap("让它自己翻笔记")
        let say = find("say")
        say.tap()
        say.typeText("红茶闷多久合适？改准一点")
        tap("发")
        if find("consent").waitForExistence(timeout: 3) { find("consent").buttons["发"].firstMatch.tap() }
        XCTAssertTrue(app.buttons["写进去"].firstMatch.waitForExistence(timeout: 15))
        sleep(1)
        shoot("提议")
        app.buttons["写进去"].firstMatch.tap()
        XCTAssertTrue(find("proposals").buttons["撤销"].firstMatch.waitForExistence(timeout: 8))
        shoot("写好了")
    }

    func testSettings() throws {
        if isPad {
            showSide()
            tap("设置")
        } else {
            tap("更多")
            tap("设置")
        }
        XCTAssertTrue(app.staticTexts["主题"].waitForExistence(timeout: 6))
        let pick = find("pick-model")
        for _ in 0..<6 where !(pick.exists && pick.isHittable) { app.swipeUp() }
        shoot("设置")
        pick.tap()
        XCTAssertTrue(find("model-row").waitForExistence(timeout: 8))
        shoot("挑模型")
        find("model-row").tap()
        find("try").tap()
        XCTAssertTrue(find("outcome").waitForExistence(timeout: 8))
        shoot("试过了")
    }

    /// 不要模型也能问，原文摆在上面。
    func testQuotes() throws {
        guard !isPad else { return try quotesInSide() }
        tap("搜索")
        let field = app.searchFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.tap()
        field.typeText("绿茶开封以后多久喝完？")
        XCTAssertTrue(find("quote").waitForExistence(timeout: 6))
        shoot("问句")
        find("quote").tap()
        XCTAssertTrue(page.waitForExistence(timeout: 6))
        shoot("跳过去")
    }

    private func quotesInSide() throws {
        showSide()
        tap("搜索")
        let field = app.textFields["查找"].firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        field.tap()
        field.typeText("绿茶开封以后多久喝完？")
        XCTAssertTrue(find("quote").waitForExistence(timeout: 6))
        shoot("问句")
        find("quote").tap()
        XCTAssertTrue(page.waitForExistence(timeout: 6))
        shoot("跳过去")
    }
}
