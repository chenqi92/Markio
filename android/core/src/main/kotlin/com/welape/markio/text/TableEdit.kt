package com.welape.markio.text

/**
 * Markdown 表格的加行、删行、挪行、加列、删列、挪列、列对齐，以及新建和表格剪贴板展开。
 * 规则和用例在 `dialect/table.json`，没碰到的格子一个字节都不动。
 */
object TableEdit {
    enum class Direction(val code: String) {
        Above("above"), Below("below"), Up("up"), Down("down"), Left("left"), Right("right");

        companion object {
            fun fromCode(code: String): Direction? = entries.firstOrNull { it.code == code }
        }
    }

    enum class Alignment(val code: String) {
        Left("left"), Center("center"), Right("right"), None("none");

        companion object {
            fun fromCode(code: String): Alignment? = entries.firstOrNull { it.code == code }
        }
    }

    sealed interface Action {
        data class InsertRow(val dir: Direction) : Action
        data object RemoveRow : Action
        data class MoveRow(val dir: Direction) : Action
        data class InsertColumn(val dir: Direction) : Action
        data object RemoveColumn : Action
        data class MoveColumn(val dir: Direction) : Action
        data class Align(val alignment: Alignment) : Action
    }

    /** `row == 0` 是表头，`1..` 是正文行（跳过分隔线）。 */
    data class CellPos(val row: Int, val column: Int)

    data class Result(val text: String, val to: CellPos)

    data class Located(val range: Span, val tableText: String, val pos: CellPos)

    /** 生成一张 `rows × columns`（限制 `1..8`）的空表，返回文字和表头首格的光标偏移。 */
    fun makeTable(rows: Int, columns: Int, newline: String = "\n"): Pair<String, Int> {
        val r = rows.coerceIn(1, 8)
        val c = columns.coerceIn(1, 8)
        val blankRow = "|" + List(c) { "  " }.joinToString("|") + "|"
        val ruleRow = "|" + List(c) { " --- " }.joinToString("|") + "|"
        val lines = ArrayList<String>(r + 2)
        lines.add(blankRow)
        lines.add(ruleRow)
        repeat(r) { lines.add(blankRow) }
        return (lines.joinToString(newline) + newline) to 2
    }

