import Foundation

/// Markdown 表格的加行、删行、挪行、加列、删列、挪列、列对齐，以及新建和表格剪贴板展开。
/// 规则和用例在 `dialect/table.json`，没碰到的格子一个字节都不动。
public enum TableEdit {
    public enum Direction: String, Equatable, Sendable {
        case above, below, up, down, left, right
    }

    public enum Alignment: String, Equatable, Sendable {
        case left, center, right, none
    }

    public enum Action: Equatable, Sendable {
        case insertRow(Direction)
        case removeRow
        case moveRow(Direction)
        case insertColumn(Direction)
        case removeColumn
        case moveColumn(Direction)
        case align(Alignment)
    }

    public struct CellPos: Equatable, Sendable {
        /// `0` 是表头，`1...` 是正文行（跳过分隔线）。
        public var row: Int
        public var column: Int

        public init(row: Int, column: Int) {
            (self.row, self.column) = (row, column)
        }
    }

    public struct Result: Equatable, Sendable {
        public var text: String
        public var to: CellPos
    }

    /// 生成一张 `rows × columns`（含表头共 `rows` 行正文或至少 1 行表头 + `rows` 行正文，限制 1...8）的空表。
    public static func makeTable(rows: Int, columns: Int, newline: String = "\n") -> (text: String, caretOffset: Int) {
        let r = min(max(rows, 1), 8)
        let c = min(max(columns, 1), 8)
        let blankRow = "|" + Array(repeating: "  ", count: c).joined(separator: "|") + "|"
        let ruleRow = "|" + Array(repeating: " --- ", count: c).joined(separator: "|") + "|"
        var lines = [blankRow, ruleRow]
        for _ in 0..<r { lines.append(blankRow) }
        return (lines.joined(separator: newline) + newline, 2)
    }

