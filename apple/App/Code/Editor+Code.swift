import Foundation
import MarkioLibrary
import MarkioText

/// 源码那一面要问的：第几行、每一段什么颜色。
extension Editor {
    /// 这一篇是哪门语言，Markdown 是空的。
    var language: String? { ["md", "markdown", "mdown", "mkd"].contains(card.file.split(separator: ".").last?.lowercased() ?? "") ? nil : SourceInk.language(of: card.file) }

    /// `range` 里哪几个字是什么颜色，没说的照平常的来。`text` 是屏幕上的那一份。
    func inks(in range: Range<Int>, of text: NSString) -> [(NSRange, Skin.Use)] {
        guard let language else {
            guard isDoc else { return [] }
            guard draft.isPlain else { return draft.looks(in: range).flatMap(Self.inks) }
            // 太大的 Markdown 没有整篇解析，就这几屏单看。
            let part = Draft(text.substring(with: NSRange(range)))
            return part.looks(in: 0..<range.count).flatMap(Self.inks).map { (NSRange(location: $0.location + range.lowerBound, length: $0.length), $1) }
        }
        // 往前多看一段，跨行的注释、字符串才接得上。几兆字的一行不从头看，颜色偶尔认错。
        let hereLine = text.lineRange(for: NSRange(location: min(range.lowerBound, max(0, text.length - 1)), length: 0))
        let start = if hereLine.length > 8_000 {
            max(hereLine.location, range.lowerBound - 4_096)
        } else {
            max(text.lineRange(for: NSRange(location: max(0, range.lowerBound - 20_000), length: 0)).location, range.lowerBound - 200_000)
        }
        return SourceInk.runs(in: text.substring(with: NSRange(start..<range.upperBound)), as: language).compactMap { run in
            guard case let .ink(ink) = run.kind, run.range.upperBound + start > range.lowerBound else { return nil }
            return (NSRange(location: run.range.lowerBound + start, length: run.range.count), ink.use)
        }
    }

    private static func inks(of line: PaintLine) -> [(NSRange, Skin.Use)] {
        var out: [(NSRange, Skin.Use)] = []
        switch line.kind {
        case .heading: out.append((NSRange(line.range), .link))
        case .fence, .rule, .tableRule, .front: out.append((NSRange(line.range), .syn))
        default: break
        }
        for run in line.runs {
            let use: Skin.Use? = switch run.kind {
            case .code, .math, .formula: .k2
            case .link, .image: .link
            case .tag: .k1
            case .html, .footnote: .syn
            case let .ink(ink): ink.use
            case .strong, .emphasis: .heading
            case .strike, .highlight: nil
            }
            if let use { out.append((NSRange(run.range), use)) }
        }
        if let bullet = line.bullet { out.append((NSRange(bullet.range), .k3)) }
        // 收成一张图的，原文整段都算标记，这里要当内容看。
        if case .drawing = line.kind { return out }
        return out + (line.hidden + line.shown).map { (NSRange($0), .syn) }
    }

    /// 成对、缩进、加注释、折叠照哪门语言来。
    var tongue: String? { Self.tongue(card.file) }
    static func tongue(_ file: String) -> String? { FileNode.Kind.of(file) == .doc ? "markdown" : file.split(separator: ".").last.map(String.init) }

    // MARK: 几个光标、一行一行的事

    /// 现在都选着哪里。
    var carets: [Range<Int>] { isCoding || surface == nil ? code?.carets.ranges ?? [] : selection.flatMap { Range($0) }.map { [$0] } ?? [] }

    /// 源码那一面做一个动作。`carets` 跟着变。
    func act(_ action: CaretAction, _ carets: inout Carets) {
        settle()
        if action.isWriting, isLocked || !admits() { return }
        let change = draft.act(action, &carets)
        guard !change.edits.isEmpty else { return }
        apply(change)
        scheduleSave()
    }

    /// 排序、去重这一类。
    func run(_ tool: LineTool) {
        settle()
        let language = tongue
        compute { [self] in
            let carets = carets
            return { try tool.change(in: $0, carets: carets, language: language) }
        }
    }

    /// 整篇看一遍算出来的一处或几处改动，算一步撤销。长的在后台算，能停；算的时候字又变了就重来，所以要什么每次现问 `ask`。
    func compute(_ ask: @escaping () -> @Sendable ([UInt16]) throws -> TextChange?, then: @escaping () -> Void = {}) {
        settle()
        guard !isLocked, !isComposing, !isBusy, admits() else { return }
        guard draft.units.count > 200_000 else {
            if let change = try? ask()(draft.units) { self.change(change) }
            return then()
        }
        working = Task {
            defer { working = nil }
            while !Task.isCancelled {
                let units = draft.units, make = ask(), work = Task.detached(priority: .userInitiated) { try make(units) }
                guard let change = try? await withTaskCancellationHandler(operation: { try await work.value }, onCancel: { work.cancel() }), !Task.isCancelled else { return }
                guard draft.units == units else { continue }
                self.change(change)
                return then()
            }
        }
    }

    var isBusy: Bool { working != nil }
}

private extension CaretAction {
    var isWriting: Bool {
        switch self {
        case .type, .paste, .delete, .enter, .tab, .backTab: true
        default: false
        }
    }
}