    /** 对整段表格文字执行一个动作。不能做或无需改动时返回 `null`。 */
    fun apply(action: Action, at: CellPos, tableText: String): Result? {
        val parsed = ParsedTable.parse(tableText) ?: return null
        if (at.row !in 0 until parsed.logicalRowCount) return null
        if (at.column !in 0 until parsed.columnCount) return null

        return when (action) {
            is Action.InsertRow -> {
                if (at.row == 0 && action.dir == Direction.Above) return null
                val blank = parsed.makeEmptyDataLine()
                val (physicalInsert, targetLogical) = when {
                    at.row == 0 -> 2 to 1
                    action.dir == Direction.Above -> (at.row + 1) to at.row
                    else -> (at.row + 2) to (at.row + 1)
                }
                parsed.lines.add(physicalInsert, blank)
                Result(parsed.render(), CellPos(targetLogical, 0))
            }

            Action.RemoveRow -> {
                if (at.row == 0) return null
                val physical = at.row + 1
                if (physical !in parsed.lines.indices) return null
                parsed.lines.removeAt(physical)
                val nextRow = minOf(at.row, parsed.logicalRowCount - 1)
                Result(parsed.render(), CellPos(nextRow, at.column))
            }

            is Action.MoveRow -> {
                if (at.row == 0) return null
                val targetRow = if (action.dir == Direction.Up) at.row - 1 else at.row + 1
                if (targetRow !in 1 until parsed.logicalRowCount) return null
                val a = at.row + 1
                val b = targetRow + 1
                val tmp = parsed.lines[a]
                parsed.lines[a] = parsed.lines[b]
                parsed.lines[b] = tmp
                Result(parsed.render(), CellPos(targetRow, at.column))
            }

            is Action.InsertColumn -> {
                val insertAt = if (action.dir == Direction.Left) at.column else at.column + 1
                val wasCols = parsed.columnCount
                val insertingAtLeftEdge = insertAt == 0
                val insertingAtRightEdge = insertAt == wasCols
                for (line in parsed.lines) {
                    val fill = if (line.isRule) " --- " else "  "
                    if (insertAt > line.cells.size) {
                        while (line.cells.size < insertAt) {
                            line.cells.add(if (line.isRule) " --- " else "  ")
                        }
                    }
                    if (insertingAtLeftEdge && !line.hasLeadingPipe && line.cells.isNotEmpty()) {
                        if (!line.cells[0].startsWith(" ")) line.cells[0] = " " + line.cells[0]
                    }
                    if (insertingAtRightEdge && !line.hasTrailingPipe && line.cells.isNotEmpty() && insertAt == line.cells.size) {
                        val last = line.cells.lastIndex
                        if (!line.cells[last].endsWith(" ")) line.cells[last] = line.cells[last] + " "
                    }
                    line.cells.add(insertAt, fill)
                    if (insertingAtLeftEdge && !line.hasLeadingPipe) line.hasLeadingPipe = true
                    if (insertingAtRightEdge && !line.hasTrailingPipe) line.hasTrailingPipe = true
                }
                parsed.ensureEdgePipesIfNeeded()
                Result(parsed.render(), CellPos(at.row, insertAt))
            }

            Action.RemoveColumn -> {
                val oldCols = parsed.columnCount
                if (oldCols <= 1) return null
                for (line in parsed.lines) {
                    if (at.column < line.cells.size) {
                        line.cells.removeAt(at.column)
                    }
                }
                parsed.ensureEdgePipesIfNeeded()
                val nextCol = minOf(at.column, oldCols - 2)
                Result(parsed.render(), CellPos(at.row, nextCol))
            }

            is Action.MoveColumn -> {
                val targetCol = if (action.dir == Direction.Left) at.column - 1 else at.column + 1
                if (targetCol !in 0 until parsed.columnCount) return null
                val needed = maxOf(at.column, targetCol) + 1
                for (line in parsed.lines) {
                    while (line.cells.size < needed) {
                        if (!line.hasTrailingPipe && line.cells.isNotEmpty() && !line.cells.last().endsWith(" ")) {
                            line.cells[line.cells.lastIndex] = line.cells.last() + " "
                        }
                        line.cells.add(if (line.isRule) " --- " else "  ")
                    }
                    val wasBorderlessLeft = !line.hasLeadingPipe && (at.column == 0 || targetCol == 0)
                    val wasBorderlessRight = !line.hasTrailingPipe && (at.column == line.cells.lastIndex || targetCol == line.cells.lastIndex)
                    val tmp = line.cells[at.column]
                    line.cells[at.column] = line.cells[targetCol]
                    line.cells[targetCol] = tmp
                    if (wasBorderlessLeft && !line.cells[1].startsWith(" ")) {
                        line.cells[1] = " " + line.cells[1]
                    }
                    if (wasBorderlessRight && line.cells.size >= 2) {
                        val prev = line.cells.size - 2
                        if (!line.cells[prev].endsWith(" ")) line.cells[prev] = line.cells[prev] + " "
                    }
                }
                parsed.ensureEdgePipesIfNeeded()
                Result(parsed.render(), CellPos(at.row, targetCol))
            }

            is Action.Align -> {
                if (parsed.lines.size < 2) return null
                val rule = parsed.lines[1]
                while (rule.cells.size <= at.column) rule.cells.add(" --- ")
                val current = rule.cells[at.column]
                val updated = rewriteRuleCell(current, action.alignment) ?: return null
                if (updated == current) return null
                rule.cells[at.column] = updated
                Result(parsed.render(), at)
            }
        }
    }

