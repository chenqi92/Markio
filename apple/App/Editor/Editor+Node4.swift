import Foundation
import MarkioLibrary
import MarkioText
import SwiftUI
import UniformTypeIdentifiers
#if os(macOS)
import AppKit
#else
import UIKit
#endif

// MARK: - 网上的图名单门禁（默认不取，按次或按域名放行）

@MainActor
enum RemoteImageGate {
    private static let defaultsKey = "allowedRemoteImageDomains"

    static var allowedDomains: [String] {
        (UserDefaults.standard.stringArray(forKey: defaultsKey) ?? []).sorted()
    }

    static func domain(of target: String) -> String? {
        guard target.lowercased().hasPrefix("http://") || target.lowercased().hasPrefix("https://"),
              let url = URL(string: target),
              let host = url.host?.lowercased(), !host.isEmpty
        else { return nil }
        return host
    }

    static func isRemote(_ target: String) -> Bool {
        domain(of: target) != nil
    }

    static func isAllowed(_ target: String) -> Bool {
        guard let host = domain(of: target) else { return false }
        let set = Set(UserDefaults.standard.stringArray(forKey: defaultsKey) ?? [])
        return set.contains(host)
    }

    static func allowDomain(of target: String) {
        guard let host = domain(of: target) else { return }
        var set = Set(UserDefaults.standard.stringArray(forKey: defaultsKey) ?? [])
        set.insert(host)
        UserDefaults.standard.set(Array(set).sorted(), forKey: defaultsKey)
    }

    static func clearAll() {
        UserDefaults.standard.removeObject(forKey: defaultsKey)
    }
}

// MARK: - 图片宽度写法解析：`![图|300](…)`

enum PictureLabelWidth {
    static func parse(_ rawLabel: String) -> (label: String, width: CGFloat?) {
        guard let pipe = rawLabel.lastIndex(of: "|") else { return (rawLabel, nil) }
        let tail = rawLabel[rawLabel.index(after: pipe)...].trimmingCharacters(in: .whitespaces)
        guard let w = Int(tail), w >= 40, w <= 4000 else { return (rawLabel, nil) }
        return (String(rawLabel[..<pipe]), CGFloat(w))
    }

    static func format(label: String, width: Int?) -> String {
        guard let width, width > 0 else { return label }
        return label.isEmpty ? "|\(width)" : "\(label)|\(width)"
    }
}

// MARK: - 剪贴板内部标记（本应用内拷贝贴回原样）

enum MarkioPasteboard {
    static let rawType = "com.welape.markio.raw-markdown"

    @MainActor
    static func writeRawMarkdown(_ text: String) {
        #if os(macOS)
        let board = Clip.board
        board.clearContents()
        board.setString(text, forType: .string)
        board.setString(text, forType: NSPasteboard.PasteboardType(rawType))
        #else
        UIPasteboard.general.setItems([
            [
                UTType.utf8PlainText.identifier: text,
                rawType: Data(text.utf8),
            ],
        ])
        #endif
    }

    @MainActor
    static func readRawMarkdown() -> String? {
        #if os(macOS)
        return Clip.board.string(forType: NSPasteboard.PasteboardType(rawType))
        #else
        for item in UIPasteboard.general.items {
            if let data = item[rawType] as? Data, let s = String(data: data, encoding: .utf8) { return s }
            if let s = item[rawType] as? String { return s }
        }
        return nil
        #endif
    }

    @MainActor
    static func readHtml() -> String? {
        #if os(macOS)
        if let html = Clip.board.string(forType: .html), !html.isEmpty { return html }
        if let data = Clip.board.data(forType: .html), let s = String(data: data, encoding: .utf8), !s.isEmpty { return s }
        return nil
        #else
        let board = UIPasteboard.general
        for item in board.items {
            if let data = item[UTType.html.identifier] as? Data, let s = String(data: data, encoding: .utf8), !s.isEmpty { return s }
            if let s = item[UTType.html.identifier] as? String, !s.isEmpty { return s }
        }
        return nil
        #endif
    }

