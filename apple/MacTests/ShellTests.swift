import AppKit
import MarkioLibrary
import MarkioText
import SwiftUI
import XCTest

@testable import Markio

/// 主窗口：文件树、标签、三种看法、快速打开，和重开以后照旧。
@MainActor
final class ShellTests: XCTestCase {
    private var root: URL!

    override func setUp() async throws { root = FileManager.default.temporaryDirectory.appending(path: "shell-\(UUID().uuidString)") }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: root) }

    private func put(_ files: [String: String]) throws {
        for (path, text) in files {
            let url = root.appending(path: "资料").appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(text.utf8).write(to: url)
        }
    }

    private static let sample: [String: String] = [
        "从这里开始.md": "# 从这里开始\n\n写下来的每一篇都是一个文件。\n",
        "项目/会议纪要.md": """
            # 会议纪要

            三月的第一次例会，定了几件事。 #项目/甲

            ## 结论

            - [x] 确认**部署方案**
            - [ ] 把[[部署手册]]发给大家
            - [ ] 约下一次时间

            > [!tip] 别忘了
            > 下周三之前把清单交上来。

            | 事情 | 谁 | 什么时候 |
            | --- | --- | --- |
            | 部署 | 小林 | 周三 |
            | 文档 | 小周 | 周五 |

            ```swift
            let plan = Plan(days: 3) // 先试三天
            plan.start()
            ```

            """,
        "项目/部署手册.md": "# 部署手册\n\n先看[[会议纪要]]。\n\n## 准备\n\n1. 装好系统\n2. 配好网络\n",
        "项目/设计/第2节 颜色.md": "# 颜色\n",
        "项目/设计/第10节 字体.md": "# 字体\n",
        "项目/config.yaml": "name: markio\nport: 8080\nlogs:\n  - path: /var/log\n    level: info # 平常这样就够\n",
        "日记/2026-12-21.md": "# 十二月二十一日\n\n冬至，吃了饺子。 #生活\n",
        "日记/2026-12-22.md": "# 十二月二十二日\n\n降温了。 #生活\n",
        "读书/看见.md": "# 看见\n\n==摘几句== #读书\n",
    ]

    private func start(_ skin: String = "native", isDark: Bool = false, size: CGSize = CGSize(width: 1280, height: 820)) async throws -> (window: NSWindow, model: AppModel) {
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        if await store.library.places.isEmpty { _ = try await store.library.addFolder(root.appending(path: "资料"), name: nil) }
        let model = AppModel(store)
        await store.begin()
        let host = NSHostingController(rootView: MainWindow(model).themed(with: .named(skin), shade: isDark ? .dark : .light))
        host.sceneBridgingOptions = .all
        let window = NSWindow(contentViewController: host)
        window.isReleasedWhenClosed = false
        window.styleMask = [.titled, .closable, .resizable, .miniaturizable, .fullSizeContentView]
        window.toolbarStyle = .unified
        window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
        window.setContentSize(size)
        window.setFrameOrigin(CGPoint(x: 40, y: 40))
        window.makeKeyAndOrderFront(nil)
        addTeardownBlock { @MainActor in
            await store.saveAll()
            window.close()
            await store.library.stop()
        }
        try await until { model.isDesk && store.isRestored && (model.side.view != .files || !model.side.tree.rows.isEmpty && !store.trees.isEmpty && store.trees.values.allSatisfy { !$0.isPartial }) }
        return (window, model)
    }

    /// 整个窗口存成图，连顶栏一起。
    private func shoot(_ window: NSWindow, _ name: String) async throws {
        try await Task.sleep(for: .milliseconds(700))
        guard Self.folder != nil, let view = window.contentView?.superview, let map = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
        view.cacheDisplay(in: view.bounds, to: map)
        try keep(map.representation(using: .png, properties: [:]), name + ".png")
    }

    private func names(_ model: AppModel) -> [String] { model.side.tree.rows.map(\.name).filter { !$0.isEmpty } }
    private func own(_ model: AppModel, _ path: String) -> Where { Where(place: model.places[0].id, path: path) }

    func testWindow() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        try await shoot(window, "主窗口-书架")
        await model.open(own(model, "项目/部署手册.md"))
        await model.open(own(model, "项目/config.yaml"))
        await model.open(own(model, "项目/会议纪要.md"))
        XCTAssertEqual(model.tabs.list.map(\.name), ["部署手册", "config.yaml", "会议纪要"])
        // 树跟着展开到这一篇。
        try await until { model.side.tree.lead == .file(self.own(model, "项目/会议纪要.md")) }
        XCTAssertTrue(names(model).contains("config.yaml"))
        try await shoot(window, "主窗口-排版")
        UserDefaults.standard.removeObject(forKey: "split")
        model.side.tree.set(own(model, "项目/设计"), true)
        XCTAssertEqual(names(model).filter { $0.hasPrefix("第") }, ["第2节 颜色", "第10节 字体"])
        let editor = try XCTUnwrap(model.store.unfinished.allObjects.compactMap { $0 as? Editor }.first { $0.card.stem == "会议纪要" })
        editor.turn(to: .both)
        model.showsOutline = true
        try await shoot(window, "主窗口-对照")
        model.showsOutline = false
        model.quick = .init(words: "部署")
        try await shoot(window, "主窗口-快速打开")
        model.quick = .init(words: ">")
        try await shoot(window, "主窗口-命令")
        model.quick = nil
        model.side.sweep.query.words = "部署"
        model.look(.search)
        try await shoot(window, "主窗口-搜索")
        model.look(.tags)
        try await shoot(window, "主窗口-标签")
        model.look(.todos)
        try await shoot(window, "主窗口-待办")
    }

    func testTabsAndFiles() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        // 一个一个点着看，只占一个标签。
        await model.open(own(model, "项目/部署手册.md"), isPassing: true)
        await model.open(own(model, "项目/config.yaml"), isPassing: true)
        XCTAssertEqual(model.tabs.list.map(\.name), ["config.yaml"])
        model.tabs.keep(model.doc!)
        await model.open(own(model, "日记/2026-12-21.md"), isPassing: true)
        XCTAssertEqual(model.tabs.list.map(\.name), ["config.yaml", "2026-12-21"])
        // 动过一个字就留下。
        try await until { model.store.unfinished.allObjects.contains { ($0 as? Editor)?.doc == model.doc } }
        let editor = try XCTUnwrap(model.store.unfinished.allObjects.compactMap { $0 as? Editor }.first { $0.doc == model.doc })
        editor.wrote(0..<0, "甲")
        XCTAssertFalse(model.tabs.list[1].isPassing)
        // 改名、移动，标签跟着变，别处的链接也跟着变。
        await model.rename(own(model, "项目/部署手册.md"), to: "上线手册")
        XCTAssertTrue(FileManager.default.fileExists(atPath: root.appending(path: "资料/项目/上线手册.md").path(percentEncoded: false)))
        XCTAssertTrue(try String(contentsOf: root.appending(path: "资料/项目/会议纪要.md"), encoding: .utf8).contains("[[上线手册]]"))
        await model.move([own(model, "日记/2026-12-21.md")], into: own(model, "读书"))
        try await until { model.tabs.list[1].path == "读书/2026-12-21.md" }
        XCTAssertFalse(model.canMove([own(model, "项目")], into: own(model, "项目/设计")))
        // 就地新建。
        await model.make("新的", in: own(model, "读书"), isFolder: false)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "读书/新的.md")
        await model.make("a.json", in: own(model, "读书"), isFolder: false)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "读书/a.json")
        // 关掉的能恢复，扔掉的不能。
        let last = try XCTUnwrap(model.doc)
        await model.closeTabs([last])
        XCTAssertNil(model.tabs[last])
        await model.reopenTab()
        XCTAssertEqual(model.doc, last)
        await model.trash([own(model, "读书")])
        XCTAssertEqual(model.throwing, [own(model, "读书")])
        await model.trash(model.throwing, isSure: true)
        XCTAssertEqual(model.tabs.list.map(\.name), ["config.yaml"])
        try await until { !self.names(model).contains("读书") }
    }

    func testSweep() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        await model.open(own(model, "项目/会议纪要.md"))
        try await until { model.store.unfinished.allObjects.contains { $0 is Editor } }
        let editor = try XCTUnwrap(model.store.unfinished.allObjects.compactMap { $0 as? Editor }.first), sweep = model.side.sweep
        // 还没存的字也要找得到。
        editor.wrote(0..<0, "部署先说。\n\n")
        model.look(.search)
        sweep.query.words = "部署"
        try await until { sweep.isDone && !sweep.isRunning }
        XCTAssertEqual(sweep.files.map(\.own.path), ["项目/部署手册.md", "项目/会议纪要.md"])
        XCTAssertEqual(sweep.files.map(\.lines.count), [1, 4])
        // 别的文字文件也找，能只看几种。
        sweep.query.words = "o"
        try await until { sweep.files.contains { $0.own.path == "项目/config.yaml" } }
        (sweep.isFiltering, sweep.glob) = (true, "*.md")
        try await until { !sweep.isRunning && !sweep.files.contains { $0.own.path == "项目/config.yaml" } }
        sweep.isFiltering = false
        sweep.query = Query("部署(手册|方案)", isRegex: true)
        (sweep.isReplacing, sweep.filler) = (true, "上线$1")
        try await until { sweep.count == 3 && !sweep.isRunning }
        try await shoot(window, "主窗口-替换")
        // 去掉一处，剩下的都换。
        let file = try XCTUnwrap(sweep.files.first { $0.own.path == "项目/部署手册.md" })
        sweep.drop(file)
        sweep.replaceAll(model)
        try await until { sweep.report != nil }
        XCTAssertEqual(sweep.report?.count, 2)
        try await until { editor.draft.text.contains("上线方案") && editor.draft.text.contains("[[上线手册]]") }
        try await shoot(window, "主窗口-换好了")
        sweep.undo(model)
        try await until { editor.draft.text.contains("部署方案") && !editor.draft.text.contains("上线") }
        XCTAssertTrue(try String(contentsOf: root.appending(path: "资料/项目/会议纪要.md"), encoding: .utf8).hasPrefix("部署先说。"))
        sweep.query = Query("(", isRegex: true)
        try await until { sweep.failure != nil }
    }

    /// 换标签只换里面那一篇：正写着的换过去接着能写，要去哪一节也不会翻错篇。
    func testTurning() async throws {
        var files = Self.sample
        files["长.md"] = "# 长\n\n" + (0..<60).map { "## 第\($0)节\n\n一段字。\n\n" }.joined()
        try put(files)
        let (window, model) = try await start()
        func page() -> PageView? { window.contentView?.descendants(PageView.self).first { $0.window != nil && $0.editor.doc == model.doc } }
        await model.open(own(model, "项目/部署手册.md"))
        try await until { page() != nil }
        let first = try XCTUnwrap(page()), manual = try XCTUnwrap(model.doc)
        window.makeFirstResponder(first)
        first.setSelectedRange(NSRange(location: 6, length: 0))
        await model.open(own(model, "长.md"))
        try await until { page() != nil && window.firstResponder === page() }
        let long = try XCTUnwrap(page()), id = try XCTUnwrap(model.doc)
        XCTAssertNil(first.window)
        long.insertText("写在新的这篇", replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssertTrue(long.editor.draft.text.contains("写在新的这篇"))
        XCTAssertFalse(first.editor.draft.text.contains("写在新的这篇"))
        // 回到前一篇，再直接跳到长的那篇的某一节。
        model.turn(to: manual)
        try await until { page() === first && window.firstResponder === first }
        XCTAssertEqual(first.selectedRange().location, 6)
        model.show(id, at: .heading("第50节"))
        try await until { page() === long && long.enclosingScrollView!.contentView.bounds.minY > 1000 }
        XCTAssertNil(model.goal)
        XCTAssertEqual(first.selectedRange().location, 6)
        // 只有源码的文件，格式和看法都还摆着，点不了。
        let count = window.toolbar?.items.count
        await model.open(own(model, "项目/config.yaml"))
        try await until { window.contentView!.descendants(CodeView.self).contains { $0.window != nil && $0.editor.doc == model.doc } }
        try await shoot(window, "主窗口-只有源码的")
        XCTAssertEqual(window.toolbar?.items.count, count)
    }

    /// 标签改名全库一起改，开着的那篇跟着变，能撤销。
    func testRenameTag() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        await model.open(own(model, "项目/会议纪要.md"))
        try await until { model.store.unfinished.allObjects.contains { $0 is Editor } && model.tags.contains { $0.name == "生活" } }
        let editor = try XCTUnwrap(model.store.unfinished.allObjects.compactMap { $0 as? Editor }.first), sweep = model.side.sweep
        model.look(.tags)
        sweep.rename(tag: "项目", to: " #工作 ", model)
        try await until { sweep.report != nil && editor.draft.text.contains("#工作/甲") }
        XCTAssertEqual(sweep.report?.changed.map(\.path), ["项目/会议纪要.md"])
        // 别处改进来的那几段马上排好，不用滚一下才出来。
        let manager = try XCTUnwrap(window.contentView?.descendants(PageView.self).first { $0.window != nil }?.textLayoutManager)
        try await until {
            var isReady = true
            manager.enumerateTextLayoutFragments(from: manager.documentRange.location, options: []) { one in
                if one.state != .layoutAvailable { isReady = false }
                return isReady
            }
            return isReady
        }
        sweep.rename(tag: "生活", to: "日常", model)
        try await until { sweep.report?.changed.count == 2 && model.tags.contains { $0.name == "日常" } && !model.tags.contains { $0.name == "生活" } }
        try await shoot(window, "主窗口-标签改名")
        sweep.undo(model)
        try await until { model.tags.contains { $0.name == "生活" } && !model.tags.contains { $0.name == "日常" } }
        XCTAssertTrue(try String(contentsOf: root.appending(path: "资料/日记/2026-12-21.md"), encoding: .utf8).contains("#生活"))
    }

    /// 关了自动保存，按了才写进文件；关标签先问，字一直留着底。
    func testSavingByHand() async throws {
        UserDefaults.standard.set(false, forKey: "savesItself")
        defer { UserDefaults.standard.removeObject(forKey: "savesItself") }
        try put(Self.sample)
        let (window, model) = try await start(), file = root.appending(path: "资料/读书/看见.md")
        func editor(_ model: AppModel) async throws -> Editor {
            try await until { model.store.unfinished.allObjects.contains { $0 is Editor } }
            return try XCTUnwrap(model.store.unfinished.allObjects.compactMap { $0 as? Editor }.first)
        }
        await model.open(own(model, "读书/看见.md"))
        let first = try await editor(model), old = try String(contentsOf: file, encoding: .utf8)
        first.wrote(0..<0, "先写一句。\n\n")
        try await Task.sleep(for: .milliseconds(1200))
        XCTAssertEqual(try String(contentsOf: file, encoding: .utf8), old)
        XCTAssertTrue(first.isWaiting)
        let doc = try XCTUnwrap(model.doc)
        await model.closeTabs([doc])
        XCTAssertEqual(model.closing, [doc])
        XCTAssertNotNil(model.tabs[doc])
        try await shoot(window, "主窗口-没存")
        model.closing = []
        await model.note()
        await model.store.saveAll()
        await model.library.stop()
        window.close()
        // 重开还在，按了才写进去。
        let (_, again) = try await start()
        let fresh = try await editor(again)
        XCTAssertTrue(fresh.draft.text.hasPrefix("先写一句。"))
        XCTAssertTrue(fresh.isWaiting)
        XCTAssertEqual(try String(contentsOf: file, encoding: .utf8), old)
        await fresh.saveNow()
        XCTAssertTrue(try String(contentsOf: file, encoding: .utf8).hasPrefix("先写一句。"))
        XCTAssertFalse(fresh.isWaiting)
        fresh.wrote(0..<0, "不要的")
        await fresh.discard()
        XCTAssertTrue(fresh.draft.text.hasPrefix("先写一句。"))
        XCTAssertFalse(fresh.isWaiting)
    }

    func testReopen() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        for path in ["项目/部署手册.md", "项目/config.yaml", "项目/会议纪要.md"] { await model.open(own(model, path)) }
        try await until { model.store.unfinished.allObjects.contains { ($0 as? Editor)?.card.stem == "会议纪要" } }
        let editor = try XCTUnwrap(model.store.unfinished.allObjects.compactMap { $0 as? Editor }.first { $0.card.stem == "会议纪要" })
        editor.turn(to: .code)
        try await until { editor.code != nil }
        try await Task.sleep(for: .milliseconds(300))
        editor.go(line: 5)
        model.tabs.pin(model.tabs.list[1].id, true)
        model.look(.tags)
        try await Task.sleep(for: .milliseconds(900))
        await model.note()
        await model.library.stop()
        window.close()
        let (_, again) = try await start()
        try await until { again.tabs.list.count == 3 }
        XCTAssertEqual(again.tabs.list.map(\.name), ["config.yaml", "部署手册", "会议纪要"])
        XCTAssertTrue(again.tabs.list[0].isPinned)
        XCTAssertEqual(again.side.view, .tags)
        XCTAssertEqual(again.doc.flatMap(again.known)?.stem, "会议纪要")
        try await until { again.store.unfinished.allObjects.contains { ($0 as? Editor)?.code != nil } }
        let fresh = try XCTUnwrap(again.store.unfinished.allObjects.compactMap { $0 as? Editor }.first)
        XCTAssertEqual(fresh.mode, .code)
        try await until { fresh.caret.line == 5 }
        // 没点到的不先读。
        XCTAssertEqual(again.store.unfinished.allObjects.count, 1)
    }

    // MARK: 名字

    /// 就地起名：撞了名不盖掉原来的，斜杠不当成文件夹，改不成的时候不选到别的文件上去。
    func testNames() async throws {
        var files = Self.sample
        files["读书/部署手册.md"] = "# 读书里的部署手册\n"
        try put(files)
        let (_, model) = try await start(), tree = model.side.tree
        let old = root.appending(path: "资料/项目/config.yaml")
        await model.make("config.yaml", in: own(model, "项目"), isFolder: false)
        XCTAssertEqual(try String(contentsOf: old, encoding: .utf8), Self.sample["项目/config.yaml"])
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/config 2.yaml")
        await model.make("说明.md", in: own(model, "读书"), isFolder: false)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "读书/说明.md")
        await model.make("甲/乙", in: own(model, "读书"), isFolder: true)
        XCTAssertEqual(model.store.trees[model.places[0].id]?.node(at: "读书/甲 乙")?.kind, .folder)
        // 已经有叫这个的了。
        await model.rename(own(model, "项目/部署手册.md"), to: "会议纪要")
        XCTAssertNotNil(model.trouble)
        XCTAssertNotEqual(tree.lead, .file(own(model, "项目/会议纪要.md")))
        model.trouble = nil
        await model.move([own(model, "项目/部署手册.md")], into: own(model, "读书"))
        XCTAssertNotNil(model.trouble)
        XCTAssertNotEqual(tree.lead, .file(own(model, "读书/部署手册.md")))
        model.trouble = nil
        // 名字里的斜杠换成空格，还在原来的文件夹里。
        await model.rename(own(model, "项目/部署手册.md"), to: "一/二.md")
        XCTAssertNil(model.trouble)
        XCTAssertEqual(tree.lead, .file(own(model, "项目/一 二.md")))
        // 正开着的文字文件从“更多”里改名，扩展名还是原来的。
        await model.open(own(model, "项目/config.yaml"))
        let card = try XCTUnwrap(model.doc.flatMap(model.known))
        await model.rename(card, to: "设置.yaml")
        XCTAssertTrue(FileManager.default.fileExists(atPath: root.appending(path: "资料/项目/设置.yaml").path(percentEncoded: false)))
    }

    /// 要起名字的那一行一定看得见：文件那一段收着、上面几层没展开、正看着别的来源，都一样。
    func testNamingIsSeen() async throws {
        try put(Self.sample)
        let (_, model) = try await start(), tree = model.side.tree, design = own(model, "项目/设计")
        let other = try await model.library.addOwn(name: "别处")
        try await model.refresh()
        try await until { tree.rows.contains { $0.name == "别处" } }
        func isNaming() -> Bool { tree.rows.contains { $0.id == .fresh } }
        await model.star(design, true)
        tree.shutAll()
        model.startNaming(in: design, isFolder: false)
        XCTAssertTrue(isNaming())
        XCTAssertEqual(tree.goal?.id, .fresh)
        tree.naming = nil
        tree.toggle(.files)
        model.startNaming(in: design, isFolder: true)
        XCTAssertTrue(isNaming())
        tree.naming = nil
        tree.place = other.id
        tree.build()
        model.startNaming(in: design, isFolder: true)
        XCTAssertTrue(isNaming())
        tree.naming = nil
        // 从“最近”、标签页上改名，树里那一行也要露出来。
        await model.open(own(model, "项目/部署手册.md"))
        tree.place = other.id
        tree.build()
        model.look(.tags)
        model.startRenaming(own(model, "项目/部署手册.md"))
        XCTAssertEqual(model.side.view, .files)
        XCTAssertTrue(tree.rows.contains { $0.id == .file(own(model, "项目/部署手册.md")) })
        XCTAssertEqual(tree.naming, .old(own(model, "项目/部署手册.md")))
        // F2 在源码里是下一个书签，键盘停在树里的时候是改名。
        tree.naming = nil
        await model.open(own(model, "项目/config.yaml"))
        tree.reveal(own(model, "项目/config.yaml"))
        let act = try XCTUnwrap(Act.flags.first { $0.key?.label == "F2" }), hands = Act.Hands(window: model, editor: try await editor(model, model.doc))
        act.run(hands)
        XCTAssertNil(tree.naming)
        model.side.isInTree = true
        act.run(hands)
        XCTAssertEqual(tree.naming, .old(own(model, "项目/config.yaml")))
        // 只看不改的来源里不改。
        tree.naming = nil
        await model.setReadOnly(true, model.places[0].id)
        act.run(hands)
        XCTAssertNil(tree.naming)
    }

    /// 新建放到正看着的地方，不跑到别的来源里去。
    func testNewGoesWhereYouLook() async throws {
        try put(Self.sample)
        let (_, model) = try await start(), tree = model.side.tree
        let other = try await model.library.addOwn(name: "别处")
        try await model.refresh()
        tree.place = other.id
        tree.build()
        await model.newDoc()
        XCTAssertEqual(model.doc.flatMap(model.known)?.place, other.id)
        tree.place = nil
        tree.build()
        await model.open(own(model, "项目/部署手册.md"))
        tree.reveal(own(model, "项目/部署手册.md"))
        await model.newDoc()
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/未命名.md")
    }

    // MARK: 换来换去

    /// 先点的读得慢，后点的先出来，最后停在后点的那一个上。
    func testLastClickWins() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for _ in 0..<4 {
            let slow = Task { await model.open(own(model, "项目/config.yaml"), isPassing: true) }, quick = Task { await model.open(own(model, "项目/会议纪要.md"), isPassing: true) }
            await slow.value
            await quick.value
            try await Task.sleep(for: .milliseconds(60))
            XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/会议纪要.md")
            XCTAssertEqual(model.tabs.list.count, 1)
            model.go(to: .shelf)
            await model.closeTabs(Set(model.tabs.list.map(\.id)))
        }
    }

    /// 后退回去的还是看一眼的样子，不会越退标签越多；删掉的跳过去。
    func testBack() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for path in ["从这里开始.md", "项目/会议纪要.md", "项目/config.yaml", "读书/看见.md"] { await model.open(own(model, path), isPassing: true) }
        XCTAssertEqual(model.tabs.list.count, 1)
        model.travel(back: true)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/config.yaml")
        model.travel(back: true)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/会议纪要.md")
        XCTAssertEqual(model.tabs.list.count, 1)
        await model.trash([own(model, "项目/config.yaml")])
        try await until { model.store.trees.values.allSatisfy { $0.node(at: "项目/config.yaml") == nil } }
        await model.follow()
        model.travel(back: false)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "读书/看见.md")
    }

    /// 关掉以后文件没了的不恢复，恢复前面一个。空着没写的那一篇关了就没了，也一样。
    func testReopenSkipsGone() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for path in ["项目/会议纪要.md", "读书/看见.md", "项目/config.yaml"] {
            await model.open(own(model, path))
            await model.closeTabs([try XCTUnwrap(model.doc)])
        }
        await model.trash([own(model, "读书/看见.md"), own(model, "项目/config.yaml")])
        await model.newDoc()
        let blank = try XCTUnwrap(model.doc)
        try await until { model.store.editors([blank]).count == 1 }
        await model.closeTabs([blank])
        try await until { model.card(blank) == nil }
        await model.reopenTab()
        XCTAssertNil(model.trouble)
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/会议纪要.md")
        XCTAssertEqual(model.tabs.list.count, 1)
    }

    /// 从“更多”里删掉正看着的，回到上一个看着的标签，不是一下子退回书架。
    func testTrashFromEditor() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        await model.open(own(model, "项目/会议纪要.md"))
        let first = model.doc
        await model.open(own(model, "读书/看见.md"))
        await model.trash(try XCTUnwrap(model.doc.flatMap(model.known)))
        XCTAssertEqual(model.doc, first)
    }

    /// 从菜单里换标签，没有按着 control 等松开这回事，换了就算数。
    func testCycleFromMenu() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for path in ["从这里开始.md", "项目/会议纪要.md"] { await model.open(own(model, path)) }
        model.cycle(1)
        XCTAssertEqual(model.doc.flatMap(model.known)?.stem, "从这里开始")
        XCTAssertNil(model.tabs.cycling)
        await model.open(own(model, "读书/看见.md"))
        XCTAssertEqual(model.tabs.used.first, model.doc)
    }

    // MARK: 树

    /// 选中的没了、收起来看不见了，就不再算选中，按删除不会删到看不见的。
    func testPicksStayVisible() async throws {
        try put(Self.sample)
        let (_, model) = try await start(), tree = model.side.tree
        tree.set(own(model, "项目"), true)
        tree.pick(.file(own(model, "项目/会议纪要.md")))
        tree.pick(.file(own(model, "项目/config.yaml")), .toggle)
        XCTAssertEqual(tree.files.count, 2)
        await model.trash([own(model, "项目/config.yaml")])
        try await until { tree.files.map(\.path) == ["项目/会议纪要.md"] }
        tree.shutAll()
        XCTAssertTrue(tree.files.isEmpty)
    }

    /// 选中一万个也不卡。
    func testManyPicked() async throws {
        try put(Self.sample)
        let (_, model) = try await start(), tree = Tree(), place = Place(name: "大", origin: .folder)
        _ = model
        for index in 0..<10_000 { tree.pick(.file(Where(place: place.id, path: "第\(index / 100)卷/第\(index)篇.md")), .toggle) }
        let time = ContinuousClock().measure { for _ in 0..<20 { XCTAssertEqual(tree.files.count, 10_000) } }
        XCTAssertLessThan(time, .seconds(1))
    }

    /// 在设置那个窗口里断开来源，主窗口里它的标签跟着收掉，树也不停在一个没有了的来源上。
    func testLeaveFromElsewhere() async throws {
        try put(Self.sample)
        let (_, model) = try await start(), place = model.places[0]
        let other = try await model.library.addOwn(name: "别处")
        try await model.refresh()
        await model.open(own(model, "项目/会议纪要.md"))
        await model.open(own(model, "项目/config.yaml"))
        (model.side.tree.place, model.side.sweep.reach) = (place.id, .place(place.id))
        await AppModel(model.store).leave(place)
        try await until { model.tabs.list.isEmpty && model.doc == nil }
        XCTAssertEqual(model.places.map(\.id), [other.id])
        XCTAssertNil(model.side.tree.place)
        XCTAssertEqual(model.side.sweep.reach, .all)
    }

    /// 来源里的文字文件从访达双击进来，还是树里的那一个，不算两份。
    func testOpenFromOutside() async throws {
        try put(Self.sample)
        let (_, model) = try await start(), inside = root.appending(path: "资料/项目/config.yaml")
        let id = await model.open(inside)
        await model.open(own(model, "项目/config.yaml"))
        XCTAssertEqual(id, model.doc)
        // 拖进来的抄一份，是什么文件还是什么文件；有一个抄不了，别的照样抄。
        let outside = root.appending(path: "外面")
        try FileManager.default.createDirectory(at: outside, withIntermediateDirectories: true)
        try Data("一行\n".utf8).write(to: outside.appending(path: "记录.txt"))
        await model.bring([outside.appending(path: "没有的.md"), outside.appending(path: "记录.txt")], to: model.places[0].id, folder: "读书")
        XCTAssertNotNil(model.trouble)
        XCTAssertEqual(try String(contentsOf: root.appending(path: "资料/读书/记录.txt"), encoding: .utf8), "一行\n")
        // 扩展名不认识，里面是字的，也在标签里看。
        try put(["项目/说明.xyz": "也是字\n"])
        try await model.library.refresh(model.places[0].id)
        await model.open(own(model, "项目/说明.xyz"))
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, "项目/说明.xyz")
    }

    // MARK: 退出和重开

    /// 刚换了标签就退出，也照最后的样子放回来；关掉的还能恢复。后开的窗口不抢着记。
    func testLastMoments() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        for path in ["项目/会议纪要.md", "项目/config.yaml", "读书/看见.md"] { await model.open(own(model, path)) }
        await model.closeTabs([try XCTUnwrap(model.doc)])
        try await Task.sleep(for: .milliseconds(1800))
        let second = AppModel(model.store), host = NSWindow(contentViewController: NSHostingController(rootView: MainWindow(second).themed(with: .named("native"), shade: .light)))
        host.isReleasedWhenClosed = false
        host.makeKeyAndOrderFront(nil)
        try await until { second.isDesk }
        await second.open(own(model, "从这里开始.md"))
        try await Task.sleep(for: .milliseconds(1800))
        await model.open(own(model, "日记/2026-12-21.md"))
        await model.store.leave(within: .seconds(5))
        // 就当这时候已经退出了：另开一份，照文件里记的来。
        let after = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        let last = await after.library.lastSession()
        XCTAssertEqual(last?.tabs.map(\.path), ["项目/会议纪要.md", "项目/config.yaml", "日记/2026-12-21.md"])
        host.close()
        await model.library.stop()
        window.close()
        let (_, again) = try await start()
        try await until { again.tabs.list.count == 3 }
        await again.reopenTab()
        XCTAssertEqual(again.doc.flatMap(again.known)?.path, "读书/看见.md")
    }

    // MARK: 能做的事

    /// 名字、快捷键都只有一个；没开着文档、不是 Markdown、不在主窗口的时候，用不上的不出现。
    func testActs() async throws {
        let acts = Act.all, keys = acts.compactMap(\.key).map(\.label)
        XCTAssertEqual(Dictionary(grouping: acts, by: \.name).filter { $1.count > 1 }.keys.sorted(), [])
        XCTAssertEqual(Dictionary(grouping: keys) { $0 }.filter { $1.count > 1 }.keys.sorted(), [])
        try put(Self.sample)
        let (_, model) = try await start()
        func hands() -> Act.Hands { .init(window: model, editor: model.doc.flatMap { model.store.editors([$0]).first }) }
        func can(_ name: String) throws -> Bool { hands().can(try XCTUnwrap(acts.first { $0.name == name }, name).need) }
        for name in ["关掉别的标签", "恢复关掉的标签", "存", "加粗", "排版", "后退"] { XCTAssertFalse(try can(name), name) }
        await model.open(own(model, "项目/config.yaml"))
        try await until { model.store.editors([model.doc!]).count == 1 }
        for name in ["加粗", "表格", "排版", "对照"] { XCTAssertFalse(try can(name), name) }
        for name in ["存", "全部关掉", "从小到大排", "后退"] { XCTAssertTrue(try can(name), name) }
        await model.open(own(model, "项目/会议纪要.md"))
        try await until { model.store.editors([model.doc!]).count == 1 }
        for name in ["加粗", "排版"] { XCTAssertTrue(try can(name), name) }
        await model.setReadOnly(true, model.places[0].id)
        for name in ["加粗", "从小到大排"] { XCTAssertFalse(try can(name), name) }
        // 只有一篇的窗口：没有侧栏、标签和书架。
        let alone = AppModel(model.store, doc: model.doc)
        for name in ["新建文件夹…", "书架", "回收站", "侧栏", "左边的标签"] { XCTAssertFalse(Act.Hands(window: alone).can(try XCTUnwrap(acts.first { $0.name == name }, name).need), name) }
    }

    // MARK: 单独的一个文件

    private func outside(_ files: [String: Data]) throws -> URL {
        let folder = root.appending(path: "外面")
        for (path, data) in files {
            let url = folder.appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url)
        }
        return folder
    }

    private func editor(_ model: AppModel, _ id: DocID?) async throws -> Editor {
        let id = try XCTUnwrap(id)
        // 刚关掉的那一份随时会收走，找到了就先拿住。
        var found: Editor?
        try await until {
            found = model.store.editors([id]).first
            return found != nil
        }
        return try XCTUnwrap(found)
    }

    /// 在最前面打几个字。只有源码的，要从源码那一面打进去。
    private func type(_ text: String, in editor: Editor) async throws {
        if editor.modes.contains(.page) { return editor.wrote(0..<0, text) }
        try await until { (editor.code as? CodeView)?.window != nil }
        let view = try XCTUnwrap(editor.code as? CodeView)
        view.setSelectedRange(NSRange(location: 0, length: 0))
        view.insertText(text, replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssertTrue(editor.draft.text.hasPrefix(text))
    }

    private func list(_ folder: URL) throws -> [String] { try XCTUnwrap(FileManager.default.subpathsOfDirectory(atPath: folder.path(percentEncoded: false))).sorted() }

    /// 双击来的一个文件：旁边的不看也不列，写完关掉旁边什么都不多。不是文字的不打开，也不动它。
    func testSingleFile() async throws {
        try put(Self.sample)
        let binary = Data([0x89, 0x50, 0x00, 0x01, 0xFF, 0x00]), broken = Data([0xE6, 0x9D, 0x8E, 0xFF, 0x41])
        let folder = try outside(["便条.txt": Data("一\r\n二\r\n".utf8), "草稿.md": Data("# 草稿\n".utf8), "旁边的.md": Data("# 旁边\n".utf8), "程序.bin": binary, "坏的.txt": broken])
        let (_, model) = try await start(), before = try list(folder), docs = Self.sample.keys.count { $0.hasSuffix(".md") }
        try await until { model.docs.count == docs }
        for name in ["便条.txt", "草稿.md"] {
            let id = try await XCTUnwrapAsync(await model.open(folder.appending(path: name)))
            model.show(id)
            let editor = try await editor(model, id)
            try await type("头", in: editor)
            await editor.saveNow()
            await model.closeTabs([id])
        }
        XCTAssertEqual(try Data(contentsOf: folder.appending(path: "便条.txt")), Data("头一\r\n二\r\n".utf8))
        XCTAssertEqual(try list(folder), before)
        XCTAssertEqual(model.docs.count, docs)
        XCTAssertEqual(model.places.count, 1)
        try await until { model.store.recents.prefix(2).map(\.name) == ["草稿", "便条.txt"] }
        // 再打开一次还是同一个，不多出一份。
        let first = model.store.recents.first?.id, again = await model.open(folder.appending(path: "草稿.md"))
        XCTAssertEqual(first, again)
        for (name, data) in ["程序.bin": binary, "坏的.txt": broken] {
            let id = await model.open(folder.appending(path: name))
            XCTAssertNil(id, name)
            XCTAssertNotNil(model.trouble, name)
            model.trouble = nil
            XCTAssertEqual(try Data(contentsOf: folder.appending(path: name)), data)
        }
        XCTAssertTrue(model.tabs.list.isEmpty)
        // 文件没了，从“最近”里点它，说一声，不留一个空标签。
        try FileManager.default.removeItem(at: folder.appending(path: "草稿.md"))
        let gone = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试"), other = AppModel(gone)
        other.isDesk = true
        other.show(try XCTUnwrap(first))
        try await until { other.trouble != nil }
        XCTAssertTrue(other.tabs.list.isEmpty)
        XCTAssertNil(other.doc)
    }

    /// 没有权限写：原件不动，字留着，说得出原因；有了权限再存就进去了。
    func testNoPermission() async throws {
        try put(Self.sample)
        let folder = try outside(["锁着/合同.txt": Data("原来的\n".utf8)]), file = folder.appending(path: "锁着/合同.txt")
        let files = FileManager.default
        try files.setAttributes([.posixPermissions: 0o444], ofItemAtPath: file.path(percentEncoded: false))
        try files.setAttributes([.posixPermissions: 0o555], ofItemAtPath: folder.appending(path: "锁着").path(percentEncoded: false))
        addTeardownBlock { try? files.setAttributes([.posixPermissions: 0o755], ofItemAtPath: folder.appending(path: "锁着").path(percentEncoded: false)) }
        let (_, model) = try await start(), id = try await XCTUnwrapAsync(await model.open(file))
        model.show(id)
        let editor = try await editor(model, id)
        try await type("改过：", in: editor)
        await editor.saveNow()
        XCTAssertNotNil(editor.trouble)
        XCTAssertEqual(try String(contentsOf: file, encoding: .utf8), "原来的\n")
        XCTAssertEqual(editor.draft.text, "改过：原来的\n")
        try files.setAttributes([.posixPermissions: 0o755], ofItemAtPath: folder.appending(path: "锁着").path(percentEncoded: false))
        try files.setAttributes([.posixPermissions: 0o644], ofItemAtPath: file.path(percentEncoded: false))
        await editor.saveNow()
        XCTAssertNil(editor.trouble)
        XCTAssertEqual(try String(contentsOf: file, encoding: .utf8), "改过：原来的\n")
    }

    /// 另存为：新的一份编码、换行都照原来，打开的是新的；原来的一个字节也不动。
    func testSaveAs() async throws {
        UserDefaults.standard.set(false, forKey: "savesItself")
        defer { UserDefaults.standard.removeObject(forKey: "savesItself") }
        try put(Self.sample)
        let old = try TextCodec.encode("标题\r\n第二行\r\n", as: .gb18030), folder = try outside(["旧.txt": old, "占着.txt": Data("占着\n".utf8)])
        let (_, model) = try await start(), id = try await XCTUnwrapAsync(await model.open(folder.appending(path: "旧.txt")))
        model.show(id)
        let editor = try await editor(model, id)
        try await type("新", in: editor)
        // 旁边、别的来源里、已经有文件的地方。
        for (url, isInside) in [(folder.appending(path: "新.txt"), false), (root.appending(path: "资料/项目/新.txt"), true), (folder.appending(path: "占着.txt"), false)] {
            await model.save(editor, as: url)
            XCTAssertNil(model.trouble)
            XCTAssertEqual(try Data(contentsOf: url), try TextCodec.encode("新标题\r\n第二行\r\n", as: .gb18030), url.lastPathComponent)
            XCTAssertEqual(try Data(contentsOf: folder.appending(path: "旧.txt")), old)
            let now = try XCTUnwrap(model.doc.flatMap(model.known))
            XCTAssertNotEqual(now.id, id)
            XCTAssertEqual(now.isLoose, !isInside)
            XCTAssertEqual(now.path, isInside ? "项目/新.txt" : url.lastPathComponent)
        }
        // 存到自己头上，就是存。
        await model.save(editor, as: folder.appending(path: "旧.txt"))
        XCTAssertEqual(try Data(contentsOf: folder.appending(path: "旧.txt")), try TextCodec.encode("新标题\r\n第二行\r\n", as: .gb18030))
    }

    // MARK: 同名的

    /// 两篇同名的和一个单独的同名文件，换二十次、关掉、恢复、重开，光标、看法、折叠、没存的字、撤销各是各的。
    func testSameNames() async throws {
        var files = Self.sample
        let long = (0..<80).map { "## 第\($0)节\n\n一段字。\n\n" }.joined()
        (files["读书/会议纪要.md"], files["项目/会议纪要.md"]) = ("# 读书会\n\n" + long, "# 例会\n\n" + long)
        try put(files)
        let folder = try outside(["会议纪要.md": Data(("# 外面的\n\n" + long).utf8), "记录/会议纪要.txt": Data((0..<400).map { "第 \($0) 行\n" }.joined().utf8)])
        let (window, model) = try await start()
        await model.open(own(model, "项目/会议纪要.md"))
        let first = model.doc
        await model.open(own(model, "读书/会议纪要.md"))
        let second = model.doc, third = await model.open(folder.appending(path: "会议纪要.md")), fourth = await model.open(folder.appending(path: "记录/会议纪要.txt"))
        for id in [third, fourth] { model.show(try XCTUnwrap(id)) }
        let ids = try [first, second, third, fourth].map { try XCTUnwrap($0) }
        XCTAssertEqual(Set(ids).count, 4)
        let notes = model.tabs.notes(model.rooms)
        XCTAssertEqual(ids.map { notes[$0] ?? "" }, ["项目", "读书", "外面", ""])

        func visit(_ at: Int) async throws -> Editor {
            model.turn(to: ids[at])
            // 刚关掉的那一份也许还没收走，要上了屏的。
            func shown() -> Editor? { model.store.editors([ids[at]]).first { $0.surface != nil && $0.mode == .page || $0.code != nil } }
            try await until { shown() != nil }
            let one = try XCTUnwrap(shown())
            try await Task.sleep(for: .milliseconds(120))
            return one
        }
        let a = try await visit(0)
        a.turn(to: .code)
        try await until { a.code != nil }
        try await Task.sleep(for: .milliseconds(300))
        a.go(line: 9, column: 2)
        let b = try await visit(1)
        b.wrote(0..<0, "甲")
        b.reveal(500..<500)
        let c = try await visit(2)
        c.turn(to: .both)
        let d = try await visit(3)
        try await type("丁", in: d)
        d.go(line: 300, column: 3)
        try await Task.sleep(for: .milliseconds(300))
        let places = [a, b, c, d].map { $0.selection?.location ?? -1 }, top = d.stance.top
        XCTAssertGreaterThan(top, 1000)
        for turn in 0..<20 {
            let at = turn % 4, one = try await visit(at)
            XCTAssertTrue(one === [a, b, c, d][at])
            XCTAssertEqual(one.selection?.location, places[at], "第 \(turn) 次")
            XCTAssertEqual(one.mode, [.code, .page, .both, .code][at])
            XCTAssertEqual(one.canUndo, at == 1 || at == 3)
        }
        XCTAssertEqual(d.stance.top, top, accuracy: 60)
        d.undoManager.undo()
        XCTAssertFalse(d.draft.text.hasPrefix("丁"))
        XCTAssertTrue(b.draft.text.hasPrefix("甲"))
        // 撤销会翻到改的那一处，再翻下去。
        d.go(line: 300, column: 3)
        try await until { abs(d.stance.top - top) < 60 }
        // 一起关掉再一个个恢复，次序和光标都照旧。
        let order = model.tabs.list.map(\.id)
        await model.closeTabs(Set(ids))
        XCTAssertTrue(model.tabs.list.isEmpty)
        XCTAssertEqual(try XCTUnwrap(model.tabs.views[ids[3]]).top, top, accuracy: 60)
        for _ in ids { await model.reopenTab() }
        XCTAssertEqual(model.tabs.list.map(\.id), order)
        // 关掉的那一份正在收，看的是新开的。
        let back = try await visit(0)
        XCTAssertEqual(back.mode, .code)
        XCTAssertEqual(back.selection?.location, places[0])
        let low = try await visit(3)
        XCTAssertEqual(low.stance.top, top, accuracy: 60)
        _ = try await visit(0)
        await model.store.leave(within: .seconds(5))
        await model.library.stop()
        window.close()
        let (_, again) = try await start()
        try await until { again.tabs.list.count == 4 }
        XCTAssertEqual(again.tabs.list.map(\.id), order)
        try await until { again.store.unfinished.allObjects.contains { $0 is Editor } }
        XCTAssertEqual(again.store.unfinished.allObjects.count { $0 is Editor }, 1)
        again.turn(to: ids[3])
        let last = try await editor(again, ids[3])
        try await until { last.code != nil }
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertGreaterThan(last.stance.top, 1000)
        XCTAssertTrue(try String(contentsOf: root.appending(path: "资料/读书/会议纪要.md"), encoding: .utf8).hasPrefix("甲# 读书会"))
    }

    /// 飞快地换来换去，停下来以后屏幕上就是标签上那一篇，不会字写进别的一篇。
    func testFlipping() async throws {
        try put(Self.sample)
        let (window, model) = try await start(), paths = ["项目/会议纪要.md", "项目/config.yaml", "读书/看见.md", "日记/2026-12-21.md", "项目/部署手册.md"]
        func shown() -> [DocID] {
            let pages = window.contentView!.descendants(PageView.self).filter { $0.window != nil }.map(\.editor.doc)
            return pages + window.contentView!.descendants(CodeView.self).filter { $0.window != nil }.map(\.editor.doc)
        }
        for turn in 0..<24 {
            for step in 0..<(3 + turn % 4) {
                await model.open(own(model, paths[(turn * 3 + step * 2) % paths.count]), isPassing: turn % 3 == 1)
                if step % 2 == turn % 2 { try await Task.sleep(for: .milliseconds(turn * 9 % 170)) }
            }
            var left = 100
            while Set(shown()) != Set([model.doc!]), left > 0 {
                try await Task.sleep(for: .milliseconds(20))
                left -= 1
            }
            XCTAssertEqual(Set(shown()), Set([model.doc!]), "第 \(turn) 次，该是 \(model.known(model.doc!)?.path ?? "")，屏幕上是 \(shown().map { model.known($0)?.path ?? "" })")
            if turn % 5 == 4 { await model.closeTabs(Set(model.tabs.list.map(\.id))) }
        }
    }

    /// 标签关了，那一份就从内存里收走，开开关关不会越占越多。
    func testClosedGoAway() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for _ in 0..<2 {
            for path in ["项目/会议纪要.md", "项目/config.yaml", "读书/看见.md"] {
                await model.open(own(model, path))
                _ = try await editor(model, model.doc)
                try await Task.sleep(for: .milliseconds(150))
            }
            await model.closeTabs(Set(model.tabs.list.map(\.id)))
        }
        try await until { !model.store.unfinished.allObjects.contains { $0 is Editor } }
    }

    /// 屏幕上露着的那一面，里面是哪一篇都给。
    private func shown(_ window: NSWindow) -> [NSTextView] {
        let all: [NSTextView] = window.contentView!.descendants(PageView.self) + window.contentView!.descendants(CodeView.self)
        return all.filter { $0.window != nil && !$0.isHiddenOrHasHiddenAncestor }
    }

    private func isRight(_ window: NSWindow, _ model: AppModel) -> Bool {
        let docs = shown(window).compactMap { ($0 as? PageView)?.editor.doc ?? ($0 as? CodeView)?.editor.doc }
        return model.doc.map { Set(docs) == [$0] } ?? docs.isEmpty
    }

    /// 窗口已经要看另一篇了，屏幕上还是上一篇。这时候不管怎么把字弄进来，上一篇一个字节也不变。
    func testWordsStayHome() async throws {
        Clip.board = NSPasteboard(name: .init("markio-\(UUID().uuidString)"))
        defer { Clip.board = .general }
        try put(["甲.md": "# 甲\n\n原来的字。\n\n- [ ] 一件事\n", "乙.md": "# 乙\n", "丙.txt": "丙一\n丙二\n"])
        let picture = root.appending(path: "图.png")
        try XCTUnwrap(Data(base64Encoded: "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")).write(to: picture)
        let (window, model) = try await start(), folder = root.appending(path: "资料")
        await model.open(own(model, "乙.md"))
        let other = try XCTUnwrap(model.doc)
        try await until { self.isRight(window, model) }
        for path in ["甲.md", "丙.txt"] {
            await model.open(own(model, path))
            try await until { self.isRight(window, model) }
            let view = try XCTUnwrap(shown(window).first), editor = try await editor(model, model.doc), id = editor.doc
            window.makeFirstResponder(view)
            view.setSelectedRange(NSRange(location: 1, length: 0))
            view.insertText("先", replacementRange: NSRange(location: NSNotFound, length: 0))
            await editor.saveNow()
            let words = editor.draft.text, bytes = try Data(contentsOf: folder.appending(path: path)), files = try list(folder)
            XCTAssertTrue(words.contains("先"))
            XCTAssertTrue(editor.canUndo)

            Clip.board.clearContents()
            Clip.board.setString("贴的", forType: .string)
            let drag = Drag(Clip.board, view)
            let key = try XCTUnwrap(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber, context: nil, characters: "x", charactersIgnoringModifiers: "x", isARepeat: false, keyCode: 7))
            let nowhere = NSRange(location: NSNotFound, length: 0)
            var ways: [(String, () -> Void)] = [
                ("打字", { view.insertText("字", replacementRange: nowhere) }), ("按键", { view.keyDown(with: key) }), ("成对的括号", { view.insertText("(", replacementRange: nowhere) }),
                ("替换一段", { view.insertText("字", replacementRange: NSRange(location: 0, length: 1)) }), ("回车", { view.insertNewline(nil) }), ("缩进", { view.insertTab(nil) }), ("反缩进", { view.insertBacktab(nil) }),
                ("退格", { view.deleteBackward(nil) }), ("往后删", { view.deleteForward(nil) }), ("删一个词", { view.deleteWordBackward(nil) }), ("粘贴", { view.paste(nil) }), ("拖文字", { _ = view.performDragOperation(drag) }),
                ("输入法", { view.setMarkedText("ni", selectedRange: NSRange(location: 2, length: 0), replacementRange: nowhere) }), ("撤销", { editor.undoManager.undo() }),
                ("图片文件", { editor.insert(files: [picture]) }), ("图片", { if let image = NSImage(contentsOf: picture) { editor.insert(image: image) } }),
                ("改大小写", { editor.run(.upper) }), ("全部替换", { (editor.finding.query.words, editor.finding.filler) = ("一", "二"); editor.finding.replaceAll() }),
            ]
            for name in ["加粗", "列表", "从大到小排", "去掉空行", "表格"] {
                let act = try XCTUnwrap(Act.all.first { $0.name == name }, name)
                ways.append(("菜单里的" + name, { act.run(.init(window: model, editor: editor)) }))
            }
            // 硬把两边弄得对不上：从这里到最后一样做完，中间一次都不让出去，屏幕没有机会换。
            model.doc = other
            XCTAssertFalse(editor.isCurrent)
            for (name, way) in ways {
                view.setSelectedRange(NSRange(location: 1, length: 0))
                way()
                XCTAssertEqual(editor.draft.text, words, "\(path) \(name)")
                XCTAssertEqual(view.string, words, "\(path) \(name)")
                XCTAssertFalse(view.hasMarkedText(), "\(path) \(name)")
                XCTAssertTrue(view.window != nil)
            }
            // 换过去以后，新的那一篇照样能写，上一篇存下去还是原样。
            try await until { self.isRight(window, model) }
            await editor.saveNow()
            try await Task.sleep(for: .milliseconds(200))
            XCTAssertEqual(try Data(contentsOf: folder.appending(path: path)), bytes)
            XCTAssertEqual(try list(folder), files)
            let next = try XCTUnwrap(shown(window).first as? PageView)
            XCTAssertEqual(next.editor.doc, other)
            next.insertText("接着写", replacementRange: nowhere)
            XCTAssertTrue(next.editor.draft.text.contains("接着写"))
            next.editor.undoManager.undo()
            // 换回来还是能写。
            model.turn(to: id)
            try await until { self.isRight(window, model) }
            view.setSelectedRange(NSRange(location: 1, length: 0))
            view.insertText("回来了", replacementRange: nowhere)
            XCTAssertTrue(editor.draft.text.contains("回来了"))
        }
    }

    /// 列着 `[[` 的时候换了一篇，再回车、点一个，都不写进原来那一篇。
    func testChoosingAcrossTurn() async throws {
        try put(["甲.md": "# 甲\n\n", "乙.md": "# 乙\n"])
        let (window, model) = try await start(), nowhere = NSRange(location: NSNotFound, length: 0)
        // 能连到哪几篇，要名单来了才列得出来。
        try await until { model.docs.count == 2 }
        await model.open(own(model, "乙.md"))
        let other = try XCTUnwrap(model.doc)
        await model.open(own(model, "甲.md"))
        try await until { self.isRight(window, model) }
        let view = try XCTUnwrap(shown(window).first), editor = try await editor(model, model.doc)
        window.makeFirstResponder(view)
        view.setSelectedRange(NSRange(location: (view.string as NSString).length, length: 0))
        for letter in ["[", "["] { view.insertText(letter, replacementRange: nowhere) }
        try await until { !editor.choices.isEmpty }
        let words = editor.draft.text, first = try XCTUnwrap(editor.choices.first)
        model.doc = other
        editor.choose(first)
        XCTAssertEqual(editor.draft.text, words)
        view.insertNewline(nil)
        XCTAssertEqual(editor.draft.text, words)
        XCTAssertEqual(view.string, words)
    }

    /// 图片贴在哪一篇就在哪一篇，存图的那一会儿换走了也一样，不留一张没人引用的图。
    func testPictureStaysWithItsDoc() async throws {
        try put(["甲.md": "# 甲\n\n", "乙.md": "# 乙\n"])
        let (window, model) = try await start(), folder = root.appending(path: "资料")
        await model.open(own(model, "乙.md"))
        let other = try XCTUnwrap(model.doc)
        await model.open(own(model, "甲.md"))
        try await until { self.isRight(window, model) }
        let editor = try await editor(model, model.doc)
        let image = NSImage(size: CGSize(width: 8, height: 8), flipped: false) { rect in
            NSColor.gray.setFill()
            rect.fill()
            return true
        }
        editor.insert(image: image)
        model.doc = other
        try await until { editor.draft.text.contains("附件/") }
        await editor.saveNow()
        XCTAssertEqual(try String(contentsOf: folder.appending(path: "甲.md"), encoding: .utf8).components(separatedBy: "附件/").count, 2)
        XCTAssertEqual(try list(folder.appending(path: "附件")).count, 1)
        XCTAssertEqual(try String(contentsOf: folder.appending(path: "乙.md"), encoding: .utf8), "# 乙\n")
    }

    /// 没有标签的窗口：正看着的那一篇不会过一会儿就被收走；不看了，才收。
    func testCurrentStays() async throws {
        let model = try AppModel(Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")), seat = Seat()
        let place = try await model.library.addOwn(name: "测试"), card = try await model.library.create(in: place.id, folder: "", name: "甲", text: "# 甲\n")
        try await model.refresh()
        model.join(seat, .named("native"))
        // 没有哪一层界面来拿它。
        model.doc = card.id
        try await until { seat.editor(card.id) != nil }
        try await Task.sleep(for: .milliseconds(1500))
        XCTAssertNotNil(seat.editor(card.id))
        model.doc = nil
        try await until { seat.editor(card.id) == nil }
        await model.library.stop()
    }

    /// 平常拼字一点不打断；拼到一半换了一篇，拼着的留在原来那一篇里，接着拼的不再进去。
    func testComposingAcrossTurn() async throws {
        try put(["甲.md": "# 甲\n\n甲的。\n", "乙.md": "# 乙\n", "丙.txt": "丙\n"])
        let (window, model) = try await start(), nowhere = NSRange(location: NSNotFound, length: 0)
        await model.open(own(model, "乙.md"))
        let other = try XCTUnwrap(model.doc), another = try await editor(model, other)
        try await until { self.isRight(window, model) }
        for path in ["甲.md", "丙.txt"] {
            await model.open(own(model, path))
            try await until { self.isRight(window, model) }
            let view = try XCTUnwrap(shown(window).first), editor = try await editor(model, model.doc)
            window.makeFirstResponder(view)
            view.setSelectedRange(NSRange(location: 0, length: 0))
            for text in ["n", "ni", "nih", "niha", "nihao"] {
                view.setMarkedText(text, selectedRange: NSRange(location: text.utf16.count, length: 0), replacementRange: nowhere)
                XCTAssertTrue(view.hasMarkedText(), "\(path) \(text)")
                XCTAssertEqual((view.string as NSString).substring(with: view.markedRange()), text)
            }
            view.insertText("你好", replacementRange: nowhere)
            XCTAssertFalse(view.hasMarkedText())
            XCTAssertTrue(editor.draft.text.hasPrefix("你好"))
            XCTAssertFalse(editor.draft.text.contains("nihao"))
            view.setMarkedText("zai", selectedRange: NSRange(location: 3, length: 0), replacementRange: nowhere)
            model.doc = other
            XCTAssertFalse(view.hasMarkedText())
            let words = editor.draft.text
            XCTAssertEqual(words.components(separatedBy: "zai").count, 2, path)
            view.setMarkedText("zaij", selectedRange: NSRange(location: 4, length: 0), replacementRange: nowhere)
            view.insertText("再见", replacementRange: nowhere)
            XCTAssertEqual(editor.draft.text, words, path)
            try await until { self.isRight(window, model) }
            XCTAssertEqual(another.draft.text, "# 乙\n")
        }
    }

    /// 没有键盘鼠标的动静，从书架上连着点开还没读过的几篇，或者上一篇刚画好又换。最后停在哪一篇，屏幕上就是哪一篇。
    func testLastSwitchWins() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        var wrong = 0
        for turn in 0..<60 {
            for path in ["从这里开始.md", "项目/config.yaml", "项目/会议纪要.md", "读书/看见.md", "日记/2026-12-21.md", "项目/会议纪要.md"] {
                await model.open(own(model, path))
                if turn % 3 == 2 { try await Task.sleep(for: .microseconds(turn * 131 % 4000)) }
            }
            var left = 60
            while !isRight(window, model), left > 0 {
                try await Task.sleep(for: .milliseconds(10))
                left -= 1
            }
            if !isRight(window, model) { wrong += 1 }
            model.go(to: .shelf)
            await model.closeTabs(Set(model.tabs.list.map(\.id)))
            try await Task.sleep(for: .milliseconds(30))
        }
        XCTAssertEqual(wrong, 0)
        for path in ["项目/会议纪要.md", "项目/config.yaml", "读书/看见.md", "项目/部署手册.md"] {
            await model.open(own(model, path))
            try await until { self.isRight(window, model) }
        }
        let ids = model.tabs.list.map(\.id)
        var lost = 0
        for turn in 0..<100 {
            var left = 300
            while !isRight(window, model), left > 0 {
                try await Task.sleep(for: .milliseconds(1))
                left -= 1
            }
            try await Task.sleep(for: .microseconds(500 + turn * 377 % 3500))
            model.turn(to: ids[(turn * 3 + 1) % ids.count])
            if turn % 3 == 2 {
                try await Task.sleep(for: .microseconds(turn * 211 % 3000))
                model.turn(to: ids[(turn * 3 + 2) % ids.count])
            }
            left = 60
            while !isRight(window, model), left > 0 {
                try await Task.sleep(for: .milliseconds(10))
                left -= 1
            }
            if !isRight(window, model) { lost += 1 }
        }
        XCTAssertEqual(lost, 0)
    }

    /// 刚点开就关掉，文件也删了，排着队的那一遍读再轮到它：不去读，不说“不在了”，也不留一份在内存里。
    func testReadTooLate() async throws {
        let model = try AppModel(Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")), seat = Seat()
        model.isDesk = true
        let place = try await model.library.addOwn(name: "测试")
        var cards: [DocCard] = []
        for name in ["甲", "乙"] { cards.append(try await model.library.create(in: place.id, folder: "", name: name, text: "# \(name)\n")) }
        try await model.refresh()
        model.join(seat, .named("native"))
        // 文件先没了，名单还没来得及跟上，这时候点开又马上关掉。
        try FileManager.default.removeItem(at: try await model.library.url(of: cards[0].id))
        model.show(cards[0].id)
        XCTAssertEqual(model.doc, cards[0].id)
        await model.closeTabs([cards[0].id])
        XCTAssertNil(model.doc)
        try await Task.sleep(for: .milliseconds(600))
        XCTAssertNil(model.trouble)
        XCTAssertNil(seat.editor(cards[0].id))
        // 还要看的，打不开就要说。
        model.show(cards[0].id)
        try await until { model.trouble != nil }
        await model.library.stop()
    }

    /// 刚打开，界面还没来得及要，就关掉、删掉了：不再去读它，也不说“不在了”。
    func testClosedAtOnce() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for turn in 0..<12 {
            await model.newDoc()
            let blank = try XCTUnwrap(model.doc)
            if turn % 2 == 1 { try await Task.sleep(for: .milliseconds(turn)) }
            await model.closeTabs([blank])
            if turn % 3 == 0 { try await Task.sleep(for: .milliseconds(5)) }
        }
        try await until { !model.store.unfinished.allObjects.contains { $0 is Editor } }
        XCTAssertNil(model.trouble)
        XCTAssertNil(model.doc)
    }

    /// 文件夹也同名的，多说一层，到分得清为止。
    func testNotes() {
        let place = UUID()
        func tab(_ path: String) -> Tabs.Tab { .init(DocCard(id: UUID(), place: place, path: path, name: "", excerpt: "", modified: .now)) }
        let tabs = Tabs(), all = ["甲/记录/周报.md", "乙/记录/周报.md", "周报.md", "别的.md"].map(tab)
        tabs.restore(all, used: [], closed: [])
        let notes = tabs.notes { ["随手记"] + $0.path.split(separator: "/").dropLast().map(String.init) }
        XCTAssertEqual(all.map { notes[$0.id] }, ["甲/记录", "乙/记录", "随手记", nil])
    }

    // MARK: 几个窗口

    /// 一个窗口里扔掉的，别的窗口里也收掉；管着记的那个关了，由还开着的接过去。
    func testTwoWindows() async throws {
        try put(Self.sample)
        let (window, model) = try await start(), second = AppModel(model.store)
        let host = NSWindow(contentViewController: NSHostingController(rootView: MainWindow(second).themed(with: .named("native"), shade: .light)))
        host.isReleasedWhenClosed = false
        host.makeKeyAndOrderFront(nil)
        try await until { second.isDesk }
        for one in [model, second] { for path in ["项目/会议纪要.md", "项目/config.yaml"] { await one.open(own(model, path)) } }
        await model.trash([own(model, "项目/config.yaml")])
        XCTAssertEqual(second.tabs.list.map(\.name), ["会议纪要"])
        XCTAssertEqual(second.doc.flatMap(second.known)?.stem, "会议纪要")
        XCTAssertTrue(model.store.keeper === model)
        window.close()
        try await until { model.store.keeper == nil }
        await second.open(own(model, "读书/看见.md"))
        try await Task.sleep(for: .milliseconds(1800))
        XCTAssertTrue(model.store.keeper === second)
        var done = false
        XCTAssertTrue(model.store.hand { done = $0 === second })
        try await until { done }
        host.close()
    }

    /// 真的应用、真的窗口：访达里双击的开成标签；窗口关了再来一个，重新开一个窗口，原来的标签也回来。
    func testFinder() async throws {
        let opener = try XCTUnwrap(Opener.shared), store = try XCTUnwrap(opener.store)
        func front() -> AppModel? { store.windows.allObjects.filter { $0.rank > 0 }.max { $0.rank < $1.rank } }
        func own(_ model: AppModel) -> NSWindow? { NSApp.windows.first { $0.isVisible && $0.contentView?.descendants(WindowGrip.Grip.self).isEmpty == false } }
        let name = UUID().uuidString, folder = try outside(["甲 \(name).md": Data("# 甲\n".utf8), "乙 \(name).txt": Data("乙\n".utf8)])
        opener.application(.shared, open: [folder.appending(path: "甲 \(name).md")])
        try await until { front()?.tabs.list.contains { $0.file == "甲 \(name).md" } == true }
        let first = try XCTUnwrap(front()), window = try XCTUnwrap(own(first))
        XCTAssertEqual(first.doc.flatMap(first.known)?.path, "甲 \(name).md")
        window.close()
        try await until { first.rank == 0 && store.keeper == nil }
        opener.application(.shared, open: [folder.appending(path: "乙 \(name).txt")])
        try await until { front()?.tabs.list.contains { $0.file == "乙 \(name).txt" } == true }
        let second = try XCTUnwrap(front())
        XCTAssertFalse(second === first)
        try await until { second.tabs.list.contains { $0.file == "甲 \(name).md" } }
        XCTAssertEqual(second.doc.flatMap(second.known)?.path, "乙 \(name).txt")
        XCTAssertEqual(try list(folder).count, 2)
        await second.closeTabs(Set(second.tabs.list.map(\.id)))
        await store.forgetRecents()
    }

    /// 刚打开的马上在“最近”的最前面。
    func testRecents() async throws {
        try put(Self.sample)
        let (_, model) = try await start()
        for path in ["项目/会议纪要.md", "项目/config.yaml", "读书/看见.md"] {
            await model.open(own(model, path))
            try await until { model.store.recents.first?.path == path }
        }
        let rows = model.side.tree.rows.compactMap { if case let .recent(one) = $0 { one.name } else { nil } }
        XCTAssertEqual(rows.prefix(3), ["看见", "config.yaml", "会议纪要"])
    }

    // MARK: 待办和今日笔记

    /// 勾一下只改那一个字，第两百零一条、最后一条也一样。文件在这期间变过的，照那句话找；分不清的不动。
    func testTodos() async throws {
        let line = { (index: Int) in "- [ ] 第\(index)件事\n" }
        var files = Self.sample
        files["很多.md"] = "# 很多\r\n\r\n" + (0..<250).map(line).joined()
        for index in 0..<30 { files["一堆/第\(index)篇.md"] = "# 第\(index)篇\n\n" + (0..<100).map(line).joined() }
        files["重复.md"] = "- [ ] 买菜\n- [ ] 买菜\n- [ ] 做饭\n"
        try put(files)
        let (_, model) = try await start(), chores = Chores()
        try await until { model.docs.count == files.count - 1 }
        await chores.load(model)
        let all = try XCTUnwrap(chores.groups).flatMap(\.todos)
        XCTAssertEqual(all.count, 2 + 250 + 3000 + 3)
        XCTAssertEqual(Set(all.map(\.id)).count, all.count)
        for todo in [all[200], all[all.count - 1], try XCTUnwrap(all.last { $0.card.path == "很多.md" })] {
            let url = root.appending(path: "资料").appending(path: todo.card.path), old = try Data(contentsOf: url)
            chores.tick(todo)
            XCTAssertEqual(try Data(contentsOf: url), old)
            await chores.save()
            let new = try Data(contentsOf: url), changed = old.indices.filter { old[$0] != new[$0] }
            XCTAssertEqual([old.count, changed.count], [new.count, 1], todo.card.path)
            XCTAssertEqual(new[try XCTUnwrap(changed.first)], UInt8(ascii: "x"))
            // 变了的正好是写着这件事的那一行。
            func lines(_ data: Data) throws -> [String] { try XCTUnwrap(String(data: data, encoding: .utf8)).components(separatedBy: "\n") }
            let pairs = zip(try lines(old), try lines(new)).filter { $0 != $1 }
            XCTAssertEqual(pairs.count, 1)
            XCTAssertEqual(pairs.first.map { analyze($0.0).tasks.map(\.text) }, [todo.text])
            XCTAssertEqual(pairs.first.map { analyze($0.1).tasks.map(\.isDone) }, [true])
            XCTAssertFalse(try XCTUnwrap(chores.groups).contains { $0.todos.contains { $0.id == todo.id } })
        }
        // 反悔的不写。
        let calm = try XCTUnwrap(all.first { $0.card.path == "一堆/第3篇.md" }), url = root.appending(path: "资料/一堆/第3篇.md"), old = try Data(contentsOf: url)
        chores.tick(calm)
        chores.tick(calm)
        await chores.save()
        XCTAssertEqual(try Data(contentsOf: url), old)
        // 上面少了一行，后面每一条都挪了一样长的一段，不能勾到下一条上去。
        let moved = root.appending(path: "资料/一堆/第5篇.md"), lines = (0..<9).map(line)
        try Data(("# 第5篇\n\n" + lines.dropFirst().joined()).utf8).write(to: moved)
        let fifth = try XCTUnwrap(all.first { $0.card.path == "一堆/第5篇.md" && $0.text == "第4件事" })
        let isDone = await model.finish(fifth)
        XCTAssertTrue(isDone)
        XCTAssertEqual(try String(contentsOf: moved, encoding: .utf8), "# 第5篇\n\n" + lines.dropFirst().joined().replacingOccurrences(of: "[ ] 第4件事", with: "[x] 第4件事"))
        let twin = root.appending(path: "资料/重复.md")
        try Data("多一行\n\n- [ ] 买菜\n- [ ] 买菜\n".utf8).write(to: twin)
        let isGuessed = await model.finish(try XCTUnwrap(all.first { $0.card.path == "重复.md" }))
        XCTAssertFalse(isGuessed)
        XCTAssertEqual(try String(contentsOf: twin, encoding: .utf8), "多一行\n\n- [ ] 买菜\n- [ ] 买菜\n")
    }

    /// 整理一遍资料库：找到那次决定，顺着两种链接过去，改名，勾掉一条，扔掉再放回来。别的一个字节都不动。
    func testLibraryRound() async throws {
        let home = "# 首页\n\n[[项目/周报#决定]]\n\n[行动](项目/周报.md#决定)\n\n- [ ] 整理书单 #工作/本周\n"
        let note = "---\naliases: [春季复盘]\n---\n# 周报\n\n## 决定\n\n𠮷 会议：**松针航线**，保留两个空格  \n下一行\n", old = "# 周报\n\n## 决定\n\n去年版本 #归档\n"
        try put([
            "首页.md": home, "项目/周报.md": note, "归档/周报.md": old, "项目/账号.md": "# 保护区\n\n```server\nname: 虚构示例\npassword: FICTIONALHIDDEN7391\n```\n",
            ".隐藏/周报.md": "松针航线\n", "node_modules/示例.md": "松针航线\n",
        ])
        let (_, model) = try await start(), sweep = model.side.sweep, place = model.places[0].id
        func text(_ path: String) throws -> String { try String(contentsOf: root.appending(path: "资料").appending(path: path), encoding: .utf8) }
        try await until { model.docs.count == 4 }
        model.look(.search)
        sweep.query.words = "松针航线"
        try await until { sweep.isDone && !sweep.isRunning }
        XCTAssertEqual(sweep.files.map(\.own.path), ["项目/周报.md"])
        let found = try await model.library.search("春季复盘"), hidden = try await model.library.search("FICTIONALHIDDEN7391")
        XCTAssertEqual(found.map(\.card.path), ["项目/周报.md"])
        XCTAssertEqual(hidden.count, 0)
        // 拷贝出来的双链，同名的写上文件夹，指得到自己。
        for path in ["项目/周报.md", "归档/周报.md", "首页.md"] {
            let link = String(model.store.link(to: own(model, path)).dropFirst(2).dropLast(2)), goal = try await model.library.follow(link, from: found[0].card.id)
            XCTAssertEqual(goal.map(\.path), [path], link)
        }
        // 首页上的两种链接，改名前后都到同一篇的“决定”。
        func follow() async throws {
            let page = try await model.library.id(of: "首页.md", in: place), links = analyze(try text("首页.md")).links.map(\.target)
            XCTAssertEqual(links.count, 2)
            for link in links {
                let cards = try await model.library.follow(link, from: page), card = try XCTUnwrap(cards.first)
                XCTAssertEqual(cards.count, 1, link)
                model.show(card.id, at: .heading("决定"))
                XCTAssertEqual(model.doc, found[0].card.id)
                model.travel(back: true)
            }
        }
        await model.open(own(model, "首页.md"))
        try await follow()
        await model.rename(own(model, "项目/周报.md"), to: "春季周报")
        XCTAssertNil(model.trouble)
        XCTAssertTrue(try text("首页.md").contains("春季周报#决定]]") && text("首页.md").contains("春季周报.md#决定)"))
        XCTAssertEqual(try text("项目/春季周报.md"), note)
        XCTAssertEqual(try text("归档/周报.md"), old)
        try await follow()
        let back = try await model.library.backlinks(to: found[0].card.id)
        XCTAssertEqual(Set(back.map(\.card.path)), ["首页.md"])
        // 勾掉只改一个字。
        let before = try text("首页.md"), chores = Chores()
        await chores.load(model)
        let todo = try XCTUnwrap(chores.groups?.first?.todos.first)
        chores.tick(todo)
        await chores.save()
        XCTAssertEqual(try text("首页.md"), before.replacingOccurrences(of: "- [ ]", with: "- [x]"))
        // 扔掉再放回来，还在原处，还是原来的字，链接还通。
        await model.trash([own(model, "项目/春季周报.md")])
        XCTAssertThrowsError(try text("项目/春季周报.md"))
        let binned = await model.library.binned()
        try await model.library.restore(try XCTUnwrap(binned.first { $0.path == "项目/春季周报.md" }))
        try await model.refresh()
        XCTAssertEqual(try text("项目/春季周报.md"), note)
        let again = try await model.library.follow("项目/春季周报", from: try await model.library.id(of: "首页.md", in: place))
        XCTAssertEqual(again.map(\.path), ["项目/春季周报.md"])
        XCTAssertEqual(try text("归档/周报.md"), old)
        XCTAssertEqual(try text(".隐藏/周报.md") + text("node_modules/示例.md"), "松针航线\n松针航线\n")
    }

    /// 今天是哪天照这里的日历，不照格林尼治的。磁盘上已经有今天的，就打开它。
    func testToday() async throws {
        let late = try Date("2026-12-23T23:30:00Z", strategy: .iso8601)
        XCTAssertEqual(AppModel.day(late, try XCTUnwrap(TimeZone(identifier: "Asia/Shanghai"))), "2026-12-24")
        XCTAssertEqual(AppModel.day(late, try XCTUnwrap(TimeZone(identifier: "America/New_York"))), "2026-12-23")
        try put(Self.sample)
        let (_, model) = try await start(), path = "日记/\(AppModel.day(.now)).md"
        await model.library.pause()
        try put([path: "# 别处写的\n"])
        await model.today()
        XCTAssertEqual(model.doc.flatMap(model.known)?.path, path)
        await model.today()
        XCTAssertEqual(model.tabs.list.count, 1)
        XCTAssertEqual(try list(root.appending(path: "资料/日记")).count, 3)
    }

    // MARK: 全库查找和替换

    /// 在哪里找、只看哪些、去掉哪些都算数；不点“全部替换”一个字节也不写；只看不改的、后来又改过的跳过。
    func testSweepScopes() async throws {
        try put(["甲/一.md": "苹果 苹果\n苹果\n", "甲/二.txt": "苹果\n", "甲/里/三.md": "苹果\n", "乙/四.md": "苹果\n"])
        let locked = root.appending(path: "锁着")
        try FileManager.default.createDirectory(at: locked, withIntermediateDirectories: true)
        try Data("苹果\n".utf8).write(to: locked.appending(path: "五.md"))
        let (_, model) = try await start(), sweep = model.side.sweep
        let other = try await model.library.addFolder(locked, name: nil)
        try await model.refresh()
        await model.setReadOnly(true, other.id)
        func text(_ path: String) throws -> String { try String(contentsOf: root.appending(path: path), encoding: .utf8) }
        let all = ["资料/甲/一.md", "资料/甲/二.txt", "资料/甲/里/三.md", "资料/乙/四.md", "锁着/五.md"], old = try all.map(text)
        model.look(.search)
        (sweep.query.words, sweep.isReplacing, sweep.filler) = ("苹果", true, "梨")
        func found() -> [String] { sweep.files.map(\.own.path).sorted() }
        func settle() async throws {
            try await Task.sleep(for: .milliseconds(60))
            try await until { !sweep.isRunning && sweep.isDone }
        }
        try await settle()
        XCTAssertEqual(found(), ["五.md", "乙/四.md", "甲/一.md", "甲/二.txt", "甲/里/三.md"].sorted())
        sweep.reach = .folder(own(model, "甲"))
        try await settle()
        XCTAssertEqual(found(), ["甲/一.md", "甲/二.txt", "甲/里/三.md"].sorted())
        (sweep.isFiltering, sweep.glob) = (true, "*.md, !里/**, !甲/里/**")
        try await settle()
        XCTAssertEqual(found(), ["甲/一.md"])
        sweep.isFiltering = false
        await model.open(own(model, "甲/二.txt"))
        sweep.reach = .tabs
        try await settle()
        XCTAssertEqual(found(), ["甲/二.txt"])
        sweep.reach = .all
        try await settle()
        // 去掉一处、去掉一个文件。
        let first = try XCTUnwrap(sweep.files.first { $0.own.path == "甲/一.md" })
        XCTAssertEqual(first.lines.count, 3)
        sweep.drop(first.lines[1], of: first)
        sweep.drop(try XCTUnwrap(sweep.files.first { $0.own.path == "甲/里/三.md" }))
        XCTAssertEqual(try all.map(text), old)
        sweep.replaceAll(model)
        try await until { sweep.report != nil && !sweep.isWriting }
        XCTAssertEqual(sweep.report?.skipped.map(\.path), ["五.md"])
        XCTAssertEqual(try all.map(text), ["梨 苹果\n梨\n", "梨\n", "苹果\n", "梨\n", "苹果\n"])
        // 撤销之前别处又改过一个。
        try Data("梨和桃\n".utf8).write(to: root.appending(path: "资料/乙/四.md"))
        sweep.undo(model)
        try await until { !sweep.isWriting && sweep.report?.skipped.map(\.path) == ["乙/四.md"] }
        XCTAssertEqual(try all.map(text), [old[0], old[1], old[2], "梨和桃\n", old[4]])
    }

    // MARK: 快捷键

    /// 约好的每一个快捷键都在菜单里，只在一个地方。
    func testKeys() {
        var keys: [String: String] = [:]
        for act in Act.all + Act.go { if let key = act.key { keys[key.label] = act.name } }
        let wanted = [
            "⌘K": "快速打开…", "⇧⌘F": "在全部文件里查找", "⌘F": "查找…", "⌥⌘F": "查找和替换…", "⌘1": "源码", "⌘2": "对照", "⌘3": "排版", "⌘N": "新建文档", "⇧⌘D": "今日笔记",
            "⌘W": "关掉标签", "⇧⌘T": "恢复关掉的标签", "⌃⇥": "上一个用过的标签", "⌃⇧⇥": "倒着换标签", "⇧⌘[": "左边的标签", "⇧⌘]": "右边的标签", "⇧⌘L": "侧栏", "⌃⌘G": "一样的全选上",
            "⇧⌘R": "大纲和链接", "⌘J": "助手", "⌘.": "专注", "⌘S": "存", "⇧⌘S": "另存为…", "⌘O": "打开文件…", "⇧⌘O": "打开文件夹…", "⌘Y": "以前的版本", "⌘E": "导出…", "⌃G": "跳到第几行…",
            "⌃-": "后退", "⌃⇧-": "前进", "⌘D": "下一处一样的也选上", "⌥↑": "上移", "⌥↓": "下移", "⇧⌘K": "删掉这一行", "⌃J": "接成一行", "⌘/": "加上或去掉注释", "⌘F2": "加上或去掉书签", "F2": "下一个书签",
        ]
        for (key, name) in wanted { XCTAssertEqual(keys[key], name, key) }
        for key in ["⌘P", "⌘,"] { XCTAssertNil(keys[key], key) }
        for index in 1...9 { XCTAssertNil(keys["⌃\(index)"]) }
        // 菜单栏上真的是这些，一个键没有两处。
        var seen: [String: String] = [:]
        func walk(_ menu: NSMenu) {
            for item in menu.items {
                if let next = item.submenu { walk(next) }
                guard !item.keyEquivalent.isEmpty, !item.isAlternate, !item.isHidden else { continue }
                let key = "\(item.keyEquivalentModifierMask.rawValue) \(item.keyEquivalent)"
                XCTAssertNil(seen[key], "\(item.title)和\(seen[key] ?? "")是同一个键")
                seen[key] = item.title
            }
        }
        if let menu = NSApp.mainMenu { walk(menu) }
        XCTAssertGreaterThan(seen.count, 40)
    }

    /// 命中的前面太长就从附近说起，不把一个字切成两半。
    func testHitStart() {
        func start(_ text: String, _ first: Int, _ room: Int) -> Int { HitLine.start(Array(text.utf16), first, 0, room: room) }
        XCTAssertEqual(start("abc 找", 4, 20), 0)
        XCTAssertEqual(start(String(repeating: "很", count: 30), 20, 12), 14)
        XCTAssertEqual(start(String(repeating: "a", count: 30), 20, 12), 8)
        XCTAssertEqual(start(String(repeating: "👍", count: 10), 10, 3) % 2, 0)
    }

    /// 平板竖着的时候侧栏先收在一边，叫它才出来；这时候收起来不算以后都不要了。
    func testTuckedSide() {
        let side = SideState()
        XCTAssertTrue(side.isOut)
        (side.isNarrow, side.isTucked) = (true, true)
        XCTAssertFalse(side.isOut)
        side.show(.search)
        XCTAssertTrue(side.isOut)
        side.toggle()
        XCTAssertFalse(side.isOut)
        XCTAssertTrue(side.isShown)
        side.isNarrow = false
        side.isTucked = false
        side.toggle()
        XCTAssertFalse(side.isShown)
    }

    /// 手机上没有标签，看完离开也记得停在哪里，重开还在。
    func testPhoneKeepsPlace() async throws {
        try put(Self.sample)
        let (window, desk) = try await start()
        window.close()
        try await until { desk.store.keeper == nil }
        func phone(_ store: Store) async -> AppModel {
            let model = AppModel(store)
            model.stance = { _ in .init(mode: .code, top: 6, select: NSRange(location: 9, length: 2), folded: []) }
            await model.restore()
            return model
        }
        let model = await phone(desk.store), id = try await model.library.id(of: "项目/会议纪要.md", in: model.places[0].id)
        XCTAssertNil(model.tabs.views[id])
        model.show(id)
        try await until { model.doc == id }
        XCTAssertTrue(model.tabs.list.isEmpty)
        model.doc = nil
        XCTAssertEqual(model.tabs.views[id]?.select, [9..<11])
        await model.store.noteNow()
        let after = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        await after.begin()
        let next = await phone(after)
        XCTAssertEqual(next.tabs.views[id]?.select, [9..<11])
        XCTAssertEqual(next.tabs.views[id]?.view, .source)
        XCTAssertNil(next.doc)
        await after.library.stop()
    }

    // MARK: 看一眼

    /// 夜里、窄窗口、很长的名字和很深的文件夹。
    func testLooks() async throws {
        var files = Self.sample
        let deep = "项目/一个名字特别长的文件夹用来看看放不下的时候怎么办/第二层也很长很长很长很长很长/第三层"
        files["\(deep)/一篇名字很长很长很长很长很长很长很长很长很长很长的会议纪要.md"] = "# 很长\n\n- [ ] 很长很长很长很长很长很长很长很长很长很长很长很长很长很长很长很长的一件事\n"
        files["\(deep)/a-very-long-file-name-without-any-space-in-it-2026-12-23.config.yaml"] = "a: 1\n"
        files["读书/会议纪要.md"] = "# 读书会\n"
        try put(files)
        for (isDark, size, name) in [(true, CGSize(width: 1280, height: 820), "夜里"), (false, CGSize(width: 720, height: 480), "窄"), (false, CGSize(width: 1900, height: 1000), "宽")] {
            let (window, model) = try await start(isDark: isDark, size: size)
            for path in files.keys.sorted().filter({ $0.hasPrefix(deep) }) + ["项目/会议纪要.md", "读书/会议纪要.md", "项目/config.yaml", "项目/会议纪要.md"] { await model.open(own(model, path)) }
            await model.star(own(model, "项目/设计"), true)
            _ = try await editor(model, model.doc)
            // 屏幕上那一篇和标签要对得上。
            try await until { window.contentView!.descendants(PageView.self).contains { $0.window != nil && $0.editor.doc == model.doc } }
            XCTAssertFalse(window.contentView!.descendants(CodeView.self).contains { $0.window != nil && !$0.isHiddenOrHasHiddenAncestor && $0.editor.doc != model.doc })
            XCTAssertEqual(model.side.tree.twins, ["会议纪要"])
            try await shoot(window, "看一眼-\(name)-写")
            model.go(to: .shelf)
            try await shoot(window, "看一眼-\(name)-书架")
            model.look(.todos)
            try await shoot(window, "看一眼-\(name)-待办")
            model.look(.search)
            let sweep = model.side.sweep
            (sweep.query.words, sweep.isReplacing, sweep.filler) = ("很长", true, "很短")
            try await until { sweep.isDone && !sweep.isRunning && sweep.count > 0 }
            try await shoot(window, "看一眼-\(name)-替换")
            model.quick = .init(words: "会议")
            try await shoot(window, "看一眼-\(name)-快速打开")
            model.quick = nil
            model.look(.files)
            await model.library.stop()
            window.contentViewController = nil
            window.close()
        }
    }

    func testThinOverlayScrollers() async throws {
        try put(Self.sample)
        let (window, model) = try await start()
        await model.open(own(model, "项目/部署手册.md"))
        try await until { window.contentView?.descendants(PageView.self).contains { $0.editor.doc == model.doc } == true }
        let page = try XCTUnwrap(window.contentView?.descendants(PageView.self).first { $0.editor.doc == model.doc })
        let editor = try XCTUnwrap(page.editor)
        editor.turn(to: .both)
        try await until { window.contentView?.descendants(CodeView.self).first != nil }
        let code = try XCTUnwrap(window.contentView?.descendants(CodeView.self).first)
        let pageScroll = try XCTUnwrap(page.enclosingScrollView)
        let codeScroll = try XCTUnwrap(code.enclosingScrollView)

        pageScroll.scrollerStyle = .legacy
        codeScroll.scrollerStyle = .legacy
        NotificationCenter.default.post(name: NSScroller.preferredScrollerStyleDidChangeNotification, object: nil)
        try await Task.sleep(for: .milliseconds(50))

        XCTAssertEqual(pageScroll.scrollerStyle, .overlay)
        XCTAssertEqual(codeScroll.scrollerStyle, .overlay)
        XCTAssertTrue(pageScroll.verticalScroller is ThinScroller)
        XCTAssertTrue(codeScroll.verticalScroller is ThinScroller)
        XCTAssertLessThanOrEqual(ThinScroller.scrollerWidth(for: .regular, scrollerStyle: .overlay), 8)
        for scroll in window.contentView?.descendants(NSScrollView.self) ?? [] where scroll.hasVerticalScroller {
            XCTAssertEqual(scroll.scrollerStyle, .overlay)
            XCTAssertTrue(scroll.verticalScroller is ThinScroller)
        }
    }
}

