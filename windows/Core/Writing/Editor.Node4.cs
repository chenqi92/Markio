using System.Globalization;
using System.Text;
using Markio.Text;

namespace Markio.Writing;

/// <summary>第四个节点：表格编辑与网格粘贴、配对与弯引号、中英文空格、下划线、段落块操作、代码块换语言、链接与图片宽度改写、属性表就地编辑。</summary>
public sealed partial class Editor
{
    public const string IntraAppRawFormat = "Markio.RawMarkdown";

    private void ReloadRemotePictures()
    {
        Pictures.ReloadRemotes();
        Redo();
    }

    // MARK: - 下划线（写成 `<u>…</u>`）

    public void ToggleUnderline()
    {
        if (IsLocked) return;
        var sel = Picked;
        var text = Draft.Text;
        if (!sel.IsEmpty)
        {
            var selected = text[sel.Start..sel.End];
            if (selected.StartsWith("<u>", StringComparison.OrdinalIgnoreCase) &&
                selected.EndsWith("</u>", StringComparison.OrdinalIgnoreCase) &&
                selected.Length >= 7)
            {
                var inner = selected[3..^4];
                SwapWithSelection(sel, inner, new Span(sel.Start, sel.Start + inner.Length));
                return;
            }
            if (sel.Start >= 3 && sel.End + 4 <= text.Length &&
                text[(sel.Start - 3)..sel.Start].Equals("<u>", StringComparison.OrdinalIgnoreCase) &&
                text[sel.End..(sel.End + 4)].Equals("</u>", StringComparison.OrdinalIgnoreCase))
            {
                var outer = new Span(sel.Start - 3, sel.End + 4);
                SwapWithSelection(outer, selected, new Span(outer.Start, outer.Start + selected.Length));
                return;
            }
            var wrapped = $"<u>{selected}</u>";
            SwapWithSelection(sel, wrapped, new Span(sel.Start + 3, sel.Start + 3 + selected.Length));
            return;
        }

        if (sel.Start >= 3 && sel.Start + 4 <= text.Length &&
            text[(sel.Start - 3)..sel.Start].Equals("<u>", StringComparison.OrdinalIgnoreCase) &&
            text[sel.Start..(sel.Start + 4)].Equals("</u>", StringComparison.OrdinalIgnoreCase))
        {
            SwapWithSelection(new Span(sel.Start - 3, sel.Start + 4), "", Span.At(sel.Start - 3));
            return;
        }
        SwapWithSelection(sel, "<u></u>", Span.At(sel.Start + 3));
    }

    private void SwapWithSelection(Span range, string replacement, Span nextSelect)
    {
        if (IsLocked || IsAnyComposing || range.Start < 0 || range.End > Draft.Length) return;
        var clean = Lined(replacement);
        var edit = new TextEdit(range, clean);
        var change = new TextChange([edit], nextSelect);
        Draft.Edit(change, [Picked]);
        Apply(change);
        ScheduleSave();
    }

    // MARK: - 中英文之间加空格（显式动作，一步撤销，存盘时不自动改）

    public bool FormatCjkSpacing()
    {
        if (IsLocked) return false;
        var sel = Picked;
        var target = sel.IsEmpty ? (Span?)null : sel;
        if (CjkSpacing.Format(Draft.Text, target) is not { } formatted || formatted == Draft.Text) return false;
        Replace(formatted);
        return true;
    }

    // MARK: - 排版视图打字配对、弯引号与退格成对删

    public bool TypePairedChar(string ch)
    {
        if (IsLocked || IsCoding || IsComposing || Draft.IsPlain) return false;
        if (PageTyping.Type(ch, Draft.Text, Picked, Model.SmartQuotes) is not { } outcome) return false;
        ApplyPageTypingOutcome(outcome);
        return true;
    }

    public bool BackspacePaired()
    {
        if (IsLocked || IsCoding || IsComposing || Draft.IsPlain) return false;
        if (PageTyping.Backspace(Draft.Text, Picked) is not { } outcome) return false;
        ApplyPageTypingOutcome(outcome);
        return true;
    }

