import MarkioLibrary
import MarkioText
import PDFKit
import SwiftUI
import UniformTypeIdentifiers

/// 能导出成什么。
enum Export: String, CaseIterable, Identifiable {
    case pdf, docx, epub, web
    var id: Self { self }

    var name: String {
        switch self {
        case .pdf: "PDF…"
        case .docx: "Word (.docx)…"
        case .epub: "电子书 (.epub)…"
        case .web: "网页…"
        }
    }

    var symbol: String {
        switch self {
        case .pdf: "arrow.down.doc"
        case .docx: "doc.richtext"
        case .epub: "book.closed"
        case .web: "globe"
        }
    }

    fileprivate var ending: String {
        switch self {
        case .pdf: "pdf"
        case .docx: "docx"
        case .epub: "epub"
        case .web: "html"
        }
    }

    fileprivate var contentType: UTType {
        switch self {
        case .pdf: .pdf
        case .docx: UTType(filenameExtension: "docx") ?? .data
        case .epub: .epub
        case .web: .html
        }
    }
}

/// 把一篇带出去：PDF、网页、打印、带格式地拷贝。都从同一张网页来，公式、图表、图片一起带着。
@MainActor
enum Exporter {
    static func export(_ editor: Editor, as kind: Export) async {
        await editor.save()
        let name = title(editor)
        await editor.model.attempt {
            #if os(macOS)
            let panel = NSSavePanel()
            (panel.nameFieldStringValue, panel.canCreateDirectories) = ("\(name).\(kind.ending)", true)
            panel.allowedContentTypes = [kind.contentType]
            guard await panel.ask() == .OK, let url = panel.url else { return }
            try await file(editor, as: kind).write(to: url, options: .atomic)
            #else
            let folder = URL.temporaryDirectory.appending(path: "Export")
            try? FileManager.default.removeItem(at: folder)
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            let url = folder.appending(path: "\(name).\(kind.ending)")
            try await file(editor, as: kind).write(to: url, options: .atomic)
            share(url)
            #endif
        }
    }

    /// 导出的那个文件里是什么。
    static func file(_ editor: Editor, as kind: Export) async throws -> Data {
        switch kind {
        case .web:
            return await Data(page(editor, isPaper: false).utf8)
        case .pdf:
            let sheet = WebSheet()
            try await sheet.load(page(editor, isPaper: true))
            let rawPdf = try await sheet.pdf()
            let cleanMd = editor.handed
            let outline = analyze(cleanMd).headings.map { h in
                PdfOutlineHeading(level: max(1, min(6, h.level)), title: h.text, pageIndex: 1)
            }
            let patched = PdfTailPatcher.patch(pdfData: rawPdf, title: editor.card.name, headings: outline)
            if let origDoc = PDFDocument(data: rawPdf), let patchedDoc = PDFDocument(data: patched), patchedDoc.pageCount == origDoc.pageCount {
                return patched
            }
            return rawPdf
        case .docx:
            let cleanMd = editor.handed
            let images = await preloadLocalImages(in: cleanMd, editor: editor)
            return DocxExporter.export(
                markdown: cleanMd,
                title: editor.card.name,
                loadImageData: { images[$0] }
            ).data
        case .epub:
            let cleanMd = editor.handed
            let images = await preloadLocalImages(in: cleanMd, editor: editor)
            let iso = ISO8601DateFormatter().string(from: editor.card.modified)
            return EpubExporter.export(
                title: editor.card.name,
                identifierSeed: editor.doc.uuidString,
                modifiedIso: iso,
                chapters: [EpubChapterInput(title: editor.card.name, markdown: cleanMd, sourcePath: editor.card.path)],
                loadImageData: { images[$0] }
            )
        }
    }

    static func preloadLocalImages(in markdown: String, editor: Editor) async -> [String: Data] {
        var resolved: [String: Data] = [:]
        for link in analyze(markdown).links where link.kind == .image && !link.isExternal {
            if resolved[link.target] != nil { continue }
            if let (_, bytes) = await editor.pictures.bytes(link.target) {
                resolved[link.target] = bytes
            }
        }
        return resolved
    }

    static func print(_ editor: Editor) async {
        await editor.save()
        await editor.model.attempt {
            let sheet = WebSheet()
            try await sheet.load(page(editor, isPaper: true))
            await sheet.print(title(editor))
        }
    }