    /// 对整段表格文字执行一个动作。不能做或无需改动时返回 `nil`。
    public static func apply(_ action: Action, at pos: CellPos, in tableText: String) -> Result? {
        guard var parsed = ParsedTable.parse(tableText) else { return nil }
        guard pos.row >= 0, pos.row < parsed.logicalRowCount else { return nil }
        guard pos.column >= 0, pos.column < parsed.columnCount else { return nil }

        switch action {
        case .insertRow(let dir):
            if pos.row == 0 && dir == .above { return nil }
            let blank = parsed.makeEmptyDataLine()
            let physicalInsert: Int
            let targetLogical: Int
            if pos.row == 0 {
                // 表头下面加一行：插在分隔线（下标 1）后面，即下标 2。
                physicalInsert = 2
                targetLogical = 1
            } else if dir == .above {
                physicalInsert = pos.row + 1
                targetLogical = pos.row
            } else {
                physicalInsert = pos.row + 2
                targetLogical = pos.row + 1
            }
            parsed.lines.insert(blank, at: physicalInsert)
            return Result(text: parsed.render(), to: CellPos(row: targetLogical, column: 0))

        case .removeRow:
            if pos.row == 0 { return nil }
            let physical = pos.row + 1
            guard parsed.lines.indices.contains(physical) else { return nil }
            parsed.lines.remove(at: physical)
            let nextRow = min(pos.row, parsed.logicalRowCount - 1)
            return Result(text: parsed.render(), to: CellPos(row: nextRow, column: pos.column))

        case .moveRow(let dir):
            if pos.row == 0 { return nil }
            let targetRow = dir == .up ? pos.row - 1 : pos.row + 1
            guard targetRow >= 1, targetRow < parsed.logicalRowCount else { return nil }
            parsed.lines.swapAt(pos.row + 1, targetRow + 1)
            return Result(text: parsed.render(), to: CellPos(row: targetRow, column: pos.column))

        case .insertColumn(let dir):
            let insertAt = dir == .left ? pos.column : pos.column + 1
            let wasCols = parsed.columnCount
            let insertingAtLeftEdge = insertAt == 0
            let insertingAtRightEdge = insertAt == wasCols
            for i in parsed.lines.indices {
                var line = parsed.lines[i]
                let fill = line.isRule ? " --- " : "  "
                if insertAt > line.cells.count {
                    // 缺了格子的行，若插入位置在它末尾之后，不强行补后面的列；若正好在或先补齐到 insertAt：
                    // 见 `缺了格子的行先补齐`：`| 1 |`（1 格）在 col 0 右边（insertAt = 1）加一列 -> `| 1 |  |`。
                    while line.cells.count < insertAt {
                        line.cells.append(line.isRule ? " --- " : "  ")
                    }
                }
                if insertingAtLeftEdge && !line.hasLeadingPipe && !line.cells.isEmpty {
                    if !line.cells[0].hasPrefix(" ") { line.cells[0] = " " + line.cells[0] }
                }
                if insertingAtRightEdge && !line.hasTrailingPipe && !line.cells.isEmpty && insertAt == line.cells.count {
                    let last = line.cells.count - 1
                    if !line.cells[last].hasSuffix(" ") { line.cells[last] += " " }
                }
                line.cells.insert(fill, at: insertAt)
                if insertingAtLeftEdge && !line.hasLeadingPipe { line.hasLeadingPipe = true }
                if insertingAtRightEdge && !line.hasTrailingPipe { line.hasTrailingPipe = true }
                parsed.lines[i] = line
            }
            parsed.ensureEdgePipesIfNeeded()
            return Result(text: parsed.render(), to: CellPos(row: pos.row, column: insertAt))

        case .removeColumn:
            let oldCols = parsed.columnCount
            if oldCols <= 1 { return nil }
            for i in parsed.lines.indices {
                var line = parsed.lines[i]
                if pos.column < line.cells.count {
                    line.cells.remove(at: pos.column)
                }
                parsed.lines[i] = line
            }
            parsed.ensureEdgePipesIfNeeded()
            let nextCol = min(pos.column, oldCols - 2)
            return Result(text: parsed.render(), to: CellPos(row: pos.row, column: nextCol))

        case .moveColumn(let dir):
            let targetCol = dir == .left ? pos.column - 1 : pos.column + 1
            guard targetCol >= 0, targetCol < parsed.columnCount else { return nil }
            let needed = max(pos.column, targetCol) + 1
            for i in parsed.lines.indices {
                var line = parsed.lines[i]
                while line.cells.count < needed {
                    if !line.hasTrailingPipe, let last = line.cells.indices.last, !line.cells[last].hasSuffix(" ") {
                        line.cells[last] += " "
                    }
                    line.cells.append(line.isRule ? " --- " : "  ")
                }
                let wasBorderlessLeft = !line.hasLeadingPipe && (pos.column == 0 || targetCol == 0)
                let wasBorderlessRight = !line.hasTrailingPipe && (pos.column == line.cells.count - 1 || targetCol == line.cells.count - 1)
                line.cells.swapAt(pos.column, targetCol)
                if wasBorderlessLeft && !line.cells[1].hasPrefix(" ") {
                    line.cells[1] = " " + line.cells[1]
                }
                if wasBorderlessRight && line.cells.count >= 2 {
                    let prev = line.cells.count - 2
                    if !line.cells[prev].hasSuffix(" ") { line.cells[prev] += " " }
                }
                parsed.lines[i] = line
            }
            parsed.ensureEdgePipesIfNeeded()
            return Result(text: parsed.render(), to: CellPos(row: pos.row, column: targetCol))

        case .align(let alignment):
            guard parsed.lines.count >= 2 else { return nil }
            var rule = parsed.lines[1]
            while rule.cells.count <= pos.column { rule.cells.append(" --- ") }
            let current = rule.cells[pos.column]
            guard let updated = Self.rewriteRuleCell(current, to: alignment), updated != current else { return nil }
            rule.cells[pos.column] = updated
            parsed.lines[1] = rule
            return Result(text: parsed.render(), to: pos)
        }
    }