    @MainActor
    static func readPlainText() -> String? {
        #if os(macOS)
        return Clip.board.string(forType: .string)
        #else
        return UIPasteboard.general.string
        #endif
    }
}

// MARK: - Editor 第四节点编辑与排版交互能力

extension Editor {
    static var smartQuotesEnabled: Bool {
        UserDefaults.standard.bool(forKey: "smartQuotes")
    }

    static var bubbleBarEnabled: Bool {
        UserDefaults.standard.object(forKey: "showsBubbleBar") as? Bool ?? true
    }

    // MARK: 1. 括号/引号配对与退格成对删除

    @discardableResult
    func handlePageTyping(_ input: String) -> Bool {
        guard !isLocked, !isCoding, isDoc, !isComposing,
              let sel = surface?.selection,
              PageTyping.mayHandleTyping(input, hasSelection: sel.length > 0, smartQuotes: Self.smartQuotesEnabled),
              admits()
        else { return false }
        settle()
        guard let currentSel = surface?.selection, let range = Range(currentSel),
              range.upperBound <= draft.text.utf16.count,
              let outcome = PageTyping.type(input, in: draft.text, selection: range, smartQuotes: Self.smartQuotesEnabled)
        else { return false }
        if let editRange = outcome.editRange, let replacement = outcome.replacement {
            change(TextChange(edits: [TextEdit(range: editRange, text: replacement)], select: outcome.selection))
            return true
        }
        if outcome.text == draft.text {
            surface?.rewrite(select: NSRange(outcome.selection)) { _ in }
            noteCaret()
            return true
        }
        applyReplacedDocument(outcome.text, selection: outcome.selection)
        return true
    }

    @discardableResult
    func handlePageBackspace() -> Bool {
        guard !isLocked, !isCoding, isDoc, !isComposing,
              let sel = surface?.selection, sel.length == 0
        else { return false }
        if pending == nil, !PageTyping.mayHandleBackspace(in: draft.text, at: sel.location) {
            return false
        }
        guard admits() else { return false }
        settle()
        guard let currentSel = surface?.selection, currentSel.length == 0, let range = Range(currentSel),
              PageTyping.mayHandleBackspace(in: draft.text, at: range.lowerBound),
              range.upperBound <= draft.text.utf16.count,
              let outcome = PageTyping.backspace(in: draft.text, selection: range)
        else { return false }
        if let editRange = outcome.editRange, let replacement = outcome.replacement {
            change(TextChange(edits: [TextEdit(range: editRange, text: replacement)], select: outcome.selection))
            return true
        }
        applyReplacedDocument(outcome.text, selection: outcome.selection)
        return true
    }

    func applyReplacedDocument(_ newText: String, selection newSelection: Range<Int>? = nil) {
        settle()
        guard !isLocked, !isComposing, var replaced = draft.replace(with: newText) else { return }
        if let newSelection { replaced.select = newSelection }
        apply(replaced)
        scheduleSave()
    }

    // MARK: 2. 中英文之间加空格（一步撤销，不在存盘时自动改）

    func applyCjkSpacing() {
        settle()
        guard !isLocked, !isComposing, admits() else { return }
        let targetRange: Range<Int>? = if let sel = selection, sel.length > 0 { Range(sel) } else { nil }
        guard let formatted = CjkSpacing.format(draft.text, in: targetRange) else { return }
        let keepSel = selection.flatMap(Range.init)
        applyReplacedDocument(formatted, selection: keepSel)
    }

    // MARK: 3. 下划线 `<u>…</u>`