    /// 选中了几段就只拷那几段。
    static func copy(_ editor: Editor, asCode: Bool) async {
        let text = editor.picked
        // 选中的全是账号块，剪贴板里原来的东西也别动。
        guard text.contains(where: { !$0.isWhitespace }) else { return }
        let body = await write(text, editor, isPaper: false).trimmingCharacters(in: .newlines)
        let html = "<meta charset=\"utf-8\">" + body
        #if os(macOS)
        let board = Clip.board
        board.clearContents()
        if asCode { board.setString(body, forType: .string) } else {
            board.setString(html, forType: .html)
            if let rich = NSAttributedString(html: Data(html.utf8), documentAttributes: nil),
               let data = rich.rtf(from: NSRange(location: 0, length: rich.length), documentAttributes: [:]) {
                board.setData(data, forType: .rtf)
                board.setString(rich.string, forType: .string)
            }
        }
        #else
        if asCode { UIPasteboard.general.string = body } else {
            var item: [String: Any] = [UTType.html.identifier: Data(html.utf8), UTType.utf8PlainText.identifier: text]
            let options: [NSAttributedString.DocumentReadingOptionKey: Any] = [.documentType: NSAttributedString.DocumentType.html, .characterEncoding: String.Encoding.utf8.rawValue]
            if let rich = try? NSAttributedString(data: Data(html.utf8), options: options, documentAttributes: nil) {
                item[UTType.utf8PlainText.identifier] = rich.string
                item[UTType.rtf.identifier] = try? rich.data(from: NSRange(location: 0, length: rich.length), documentAttributes: [.documentType: NSAttributedString.DocumentType.rtf])
            }
            UIPasteboard.general.setItems([item])
        }
        #endif
    }

    private static func title(_ editor: Editor) -> String {
        let name = editor.card.name.map { "/\\:\n".contains($0) ? " " : $0 }.reduce(into: "") { $0.append($1) }.trimmingCharacters(in: .whitespaces)
        return name.isEmpty ? editor.card.stem : String(name.prefix(80))
    }

    // MARK: 网页

    /// 自成一份的网页：样式、图片都装在里面，没有脚本，不向外面取东西。
    static func page(_ editor: Editor, isPaper: Bool) async -> String {
        let skin = editor.page.skin, body = await write(editor.draft.text, editor, isPaper: isPaper)
        let style = Bundle.main.url(forResource: "doc", withExtension: "css").flatMap { try? String(contentsOf: $0, encoding: .utf8) } ?? ""
        let slots = [("title", skin.slots.title), ("quote", skin.slots.quote), ("link", skin.slots.link), ("table", skin.slots.table), ("digits", skin.slots.digits)]
        let images = isPaper ? "data:" : "data: https: http:"
        return """
            <!doctype html>
            <html lang="zh-CN" \(slots.map { "data-\($0)=\"\($1)\"" }.joined(separator: " "))>
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src \(images); base-uri 'none'; form-action 'none'">
            <title>\(editor.card.name.webSafe)</title>
            <style>
            \(skin.webStyle(isPaper: isPaper))
            \(style)
            \(isPaper ? paper : screen)
            </style>
            </head>
            <body><main class="doc">
            \(body)</main></body>
            </html>

            """
    }

    private static func write(_ text: String, _ editor: Editor, isPaper: Bool) async -> String {
        var page = WebPage(text)
        page.keepsRemote = !isPaper
        let needs = page.needs, skin = editor.page.skin
        var pictures: [String: WebPage.Sight] = [:], diagrams: [String: String] = [:]
        for target in needs.pictures { pictures[target] = await editor.pictures.web(target) }
        for source in needs.diagrams {
            guard let drawn = await Diagrams.shared.picture(source, skin: skin, size: skin.type.size) else { continue }
            diagrams[source] = isPaper ? drawn.svg : "<div class=\"day\">\(drawn.svg)</div><div class=\"night\">\(drawn.svgDark)</div>"
        }
        (page.picture, page.diagram) = ({ pictures[$0] }, { diagrams[$0] })
        return page.body
    }

