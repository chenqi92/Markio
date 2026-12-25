using System.Text;

namespace Markio.Text;

/// <summary>
/// Markdown 表格的加行、删行、挪行、加列、删列、挪列、列对齐，以及新建和表格剪贴板展开。
/// 规则和用例在 <c>dialect/table.json</c>，没碰到的格子一个字节都不动。
/// </summary>
public static class TableEdit
{
    public enum Direction
    {
        Above, Below, Up, Down, Left, Right,
    }

    public enum Alignment
    {
        Left, Center, Right, None,
    }

    public abstract record Action
    {
        private Action() { }
        public sealed record InsertRow(Direction Dir) : Action;
        public sealed record RemoveRow : Action;
        public sealed record MoveRow(Direction Dir) : Action;
        public sealed record InsertColumn(Direction Dir) : Action;
        public sealed record RemoveColumn : Action;
        public sealed record MoveColumn(Direction Dir) : Action;
        public sealed record Align(Alignment Value) : Action;
    }

    /// <param name="Row"><c>0</c> 是表头，<c>1..</c> 是正文行（跳过分隔线）。</param>
    public readonly record struct CellPos(int Row, int Column);

    public sealed record Result(string Text, CellPos To);

    public static Direction? ParseDirection(string? code) => code switch
    {
        "above" => Direction.Above,
        "below" => Direction.Below,
        "up" => Direction.Up,
        "down" => Direction.Down,
        "left" => Direction.Left,
        "right" => Direction.Right,
        _ => null,
    };

    public static Alignment? ParseAlignment(string? code) => code switch
    {
        "left" => Alignment.Left,
        "center" => Alignment.Center,
        "right" => Alignment.Right,
        "none" => Alignment.None,
        _ => null,
    };

    /// <summary>生成一张 <paramref name="rows"/> × <paramref name="columns"/>（限制 1..8）的空表。</summary>
    public static (string Text, int CaretOffset) MakeTable(int rows, int columns, string newline = "\n")
    {
        var r = Math.Clamp(rows, 1, 8);
        var c = Math.Clamp(columns, 1, 8);
        var blankRow = "|" + string.Join("|", Enumerable.Repeat("  ", c)) + "|";
        var ruleRow = "|" + string.Join("|", Enumerable.Repeat(" --- ", c)) + "|";
        var lines = new List<string>(r + 2) { blankRow, ruleRow };
        for (var i = 0; i < r; i++) lines.Add(blankRow);
        return (string.Join(newline, lines) + newline, 2);
    }

