import AppKit
@testable import MarkioLibrary
import MarkioText
import SwiftUI
import XCTest

@testable import Markio

/// 说好的快慢，在真的窗口里量。界限是要求的三倍，机器忙一点也不冤枉。
@MainActor
final class SpeedTests: XCTestCase {
    private var root: URL!
    private let clock = ContinuousClock()

    override func setUp() async throws { root = FileManager.default.temporaryDirectory.appending(path: "speed-\(UUID().uuidString)") }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: root) }

    /// 每个文件夹一百篇。
    private func put(_ count: Int, _ text: (Int) -> String) throws {
        let files = root.appending(path: "资料")
        for folder in 0...(count - 1) / 100 { try FileManager.default.createDirectory(at: files.appending(path: "第\(folder)卷"), withIntermediateDirectories: true) }
        for index in 0..<count { try Data(text(index).utf8).write(to: files.appending(path: "第\(index / 100)卷/第\(index)篇.md")) }
    }

    private func start() async throws -> (NSWindow, AppModel) {
        let store = try Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试")
        if await store.library.places.isEmpty { _ = try await store.library.addFolder(root.appending(path: "资料"), name: nil) }
        let model = AppModel(store)
        await store.begin()
        let window = NSWindow(contentViewController: NSHostingController(rootView: MainWindow(model).themed(with: .named("native"), shade: .light)))
        window.isReleasedWhenClosed = false
        window.setContentSize(CGSize(width: 1280, height: 820))
        window.makeKeyAndOrderFront(nil)
        addTeardownBlock { @MainActor in
            await store.saveAll()
            window.close()
            await store.library.stop()
        }
        return (window, model)
    }

    private func own(_ model: AppModel, _ index: Int) -> Where { Where(place: model.places[0].id, path: "第\(index / 100)卷/第\(index)篇.md") }

    /// 一直到这样为止用了多久，隔一毫秒看一眼。
    private func took(_ line: UInt = #line, _ work: () async throws -> Void, until isDone: () -> Bool) async throws -> Duration {
        let start = clock.now
        try await work()
        while !isDone() {
            if clock.now - start > .seconds(30) { XCTFail("等了半分钟也没好", line: line); break }
            try await Task.sleep(for: .milliseconds(1))
        }
        return clock.now - start
    }

    /// 这一篇已经在窗口里，能写了。
    private func isReady(_ window: NSWindow, _ model: AppModel) -> Bool {
        guard let doc = model.doc, let page = window.contentView?.descendants(PageView.self).first(where: { !$0.isHiddenOrHasHiddenAncestor }) else { return false }
        return page.editor.doc == doc && page.window != nil && page.bounds.width > 0
    }

    func testTabs() async throws {
        try put(30) { "# 第\($0)篇\n\n" + String(repeating: "一段差不多这么长的字，有**重点**，也有[[第1篇]]。\n\n", count: 200) }
        let (window, model) = try await start()
        try await until { model.isDesk && model.store.isRestored && model.docs.count == 30 }
        for index in 0..<20 {
            await model.open(own(model, index))
            try await until { self.isReady(window, model) }
        }
        XCTAssertEqual(model.tabs.list.count, 20)
        var worst = Duration.zero
        for index in [3, 15, 7, 19, 0] {
            let id = model.tabs.list[index].id
            // 上一次刚画完的两三毫秒里又换、又没有鼠标键盘的动静，系统会攒到下一次才做。人换不了这么快。
            try await Task.sleep(for: .milliseconds(60))
            worst = max(worst, try await took { model.turn(to: id) } until: { isReady(window, model) })
        }
        print("SPEED 换标签 \(worst)")
        XCTAssertLessThan(worst, .milliseconds(300))
        await model.note()
        await model.store.saveAll()
        await model.library.stop()
        window.close()
        let begin = clock.now
        let (again, next) = try await start()
        _ = try await took {} until: { next.tabs.list.count == 20 && isReady(again, next) }
        print("SPEED 二十个标签重开 \(clock.now - begin)")
        XCTAssertLessThan(clock.now - begin, .seconds(3))
    }

    func testFindEverywhere() async throws {
        let filler = String(repeating: "平常的一段字，凑够长短，没有别的意思。\n", count: 88)
        try put(10_000) { "# 第\($0)篇\n\n\(filler)\($0 % 10 == 0 ? "藏着的那句话\n" : "")" }
        let (_, model) = try await start()
        let limit = clock.now + .seconds(120)
        while !(model.isDesk && model.docs.count == 10_000), clock.now < limit { try await Task.sleep(for: .milliseconds(50)) }
        XCTAssertEqual(model.docs.count, 10_000)
        let sweep = model.side.sweep
        model.look(.search)
        (sweep.isReplacing, sweep.query.words) = (true, "藏着的那句")
        let time = try await took {} until: { sweep.isDone && !sweep.isRunning && sweep.count == 1000 }
        print("SPEED 一万个文件里照字面找 \(time)")
        XCTAssertLessThan(time, .seconds(3))
    }

    func testTree() async throws {
        let place = Place(name: "资料", origin: .folder), tree = Tree()
        var files = Files()
        files.fill((0..<500).lazy.flatMap { folder in (0..<100).lazy.map { FileNode("第\(folder)卷/第\($0)篇.md", .doc) } })
        let whole = files.tree(place.id)
        let time = clock.measure {
            tree.use(.init(places: [place], trees: [place.id: whole]))
            tree.set(Where(place: place.id, path: ""), true)
        }
        XCTAssertEqual(tree.rows.count, 501)
        print("SPEED 五万个文件的树 \(time)")
        XCTAssertLessThan(time, .milliseconds(900))
    }

    func testLongPage() async throws {
        var text = "# 长的一篇\n\n"
        while text.utf8.count < 1 << 20 { text += "## 第\(text.utf8.count)节\n\n一段差不多这么长的字，有**重点**，也有`代码`。\n\n- 一条\n- 又一条\n\n" }
        let model = try AppModel(Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试"))
        let place = try await model.library.addOwn(name: "测试"), card = try await model.library.create(in: place.id, folder: "", name: "记", text: text)
        let window = NSWindow(contentRect: CGRect(x: 40, y: 40, width: 760, height: 900), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let start = clock.now
        let editor = Editor(model: model, opened: try await model.library.open(card.id), page: PageStyle(skin: .named("native"), room: 760, isCompact: false))
        let scroll = PageView.make(editor), page = try XCTUnwrap(scroll.documentView as? PageView)
        window.contentView = scroll
        window.orderFront(nil)
        page.fit()
        window.displayIfNeeded()
        let opening = clock.now - start
        addTeardownBlock { @MainActor in
            window.close()
            await editor.close()
            await model.library.stop()
        }
        print("SPEED 一兆的 Markdown 打开 \(opening)")
        XCTAssertLessThan(opening, .milliseconds(600))
        page.setSelectedRange(NSRange(location: page.string.utf16.count / 2, length: 0))
        page.insertText("热", replacementRange: NSRange(location: NSNotFound, length: 0))
        let worst = (0..<5).map { _ in clock.measure { page.insertText("字", replacementRange: NSRange(location: NSNotFound, length: 0)) } }.sorted()[2]
        print("SPEED 一兆的 Markdown 按一个键 \(worst)")
        XCTAssertLessThan(worst, .milliseconds(48))
    }

    // MARK: 一个键一个键地打

    /// 只有这一篇的窗口，源码那一面或者排好的那一面。
    private func alone(_ text: String, _ name: String, _ mode: ViewMode) async throws -> (view: NSTextView, editor: Editor, window: NSWindow) {
        let model = try AppModel(Store(home: root.appending(path: "home"), files: root.appending(path: "files"), device: "测试"))
        let place = if let one = await model.library.places.first { one } else { try await model.library.addOwn(name: "测试") }
        let path = try await model.library.attach(Data(text.utf8), name: name, folder: "", in: place.id)
        let editor = Editor(model: model, opened: try await model.library.open(model.library.id(of: path, in: place.id)), page: PageStyle(skin: .named("native"), room: 760, isCompact: false))
        editor.restore(mode, Perch(), NSRange(location: 0, length: 0))
        let window = NSWindow(contentRect: CGRect(x: 40, y: 40, width: 900, height: 700), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let view: NSTextView
        if mode == .code {
            let frame = CodeView.make(editor)
            (editor.codeSheet, window.contentView, view) = (frame, frame, frame.view)
        } else {
            let scroll = PageView.make(editor)
            (editor.sheet, window.contentView) = (scroll, scroll)
            view = try XCTUnwrap(scroll.documentView as? PageView)
        }
        window.orderFront(nil)
        window.contentView?.layoutSubtreeIfNeeded()
        (view as? PageView)?.fit()
        window.displayIfNeeded()
        window.makeFirstResponder(view)
        addTeardownBlock { @MainActor in
            window.close()
            await editor.close()
            await model.library.stop()
        }
        return (view, editor, window)
    }

    /// 在开头、中间、末尾各连着打一百个字，字画出来才算。再照人打字的快慢打三秒，中间自己存几次，看主线程最久堵多长。
    private func type(_ name: String, _ text: String, _ file: String, _ mode: ViewMode, limit: Duration = .milliseconds(48)) async throws {
        let (view, editor, window) = try await alone(text, file, mode)
        // 后面还没涂完的先等它涂完，量的是写到一半的时候。
        try await Task.sleep(for: .seconds(2))
        for (part, place) in [("开头", 20), ("中间", text.utf16.count / 2), ("末尾", text.utf16.count - 20)] {
            view.setSelectedRange(NSRange(location: place, length: 0))
            view.scrollRangeToVisible(view.selectedRange())
            try await Task.sleep(for: .milliseconds(300))
            var times: [Duration] = []
            for at in 0..<100 {
                times.append(clock.measure {
                    view.insertText(at % 10 == 9 ? "，" : "字", replacementRange: NSRange(location: NSNotFound, length: 0))
                    window.displayIfNeeded()
                })
                try await Task.sleep(for: .milliseconds(2))
            }
            times.sort()
            print("SPEED 打一百个字 \(name) \(part) 中位 \(times[49].spoken) p95 \(times[94].spoken) 最久 \(times[99].spoken)")
            XCTAssertLessThan(times[94], limit, "\(name) \(part)")
        }
        let ticker = Task { @MainActor in
            var (stalls, last) = ([Duration](), clock.now)
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(1))
                stalls.append(clock.now - last)
                last = clock.now
            }
            return stalls.sorted()
        }
        for _ in 0..<60 {
            view.insertText("字", replacementRange: NSRange(location: NSNotFound, length: 0))
            try await Task.sleep(for: .milliseconds(50))
        }
        try await Task.sleep(for: .seconds(3))
        ticker.cancel()
        let stalls = await ticker.value
        print("SPEED 边打边存 \(name) 主线程最久堵 \(stalls.last!.spoken)，其次 \(stalls.dropLast().last!.spoken)")
        XCTAssertFalse(editor.isWaiting)
        XCTAssertEqual(view.string.utf16.count, text.utf16.count + 360)
    }

    private static func notes(_ size: Int) -> String {
        var text = "# 长的一篇\n\n"
        while text.utf8.count < size { text += "## 第\(text.utf8.count)节\n\n一段差不多这么长的字，有**重点**，也有`代码`。\n\n- 一条\n- [ ] 又一条\n\n| 甲 | 乙 |\n| --- | --- |\n| 一 | 二 |\n\n" }
        return text
    }

    private static func log(_ size: Int) -> String {
        var text = ""
        while text.utf8.count < size { text += "2026-12-23 10:22:31.120 INFO  [worker-3] 请求 /api/v1/items?id=\(text.utf8.count) 用了 12ms，返回 200\n" }
        return text
    }

    private static func line(_ size: Int) -> String {
        var text = "{\"items\":["
        while text.utf16.count < size { text += "{\"id\":\(text.utf16.count),\"name\":\"茶\",\"tags\":[\"a\",\"b\"]}," }
        return text + "{}]}"
    }

    func testTypingInNotes() async throws { try await type("1 MB 的 Markdown 排版", Self.notes(1 << 20), "长.md", .page) }
    func testTypingInNotesSource() async throws { try await type("1 MB 的 Markdown 源码", Self.notes(1 << 20), "长.md", .code) }
    func testTypingInALog() async throws { try await type("20 MB 的日志", Self.log(20 << 20), "大.log", .code) }
    func testTypingInALongLine() async throws {
        try await type("一行十万字 txt", Self.line(100_000), "行.txt", .code)
        try await type("一行十万字 json", Self.line(100_000), "行.json", .code)
    }

    // MARK: 内存

    /// 二十篇开了又关，来两回。关掉的一篇都不留，第二回不比第一回多占。
    func testMemory() async throws {
        try put(20) { "# 第\($0)篇\n\n[去末尾](#末尾)\n\n" + String(repeating: "一段差不多这么长的字，有**重点**，也有`代码`。\n\n", count: 2000) + "## 末尾\n\n到了\n" }
        let (window, model) = try await start()
        try await until { model.isDesk && model.store.isRestored && model.docs.count == 20 }
        var (sizes, held, seen) = ([Int](), [Int](), [Gone]())
        for round in 0..<3 {
            for index in 0..<20 {
                await model.open(own(model, index))
                try await until { self.isReady(window, model) }
                let page = try XCTUnwrap(window.contentView?.descendants(PageView.self).first { $0.editor.doc == model.doc }), editor = try XCTUnwrap(page.editor)
                editor.turn(to: .both)
                try await until { (window.contentView?.descendants(CodeView.self).first).map { $0.editor === editor } ?? false }
                let code = try XCTUnwrap(window.contentView?.descendants(CodeView.self).first)
                editor.finding.take(.find)
                editor.finding.query.words = "重点"
                try await until { editor.finding.hits.count == 2000 }
                editor.finding.pickAll()
                editor.turn(to: .page)
                // 收掉过又打开的，点了链接也要有反应。
                editor.follow(Goal(target: "", anchor: "末尾", isExternal: false))
                try await until { page.selectedRange().location == (page.string as NSString).range(of: "## 末尾").location }
                seen.append(Gone(editor: editor, page: page, code: code))
            }
            if round == 0 { sizes.append(Self.footprint) }
            await model.closeTabs(Set(model.tabs.list.map(\.id)))
            try await until { !model.store.unfinished.allObjects.contains { $0 is Editor } }
            try await Task.sleep(for: .seconds(2))
            sizes.append(Self.footprint)
            held.append(Self.held)
        }
        let left = seen.filter { $0.editor != nil || $0.page != nil || $0.code != nil }
        print("SPEED 二十篇开着 \(sizes[0] >> 20) MB，关掉 \(sizes[1] >> 20) MB，再来一回关掉 \(sizes[2] >> 20) MB，没收掉的 \(left.count)；真占着的 \(held[0] >> 10) KB，再来两回 \(held[1] >> 10) KB、\(held[2] >> 10) KB")
        XCTAssertEqual(left.count, 0, "编辑器 \(seen.count { $0.editor != nil })，排版 \(seen.count { $0.page != nil })，源码 \(seen.count { $0.code != nil })")
        XCTAssertLessThan(held[2] - held[1], 5 << 20)
    }

    private struct Gone {
        weak var editor: Editor?
        weak var page: PageView?
        weak var code: CodeView?
    }

    /// 还没还回去的有多少字节。腾出来的页系统什么时候收走不一定，看它才知道是不是真有东西攥着。
    private static var held: Int {
        var all = malloc_statistics_t()
        malloc_zone_statistics(nil, &all)
        return all.size_in_use
    }

    /// 现在占着多少内存，和活动监视器里看到的一样。
    private static var footprint: Int {
        var info = task_vm_info_data_t(), count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<natural_t>.size)
        let done = withUnsafeMutablePointer(to: &info) { $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count) } }
        return done == KERN_SUCCESS ? Int(info.phys_footprint) : 0
    }
}

private extension Duration {
    var spoken: String { String(format: "%.1f 毫秒", Double(components.seconds) * 1000 + Double(components.attoseconds) / 1e15) }
}
