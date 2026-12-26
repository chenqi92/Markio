import AppKit
import MarkioLibrary
import MarkioText
import XCTest

@testable import Markio

@MainActor
final class Node4AppTests: XCTestCase {
    private var window: NSWindow!
    private var model: AppModel!
    private var editor: Editor!
    private var page: PageView!
    private var root: URL!

    private func openDoc(_ text: String, extraDocs: [(folder: String, name: String, body: String)] = []) async throws {
        root = FileManager.default.temporaryDirectory.appending(path: "node4-\(UUID().uuidString)")
        model = try AppModel(Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试"))
        let place = try await model.library.addOwn(name: "测试")
        for item in extraDocs {
            _ = try await model.library.create(in: place.id, folder: item.folder, name: item.name, text: item.body)
        }
        let card = try await model.library.create(in: place.id, folder: "", name: "主笔记", text: text)
        try await model.refresh()
        editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named("native"), room: 700, isCompact: false))
        window = NSWindow(contentRect: CGRect(x: 40, y: 40, width: 760, height: 620), styleMask: [.titled, .resizable], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let scroll = PageView.make(editor)
        window.contentView = scroll
        window.makeKeyAndOrderFront(nil)
        page = try XCTUnwrap(scroll.documentView as? PageView)
        XCTAssertTrue(window.makeFirstResponder(page))
        page.setSelectedRange(NSRange(location: (text as NSString).length, length: 0))
    }

    override func tearDown() async throws {
        Clip.board = .general
        RemoteImageGate.clearAll()
        UserDefaults.standard.removeObject(forKey: "smartQuotes")
        UserDefaults.standard.removeObject(forKey: "dailyFolder")
        UserDefaults.standard.removeObject(forKey: "dailyFormat")
        UserDefaults.standard.removeObject(forKey: "dailyTemplate")
        window?.close()
        await editor?.close()
        await model?.library.stop()
        if let root { try? FileManager.default.removeItem(at: root) }
    }

    private func type(_ chars: String) {
        for ch in chars {
            page.insertText(String(ch), replacementRange: NSRange(location: NSNotFound, length: 0))
        }
    }

    func testBracketPairingSkipCloseWrapAndBackspace() async throws {
        try await openDoc("")
        type("(")
        XCTAssertEqual(page.string, "()")
        XCTAssertEqual(page.selectedRange(), NSRange(location: 1, length: 0))

        // 空对中间退格：两边一起删掉
        page.deleteBackward(nil)
        XCTAssertEqual(page.string, "")

        // 贴着右括号再打 `)`：跳过，不多一个
        type("(")
        type("a")
        type(")")
        XCTAssertEqual(page.string, "(a)")
        XCTAssertEqual(page.selectedRange(), NSRange(location: 3, length: 0))

        // 选中文字按 `“` 包起来
        page.setSelectedRange(NSRange(location: 1, length: 1))
        type("“")
        XCTAssertEqual(page.string, "(“a”)")
    }

    func testSmartPasteHtmlTsvRawIntraAppAndPlainOnly() async throws {
        let testBoard = NSPasteboard.withUniqueName()
        Clip.board = testBoard
        try await openDoc("")

        // 1) 外部 HTML 粘贴成干净 Markdown，一步撤销
        testBoard.clearContents()
        testBoard.setString("<h2>小节</h2><p>一段<strong>重点</strong>与<a href=\"https://example.com\">链接</a></p>", forType: .html)
        testBoard.setString("小节\n一段重点与链接", forType: .string)
        page.paste(nil)
        XCTAssertTrue(editor.draft.text.contains("## 小节"), editor.draft.text)
        XCTAssertTrue(editor.draft.text.contains("**重点**"), editor.draft.text)
        XCTAssertTrue(editor.draft.text.contains("[链接](https://example.com)"), editor.draft.text)

        // 2) ⇧⌘V 只贴纯文字
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, "")
        page.pasteAsPlainText(nil)
        XCTAssertEqual(editor.draft.text, "小节\n一段重点与链接")

        // 3) 本应用内拷贝再贴回：保持原文（在段落尾按回车另起一段为 \n\n）
        editor.replace(with: "**内部原样**")
        page.setSelectedRange(NSRange(location: 0, length: (page.string as NSString).length))
        page.copy(nil)
        page.setSelectedRange(NSRange(location: (page.string as NSString).length, length: 0))
        page.insertNewline(nil)
        page.paste(nil)
        XCTAssertEqual(editor.draft.text, "**内部原样**\n\n**内部原样**")