    /// <summary>对整段表格文字执行一个动作。不能做或无需改动时返回 <c>null</c>。</summary>
    public static Result? Apply(Action action, CellPos at, string tableText)
    {
        if (ParsedTable.Parse(tableText) is not { } parsed) return null;
        if (at.Row < 0 || at.Row >= parsed.LogicalRowCount) return null;
        if (at.Column < 0 || at.Column >= parsed.ColumnCount) return null;

        switch (action)
        {
            case Action.InsertRow(var dir):
            {
                if (at.Row == 0 && dir == Direction.Above) return null;
                var blank = parsed.MakeEmptyDataLine();
                var (physicalInsert, targetLogical) = at.Row == 0
                    ? (2, 1)
                    : dir == Direction.Above ? (at.Row + 1, at.Row) : (at.Row + 2, at.Row + 1);
                parsed.Lines.Insert(physicalInsert, blank);
                return new Result(parsed.Render(), new CellPos(targetLogical, 0));
            }

            case Action.RemoveRow:
            {
                if (at.Row == 0) return null;
                var physical = at.Row + 1;
                if (physical < 0 || physical >= parsed.Lines.Count) return null;
                parsed.Lines.RemoveAt(physical);
                var nextRow = Math.Min(at.Row, parsed.LogicalRowCount - 1);
                return new Result(parsed.Render(), new CellPos(nextRow, at.Column));
            }

            case Action.MoveRow(var dir):
            {
                if (at.Row == 0) return null;
                var targetRow = dir == Direction.Up ? at.Row - 1 : at.Row + 1;
                if (targetRow < 1 || targetRow >= parsed.LogicalRowCount) return null;
                (parsed.Lines[at.Row + 1], parsed.Lines[targetRow + 1]) = (parsed.Lines[targetRow + 1], parsed.Lines[at.Row + 1]);
                return new Result(parsed.Render(), new CellPos(targetRow, at.Column));
            }

            case Action.InsertColumn(var dir):
            {
                var insertAt = dir == Direction.Left ? at.Column : at.Column + 1;
                var wasCols = parsed.ColumnCount;
                var insertingAtLeftEdge = insertAt == 0;
                var insertingAtRightEdge = insertAt == wasCols;
                foreach (var line in parsed.Lines)
                {
                    var fill = line.IsRule ? " --- " : "  ";
                    while (line.Cells.Count < insertAt)
                    {
                        line.Cells.Add(line.IsRule ? " --- " : "  ");
                    }
                    if (insertingAtLeftEdge && !line.HasLeadingPipe && line.Cells.Count > 0 && !line.Cells[0].StartsWith(' '))
                    {
                        line.Cells[0] = " " + line.Cells[0];
                    }
                    if (insertingAtRightEdge && !line.HasTrailingPipe && line.Cells.Count > 0 && insertAt == line.Cells.Count)
                    {
                        var last = line.Cells.Count - 1;
                        if (!line.Cells[last].EndsWith(' ')) line.Cells[last] += " ";
                    }
                    line.Cells.Insert(insertAt, fill);
                    if (insertingAtLeftEdge && !line.HasLeadingPipe) line.HasLeadingPipe = true;
                    if (insertingAtRightEdge && !line.HasTrailingPipe) line.HasTrailingPipe = true;
                }
                parsed.EnsureEdgePipesIfNeeded();
                return new Result(parsed.Render(), new CellPos(at.Row, insertAt));
            }

            case Action.RemoveColumn:
            {
                var oldCols = parsed.ColumnCount;
                if (oldCols <= 1) return null;
                foreach (var line in parsed.Lines)
                {
                    if (at.Column < line.Cells.Count) line.Cells.RemoveAt(at.Column);
                }
                parsed.EnsureEdgePipesIfNeeded();
                var nextCol = Math.Min(at.Column, oldCols - 2);
                return new Result(parsed.Render(), new CellPos(at.Row, nextCol));
            }

            case Action.MoveColumn(var dir):
            {
                var targetCol = dir == Direction.Left ? at.Column - 1 : at.Column + 1;
                if (targetCol < 0 || targetCol >= parsed.ColumnCount) return null;
                var needed = Math.Max(at.Column, targetCol) + 1;
                foreach (var line in parsed.Lines)
                {
                    while (line.Cells.Count < needed)
                    {
                        if (!line.HasTrailingPipe && line.Cells.Count > 0 && !line.Cells[^1].EndsWith(' '))
                        {
                            line.Cells[^1] += " ";
                        }
                        line.Cells.Add(line.IsRule ? " --- " : "  ");
                    }
                    var wasBorderlessLeft = !line.HasLeadingPipe && (at.Column == 0 || targetCol == 0);
                    var wasBorderlessRight = !line.HasTrailingPipe && (at.Column == line.Cells.Count - 1 || targetCol == line.Cells.Count - 1);
                    (line.Cells[at.Column], line.Cells[targetCol]) = (line.Cells[targetCol], line.Cells[at.Column]);
                    if (wasBorderlessLeft && !line.Cells[1].StartsWith(' '))
                    {
                        line.Cells[1] = " " + line.Cells[1];
                    }
                    if (wasBorderlessRight && line.Cells.Count >= 2 && !line.Cells[^2].EndsWith(' '))
                    {
                        line.Cells[^2] += " ";
                    }
                }
                parsed.EnsureEdgePipesIfNeeded();
                return new Result(parsed.Render(), new CellPos(at.Row, targetCol));
            }

            case Action.Align(var align):
            {
                if (parsed.Lines.Count < 2) return null;
                var rule = parsed.Lines[1];
                while (rule.Cells.Count <= at.Column) rule.Cells.Add(" --- ");
                var current = rule.Cells[at.Column];
                if (RewriteRuleCell(current, align) is not { } updated || updated == current) return null;
                rule.Cells[at.Column] = updated;
                return new Result(parsed.Render(), at);
            }

            default:
                return null;
        }
    }