    private void ApplyPageTypingOutcome(PageTyping.Outcome outcome)
    {
        var old = Draft.Text;
        var now = outcome.Text;
        if (now == old)
        {
            surface?.Rewrite([], outcome.Selection);
            SelectionChanged(surface);
            return;
        }
        var most = Math.Min(old.Length, now.Length);
        var head = old.AsSpan().CommonPrefixLength(now);
        var tail = 0;
        while (tail < most - head && old[old.Length - 1 - tail] == now[now.Length - 1 - tail]) tail++;
        var edit = new TextEdit(new Span(head, old.Length - tail), now[head..(now.Length - tail)]);
        var change = new TextChange([edit], outcome.Selection);
        Draft.Edit(change, [Picked]);
        Apply(change);
        ScheduleSave();
    }

    // MARK: - 表格定位、插入、加删挪对齐、Tab 走格与电子表格网格粘贴

    public (Span Range, string TableText, TableEdit.CellPos Pos)? LocatedTable(int? at = null) =>
        TableEdit.Locate(Math.Clamp(at ?? Picked.Start, 0, Draft.Length), Draft.Text);

    public void InsertTable(int rows, int columns)
    {
        if (IsLocked) return;
        var (tableText, caretInTable) = TableEdit.MakeTable(rows, columns, Draft.Newline);
        var caret = Picked.Start;
        var text = Draft.Text;
        var prefix = caret > 0 && text[caret - 1] != '\n' ? Draft.Newline : "";
        var full = prefix + tableText;
        SwapWithSelection(Picked, full, Span.At(caret + prefix.Length + caretInTable));
    }

    public bool ApplyTable(TableEdit.Action action, int? at = null)
    {
        if (IsLocked || LocatedTable(at) is not var (range, tableText, pos)) return false;
        if (TableEdit.Apply(action, pos, tableText) is not { } result) return false;
        var caret = range.Start + TableEdit.CaretOffset(result.To, result.Text);
        SwapWithSelection(range, result.Text, Span.At(caret));
        return true;
    }

    public bool StepTableCell(bool backwards)
    {
        if (LocatedTable() is not var (range, tableText, pos)) return false;
        var lines = tableText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return false;
        var cols = Math.Max(1, lines[0].Trim().Trim('|').Split('|').Length);
        var logicalRows = Math.Max(1, lines.Length - 1);
        int nextRow = pos.Row, nextCol = pos.Column + (backwards ? -1 : 1);
        if (nextCol >= cols) { nextCol = 0; nextRow++; }
        else if (nextCol < 0) { nextCol = cols - 1; nextRow--; }
        if (nextRow < 0) return true;
        if (nextRow >= logicalRows)
        {
            return !IsLocked && ApplyTable(new TableEdit.Action.InsertRow(TableEdit.Direction.Below));
        }
        var targetCaret = range.Start + TableEdit.CaretOffset(new TableEdit.CellPos(nextRow, nextCol), tableText);
        surface?.Rewrite([], Span.At(targetCaret));
        SelectionChanged(surface);
        return true;
    }

    public bool DeleteTable(int? at = null)
    {
        if (IsLocked || LocatedTable(at) is not var (range, _, _)) return false;
        var end = range.End < Draft.Length && Draft.Text[range.End] == '\n' ? range.End + 1 : range.End;
        SwapWithSelection(new Span(range.Start, end), "", Span.At(range.Start));
        return true;
    }

    public bool TryPasteTableGrid(string clipboardText)
    {
        if (IsLocked || LocatedTable() is not var (range, tableText, pos)) return false;
        var normalized = clipboardText.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        if (!normalized.Contains('\t') && !normalized.Contains('\n')) return false;
        var rawRows = normalized.Split('\n');
        if (rawRows.Length == 1 && !rawRows[0].Contains('\t')) return false;
        var grid = rawRows.Select(r => (IReadOnlyList<string>)r.Split('\t')).ToList();
        if (grid.All(r => r.Count <= 1)) return false;
        if (TableEdit.PasteGrid(grid, pos, tableText) is not { } result) return false;
        var caret = range.Start + TableEdit.CaretOffset(result.To, result.Text);
        SwapWithSelection(range, result.Text, Span.At(caret));
        return true;
    }

