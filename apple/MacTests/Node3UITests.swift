import AppKit
import MarkioLibrary
import SwiftUI
import XCTest

@testable import Markio

@MainActor
final class Node3UITests: XCTestCase {
    func testAllCoverStylesAndThemesMeetContrast4_5() throws {
        XCTAssertFalse(Skin.all.isEmpty)
        let art = try XCTUnwrap(CoverArt.all)
        XCTAssertFalse(art.styles.isEmpty)
        for skin in Skin.all {
            // 既测这套主题自己的封面画法，也交叉测全部画法（新加一套主题不改代码也能满足 >= 4.5）。
            for style in art.styles.keys.sorted() {
                for isDark in [false, true] {
                    for index in 0..<12 {
                        let (fg, bg) = CoverContrast.titlePair(skin: skin, style: style, index: index, isDark: isDark)
                        let ratio = fg.contrast(with: bg)
                        XCTAssertGreaterThanOrEqual(
                            ratio,
                            4.5 - 1e-6,
                            "封皮对比度不足 4.5：theme=\(skin.id) style=\(style) dark=\(isDark) idx=\(index) ratio=\(ratio)"
                        )
                    }
                }
            }
        }
    }

    func testMotionReduceMotionGate() {
        defer { Motion.overrideReduced = nil }

        Motion.overrideReduced = false
        XCTAssertTrue(Motion.allowsScrollAnimation)
        XCTAssertEqual(Motion.offset(12), 12)
        XCTAssertEqual(Motion.scale(0.97), 0.97)
        XCTAssertEqual(Motion.clamped(0.05), 0.12)
        XCTAssertEqual(Motion.clamped(0.9), 0.42)

        Motion.overrideReduced = true
        XCTAssertFalse(Motion.allowsScrollAnimation)
        XCTAssertEqual(Motion.offset(12), 0)
        XCTAssertEqual(Motion.scale(0.97), 1)
    }

    func testPersistentOutlineStaysOpenAcrossDocSwitchAndCollapsesOnPhone() async throws {
        defer { UserDefaults.standard.removeObject(forKey: "showsOutline") }
        let root = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        let folder = root.appending(path: "资料")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data("# 第一篇\n\n## 小节一\n\n内容\n".utf8).write(to: folder.appending(path: "甲.md"))
        try Data("没有标题的一篇正文。\n".utf8).write(to: folder.appending(path: "乙.md"))

        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        let place = try await store.library.addFolder(folder, name: nil)
        await store.begin()
        defer {
            Task { @MainActor in
                await store.library.stop()
                try? FileManager.default.removeItem(at: root)
            }
        }

        let docA = try await store.library.id(of: "甲.md", in: place.id)
        let docB = try await store.library.id(of: "乙.md", in: place.id)

        let model = AppModel(store)
        model.isDesk = true
        model.showsOutline = true
        model.showsPhoneOutline = true
        model.doc = docA
        XCTAssertTrue(model.showsOutline)
        XCTAssertFalse(model.showsPhoneOutline, "换篇时手机半屏大纲应自动收起")

        model.showsPhoneOutline = true
        model.doc = docB
        XCTAssertTrue(model.showsOutline, "宽屏大纲跟窗口走，换篇保持打开")
        XCTAssertFalse(model.showsPhoneOutline)

        // 首帧打开即算出标题，不闪 300ms 空白。
        let openedA = try await store.library.open(docA)
        let page = PageStyle(skin: .standard, room: 800, isCompact: false, scale: 1)
        let editorA = Editor(model: model, opened: openedA, page: page)
        XCTAssertEqual(editorA.headings.map(\.text), ["第一篇", "小节一"])
        await editorA.close()
    }
}