    private static let common = """
        *{box-sizing:border-box}
        body{margin:0;background:var(--page);color:var(--ink);-webkit-font-smoothing:antialiased}
        .doc .syn-k{color:var(--k1)}.doc .syn-f{color:var(--k3)}.doc .syn-c{color:var(--k5)}
        .doc .mk-diagram{margin:1.2em 0}
        .doc figure.mk-diagram{text-align:center}
        .doc .mk-diagram svg{max-width:100%;height:auto}
        .doc .mk-ink svg{display:block;max-width:100%;height:auto;margin:0 auto}
        """
    private static let screen = common + """
        html{--scrollbar-thumb:color-mix(in srgb,var(--ink2,currentColor) 38%,transparent);--scrollbar-track:transparent}
        @media(prefers-contrast:more){html{--scrollbar-thumb:var(--ink,currentColor)}}
        *{scrollbar-width:thin;scrollbar-color:var(--scrollbar-thumb) var(--scrollbar-track)}
        @supports not (scrollbar-color:auto){*{scrollbar-width:auto}::-webkit-scrollbar{width:5px;height:5px}::-webkit-scrollbar-track,::-webkit-scrollbar-corner{background:var(--scrollbar-track)}::-webkit-scrollbar-thumb{background:var(--scrollbar-thumb);border-radius:999px}}
        .doc{margin:0 auto;padding:clamp(28px,7vw,72px) 22px 96px;max-width:calc(var(--measure)*var(--size) + 44px)}
        .night{display:none}
        @media(prefers-color-scheme:dark){.day{display:none}.night{display:block}}
        """
    /// 印在纸上：字小一些，标题不单独留在页底，短的一块不拆到两页上。
    private static let paper = common + """
        @page{margin:18mm 17mm}
        *{-webkit-print-color-adjust:exact;print-color-adjust:exact}
        .doc{max-width:none;orphans:2;widows:2}
        .doc :is(h1,h2,h3,h4,h5,h6){break-after:avoid}
        .doc :is(tr,figure,img,pre,.mk-table,.mk-callout,.mk-math-display,.mk-ink){break-inside:avoid}
        .doc pre{white-space:pre-wrap;overflow-wrap:anywhere}
        .doc pre code{width:auto;font-size:.86em}
        .doc :is(.mk-table,.mk-math-display,pre){overflow:visible}
        .doc thead{display:table-header-group}
        .doc a[rel]::after{content:none}
        """
}

extension Skin {
    /// 主题变成网页样式里的变量，名字和服务端的一样。
    fileprivate func webStyle(isPaper: Bool) -> String {
        func fonts(_ names: [String]) -> String { names.map { $0.contains(" ") ? "\"\($0)\"" : $0 }.joined(separator: ",") }
        func colors(_ all: [String: String]) -> String { all.sorted { $0.key < $1.key }.map { "--\($0):\($1)" }.joined(separator: ";") }
        let size = isPaper ? 14.5 : type.size
        // 一个字体都没装的机器上，代码也要等宽；中文的排在后面。
        let mono = self.fonts.mono.filter { !self.fonts.ui.contains($0) && $0 != "monospace" } + ["ui-monospace", "Menlo", "Consolas", "monospace"]
        let values = [
            "f-text": fonts(self.fonts.text), "f-heading": fonts(self.fonts.heading), "f-ui": fonts(self.fonts.ui), "f-mono": fonts(mono),
            "size": "\(size)px", "lead": "\(isPaper ? min(type.leading, 1.8) : type.leading)", "measure": "\(type.measure)", "hw": "\(type.headingWeight)", "title": "\(type.titleSize * size / type.size)px",
            "track": "\(type.tracking)em", "ui2": "13px", "lw": "\(chrome.line)px", "r": "\(shape.radius)px", "R": "\(shape.radiusLarge)px",
        ]
        var out = ":root{color-scheme:light;\(values.sorted { $0.key < $1.key }.map { "--\($0):\($1)" }.joined(separator: ";"));\(colors(light))}"
        // 纸是白的。
        if isPaper { out += ":root{--page:#ffffff}" } else { out += "@media(prefers-color-scheme:dark){:root{color-scheme:dark;\(colors(dark))}}" }
        return out
    }

}

extension Pictures {
    /// 放进网页里的样子。太大的照片缩一缩，手写跟着页面的颜色走。
    fileprivate func web(_ target: String) async -> WebPage.Sight? {
        guard let (path, bytes) = await bytes(target) else { return nil }
        let ending = path.split(separator: ".").last.map { $0.lowercased() } ?? ""
        if ending == "svg" {
            if let ink = InkFile(svg: bytes) { return .drawing(ink.webDrawing) }
            return .address("data:image/svg+xml;base64,\(bytes.base64EncodedString())")
        }
        let kinds = ["png": "png", "jpg": "jpeg", "jpeg": "jpeg", "gif": "gif", "webp": "webp", "avif": "avif", "bmp": "bmp"]
        if let kind = kinds[ending], bytes.count < 3_000_000 { return .address("data:image/\(kind);base64,\(bytes.base64EncodedString())") }
        guard let small = await Self.decode(bytes)?.file else { return nil }
        return .address("data:image/\(small.name.hasSuffix("png") ? "png" : "jpeg");base64,\(small.bytes.base64EncodedString())")
    }
}