    func toggleUnderlineTag() {
        settle()
        guard !isLocked, !isComposing, admits(), let sel = selection, let range = Range(sel) else { return }
        let units = Array(draft.text.utf16)
        guard range.upperBound <= units.count else { return }
        let selected = String(decoding: units[range], as: UTF16.self)

        // 若选区本身或两侧已经是 `<u>...</u>`，则去掉下划线
        if selected.hasPrefix("<u>") && selected.hasSuffix("</u>") && selected.utf16.count >= 7 {
            let inner = String(selected.dropFirst(3).dropLast(4))
            let newEnd = range.lowerBound + inner.utf16.count
            change(TextChange(edits: [TextEdit(range: range, text: inner)], select: range.lowerBound..<newEnd))
            return
        }
        if range.lowerBound >= 3 && range.upperBound + 4 <= units.count {
            let before = String(decoding: units[(range.lowerBound - 3)..<range.lowerBound], as: UTF16.self)
            let after = String(decoding: units[range.upperBound..<(range.upperBound + 4)], as: UTF16.self)
            if before.lowercased() == "<u>" && after.lowercased() == "</u>" {
                let outer = (range.lowerBound - 3)..<(range.upperBound + 4)
                let newEnd = outer.lowerBound + selected.utf16.count
                change(TextChange(edits: [TextEdit(range: outer, text: selected)], select: outer.lowerBound..<newEnd))
                return
            }
        }
        let wrapped = "<u>\(selected)</u>"
        let nextSel = selected.isEmpty
            ? (range.lowerBound + 3)..<(range.lowerBound + 3)
            : (range.lowerBound + 3)..<(range.lowerBound + 3 + selected.utf16.count)
        change(TextChange(edits: [TextEdit(range: range, text: wrapped)], select: nextSel))
    }

    // MARK: 4. 智能粘贴（本应用原样 / 表格 TSV 按格展开 / HTML 转 Markdown / ⇧⌘V 只贴纯字）

    @discardableResult
    func performSmartPaste(plainOnly: Bool) -> Bool {
        guard !isLocked, admits() else { return false }
        settle()

        // 1) 只贴纯文字（⇧⌘V）
        if plainOnly {
            guard let plain = MarkioPasteboard.readPlainText() else { return false }
            insertPastedString(fitted(plain))
            return true
        }

        // 2) 本应用自己拷出来的：原样贴回
        if let raw = MarkioPasteboard.readRawMarkdown() {
            insertPastedString(fitted(raw))
            return true
        }

        // 3) 光标在表格里，且剪贴板是制表符分格数据（电子表格 TSV）-> 按格展开
        if isDoc, !isCoding,
           let loc = currentTableLocation(),
           let plain = MarkioPasteboard.readPlainText(),
           plain.contains("\t") {
            let cleanRows = plain.replacingOccurrences(of: "\r\n", with: "\n")
                .trimmingCharacters(in: CharacterSet(charactersIn: "\n"))
                .components(separatedBy: "\n")
                .map { $0.components(separatedBy: "\t") }
            if !cleanRows.isEmpty, let expanded = TableEdit.pasteGrid(cleanRows, at: loc.pos, in: loc.tableText) {
                let caret = loc.range.lowerBound + TableEdit.caretOffset(for: expanded.to, in: expanded.text)
                change(TextChange(edits: [TextEdit(range: loc.range, text: fitted(expanded.text))], select: caret..<caret))
                return true
            }
        }

        // 4) 剪贴板里有外部 HTML -> 转成干净 Markdown
        if isDoc, !isCoding, let html = MarkioPasteboard.readHtml() {
            let md = HtmlPaste.toMarkdown(html)
            if !md.isEmpty {
                insertPastedString(fitted(md))
                return true
            }
        }

        // 5) 普通文本
        if let plain = MarkioPasteboard.readPlainText() {
            insertPastedString(fitted(plain))
            return true
        }
        return false
    }

    private func insertPastedString(_ text: String) {
        settle()
        guard let sel = selection, let range = Range(sel) else { return }
        let caret = range.lowerBound + text.utf16.count
        change(TextChange(edits: [TextEdit(range: range, text: text)], select: caret..<caret))
    }

    // MARK: 5. 表格定位、加删挪对齐、上下格切换与新建