    /// 把从电子表格拷来的制表符/多行文本（TSV）从 `at` 这一格展开贴进表里，不够的行和列自动补齐。
    public static func pasteGrid(_ grid: [[String]], at pos: CellPos, in tableText: String) -> Result? {
        guard !grid.isEmpty, var parsed = ParsedTable.parse(tableText) else { return nil }
        guard pos.row >= 0, pos.row < parsed.logicalRowCount, pos.column >= 0 else { return nil }
        let maxNeededCols = pos.column + (grid.map(\.count).max() ?? 0)
        while parsed.columnCount < maxNeededCols {
            guard let grown = apply(.insertColumn(.right), at: CellPos(row: 0, column: parsed.columnCount - 1), in: parsed.render()),
                  let next = ParsedTable.parse(grown.text) else { break }
            parsed = next
        }
        while parsed.logicalRowCount < pos.row + grid.count {
            guard let grown = apply(.insertRow(.below), at: CellPos(row: parsed.logicalRowCount - 1, column: 0), in: parsed.render()),
                  let next = ParsedTable.parse(grown.text) else { break }
            parsed = next
        }
        for (rOffset, rowValues) in grid.enumerated() {
            let physical = pos.row + rOffset == 0 ? 0 : pos.row + rOffset + 1
            guard parsed.lines.indices.contains(physical) else { continue }
            var line = parsed.lines[physical]
            while line.cells.count < pos.column + rowValues.count { line.cells.append("  ") }
            for (cOffset, rawVal) in rowValues.enumerated() {
                let escaped = rawVal
                    .replacingOccurrences(of: "\r\n", with: " ")
                    .replacingOccurrences(of: "\n", with: " ")
                    .replacingOccurrences(of: "|", with: "\\|")
                    .trimmingCharacters(in: .whitespaces)
                line.cells[pos.column + cOffset] = escaped.isEmpty ? "  " : " \(escaped) "
            }
            parsed.lines[physical] = line
        }
        parsed.ensureEdgePipesIfNeeded()
        let lastRow = pos.row + grid.count - 1
        let lastCol = pos.column + (grid.last?.count ?? 1) - 1
        return Result(text: parsed.render(), to: CellPos(row: lastRow, column: max(0, lastCol)))
    }

    /// 在整篇文档里找出光标 `caret`（UTF-16 偏移）所在的表范围以及行列位置，不在表里返回 `nil`。
    public static func locate(caret: Int, in docText: String) -> (range: Range<Int>, tableText: String, pos: CellPos)? {
        let blocks = analyze(docText).blocks
        guard let block = blocks.first(where: { $0.kind == .table && caret >= $0.range.lowerBound && caret <= $0.range.upperBound }) else {
            return nil
        }
        let units = Array(docText.utf16)
        let tableText = String(decoding: units[block.range], as: UTF16.self)
        guard let parsed = ParsedTable.parse(tableText) else { return nil }
        let local = caret - block.range.lowerBound
        return (block.range, tableText, parsed.locate(localOffset: local))
    }

    /// 计算表格文字里 `pos` 那一格的光标落点（UTF-16 偏移）。
    public static func caretOffset(for pos: CellPos, in tableText: String) -> Int {
        guard let parsed = ParsedTable.parse(tableText) else { return 0 }
        return parsed.caretOffset(for: pos)
    }

    private static func rewriteRuleCell(_ raw: String, to align: Alignment) -> String? {
        let chars = Array(raw)
        var start = 0
        while start < chars.count && (chars[start] == " " || chars[start] == "\t") { start += 1 }
        var end = chars.count
        while end > start && (chars[end - 1] == " " || chars[end - 1] == "\t") { end -= 1 }
        guard start < end else { return nil }
        let lead = String(chars[0..<start])
        let tail = String(chars[end..<chars.count])
        var innerStart = start
        var innerEnd = end
        if chars[innerStart] == ":" { innerStart += 1 }
        if innerEnd > innerStart && chars[innerEnd - 1] == ":" { innerEnd -= 1 }
        let dashesCount = max(1, innerEnd - innerStart)
        let dashes = String(repeating: "-", count: dashesCount)
        let core = switch align {
        case .left: ":" + dashes
        case .center: ":" + dashes + ":"
        case .right: dashes + ":"
        case .none: dashes
        }
        return lead + core + tail
    }
}

private struct ParsedTable {
    struct Line {
        var prefix: String
        var hasLeadingPipe: Bool
        var hasTrailingPipe: Bool
        var trailingSpaces: String
        var cells: [String]
        var isRule: Bool
    }

    var lines: [Line]
    var newline: String
    var hasTrailingNewline: Bool

    var columnCount: Int { max(lines.first?.cells.count ?? 0, lines.count > 1 ? lines[1].cells.count : 0) }