    /// <summary>把从电子表格拷来的制表符/多行网格从 <paramref name="at"/> 这一格展开贴进表里，不够的行和列自动补齐。</summary>
    public static Result? PasteGrid(IReadOnlyList<IReadOnlyList<string>> grid, CellPos at, string tableText)
    {
        if (grid.Count == 0 || ParsedTable.Parse(tableText) is not { } parsed) return null;
        if (at.Row < 0 || at.Row >= parsed.LogicalRowCount || at.Column < 0) return null;
        var maxNeededCols = at.Column + grid.Max(r => r.Count);
        while (parsed.ColumnCount < maxNeededCols)
        {
            if (Apply(new Action.InsertColumn(Direction.Right), new CellPos(0, parsed.ColumnCount - 1), parsed.Render()) is not { } grown ||
                ParsedTable.Parse(grown.Text) is not { } next) break;
            parsed = next;
        }
        while (parsed.LogicalRowCount < at.Row + grid.Count)
        {
            if (Apply(new Action.InsertRow(Direction.Below), new CellPos(parsed.LogicalRowCount - 1, 0), parsed.Render()) is not { } grown ||
                ParsedTable.Parse(grown.Text) is not { } next) break;
            parsed = next;
        }
        for (var rOffset = 0; rOffset < grid.Count; rOffset++)
        {
            var rowValues = grid[rOffset];
            var physical = at.Row + rOffset == 0 ? 0 : at.Row + rOffset + 1;
            if (physical < 0 || physical >= parsed.Lines.Count) continue;
            var line = parsed.Lines[physical];
            while (line.Cells.Count < at.Column + rowValues.Count) line.Cells.Add("  ");
            for (var cOffset = 0; cOffset < rowValues.Count; cOffset++)
            {
                var escaped = rowValues[cOffset]
                    .Replace("\r\n", " ", StringComparison.Ordinal)
                    .Replace("\n", " ", StringComparison.Ordinal)
                    .Replace("|", "\\|", StringComparison.Ordinal)
                    .Trim();
                line.Cells[at.Column + cOffset] = escaped.Length == 0 ? "  " : $" {escaped} ";
            }
        }
        parsed.EnsureEdgePipesIfNeeded();
        var lastRow = at.Row + grid.Count - 1;
        var lastCol = Math.Max(0, at.Column + (grid[^1].Count > 0 ? grid[^1].Count : 1) - 1);
        return new Result(parsed.Render(), new CellPos(lastRow, lastCol));
    }

    public static (Span Range, string TableText, CellPos Pos)? Locate(int caret, string docText)
    {
        var block = Analysis.Analyze(docText).Blocks.FirstOrDefault(b => b.Kind == BlockKind.Table && caret >= b.Range.Start && caret <= b.Range.End);
        if (block is null) return null;
        var tableText = docText[block.Range.Start..block.Range.End];
        if (ParsedTable.Parse(tableText) is not { } parsed) return null;
        return (block.Range, tableText, parsed.Locate(caret - block.Range.Start));
    }

    public static int CaretOffset(CellPos pos, string tableText) =>
        ParsedTable.Parse(tableText)?.CaretOffset(pos) ?? 0;

    private static string? RewriteRuleCell(string raw, Alignment align)
    {
        var start = 0;
        while (start < raw.Length && (raw[start] == ' ' || raw[start] == '\t')) start++;
        var end = raw.Length;
        while (end > start && (raw[end - 1] == ' ' || raw[end - 1] == '\t')) end--;
        if (start >= end) return null;
        var lead = raw[..start];
        var tail = raw[end..];
        var innerStart = start;
        var innerEnd = end;
        if (raw[innerStart] == ':') innerStart++;
        if (innerEnd > innerStart && raw[innerEnd - 1] == ':') innerEnd--;
        var dashes = new string('-', Math.Max(1, innerEnd - innerStart));
        var core = align switch
        {
            Alignment.Left => $":{dashes}",
            Alignment.Center => $":{dashes}:",
            Alignment.Right => $"{dashes}:",
            _ => dashes,
        };
        return lead + core + tail;
    }