    func currentTableLocation() -> (range: Range<Int>, tableText: String, pos: TableEdit.CellPos)? {
        guard isDoc else { return nil }
        settle()
        guard let sel = selection else { return nil }
        return TableEdit.locate(caret: sel.location, in: draft.text)
    }

    @discardableResult
    func applyTable(_ action: TableEdit.Action) -> Bool {
        guard !isLocked, admits(), let loc = currentTableLocation() else { return false }
        guard let res = TableEdit.apply(action, at: loc.pos, in: loc.tableText) else { return false }
        let caret = loc.range.lowerBound + TableEdit.caretOffset(for: res.to, in: res.text)
        change(TextChange(edits: [TextEdit(range: loc.range, text: res.text)], select: caret..<caret))
        return true
    }

    @discardableResult
    func stepTableCell(forward: Bool) -> Bool {
        guard let loc = currentTableLocation() else { return false }
        let lines = loc.tableText.replacingOccurrences(of: "\r\n", with: "\n")
            .trimmingCharacters(in: CharacterSet(charactersIn: "\n"))
            .components(separatedBy: "\n")
        guard lines.count >= 2 else { return false }
        let cols = max(1, lines[1].split(separator: "|").count)
        let rows = max(1, lines.count - 1)
        var r = loc.pos.row
        var c = loc.pos.column + (forward ? 1 : -1)
        if c >= cols {
            c = 0
            r += 1
            if r >= rows {
                // 在最后一格往前走：自动在底下加一行
                return forward ? applyTable(.insertRow(.below)) : false
            }
        } else if c < 0 {
            if r > 0 {
                r -= 1
                c = cols - 1
            } else {
                return false
            }
        }
        let target = loc.range.lowerBound + TableEdit.caretOffset(for: TableEdit.CellPos(row: r, column: c), in: loc.tableText)
        surface?.rewrite(select: NSRange(location: target, length: 0)) { _ in }
        noteCaret()
        return true
    }

    func insertNewTable(rows: Int, columns: Int) {
        guard !isLocked, admits() else { return }
        settle()
        let nl = coding.newline == .crlf ? "\r\n" : "\n"
        let (table, caretInTable) = TableEdit.makeTable(rows: rows, columns: columns, newline: nl)
        let place = selection?.location ?? draft.text.utf16.count
        let prefix = (place > 0 && !(draft.text as NSString).substring(to: place).hasSuffix("\n")) ? nl : ""
        let inserted = prefix + table
        let caret = place + prefix.utf16.count + caretInTable
        change(TextChange(edits: [TextEdit(range: place..<place, text: inserted)], select: caret..<caret))
    }

    // MARK: 6. 块菜单动作（上移、下移、再来一份、换成、拷贝段落链接、删除）与代码块动作

    enum BlockConversion: String, CaseIterable, Identifiable {
        case body = "正文"
        case h1 = "一级标题"
        case h2 = "二级标题"
        case h3 = "三级标题"
        case h4 = "四级标题"
        case h5 = "五级标题"
        case h6 = "六级标题"
        case bullet = "无序列表"
        case numbered = "编号列表"
        case task = "待办"
        case quote = "引用"
        case code = "代码块"
        var id: String { rawValue }
    }

    func currentBlockRange(at offset: Int? = nil) -> Range<Int>? {
        settle()
        let loc = offset ?? selection?.location ?? 0
        let para = paragraph(at: loc)
        return Range(para)
    }