    /// 逻辑行数：表头（1）+ 正文行数（`lines.count - 2`）。
    var logicalRowCount: Int { max(1, lines.count - 1) }

    static func parse(_ text: String) -> ParsedTable? {
        if text.isEmpty { return nil }
        let newline = text.contains("\r\n") ? "\r\n" : "\n"
        let hasTrailing = text.hasSuffix(newline)
        let body = hasTrailing ? String(text.dropLast(newline.count)) : text
        let rawLines = body.components(separatedBy: newline)
        guard rawLines.count >= 2 else { return nil }
        var parsedLines: [Line] = []
        parsedLines.reserveCapacity(rawLines.count)
        for (idx, raw) in rawLines.enumerated() {
            parsedLines.append(parseLine(raw, isRule: idx == 1))
        }
        guard parsedLines[0].cells.count >= 1, isValidRuleLine(parsedLines[1]) else { return nil }
        return ParsedTable(lines: parsedLines, newline: newline, hasTrailingNewline: hasTrailing)
    }

    private static func isValidRuleLine(_ line: Line) -> Bool {
        !line.cells.isEmpty && line.cells.allSatisfy { cell in
            let trimmed = cell.trimmingCharacters(in: .whitespaces)
            guard !trimmed.isEmpty else { return false }
            let stripped = trimmed.trimmingCharacters(in: CharacterSet(charactersIn: ":"))
            return !stripped.isEmpty && stripped.allSatisfy { $0 == "-" }
        }
    }

    private static func parseLine(_ raw: String, isRule: Bool) -> Line {
        let scalars = Array(raw.unicodeScalars)
        var i = 0
        var sawQuote = false
        var prefixEnd = 0
        while i < scalars.count {
            let ch = scalars[i]
            if ch == " " || ch == "\t" {
                i += 1
            } else if ch == ">" {
                sawQuote = true
                i += 1
                if i < scalars.count && (scalars[i] == " " || scalars[i] == "\t") { i += 1 }
                prefixEnd = i
            } else {
                break
            }
        }
        if !sawQuote { prefixEnd = i }
        let prefix = String(String.UnicodeScalarView(scalars[0..<prefixEnd]))
        let restScalars = Array(scalars[prefixEnd...])

        var trimEnd = restScalars.count
        while trimEnd > 0 && (restScalars[trimEnd - 1] == " " || restScalars[trimEnd - 1] == "\t") {
            trimEnd -= 1
        }
        let trailingSpaces = String(String.UnicodeScalarView(restScalars[trimEnd...]))
        let core = Array(restScalars[0..<trimEnd])

        let hasLead = core.first == "|"
        let hasTrail = core.count > (hasLead ? 1 : 0) && core.last == "|" && !isEscaped(core, at: core.count - 1)
        let sliceStart = hasLead ? 1 : 0
        let sliceEnd = hasTrail ? core.count - 1 : core.count
        let cells = splitCells(core, from: sliceStart, to: sliceEnd)
        return Line(prefix: prefix, hasLeadingPipe: hasLead, hasTrailingPipe: hasTrail, trailingSpaces: trailingSpaces, cells: cells, isRule: isRule)
    }

    private static func isEscaped(_ chars: [Unicode.Scalar], at index: Int) -> Bool {
        var backslashes = 0
        var k = index - 1
        while k >= 0 && chars[k] == "\\" {
            backslashes += 1
            k -= 1
        }
        return (backslashes & 1) == 1
    }

    private static func splitCells(_ chars: [Unicode.Scalar], from: Int, to: Int) -> [String] {
        if from > to { return [] }
        var cells: [String] = []
        var cellStart = from
        var i = from
        var inTicks = 0
        while i < to {
            let ch = chars[i]
            if ch == "\\" && i + 1 < to {
                i += 2
                continue
            }
            if ch == "`" {
                var run = 1
                while i + run < to && chars[i + run] == "`" { run += 1 }
                if inTicks == 0 { inTicks = run }
                else if inTicks == run { inTicks = 0 }
                i += run
                continue
            }
            if ch == "|" && inTicks == 0 {
                cells.append(String(String.UnicodeScalarView(chars[cellStart..<i])))
                cellStart = i + 1
            }
            i += 1
        }
        cells.append(String(String.UnicodeScalarView(chars[cellStart..<to])))
        return cells
    }