        // 4) 表格里贴电子表格 TSV：按格展开
        editor.replace(with: "| 名 | 值 |\n| --- | --- |\n|  |  |\n")
        let cellSpot = (editor.draft.text as NSString).range(of: "|  |  |").location + 2
        page.setSelectedRange(NSRange(location: cellSpot, length: 0))
        testBoard.clearContents()
        testBoard.setString("甲\t10\n乙\t20", forType: .string)
        page.paste(nil)
        XCTAssertTrue(editor.draft.text.contains("甲") && editor.draft.text.contains("20"), editor.draft.text)
    }

    func testCompletionsForTagDateAndSectionHeading() async throws {
        try await openDoc(
            "# 总结\n\n## 第一节\n\n- [ ] 写周报 ",
            extraDocs: [("", "参考", "# 参考\n\n#工作/项目\n")]
        )
        // 待办行 `@` 日期补全
        type("@明")
        XCTAssertFalse(editor.choices.isEmpty)
        page.insertNewline(nil)
        XCTAssertTrue(editor.draft.text.contains("- [ ] 写周报 @20"), editor.draft.text)

        // `#` 标签补全
        type(" #工作/项")
        XCTAssertTrue(editor.choices.contains { $0.name == "#工作/项目" }, "\(editor.choices.map(\.name))")
        page.insertTab(nil)
        XCTAssertTrue(editor.draft.text.hasSuffix("#工作/项目"), editor.draft.text)

        // `[[#` 当前文档小节补全
        type(" [[#第")
        XCTAssertTrue(editor.choices.contains { $0.name == "#第一节" }, "\(editor.choices.map(\.name))")
        page.insertTab(nil)
        XCTAssertTrue(editor.draft.text.hasSuffix("[[#第一节]]"), editor.draft.text)
    }

    func testUnderlineCjkSpacingRemoteImageGateAndCopyFormats() async throws {
        let testBoard = NSPasteboard.withUniqueName()
        Clip.board = testBoard
        try await openDoc("在Mac上用Swift6写Markdown和![外图|240](https://img.example.com/a.png)")

        // 远程图片默认不联网，落入 isLater + isRemote
        let pic = editor.pictures.picture("https://img.example.com/a.png", width: 600)
        XCTAssertTrue(pic.isLater && pic.isRemote)
        XCTAssertEqual(pic.laterName, "img.example.com")

        // 中英文加空格：只改文字不改链接地址，一步撤销
        editor.applyCjkSpacing()
        XCTAssertTrue(editor.draft.text.hasPrefix("在 Mac 上用 Swift6 写 Markdown 和"), editor.draft.text)
        XCTAssertTrue(editor.draft.text.contains("https://img.example.com/a.png"))
        editor.undoManager.undo()
        XCTAssertTrue(editor.draft.text.hasPrefix("在Mac上用Swift6"))

        // 下划线切换
        page.setSelectedRange(NSRange(location: 1, length: 3))
        editor.toggleUnderlineTag()
        XCTAssertTrue(editor.draft.text.hasPrefix("在<u>Mac</u>上"))
        editor.toggleUnderlineTag()
        XCTAssertTrue(editor.draft.text.hasPrefix("在Mac上"))

        // 微信公众号格式拷贝：内联样式且无紫色
        page.setSelectedRange(NSRange(location: 0, length: 0))
        await ShareAndSystemExport.copy(editor, as: .wechat)
        let html = testBoard.string(forType: .html) ?? ""
        XCTAssertTrue(html.contains("style="), html)
        XCTAssertFalse(html.lowercased().contains("purple"))
    }

    func testDailyNoteTemplateAndDocColorPin() async throws {
        try await openDoc(
            "正文",
            extraDocs: [("模板", "日记", "# {{date:YYYY年M月D日}}\n\n记录：{{cursor}}")]
        )
        let day = CalendarDay(year: 2026, month: 12, day: 25)
        await model.openDailyNote(for: day)
        let dailyId = try XCTUnwrap(model.doc)
        let opened = try await model.library.open(dailyId, quietly: true)
        XCTAssertEqual(opened.card.path, "日记/2026-12-25.md")
        XCTAssertEqual(opened.text, "# 2026年12月25日\n\n记录：")

        await model.setDocColor(dailyId, color: .green)
        await model.toggleDocPinned(try XCTUnwrap(model.card(dailyId)))
        let refreshed = try XCTUnwrap(model.card(dailyId))
        XCTAssertEqual(refreshed.color, .green)
        XCTAssertTrue(refreshed.isPinned)
    }

    func testContextMenuParagraphConversionAndInsertItems() async throws {
        try await openDoc("第一段文字\n\n第二段文字")
        page.setSelectedRange(NSRange(location: 0, length: 0))
        let event = try XCTUnwrap(NSEvent.mouseEvent(
            with: .rightMouseDown,
            location: CGPoint(x: 80, y: 80),
            modifierFlags: [],
            timestamp: ProcessInfo.processInfo.systemUptime,
            windowNumber: window.windowNumber,
            context: nil,
            eventNumber: 1,
            clickCount: 1,
            pressure: 1
        ))
        let menu = try XCTUnwrap(page.menu(for: event))
        let titles = Set(menu.items.map(\.title))
        for expected in ["拷成", "样式", "段落", "插入", "这一段", "查找…", "大纲和链接"] {
            XCTAssertTrue(titles.contains(expected), "缺少右键菜单项：\(expected)，当前：\(titles)")
        }

        // 触发“段落 -> 二级标题”真实转换当前段落，且一步可撤销
        let paraMenu = try XCTUnwrap(menu.item(withTitle: "段落")?.submenu)
        let h2Item = try XCTUnwrap(paraMenu.item(withTitle: "二级标题"))
        _ = h2Item.target?.perform(h2Item.action, with: h2Item)
        XCTAssertTrue(editor.draft.text.contains("## "), editor.draft.text)
        editor.undoManager.undo()
        XCTAssertEqual(editor.draft.text, "第一段文字\n\n第二段文字")
    }
}