    func moveParagraphBlock(at offset: Int? = nil, up: Bool) {
        settle()
        guard !isLocked, admits() else { return }
        let blocks = analyze(draft.text).blocks
        let loc = offset ?? selection?.location ?? 0
        guard let idx = blocks.firstIndex(where: { loc >= $0.range.lowerBound && loc <= $0.range.upperBound }) else { return }
        let otherIdx = up ? idx - 1 : idx + 1
        guard blocks.indices.contains(otherIdx) else { return }
        let ns = draft.text as NSString
        let rA = extendToLineEnd(blocks[min(idx, otherIdx)].range, in: ns)
        let rB = extendToLineEnd(blocks[max(idx, otherIdx)].range, in: ns)
        guard rA.upperBound <= rB.lowerBound else { return }
        let textA = ns.substring(with: NSRange(rA)).trimmingCharacters(in: .newlines)
        let textB = ns.substring(with: NSRange(rB)).trimmingCharacters(in: .newlines)
        let gap = ns.substring(with: NSRange(rA.upperBound..<rB.lowerBound))
        let sep = gap.isEmpty ? "\n\n" : gap
        let trailingNl = ns.substring(with: NSRange(rB)).hasSuffix("\n") ? "\n" : ""
        let combined = textB + sep + textA + trailingNl
        let caret = up ? rA.lowerBound : (rA.lowerBound + textB.utf16.count + sep.utf16.count)
        change(TextChange(edits: [TextEdit(range: rA.lowerBound..<rB.upperBound, text: fitted(combined))], select: caret..<caret))
    }

    func duplicateParagraphBlock(at offset: Int? = nil) {
        settle()
        guard !isLocked, admits(), let range = currentBlockRange(at: offset) else { return }
        let ns = draft.text as NSString
        let chunk = ns.substring(with: NSRange(range)).trimmingCharacters(in: .newlines)
        guard !chunk.isEmpty else { return }
        let nl = coding.newline == .crlf ? "\r\n" : "\n"
        let replacement = chunk + nl + nl + chunk + (ns.substring(with: NSRange(range)).hasSuffix("\n") ? nl : "")
        let caret = range.lowerBound + chunk.utf16.count + nl.utf16.count * 2
        change(TextChange(edits: [TextEdit(range: range, text: replacement)], select: caret..<caret))
    }

    func deleteParagraphBlock(at offset: Int? = nil) {
        settle()
        guard !isLocked, admits() else { return }
        let loc = offset ?? selection?.location ?? 0
        let blocks = analyze(draft.text).blocks
        let ns = draft.text as NSString
        let rawRange = blocks.first { loc >= $0.range.lowerBound && loc <= $0.range.upperBound }?.range ?? Range(paragraph(at: loc))!
        var full = extendToLineEnd(rawRange, in: ns)
        while full.upperBound < ns.length && (ns.character(at: full.upperBound) == 10 || ns.character(at: full.upperBound) == 13) {
            full = full.lowerBound..<(full.upperBound + 1)
        }
        change(TextChange(edits: [TextEdit(range: full, text: "")], select: full.lowerBound..<full.lowerBound))
    }

    func convertParagraphBlock(at offset: Int? = nil, to target: BlockConversion) {
        settle()
        guard !isLocked, admits(), let range = currentBlockRange(at: offset) else { return }
        let ns = draft.text as NSString
        let raw = ns.substring(with: NSRange(range))
        let hasTrail = raw.hasSuffix("\n")
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let stripped = stripLeadingBlockSyntax(trimmed)
        let nl = coding.newline == .crlf ? "\r\n" : "\n"
        let converted: String = switch target {
        case .body: stripped
        case .h1: "# " + stripped
        case .h2: "## " + stripped
        case .h3: "### " + stripped
        case .h4: "#### " + stripped
        case .h5: "##### " + stripped
        case .h6: "###### " + stripped
        case .bullet: "- " + stripped
        case .numbered: "1. " + stripped
        case .task: "- [ ] " + stripped
        case .quote: stripped.components(separatedBy: .newlines).map { "> " + $0 }.joined(separator: nl)
        case .code: "```\(nl)\(stripped)\(nl)```"
        }
        let final = hasTrail ? converted + nl : converted
        let caret = range.lowerBound + converted.utf16.count
        change(TextChange(edits: [TextEdit(range: range, text: final)], select: caret..<caret))
    }