    func makeEmptyDataLine() -> Line {
        let basePrefix = lines.last?.prefix ?? lines[0].prefix
        let cells = Array(repeating: "  ", count: columnCount)
        return Line(prefix: basePrefix, hasLeadingPipe: true, hasTrailingPipe: true, trailingSpaces: "", cells: cells, isRule: false)
    }

    mutating func ensureEdgePipesIfNeeded() {
        let cols = columnCount
        let mustLead = cols <= 1 || lines.contains { !$0.isRule && !$0.hasLeadingPipe && ($0.cells.first?.trimmingCharacters(in: .whitespaces).isEmpty ?? true) }
        let mustTrail = cols <= 1 || lines.contains { !$0.isRule && !$0.hasTrailingPipe && ($0.cells.last?.trimmingCharacters(in: .whitespaces).isEmpty ?? true) }
        if !mustLead && !mustTrail { return }
        for i in lines.indices {
            if mustLead && !lines[i].hasLeadingPipe {
                lines[i].hasLeadingPipe = true
                if !lines[i].cells.isEmpty && !lines[i].cells[0].hasPrefix(" ") {
                    lines[i].cells[0] = " " + lines[i].cells[0]
                }
            }
            if mustTrail && !lines[i].hasTrailingPipe {
                lines[i].hasTrailingPipe = true
                if let last = lines[i].cells.indices.last, !lines[i].cells[last].hasSuffix(" ") {
                    lines[i].cells[last] += " "
                }
            }
        }
    }

    func render() -> String {
        let rendered = lines.map { line -> String in
            let lead = line.hasLeadingPipe ? "|" : ""
            let trail = line.hasTrailingPipe ? "|" : ""
            return line.prefix + lead + line.cells.joined(separator: "|") + trail + line.trailingSpaces
        }.joined(separator: newline)
        return hasTrailingNewline ? rendered + newline : rendered
    }

    func locate(localOffset: Int) -> TableEdit.CellPos {
        var cursor = 0
        let nlLen = newline.utf16.count
        for (lineIdx, line) in lines.enumerated() {
            let lineStr = (line.hasLeadingPipe ? "|" : "") + line.cells.joined(separator: "|") + (line.hasTrailingPipe ? "|" : "") + line.trailingSpaces
            let fullLen = line.prefix.utf16.count + lineStr.utf16.count
            if localOffset <= cursor + fullLen || lineIdx == lines.count - 1 {
                let logicalRow = lineIdx == 0 ? 0 : max(1, lineIdx - 1)
                var cellCursor = cursor + line.prefix.utf16.count + (line.hasLeadingPipe ? 1 : 0)
                for (cIdx, cell) in line.cells.enumerated() {
                    let cLen = cell.utf16.count
                    if localOffset <= cellCursor + cLen {
                        return TableEdit.CellPos(row: logicalRow, column: min(cIdx, max(0, columnCount - 1)))
                    }
                    cellCursor += cLen + 1
                }
                return TableEdit.CellPos(row: logicalRow, column: max(0, min(line.cells.count - 1, columnCount - 1)))
            }
            cursor += fullLen + nlLen
        }
        return TableEdit.CellPos(row: 0, column: 0)
    }

    func caretOffset(for pos: TableEdit.CellPos) -> Int {
        let targetPhysical = pos.row == 0 ? 0 : min(lines.count - 1, pos.row + 1)
        var offset = 0
        let nlLen = newline.utf16.count
        for idx in 0..<targetPhysical {
            let line = lines[idx]
            let s = line.prefix + (line.hasLeadingPipe ? "|" : "") + line.cells.joined(separator: "|") + (line.hasTrailingPipe ? "|" : "") + line.trailingSpaces
            offset += s.utf16.count + nlLen
        }
        let line = lines[targetPhysical]
        offset += line.prefix.utf16.count + (line.hasLeadingPipe ? 1 : 0)
        let col = min(max(0, pos.column), max(0, line.cells.count - 1))
        for c in 0..<col where c < line.cells.count {
            offset += line.cells[c].utf16.count + 1
        }
        if col < line.cells.count {
            let cell = line.cells[col]
            if cell.hasPrefix(" ") { offset += 1 }
        }
        return offset
    }
}
