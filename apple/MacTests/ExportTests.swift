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

    func testCopyBringsStyles() async throws {
        let (_, page, editor) = try await open("甲\n\n**乙** $x^2$\n\n丙")
        page.setSelectedRange((page.string as NSString).range(of: "**乙** $x^2$"))
        await Exporter.copy(editor, asCode: true)
        let code = try XCTUnwrap(NSPasteboard.general.string(forType: .string))
        XCTAssert(code.hasPrefix("<p><strong>乙</strong>"), code)
        XCTAssertFalse(code.contains("丙"))
        await Exporter.copy(editor, asCode: false)
        XCTAssertNotNil(NSPasteboard.general.data(forType: .rtf))
        XCTAssertEqual(NSPasteboard.general.string(forType: .html)?.contains("<strong>乙</strong>"), true)
    }
}