    func copyBlockLink(at offset: Int? = nil) {
        settle()
        let loc = offset ?? selection?.location ?? 0
        let headings = analyze(draft.text).headings
        let nearest = headings.last { $0.range.lowerBound <= loc }
        let docName = card.stem
        let link = if let h = nearest { "[[\(docName)#\(h.text)]]" } else { "[[\(docName)]]" }
        Clipboard.put(link)
    }

    func copyCodeBlock(at offset: Int) {
        settle()
        let blocks = analyze(draft.text).blocks
        guard let block = blocks.first(where: { $0.kind == .code && offset >= $0.range.lowerBound && offset <= $0.range.upperBound }) else { return }
        Clipboard.put(block.text)
    }

    func changeCodeBlockLanguage(at offset: Int, to newLang: String) {
        settle()
        guard !isLocked, admits() else { return }
        let blocks = analyze(draft.text).blocks
        guard let block = blocks.first(where: { $0.kind == .code && offset >= $0.range.lowerBound && offset <= $0.range.upperBound }) else { return }
        let ns = draft.text as NSString
        let firstLineRange = ns.lineRange(for: NSRange(location: block.range.lowerBound, length: 0))
        let firstLine = ns.substring(with: firstLineRange)
        let fencePrefix = firstLine.prefix { $0 == "`" || $0 == "~" }
        guard fencePrefix.count >= 3 else { return }
        let hasNl = firstLine.hasSuffix("\n")
        let nl = coding.newline == .crlf && firstLine.hasSuffix("\r\n") ? "\r\n" : (hasNl ? "\n" : "")
        let updatedFirst = String(fencePrefix) + newLang.trimmingCharacters(in: .whitespacesAndNewlines) + nl
        guard let editRange = Range(firstLineRange) else { return }
        change(TextChange(edits: [TextEdit(range: editRange, text: updatedFirst)], select: editRange.lowerBound..<editRange.lowerBound))
    }

    // MARK: 7. 链接与图片的就地编辑、去掉链接、改宽度 `![图|300](…)`、另存与替换

    func linkNode(at offset: Int) -> MarkioText.Link? {
        settle()
        return analyze(draft.text).links.first { offset >= $0.range.lowerBound && offset <= $0.range.upperBound }
    }

    func pictureLink(for target: String) -> MarkioText.Link? {
        settle()
        return analyze(draft.text).links.first { ($0.kind == .image || $0.kind == .embed) && $0.target == target }
    }

    func updateLink(_ link: MarkioText.Link, newLabel: String, newTarget: String) {
        settle()
        guard !isLocked, admits() else { return }
        let replacement: String = switch link.kind {
        case .wiki:
            newLabel.isEmpty || newLabel == newTarget ? "[[\(newTarget)]]" : "[[\(newTarget)|\(newLabel)]]"
        case .embed:
            newLabel.isEmpty ? "![[\(newTarget)]]" : "![[\(newTarget)|\(newLabel)]]"
        case .image:
            "![\(newLabel)](\(newTarget))"
        case .markdown, .auto:
            newLabel.isEmpty ? "<\(newTarget)>" : "[\(newLabel)](\(newTarget))"
        }
        let caret = link.range.lowerBound + replacement.utf16.count
        change(TextChange(edits: [TextEdit(range: link.range, text: replacement)], select: caret..<caret))
    }

    func removeLinkShell(_ link: MarkioText.Link) {
        settle()
        guard !isLocked, admits() else { return }
        let keep = link.label?.isEmpty == false ? link.label! : link.target
        let caret = link.range.lowerBound + keep.utf16.count
        change(TextChange(edits: [TextEdit(range: link.range, text: keep)], select: caret..<caret))
    }