    private sealed class ParsedTable(List<ParsedTable.Line> lines, string newline, bool hasTrailingNewline)
    {
        public sealed class Line(string prefix, bool hasLeadingPipe, bool hasTrailingPipe, string trailingSpaces, List<string> cells, bool isRule)
        {
            public string Prefix { get; } = prefix;
            public bool HasLeadingPipe { get; set; } = hasLeadingPipe;
            public bool HasTrailingPipe { get; set; } = hasTrailingPipe;
            public string TrailingSpaces { get; } = trailingSpaces;
            public List<string> Cells { get; } = cells;
            public bool IsRule { get; } = isRule;
        }

        public List<Line> Lines { get; } = lines;
        public int ColumnCount => Math.Max(Lines.Count > 0 ? Lines[0].Cells.Count : 0, Lines.Count > 1 ? Lines[1].Cells.Count : 0);
        public int LogicalRowCount => Math.Max(1, Lines.Count - 1);

        public static ParsedTable? Parse(string text)
        {
            if (text.Length == 0) return null;
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var hasTrailing = text.EndsWith(newline, StringComparison.Ordinal);
            var body = hasTrailing ? text[..^newline.Length] : text;
            var rawLines = body.Split(newline, StringSplitOptions.None);
            if (rawLines.Length < 2) return null;
            var parsedLines = new List<Line>(rawLines.Length);
            for (var i = 0; i < rawLines.Length; i++) parsedLines.Add(ParseLine(rawLines[i], isRule: i == 1));
            if (parsedLines[0].Cells.Count == 0 || !IsValidRuleLine(parsedLines[1])) return null;
            return new ParsedTable(parsedLines, newline, hasTrailing);
        }

        private static bool IsValidRuleLine(Line line) =>
            line.Cells.Count > 0 && line.Cells.All(cell =>
            {
                var trimmed = cell.Trim();
                if (trimmed.Length == 0) return false;
                var stripped = trimmed.Trim(':');
                return stripped.Length > 0 && stripped.All(c => c == '-');
            });

        private static Line ParseLine(string raw, bool isRule)
        {
            var i = 0;
            var sawQuote = false;
            var prefixEnd = 0;
            while (i < raw.Length)
            {
                var ch = raw[i];
                if (ch is ' ' or '\t') i++;
                else if (ch == '>')
                {
                    sawQuote = true;
                    i++;
                    if (i < raw.Length && raw[i] is ' ' or '\t') i++;
                    prefixEnd = i;
                }
                else break;
            }
            if (!sawQuote) prefixEnd = i;
            var prefix = raw[..prefixEnd];
            var rest = raw[prefixEnd..];

            var trimEnd = rest.Length;
            while (trimEnd > 0 && rest[trimEnd - 1] is ' ' or '\t') trimEnd--;
            var trailingSpaces = rest[trimEnd..];
            var core = rest[..trimEnd];

            var hasLead = core.StartsWith('|');
            var hasTrail = core.Length > (hasLead ? 1 : 0) && core[^1] == '|' && !IsEscaped(core, core.Length - 1);
            var sliceStart = hasLead ? 1 : 0;
            var sliceEnd = hasTrail ? core.Length - 1 : core.Length;
            return new Line(prefix, hasLead, hasTrail, trailingSpaces, SplitCells(core, sliceStart, sliceEnd), isRule);
        }

        private static bool IsEscaped(string chars, int index)
        {
            var backslashes = 0;
            for (var k = index - 1; k >= 0 && chars[k] == '\\'; k--) backslashes++;
            return (backslashes & 1) == 1;
        }

        private static List<string> SplitCells(string chars, int from, int to)
        {
            if (from > to) return [];
            var cells = new List<string>();
            var cellStart = from;
            var i = from;
            var inTicks = 0;
            while (i < to)
            {
                var ch = chars[i];
                if (ch == '\\' && i + 1 < to)
                {
                    i += 2;
                    continue;
                }
                if (ch == '`')
                {
                    var run = 1;
                    while (i + run < to && chars[i + run] == '`') run++;
                    if (inTicks == 0) inTicks = run;
                    else if (inTicks == run) inTicks = 0;
                    i += run;
                    continue;
                }
                if (ch == '|' && inTicks == 0)
                {
                    cells.Add(chars[cellStart..i]);
                    cellStart = i + 1;
                }
                i++;
            }
            cells.Add(chars[cellStart..to]);
            return cells;
        }

        public Line MakeEmptyDataLine()
        {
            var basePrefix = Lines.Count > 0 ? Lines[^1].Prefix : "";
            return new Line(basePrefix, true, true, "", [.. Enumerable.Repeat("  ", ColumnCount)], isRule: false);
        }

