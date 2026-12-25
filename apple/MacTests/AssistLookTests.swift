import AppKit
import MarkioAssist
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

/// 卡片和说话的那一栏长什么样，存成图给人看。
@MainActor
final class AssistLookTests: AssistCase {
    private nonisolated static let answer = """
        泡绿茶的水**不要太烫**，八十度左右最合适 [1]。红茶正好反过来，要用刚烧开的水 [2]。

        | 茶 | 水温 | 时间 |
        | --- | --- | --- |
        | 绿茶 | 80° | 两分钟 |
        | 红茶 | 100° | 三分钟 |

        几件要记住的事：

        - 嫩芽再低一点，`75°` 就行 [1]
        - 绿茶开封以后一个月之内喝完 [3]
        - [ ] 买一支温度计

        > 太烫了会苦，太凉了泡不出香气。
        """

    private func panel(_ skin: String, isDark: Bool) async throws {
        try put(Self.notes)
        let fake = try FakeModel { seen, _ in FakeModel.say(Self.answer, thinking: "先看绿茶那一篇写了几度，再看红茶。") }
        let (window, model) = try await start(fake, skin, isDark: isDark)
        _ = try await open("茶/绿茶.md", model)
        model.talk.open()
        model.talk.carry(.library)
        model.talk.words = "泡绿茶和红茶，水温有什么不一样？"
        model.talk.send()
        try await finished(model)
        let turn = try XCTUnwrap(model.talk.turns.last)
        XCTAssertEqual(turn.turn.end, .done, turn.turn.trouble ?? "")
        XCTAssertGreaterThan(turn.page.height, 200)
        try await shoot(window, "助手-面板-\(skin)-\(isDark ? "夜" : "日")")
    }

    func testPanelLight() async throws { try await panel("native", isDark: false) }
    func testPanelDark() async throws { try await panel("native", isDark: true) }
    func testPanelInk() async throws { try await panel("ink", isDark: false) }
    func testPanelGear() async throws { try await panel("gear", isDark: true) }

    private func card(_ skin: String, isDark: Bool) async throws {
        try put(Self.notes)
        let fake = try FakeModel { _, _ in FakeModel.say("三月的头一次例会定下来三件事，大家都同意，没有别的意见。", pause: 0.3) }
        let (window, model) = try await start(fake, skin, isDark: isDark)
        let editor = try await open("项目/会议纪要.md", model)
        select("三月的头一次例会，定下来了几件事情，大家都没有什么意见。", in: editor)
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.hasWords }
        try await shoot(window, "助手-改写中-\(skin)-\(isDark ? "夜" : "日")")
        try await until { run.stage == .done }
        XCTAssertTrue(run.canSwap)
        try await shoot(window, "助手-改写-\(skin)-\(isDark ? "夜" : "日")")
    }

    func testCardLight() async throws { try await card("native", isDark: false) }
    func testCardDark() async throws { try await card("native", isDark: true) }
    /// 重来没成，写好的那份还在。
    func testCardRedo() async throws {
        try put(Self.notes)
        let fake = try FakeModel { _, at in at == 0 ? FakeModel.say("三月的头一次例会定下来三件事，大家都同意，没有别的意见。") : FakeModel.json([:], status: 401) }
        let (window, model) = try await start(fake), editor = try await open("项目/会议纪要.md", model)
        select("三月的头一次例会，定下来了几件事情，大家都没有什么意见。", in: editor)
        editor.start(try job("polish"))
        let run = try XCTUnwrap(editor.job)
        try await until { run.stage == .done }
        run.go()
        try await until { run.redo != nil }
        XCTAssertTrue(run.canSwap)
        try await shoot(window, "助手-改写-重来没成")
    }

    /// 存好了、正说着又叫它做的，两行字摆在哪里。
    func testNext() async throws {
        try put(Self.notes)
        let fake = try FakeModel { _, _ in FakeModel.say("水温八十度左右最合适，太烫了会苦。", step: 1, pause: 0.12) }, (window, model) = try await start(fake), editor = try await open("茶/绿茶.md", model)
        model.talk.open()
        model.talk.words = "泡绿茶用多少度的水？"
        model.talk.send()
        try await until { model.talk.turns.last?.hasWords == true }
        editor.start(try job("summary"))
        try await shoot(window, "助手-说完接着")
    }

    func testCardInk() async throws { try await card("ink", isDark: true) }

    /// 设置里的那几行：选好了模型，口子开着，意思相近的那一样换过一家。
    private func settings(_ skin: String, isDark: Bool) async throws {
        try put(Self.notes)
        let fake = try FakeModel { _, _ in FakeModel.say("好") }, (_, model) = try await start(fake, skin, isDark: isDark)
        await model.store.hall.open()
        model.store.near.turnOn("换算的")
        for id in [nil, "ollama"] { model.store.mind.choose(provider: id) }
        addTeardownBlock { @MainActor in model.store.hall.close() }
        let window = NSWindow(contentViewController: NSHostingController(rootView: SettingsScreen().environment(model).themed(with: .named(skin), shade: isDark ? .dark : .light)))
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        window.setContentSize(CGSize(width: 560, height: 860))
        window.orderFront(nil)
        addTeardownBlock { @MainActor in window.close() }
        try await Task.sleep(for: .milliseconds(300))
        // 这几行在最下面。
        func scroll(_ view: NSView) -> NSScrollView? { view as? NSScrollView ?? view.subviews.lazy.compactMap(scroll).first }
        let list = try XCTUnwrap(window.contentView.flatMap(scroll)), page = try XCTUnwrap(list.documentView)
        page.scroll(CGPoint(x: 0, y: page.isFlipped ? page.bounds.height : 0))
        try await shoot(window, "助手-设置-\(skin)-\(isDark ? "夜" : "日")")
    }

    func testSettingsLight() async throws { try await settings("native", isDark: false) }
    func testSettingsDark() async throws { try await settings("ink", isDark: true) }
}