    // MARK: - 段落块菜单（上移、下移、再来一份、换成、拷贝这一段链接、删除）

    public BlockInfo? BlockAt(int offset)
    {
        var clamped = Math.Clamp(offset, 0, Draft.Length);
        var about = Analysis.Analyze(Draft.Text);
        if (about.Front is { } front && clamped >= front.Range.Start && clamped <= front.Range.End) return null;
        var blocks = about.Blocks;
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (clamped >= b.Range.Start && clamped <= b.Range.End)
            {
                return new BlockInfo(i, b.Kind, FullBlockLineRange(b.Range, Draft.Text), blocks.Count);
            }
        }
        return null;
    }

    public sealed record BlockInfo(int Index, BlockKind Kind, Span Range, int TotalBlocks);

    private static Span FullBlockLineRange(Span raw, string text)
    {
        var start = raw.Start;
        while (start > 0 && text[start - 1] is not ('\n' or '\r')) start--;
        var end = raw.End;
        while (end < text.Length && text[end] is not ('\n' or '\r')) end++;
        if (end < text.Length && text[end] == '\r') end++;
        if (end < text.Length && text[end] == '\n') end++;
        return new Span(start, end);
    }

    public bool MoveBlock(int blockIndex, int direction)
    {
        if (IsLocked) return false;
        var text = Draft.Text;
        var blocks = Analysis.Analyze(text).Blocks;
        var targetIdx = blockIndex + direction;
        if (blockIndex < 0 || blockIndex >= blocks.Count || targetIdx < 0 || targetIdx >= blocks.Count) return false;
        var firstIdx = Math.Min(blockIndex, targetIdx);
        var secondIdx = Math.Max(blockIndex, targetIdx);
        var first = blocks[firstIdx].Range;
        var second = blocks[secondIdx].Range;
        var aText = text[first.Start..first.End];
        var midText = text[first.End..second.Start];
        var bText = text[second.Start..second.End];
        var combined = bText + (midText.Length == 0 ? Draft.Newline + Draft.Newline : midText) + aText;
        var newCaret = direction < 0 ? first.Start : first.Start + bText.Length + (midText.Length == 0 ? (Draft.Newline.Length * 2) : midText.Length);
        SwapWithSelection(new Span(first.Start, second.End), combined, Span.At(newCaret));
        return true;
    }

    public void DuplicateBlock(Span blockRange)
    {
        if (IsLocked || blockRange.Start < 0 || blockRange.End > Draft.Length) return;
        var slice = Draft.Text[blockRange.Start..blockRange.End].TrimEnd('\r', '\n');
        var sep = Draft.Newline + Draft.Newline;
        var replaced = slice + sep + slice + (blockRange.End <= Draft.Length && blockRange.End > blockRange.Start && Draft.Text[blockRange.End - 1] == '\n' ? Draft.Newline : "");
        SwapWithSelection(blockRange, replaced, Span.At(blockRange.Start + slice.Length + sep.Length));
    }

    public void DeleteBlock(Span blockRange)
    {
        if (IsLocked || blockRange.Start < 0 || blockRange.End > Draft.Length) return;
        var end = blockRange.End;
        while (end < Draft.Length && Draft.Text[end] is '\r' or '\n') end++;
        SwapWithSelection(new Span(blockRange.Start, end), "", Span.At(blockRange.Start));
    }

    public void ConvertBlock(Span blockRange, string kind)
    {
        if (IsLocked || blockRange.Start < 0 || blockRange.End > Draft.Length) return;
        var raw = Draft.Text[blockRange.Start..blockRange.End];
        var trailingNewline = raw.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : raw.EndsWith('\n') ? "\n" : "";
        var core = raw[..^trailingNewline.Length];
        var stripped = StripBlockPrefix(core);
        var converted = kind switch
        {
            "body" => stripped,
            "h1" => "# " + stripped.Replace('\n', ' '),
            "h2" => "## " + stripped.Replace('\n', ' '),
            "h3" => "### " + stripped.Replace('\n', ' '),
            "h4" => "#### " + stripped.Replace('\n', ' '),
            "list" => string.Join(Draft.Newline, stripped.Split('\n').Select(l => "- " + l.TrimStart())),
            "todo" => string.Join(Draft.Newline, stripped.Split('\n').Select(l => "- [ ] " + l.TrimStart())),
            "quote" => string.Join(Draft.Newline, stripped.Split('\n').Select(l => "> " + l)),
            "code" => $"```{Draft.Newline}{stripped}{Draft.Newline}```",
            _ => stripped,
        };
        SwapWithSelection(blockRange, converted + trailingNewline, Span.At(blockRange.Start + converted.Length));
    }

    private static string StripBlockPrefix(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length >= 2 && lines[0].TrimStart().StartsWith("```", StringComparison.Ordinal) && lines[^1].Trim().StartsWith("```", StringComparison.Ordinal))
        {
            return string.Join("\n", lines.Skip(1).Take(lines.Length - 2));
        }
        return string.Join("\n", lines.Select(line =>
        {
            var s = line.TrimStart();
            if (s.StartsWith('#'))
            {
                var h = 0;
                while (h < s.Length && s[h] == '#') h++;
                if (h <= 6 && h < s.Length && s[h] == ' ') return s[(h + 1)..];
            }
            if (s.StartsWith("> ", StringComparison.Ordinal)) return s[2..];
            if (s == ">") return "";
            if (s.StartsWith("- [ ] ", StringComparison.Ordinal) || s.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase)) return s[6..];
            if (s.StartsWith("- ", StringComparison.Ordinal) || s.StartsWith("* ", StringComparison.Ordinal) || s.StartsWith("+ ", StringComparison.Ordinal)) return s[2..];
            var d = 0;
            while (d < s.Length && char.IsAsciiDigit(s[d])) d++;
            if (d > 0 && d + 1 < s.Length && s[d] == '.' && s[d + 1] == ' ') return s[(d + 2)..];
            return line;
        }));
    }

    public string SectionLinkAt(int offset)
    {
        var headings = Analysis.Analyze(Draft.Text).Headings;
        var hit = headings.LastOrDefault(h => h.Range.Start <= offset);
        return hit is not null ? $"[[{Card.Stem}#{hit.Text}]]" : $"[[{Card.Stem}]]";
    }

    // MARK: - 代码块右上角（复制、换语言、删整块）

    public sealed record CodeBlockInfo(Span Range, string Language, string Code);

    public CodeBlockInfo? CodeBlockAt(int offset)
    {
        var text = Draft.Text;
        var block = Analysis.Analyze(text).Blocks.FirstOrDefault(b => b.Kind == BlockKind.Code && offset >= b.Range.Start && offset <= b.Range.End);
        if (block is null) return null;
        var raw = text[block.Range.Start..block.Range.End];
        var lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0) return null;
        var firstTrim = lines[0].TrimStart();
        if (firstTrim.StartsWith("```", StringComparison.Ordinal) || firstTrim.StartsWith("~~~", StringComparison.Ordinal))
        {
            var fenceChar = firstTrim[0];
            var ticks = firstTrim.TakeWhile(c => c == fenceChar).Count();
            var lang = firstTrim[ticks..].Trim();
            var hasClose = lines.Length >= 2 && lines[^1].Trim().StartsWith(new string(fenceChar, ticks), StringComparison.Ordinal);
            var bodyLines = lines.Skip(1).Take(Math.Max(0, lines.Length - (hasClose ? 2 : 1)));
            return new CodeBlockInfo(block.Range, lang, string.Join("\n", bodyLines));
        }
        return new CodeBlockInfo(block.Range, "", block.Text);
    }

    public bool ChangeCodeBlockLanguage(Span blockRange, string newLanguage)
    {
        if (IsLocked || blockRange.Start < 0 || blockRange.End > Draft.Length) return false;
        var text = Draft.Text;
        var lineEnd = blockRange.Start;
        while (lineEnd < blockRange.End && text[lineEnd] is not ('\r' or '\n')) lineEnd++;
        var firstLine = text[blockRange.Start..lineEnd];
        var idx = 0;
        while (idx < firstLine.Length && firstLine[idx] is ' ' or '\t' or '>') idx++;
        if (idx >= firstLine.Length || firstLine[idx] is not ('`' or '~')) return false;
        var fenceChar = firstLine[idx];
        var ticksEnd = idx;
        while (ticksEnd < firstLine.Length && firstLine[ticksEnd] == fenceChar) ticksEnd++;
        var updatedFirst = firstLine[..ticksEnd] + newLanguage.Trim();
        SwapWithSelection(new Span(blockRange.Start, lineEnd), updatedFirst, Span.At(blockRange.Start + updatedFirst.Length));
        return true;
    }

    // MARK: - 链接与图片就地编辑、去掉链接、改图片宽度与换图

    public Link? LinkAt(int offset, string? targetMatch = null)
    {
        var links = Analysis.Analyze(Draft.Text).Links;
        if (targetMatch is not null)
        {
            var byTarget = links.FirstOrDefault(l => offset >= l.Range.Start && offset <= l.Range.End && l.Target == targetMatch)
                ?? links.FirstOrDefault(l => l.Target == targetMatch);
            if (byTarget is not null) return byTarget;
        }
        return links.FirstOrDefault(l => offset >= l.Range.Start && offset <= l.Range.End);
    }

    public void RewriteLink(Link link, string newLabel, string newTarget)
    {
        if (IsLocked) return;
        var cleanTarget = newTarget.Trim();
        if (cleanTarget.Length == 0) return;
        var cleanLabel = newLabel.Trim();
        var replacement = link.Kind switch
        {
            LinkKind.Wiki => cleanLabel.Length == 0 || cleanLabel == cleanTarget ? $"[[{cleanTarget}]]" : $"[[{cleanTarget}|{cleanLabel}]]",
            LinkKind.Embed => cleanLabel.Length == 0 ? $"![[{cleanTarget}]]" : $"![[{cleanTarget}|{cleanLabel}]]",
            LinkKind.Image => $"![{cleanLabel}]({cleanTarget})",
            _ => $"[{(cleanLabel.Length == 0 ? cleanTarget : cleanLabel)}]({cleanTarget})",
        };
        SwapWithSelection(link.Range, replacement, Span.At(link.Range.Start + replacement.Length));
    }

    public void Unlink(Link link)
    {
        if (IsLocked) return;
        var plain = link.Label is { Length: > 0 } lbl ? lbl : link.Target;
        SwapWithSelection(link.Range, plain, Span.At(link.Range.Start + plain.Length));
    }

    public void SetImageWidth(Link link, int? widthPx)
    {
        if (IsLocked) return;
        var (cleanLabel, _) = Pictures.SplitWidthLabel(link.Label ?? "");
        string nextLabel;
        if (widthPx is > 0 and var w)
        {
            nextLabel = cleanLabel.Length > 0 ? $"{cleanLabel}|{w.ToString(CultureInfo.InvariantCulture)}" : w.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            nextLabel = cleanLabel;
        }
        var replacement = link.Kind == LinkKind.Embed
            ? (nextLabel.Length > 0 ? $"![[{link.Target}|{nextLabel}]]" : $"![[{link.Target}]]")
            : $"![{nextLabel}]({link.Target}{(link.Anchor is { Length: > 0 } a ? "#" + a : "")})";
        SwapWithSelection(link.Range, replacement, Span.At(link.Range.Start + replacement.Length));
    }

    // MARK: - 属性表就地修改（只动对应字段，其余字节不动）

    public bool SetFrontField(string key, FrontValue value)
    {
        if (IsLocked) return false;
        try
        {
            var edits = Edits.SetField(key, value, Draft.Text);
            if (edits.Count == 0) return false;
            ApplyMinimalEdits(edits);
            return true;
        }
        catch (EditException)
        {
            return false;
        }
    }

    public bool RemoveFrontField(string key)
    {
        if (IsLocked) return false;
        try
        {
            var edits = Edits.RemoveField(key, Draft.Text);
            if (edits.Count == 0) return false;
            ApplyMinimalEdits(edits);
            return true;
        }
        catch (EditException)
        {
            return false;
        }
    }

    private void ApplyMinimalEdits(Values<TextEdit> edits)
    {
        var change = new TextChange(edits, null);
        Draft.Edit(change, [Picked]);
        Apply(change);
        ScheduleSave();
    }
}
