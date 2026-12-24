import PDFKit
import WebKit
import XCTest

@testable import Markio

/// 导出的 PDF 和网页。
@MainActor
final class ExportTests: XCTestCase {
    static let text = """
        # 茶经校注

        > [!tip] 先看这里
        > 水要**活水**，火要`炭火`。

        见[上面](#茶经校注)，网址 https://example.com 。脚注[^a]。

        - [x] 买水
        - [ ] 磨茶
          1. 碾
          2. 罗

        | 器 | 用途 |
        | :-- | --: |
        | 风炉 | 生火 |
        | 鍑 | 煮水 |

        ```server
        password: s3cr3t
        ```

        [^a]: 陆羽写的。

        """ + DrawnTests.maths.replacingOccurrences(of: "# 公式", with: "## 公式") + "\n\n" + DrawnTests.diagrams.replacingOccurrences(of: "# 图表", with: "## 图表")

    private func pages(_ data: Data, _ name: String) throws -> PDFDocument {
        let file = try XCTUnwrap(PDFDocument(data: data))
        try keep(data, name + ".pdf")
        for at in 0..<min(file.pageCount, 4) {
            guard let page = file.page(at: at) else { continue }
            let picture = page.thumbnail(of: CGSize(width: 893, height: 1263), for: .mediaBox)
            try keep(picture.tiffRepresentation.flatMap(NSBitmapImageRep.init)?.representation(using: .png, properties: [:]), "\(name)-\(at + 1).png")
        }
        return file
    }

    func testPDF() async throws {
        for skin in ["native", "ink"] {
            let (_, _, editor) = try await open(Self.text, skin: skin)
            let file = try pages(await Exporter.file(editor, as: .pdf), "导出-\(skin)")
            XCTAssertGreaterThan(file.pageCount, 1)
            XCTAssertLessThan(file.pageCount, 8)
            // 系统的字体把“火”记成部首里的那个，比之前先合回来。
            let words = (file.string ?? "").precomposedStringWithCompatibilityMapping
            XCTAssert(words.contains("生火"), String(words.prefix(300)))
            XCTAssertFalse(words.contains("s3cr3t"))
            XCTAssertEqual(file.page(at: 0)?.bounds(for: .mediaBox).width ?? 0, 595, accuracy: 2)
        }
    }

    func testWebPage() async throws {
        let (_, _, editor) = try await open(Self.text, skin: "native")
        let data = try await Exporter.file(editor, as: .web), html = String(decoding: data, as: UTF8.self)
        try keep(data, "导出.html")
        XCTAssert(html.contains("<math"))
        XCTAssert(html.contains("class=\"night\"><svg"))
        XCTAssert(html.contains(".doc blockquote"))
        XCTAssertFalse(html.contains("s3cr3t"))
        XCTAssertFalse(html.contains("<script"))
        for isDark in [false, true] {
            let web = WKWebView(frame: CGRect(x: 0, y: 0, width: 900, height: 1500)), window = NSWindow(contentRect: web.frame, styleMask: .borderless, backing: .buffered, defer: false)
            window.isReleasedWhenClosed = false
            window.appearance = NSAppearance(named: isDark ? .darkAqua : .aqua)
            window.contentView = web
            window.orderFront(nil)
            web.loadHTMLString(html, baseURL: nil)
            try await Task.sleep(for: .seconds(1.5))
            let picture = try await web.takeSnapshot(configuration: nil)
            try keep(picture.tiffRepresentation.flatMap(NSBitmapImageRep.init)?.representation(using: .png, properties: [:]), "网页-\(isDark ? "夜里" : "白天").png")
            window.close()
        }
    }