        public void EnsureEdgePipesIfNeeded()
        {
            var cols = ColumnCount;
            var mustLead = cols <= 1 || Lines.Any(l => !l.IsRule && !l.HasLeadingPipe && (l.Cells.Count == 0 || l.Cells[0].Trim().Length == 0));
            var mustTrail = cols <= 1 || Lines.Any(l => !l.IsRule && !l.HasTrailingPipe && (l.Cells.Count == 0 || l.Cells[^1].Trim().Length == 0));
            if (!mustLead && !mustTrail) return;
            foreach (var line in Lines)
            {
                if (mustLead && !line.HasLeadingPipe)
                {
                    line.HasLeadingPipe = true;
                    if (line.Cells.Count > 0 && !line.Cells[0].StartsWith(' ')) line.Cells[0] = " " + line.Cells[0];
                }
                if (mustTrail && !line.HasTrailingPipe)
                {
                    line.HasTrailingPipe = true;
                    if (line.Cells.Count > 0 && !line.Cells[^1].EndsWith(' ')) line.Cells[^1] += " ";
                }
            }
        }

        public string Render()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < Lines.Count; i++)
            {
                if (i > 0) sb.Append(newline);
                var line = Lines[i];
                sb.Append(line.Prefix);
                if (line.HasLeadingPipe) sb.Append('|');
                sb.Append(string.Join('|', line.Cells));
                if (line.HasTrailingPipe) sb.Append('|');
                sb.Append(line.TrailingSpaces);
            }
            if (hasTrailingNewline) sb.Append(newline);
            return sb.ToString();
        }

        public CellPos Locate(int localOffset)
        {
            var cursor = 0;
            for (var lineIdx = 0; lineIdx < Lines.Count; lineIdx++)
            {
                var line = Lines[lineIdx];
                var bodyLen = (line.HasLeadingPipe ? 1 : 0) + line.Cells.Sum(c => c.Length) + Math.Max(0, line.Cells.Count - 1) + (line.HasTrailingPipe ? 1 : 0) + line.TrailingSpaces.Length;
                var fullLen = line.Prefix.Length + bodyLen;
                if (localOffset <= cursor + fullLen || lineIdx == Lines.Count - 1)
                {
                    var logicalRow = lineIdx == 0 ? 0 : Math.Max(1, lineIdx - 1);
                    var cellCursor = cursor + line.Prefix.Length + (line.HasLeadingPipe ? 1 : 0);
                    for (var cIdx = 0; cIdx < line.Cells.Count; cIdx++)
                    {
                        var cLen = line.Cells[cIdx].Length;
                        if (localOffset <= cellCursor + cLen)
                        {
                            return new CellPos(logicalRow, Math.Min(cIdx, Math.Max(0, ColumnCount - 1)));
                        }
                        cellCursor += cLen + 1;
                    }
                    return new CellPos(logicalRow, Math.Max(0, Math.Min(line.Cells.Count - 1, ColumnCount - 1)));
                }
                cursor += fullLen + newline.Length;
            }
            return new CellPos(0, 0);
        }

        public int CaretOffset(CellPos pos)
        {
            var targetPhysical = pos.Row == 0 ? 0 : Math.Min(Lines.Count - 1, pos.Row + 1);
            var offset = 0;
            for (var idx = 0; idx < targetPhysical; idx++)
            {
                var l = Lines[idx];
                var s = l.Prefix.Length + (l.HasLeadingPipe ? 1 : 0) + l.Cells.Sum(c => c.Length) + Math.Max(0, l.Cells.Count - 1) + (l.HasTrailingPipe ? 1 : 0) + l.TrailingSpaces.Length;
                offset += s + newline.Length;
            }
            var line = Lines[targetPhysical];
            offset += line.Prefix.Length + (line.HasLeadingPipe ? 1 : 0);
            var col = Math.Clamp(pos.Column, 0, Math.Max(0, line.Cells.Count - 1));
            for (var c = 0; c < col && c < line.Cells.Count; c++) offset += line.Cells[c].Length + 1;
            if (col < line.Cells.Count && line.Cells[col].StartsWith(' ')) offset += 1;
            return offset;
        }
    }
}