    /** 把从电子表格拷来的制表符/多行网格从 `at` 这一格展开贴进表里，不够的行和列自动补齐。 */
    fun pasteGrid(grid: List<List<String>>, at: CellPos, tableText: String): Result? {
        if (grid.isEmpty()) return null
        var parsed = ParsedTable.parse(tableText) ?: return null
        if (at.row !in 0 until parsed.logicalRowCount || at.column < 0) return null
        val maxNeededCols = at.column + (grid.maxOfOrNull { it.size } ?: 0)
        while (parsed.columnCount < maxNeededCols) {
            val grown = apply(Action.InsertColumn(Direction.Right), CellPos(0, parsed.columnCount - 1), parsed.render()) ?: break
            parsed = ParsedTable.parse(grown.text) ?: break
        }
        while (parsed.logicalRowCount < at.row + grid.size) {
            val grown = apply(Action.InsertRow(Direction.Below), CellPos(parsed.logicalRowCount - 1, 0), parsed.render()) ?: break
            parsed = ParsedTable.parse(grown.text) ?: break
        }
        for ((rOffset, rowValues) in grid.withIndex()) {
            val physical = if (at.row + rOffset == 0) 0 else at.row + rOffset + 1
            if (physical !in parsed.lines.indices) continue
            val line = parsed.lines[physical]
            while (line.cells.size < at.column + rowValues.size) line.cells.add("  ")
            for ((cOffset, rawVal) in rowValues.withIndex()) {
                val escaped = rawVal
                    .replace("\r\n", " ")
                    .replace("\n", " ")
                    .replace("|", "\\|")
                    .trim()
                line.cells[at.column + cOffset] = if (escaped.isEmpty()) "  " else " $escaped "
            }
        }
        parsed.ensureEdgePipesIfNeeded()
        val lastRow = at.row + grid.size - 1
        val lastCol = maxOf(0, at.column + (grid.lastOrNull()?.size ?: 1) - 1)
        return Result(parsed.render(), CellPos(lastRow, lastCol))
    }

    /** 在整篇文档里找出光标 `caret`（UTF-16 偏移）所在的表范围以及行列位置，不在表里返回 `null`。 */
    fun locate(caret: Int, docText: String): Located? {
        val block = analyze(docText).blocks.firstOrNull {
            it.kind == Block.Kind.TABLE && caret >= it.range.start && caret <= it.range.end
        } ?: return null
        val tableText = docText.substring(block.range.start, block.range.end)
        val parsed = ParsedTable.parse(tableText) ?: return null
        return Located(block.range, tableText, parsed.locate(caret - block.range.start))
    }

    /** 计算表格文字里 `pos` 那一格的光标落点（UTF-16 偏移）。 */
    fun caretOffset(pos: CellPos, tableText: String): Int =
        ParsedTable.parse(tableText)?.caretOffset(pos) ?: 0

    private fun rewriteRuleCell(raw: String, align: Alignment): String? {
        var start = 0
        while (start < raw.length && (raw[start] == ' ' || raw[start] == '\t')) start++
        var end = raw.length
        while (end > start && (raw[end - 1] == ' ' || raw[end - 1] == '\t')) end--
        if (start >= end) return null
        val lead = raw.substring(0, start)
        val tail = raw.substring(end)
        var innerStart = start
        var innerEnd = end
        if (raw[innerStart] == ':') innerStart++
        if (innerEnd > innerStart && raw[innerEnd - 1] == ':') innerEnd--
        val dashes = "-".repeat(maxOf(1, innerEnd - innerStart))
        val core = when (align) {
            Alignment.Left -> ":$dashes"
            Alignment.Center -> ":$dashes:"
            Alignment.Right -> "$dashes:"
            Alignment.None -> dashes
        }
        return lead + core + tail
    }
}