    func setPictureWidth(target: String, width: Int?) {
        settle()
        guard !isLocked, admits(), let link = pictureLink(for: target) else { return }
        let cleanLabel = PictureLabelWidth.parse(link.label ?? "").label
        let nextLabel = PictureLabelWidth.format(label: cleanLabel, width: width)
        let replacement: String = if link.kind == .embed {
            if let width { "![[\(link.target)|\(width)]]" } else { "![[\(link.target)]]" }
        } else {
            "![\(nextLabel)](\(link.target))"
        }
        change(TextChange(edits: [TextEdit(range: link.range, text: replacement)], select: link.range.lowerBound..<link.range.lowerBound))
    }

    #if os(macOS)
    func savePictureCopy(target: String) {
        Task {
            guard let (path, bytes) = await pictures.bytes(target) else { return }
            let panel = NSSavePanel()
            panel.nameFieldStringValue = (path as NSString).lastPathComponent
            guard panel.runModal() == .OK, let url = panel.url else { return }
            try? bytes.write(to: url, options: .atomic)
        }
    }

    func replacePictureFile(target: String) {
        guard !isLocked, admits(), let link = pictureLink(for: target) else { return }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.image]
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task {
            await model.attempt {
                let opened = url.startAccessingSecurityScopedResource()
                defer { if opened { url.stopAccessingSecurityScopedResource() } }
                let data = try Data(contentsOf: url)
                let folder = card.folder.isEmpty ? "附件" : card.folder + "/附件"
                let newPath = try await model.library.attach(data, name: url.lastPathComponent, folder: folder, in: card.place)
                let rel = Links.relative(to: newPath, from: card.path)
                updateLink(link, newLabel: link.label ?? "", newTarget: rel)
                refreshPictures()
            }
        }
    }

    func revealPictureInFinder(target: String) {
        Task {
            guard let path = try? await model.library.locate(target, from: doc),
                  let folderUrl = try? await model.library.url(ofFolder: "", in: card.place)
            else { return }
            let fileUrl = folderUrl.appending(path: path)
            NSWorkspace.shared.activateFileViewerSelecting([fileUrl])
        }
    }
    #endif

    // MARK: 8. 双链 0.4s 悬停预览读取

    func loadLinkPreview(goal: Goal) async -> (title: String, body: String, docId: DocID)? {
        guard !goal.isExternal else { return nil }
        if goal.target.isEmpty {
            let body = EmbedResolver.extractSection(from: draft.text, anchor: goal.anchor)
            return (card.name, String(body.prefix(600)), doc)
        }
        guard let targetCard = (try? await model.library.follow(goal.target, from: doc))?.first,
              let opened = try? await model.library.open(targetCard.id, quietly: true)
        else { return nil }
        let section = EmbedResolver.extractSection(from: opened.text, anchor: goal.anchor)
        return (targetCard.name, String(section.prefix(600)), targetCard.id)
    }

    // MARK: 私有辅助

    private func extendToLineEnd(_ range: Range<Int>, in ns: NSString) -> Range<Int> {
        let lineR = ns.lineRange(for: NSRange(range))
        return Range(lineR) ?? range
    }

    private func stripLeadingBlockSyntax(_ line: String) -> String {
        let s = line
        if s.hasPrefix("```") && s.hasSuffix("```") && s.count >= 6 {
            let lines = s.components(separatedBy: .newlines)
            if lines.count >= 2 { return lines.dropFirst().dropLast().joined(separator: "\n") }
        }
        if s.first == "#" {
            let hashes = s.prefix { $0 == "#" }.count
            if hashes <= 6 {
                let rest = s.dropFirst(hashes)
                if rest.first == " " { return String(rest.dropFirst()) }
            }
        }
        for prefix in ["- [ ] ", "- [x] ", "- [X] ", "* [ ] ", "* [x] ", "- ", "* ", "+ ", "> "] {
            if s.hasPrefix(prefix) { return String(s.dropFirst(prefix.count)) }
        }
        if let dot = s.firstIndex(of: "."), s[..<dot].allSatisfy(\.isNumber), s.index(after: dot) < s.endIndex, s[s.index(after: dot)] == " " {
            return String(s[s.index(dot, offsetBy: 2)...])
        }
        return s
    }
}