    /// 账号块哪里都不带出去：有收尾的、没收尾的，套在列表和引用里的，选了半块的。
    func testSecretsStayHome() async throws {
        let text = "前面\n\n```server\nhost: nas\npassword: 春天的茶\n```\n\n- 一条\n\n  ```conn\n  password: 夏天的茶\n  ```\n\n> ```secret\n> 秋天的茶\n> ```\n\n后面\n\n~~~credentials\n冬天的茶\n"
        let hidden = ["春天的茶", "夏天的茶", "秋天的茶", "冬天的茶"], (window, code, page, editor) = try await openBoth(text), board = ownBoard(), whole = text as NSString
        func check(_ words: String?, _ what: String, _ line: UInt = #line) {
            for one in hidden { XCTAssertFalse(words?.contains(one) == true, "\(what)：\(words ?? "")", line: line) }
        }
        XCTAssertEqual(editor.secrets.count, 4)
        check(editor.handed, "分享原文")
        XCTAssert(editor.handed.contains("前面") && editor.handed.contains("后面"))
        for isPaper in [false, true] { check(await Exporter.page(editor, isPaper: isPaper), "网页，打印 \(isPaper)") }
        let pdf = try await Exporter.file(editor, as: .pdf), paper = try XCTUnwrap(PDFDocument(data: pdf)?.string).precomposedStringWithCompatibilityMapping
        // PDF 里取出来的“面”常是部首那个字，合成平常的再比。
        check(paper, "PDF")
        XCTAssert(paper.contains("后面"), paper)
        // 选中的从账号块里开始、在账号块里收尾、正好在里面，两面都试。
        for view in [page, code] as [NSTextView] {
            window.makeFirstResponder(view)
            for (from, to) in [("天的茶\n```", "一条"), ("前面", "host: n"), ("password: 春", "夏天"), ("前面", "冬天的茶"), ("春天", "的茶")] {
                let start = whole.range(of: from).location, end = NSMaxRange(whole.range(of: to, range: NSRange(location: start, length: whole.length - start)))
                view.setSelectedRange(NSRange(start..<end))
                for asCode in [true, false] {
                    board.clearContents()
                    await Exporter.copy(editor, asCode: asCode)
                    for kind in [NSPasteboard.PasteboardType.string, .html] { check(board.string(forType: kind), "\(from) 到 \(to) 拷贝带格式的") }
                    check(board.data(forType: .rtf).flatMap { NSAttributedString(rtf: $0, documentAttributes: nil)?.string }, "\(from) 到 \(to)，RTF")
                }
                XCTAssertTrue(editor.holdsSecret(view.selectedRange()))
            }
            // 旁白，和向系统要字的那几条路。
            for select in [NSRange(location: 0, length: 0), NSRange(location: 0, length: whole.length)] {
                view.setSelectedRange(select)
                if view === page { editor.isWriting = false }
                let all = NSRange(location: 0, length: whole.length)
                check(view.accessibilityValue(), "旁白")
                check(view.accessibilityString(for: all), "旁白要一段")
                check(view.accessibilityAttributedString(for: all)?.string, "旁白要带样子的")
                check(view.accessibilitySelectedText(), "旁白念选中的")
                XCTAssertNil(view.accessibilityRTF(for: all))
                XCTAssertEqual(view.accessibilityValue()?.utf16.count, whole.length)
                XCTAssert(view.accessibilityValue()?.contains("后面") == true)
            }
            let skipped = view.delegate?.textView?(view, writingToolsIgnoredRangesInEnclosingRange: NSRange(location: 0, length: whole.length)).map(\.rangeValue) ?? []
            for one in hidden { XCTAssertTrue(skipped.contains { NSIntersectionRange($0, whole.range(of: one)).length == 4 }, "系统改写要跳过 \(one)") }
        }
        // 自己在源码里写着的那一块，照原文念。
        window.makeFirstResponder(code)
        code.setSelectedRange(NSRange(location: whole.range(of: "春天的茶").location, length: 0))
        XCTAssert(code.accessibilityValue()?.contains("春天的茶") == true)
        XCTAssertFalse(code.accessibilityValue()?.contains("夏天的茶") == true)
        // 自己选中了拷贝，照旧。
        let (_, _, plain) = try await open("没有账号")
        XCTAssertEqual(plain.handed, "没有账号")
    }

    func testCopyBringsStyles() async throws {
        let (_, page, editor) = try await open("甲\n\n**乙** $x^2$\n\n丙")
        page.setSelectedRange((page.string as NSString).range(of: "**乙** $x^2$"))
        let board = ownBoard()
        await Exporter.copy(editor, asCode: true)
        let code = try XCTUnwrap(board.string(forType: .string))
        XCTAssert(code.hasPrefix("<p><strong>乙</strong>"), code)
        XCTAssertFalse(code.contains("丙"))
        await Exporter.copy(editor, asCode: false)
        XCTAssertNotNil(board.data(forType: .rtf))
        XCTAssertEqual(board.string(forType: .html)?.contains("<strong>乙</strong>"), true)
    }
}