private class ParsedTable(
    val lines: MutableList<Line>,
    val newline: String,
    val hasTrailingNewline: Boolean,
) {
    class Line(
        var prefix: String,
        var hasLeadingPipe: Boolean,
        var hasTrailingPipe: Boolean,
        var trailingSpaces: String,
        val cells: MutableList<String>,
        val isRule: Boolean,
    )

    val columnCount: Int
        get() = maxOf(lines.firstOrNull()?.cells?.size ?: 0, if (lines.size > 1) lines[1].cells.size else 0)

    val logicalRowCount: Int
        get() = maxOf(1, lines.size - 1)

    fun makeEmptyDataLine(): Line {
        val basePrefix = lines.lastOrNull()?.prefix ?: lines[0].prefix
        return Line(basePrefix, hasLeadingPipe = true, hasTrailingPipe = true, trailingSpaces = "", cells = MutableList(columnCount) { "  " }, isRule = false)
    }

    fun ensureEdgePipesIfNeeded() {
        val cols = columnCount
        val mustLead = cols <= 1 || lines.any { !it.isRule && !it.hasLeadingPipe && (it.cells.firstOrNull()?.trim()?.isEmpty() ?: true) }
        val mustTrail = cols <= 1 || lines.any { !it.isRule && !it.hasTrailingPipe && (it.cells.lastOrNull()?.trim()?.isEmpty() ?: true) }
        if (!mustLead && !mustTrail) return
        for (line in lines) {
            if (mustLead && !line.hasLeadingPipe) {
                line.hasLeadingPipe = true
                if (line.cells.isNotEmpty() && !line.cells[0].startsWith(" ")) {
                    line.cells[0] = " " + line.cells[0]
                }
            }
            if (mustTrail && !line.hasTrailingPipe) {
                line.hasTrailingPipe = true
                if (line.cells.isNotEmpty() && !line.cells.last().endsWith(" ")) {
                    line.cells[line.cells.lastIndex] = line.cells.last() + " "
                }
            }
        }
    }

    fun render(): String {
        val rendered = lines.joinToString(newline) { line ->
            val lead = if (line.hasLeadingPipe) "|" else ""
            val trail = if (line.hasTrailingPipe) "|" else ""
            line.prefix + lead + line.cells.joinToString("|") + trail + line.trailingSpaces
        }
        return if (hasTrailingNewline) rendered + newline else rendered
    }

    fun locate(localOffset: Int): TableEdit.CellPos {
        var cursor = 0
        val nlLen = newline.length
        for ((lineIdx, line) in lines.withIndex()) {
            val lineStr = (if (line.hasLeadingPipe) "|" else "") + line.cells.joinToString("|") + (if (line.hasTrailingPipe) "|" else "") + line.trailingSpaces
            val fullLen = line.prefix.length + lineStr.length
            if (localOffset <= cursor + fullLen || lineIdx == lines.lastIndex) {
                val logicalRow = if (lineIdx == 0) 0 else maxOf(1, lineIdx - 1)
                var cellCursor = cursor + line.prefix.length + (if (line.hasLeadingPipe) 1 else 0)
                for ((cIdx, cell) in line.cells.withIndex()) {
                    if (localOffset <= cellCursor + cell.length) {
                        return TableEdit.CellPos(logicalRow, minOf(cIdx, maxOf(0, columnCount - 1)))
                    }
                    cellCursor += cell.length + 1
                }
                return TableEdit.CellPos(logicalRow, maxOf(0, minOf(line.cells.lastIndex, columnCount - 1)))
            }
            cursor += fullLen + nlLen
        }
        return TableEdit.CellPos(0, 0)
    }

    fun caretOffset(pos: TableEdit.CellPos): Int {
        val targetPhysical = if (pos.row == 0) 0 else minOf(lines.lastIndex, pos.row + 1)
        var offset = 0
        val nlLen = newline.length
        for (idx in 0 until targetPhysical) {
            val line = lines[idx]
            val s = line.prefix + (if (line.hasLeadingPipe) "|" else "") + line.cells.joinToString("|") + (if (line.hasTrailingPipe) "|" else "") + line.trailingSpaces
            offset += s.length + nlLen
        }
        val line = lines[targetPhysical]
        offset += line.prefix.length + (if (line.hasLeadingPipe) 1 else 0)
        val col = pos.column.coerceIn(0, maxOf(0, line.cells.lastIndex))
        for (c in 0 until col) {
            if (c < line.cells.size) offset += line.cells[c].length + 1
        }
        if (col < line.cells.size && line.cells[col].startsWith(" ")) {
            offset += 1
        }
        return offset
    }

    companion object {
        fun parse(text: String): ParsedTable? {
            if (text.isEmpty()) return null
            val newline = if (text.contains("\r\n")) "\r\n" else "\n"
            val hasTrailing = text.endsWith(newline)
            val body = if (hasTrailing) text.dropLast(newline.length) else text
            val rawLines = body.split(newline)
            if (rawLines.size < 2) return null
            val parsedLines = ArrayList<Line>(rawLines.size)
            for ((idx, raw) in rawLines.withIndex()) {
                parsedLines.add(parseLine(raw, isRule = idx == 1))
            }
            if (parsedLines[0].cells.isEmpty() || !isValidRuleLine(parsedLines[1])) return null
            return ParsedTable(parsedLines, newline, hasTrailing)
        }

        private fun isValidRuleLine(line: Line): Boolean =
            line.cells.isNotEmpty() && line.cells.all { cell ->
                val trimmed = cell.trim()
                if (trimmed.isEmpty()) return@all false
                val stripped = trimmed.trim(':')
                stripped.isNotEmpty() && stripped.all { it == '-' }
            }

        private fun parseLine(raw: String, isRule: Boolean): Line {
            var i = 0
            var sawQuote = false
            var prefixEnd = 0
            while (i < raw.length) {
                val ch = raw[i]
                if (ch == ' ' || ch == '\t') {
                    i++
                } else if (ch == '>') {
                    sawQuote = true
                    i++
                    if (i < raw.length && (raw[i] == ' ' || raw[i] == '\t')) i++
                    prefixEnd = i
                } else {
                    break
                }
            }
            if (!sawQuote) prefixEnd = i
            val prefix = raw.substring(0, prefixEnd)
            val rest = raw.substring(prefixEnd)

            var trimEnd = rest.length
            while (trimEnd > 0 && (rest[trimEnd - 1] == ' ' || rest[trimEnd - 1] == '\t')) trimEnd--
            val trailingSpaces = rest.substring(trimEnd)
            val core = rest.substring(0, trimEnd)

            val hasLead = core.startsWith('|')
            val hasTrail = core.length > (if (hasLead) 1 else 0) && core.last() == '|' && !isEscaped(core, core.lastIndex)
            val sliceStart = if (hasLead) 1 else 0
            val sliceEnd = if (hasTrail) core.length - 1 else core.length
            val cells = splitCells(core, sliceStart, sliceEnd)
            return Line(prefix, hasLead, hasTrail, trailingSpaces, cells, isRule)
        }

        private fun isEscaped(chars: String, index: Int): Boolean {
            var backslashes = 0
            var k = index - 1
            while (k >= 0 && chars[k] == '\\') {
                backslashes++
                k--
            }
            return (backslashes and 1) == 1
        }

        private fun splitCells(chars: String, from: Int, to: Int): MutableList<String> {
            if (from > to) return mutableListOf()
            val cells = ArrayList<String>()
            var cellStart = from
            var i = from
            var inTicks = 0
            while (i < to) {
                val ch = chars[i]
                if (ch == '\\' && i + 1 < to) {
                    i += 2
                    continue
                }
                if (ch == '`') {
                    var run = 1
                    while (i + run < to && chars[i + run] == '`') run++
                    if (inTicks == 0) inTicks = run
                    else if (inTicks == run) inTicks = 0
                    i += run
                    continue
                }
                if (ch == '|' && inTicks == 0) {
                    cells.add(chars.substring(cellStart, i))
                    cellStart = i + 1
                }
                i++
            }
            cells.add(chars.substring(cellStart, to))
            return cells
        }
    }
}