/// 假装拖过来的一段字。
private final class Drag: NSObject, @preconcurrency NSDraggingInfo {
    let draggingPasteboard: NSPasteboard
    weak var draggingDestinationWindow: NSWindow?
    let draggingLocation: NSPoint

    @MainActor init(_ board: NSPasteboard, _ view: NSView) {
        (draggingPasteboard, draggingDestinationWindow, draggingLocation) = (board, view.window, view.convert(CGPoint(x: 60, y: 40), to: nil))
    }

    let draggingSourceOperationMask = NSDragOperation.copy, draggedImageLocation = NSPoint.zero, draggingSequenceNumber = 1
    var draggedImage: NSImage? { nil }
    var draggingSource: Any? { nil }
    var springLoadingHighlight = NSSpringLoadingHighlight.none
    var draggingFormation = NSDraggingFormation.default
    var animatesToDestination = false
    var numberOfValidItemsForDrop = 1
    func slideDraggedImage(to point: NSPoint) {}
    func resetSpringLoading() {}
    func enumerateDraggingItems(options: NSDraggingItemEnumerationOptions = [], for view: NSView?, classes: [AnyClass], searchOptions: [NSPasteboard.ReadingOptionKey: Any] = [:], using block: @escaping (NSDraggingItem, Int, UnsafeMutablePointer<ObjCBool>) -> Void) {}
}

/// `XCTUnwrap` 里面不能等，先等好再拆。
@MainActor private func XCTUnwrapAsync<T>(_ value: T?) async throws -> T { try XCTUnwrap(value) }
