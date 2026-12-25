using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

public enum AskingKind
{
    Link,
    Command,
    Heading,
    Tag,
    Date,
}

/// <summary>正打着的 <c>[[…</c>、<c>[[甲#…</c>、<c>#标签</c>、<c>@日子</c> 或行首的 <c>/…</c>。</summary>
/// <param name="At">记号从哪里开始。</param>
/// <param name="Words">记号后面跟着写了什么。</param>
public sealed record Asking(bool IsCommand, int At, string Words, AskingKind Kind = AskingKind.Link, string? TargetDoc = null);

/// <summary>光标旁边列出来的一样。</summary>
/// <param name="Note">在哪个文件夹，或者补全后的日期说明。</param>
public sealed record Choice(string Name, Glyph Glyph, string Note, DocCard? Card, Act? Act, string? Replacement = null);

public enum ChoiceStep { Up, Down, Accept, Cancel }

/// <summary>边写边挑：<c>[[</c> 连哪篇、<c>[[甲#</c> 连哪一节、<c>#</c> 用过的标签、<c>@</c> 日子与提醒时间、行首 <c>/</c> 变成什么。</summary>
public sealed partial class Editor
{
    private const int MostCards = 12;

    private static readonly string[] DatePresets =
    [
        "今天", "明天", "后天", "下周一", "下周五", "月底", "今天 18:00", "明天 09:00",
    ];

    /// <summary>刚打的字到哪里为止；正问着的那个记号在哪里；按过退出键的记号在哪里。</summary>
    private int typedAt = -1, askAt = -1, quietAt = -1;

    /// <summary>最近查过的某篇文档的标题列表，免得打字时反复从盘上读。</summary>
    private (DocId Id, IReadOnlyList<Heading> Headings)? cachedTargetHeadings;

    public Asking? Asking { get; private set; }

    /// <summary>光标前面打了 <c>[[</c>，后面跟着写了什么。</summary>
    public string? Linking => Asking is { Kind: AskingKind.Link } asking ? asking.Words : null;

    /// <summary>列出来给人挑的。</summary>
    public IReadOnlyList<Choice> Choices { get; private set; } = [];

    /// <summary>停在第几样。</summary>
    public int Chosen { get; private set; }

    /// <summary>挑了图片、手写、查询这种要界面来做的。</summary>
    public Action<Act> Reach { get; set; } = _ => { };

    /// <summary>刚打的字才问；光标路过写好的链接、在代码里写 <c>[[</c>，都不问。</summary>
    private void NoteAsking(string text, Span select)
    {
        Asking? found = null;
        if (select.IsEmpty && IsWriting && Sheet.Rows[Sheet.At(select.Start)] is var row && row.Look.Block is not (Block.Code or Block.Credential or Block.Front))
        {
            found = DetectWikiOrHeading(text, select.Start)
                ?? Commanded(text, row.Start, select.Start)
                ?? DetectTagTrigger(text, row.Start, select.Start)
                ?? DetectDateTrigger(text, row.Start, select.Start);
        }
        askAt = found is not null && (select.Start == typedAt || found.At == askAt) ? found.At : -1;
        if (askAt != quietAt) quietAt = -1;
        var now = askAt < 0 || quietAt >= 0 ? null : found;
        if (now == Asking) return;
        (Asking, Chosen) = (now, 0);
        Choices = now is null ? [] : Listed(now);
        Changed?.Invoke();
    }

    /// <summary>光标前面还没收尾的 <c>[[…</c> 或 <c>[[甲#…</c>。</summary>
    private static Asking? DetectWikiOrHeading(string text, int end)
    {
        if (end < 2) return null;
        var open = text.LastIndexOf("[[", end - 1, Math.Min(end, 64), StringComparison.Ordinal);
        if (open < 0 || open + 2 > end) return null;
        var inside = text.AsSpan(open + 2, end - open - 2);
        if (inside.IndexOfAny("\r\n]|") >= 0) return null;
        var hash = inside.IndexOf('#');
        if (hash >= 0)
        {
            var docPart = inside[..hash].ToString().Trim();
            var secPart = inside[(hash + 1)..].ToString();
            return new Asking(false, open, secPart, AskingKind.Heading, docPart);
        }
        return new Asking(false, open, inside.ToString(), AskingKind.Link);
    }

    /// <summary>一行的开头打的 <c>/</c>，中文输入法里也可能是 <c>、</c>。</summary>
    private static Asking? Commanded(string text, int start, int end)
    {
        while (start < end && " \t>-*+0123456789.[]".Contains(text[start])) start++;
        if (start >= end || text[start] is not ('/' or '、') || end - start > 12) return null;
        var words = text[(start + 1)..end];
        return words.Any(it => char.IsWhiteSpace(it) || it == '/') ? null : new Asking(true, start, words, AskingKind.Command);
    }

    /// <summary>打 <c>#</c> 补全用过的标签（排除行首写成标题的 <c>## </c>，以及 URL 锚点）。</summary>
    private static Asking? DetectTagTrigger(string text, int lineStart, int end)
    {
        if (end <= lineStart) return null;
        var scanStart = Math.Max(lineStart, end - 36);
        var hash = text.LastIndexOf('#', end - 1, end - scanStart);
        if (hash < lineStart) return null;
        if (hash > lineStart)
        {
            var prev = text[hash - 1];
            if (!char.IsWhiteSpace(prev) && !"，。；：（(「『【".Contains(prev)) return null;
        }
        else
        {
            // 行首第一个 `#`：如果已经输入空格变成标题则不弹标签，刚打 `#` 且库里有标签则只在打了至少一个标签字符后或非空行首后触发。
            if (hash + 1 == end) return null;
        }
        var words = text[(hash + 1)..end];
        if (words.Any(ch => char.IsWhiteSpace(ch) || ch is '#' or '[' or ']' or '(' or ')')) return null;
        return new Asking(false, hash, words, AskingKind.Tag);
    }

    /// <summary>打 <c>@</c> 补全日子与时间（不做人名补全）。</summary>
    private static Asking? DetectDateTrigger(string text, int lineStart, int end)
    {
        if (end <= lineStart) return null;
        var scanStart = Math.Max(lineStart, end - 28);
        var at = text.LastIndexOf('@', end - 1, end - scanStart);
        if (at < lineStart) return null;
        if (at > lineStart && !char.IsWhiteSpace(text[at - 1])) return null;
        var words = text[(at + 1)..end];
        if (words.Contains('\n') || words.Contains('\r') || words.Contains('@')) return null;
        // 允许像 `@明天 09:00` 这样中间至多一个空格。
        if (words.Count(c => c == ' ') > 1 || words.EndsWith("  ", StringComparison.Ordinal)) return null;
        return new Asking(false, at, words, AskingKind.Date);
    }

    private IReadOnlyList<Choice> Listed(Asking asking)
    {
        switch (asking.Kind)
        {
            case AskingKind.Link:
                return
                [
                    .. Model.Docs
                        .Where(it => it.Id != Doc && it.Original is null && it.Name.Contains(asking.Words, StringComparison.CurrentCultureIgnoreCase))
                        .Take(MostCards)
                        .Select(it => new Choice(it.Name, Glyph.Doc, it.Folder, it, null)),
                ];

            case AskingKind.Heading:
                return ListedHeadings(asking.TargetDoc ?? "", asking.Words);

            case AskingKind.Tag:
                return
                [
                    .. Model.Tags
                        .Where(t => asking.Words.Length == 0 || t.Name.Contains(asking.Words, StringComparison.CurrentCultureIgnoreCase))
                        .OrderByDescending(t => t.Name.StartsWith(asking.Words, StringComparison.CurrentCultureIgnoreCase))
                        .ThenByDescending(t => t.Count)
                        .Take(MostCards)
                        .Select(t => new Choice("#" + t.Name, Glyph.Tag, $"{t.Count} 篇", null, null, "#" + t.Name)),
                ];

            case AskingKind.Date:
                return ListedDates(asking.Words);

            default:
                return
                [
                    .. Acts.Commands
                        .Where(it => it.IsLike(asking.Words) && (it.Job is null || Model.Assistant?.Now is not null))
                        .OrderBy(it => !it.IsExactly(asking.Words))
                        .Select(it => new Choice(it.Name, it.Glyph ?? Glyph.Lines, "", null, it)),
                ];
        }
    }

    private IReadOnlyList<Choice> ListedHeadings(string targetDoc, string filter)
    {
        IReadOnlyList<Heading> headings;
        string prefix;
        if (targetDoc.Length == 0)
        {
            headings = Analysis.Analyze(Draft.Text).Headings;
            prefix = "[[#";
        }
        else
        {
            var matchedCard = Model.Docs.FirstOrDefault(c =>
                c.Stem.Equals(targetDoc, StringComparison.OrdinalIgnoreCase) ||
                c.Name.Equals(targetDoc, StringComparison.OrdinalIgnoreCase) ||
                c.Path.Equals(targetDoc, StringComparison.OrdinalIgnoreCase) ||
                c.Path.Equals(targetDoc + ".md", StringComparison.OrdinalIgnoreCase));
            if (matchedCard is null) return [];
            prefix = $"[[{targetDoc}#";
            if (Model.EditorOf(matchedCard.Id) is { } openEd)
            {
                headings = Analysis.Analyze(openEd.Draft.Text).Headings;
            }
            else if (cachedTargetHeadings is { } cached && cached.Id == matchedCard.Id)
            {
                headings = cached.Headings;
            }
            else
            {
                _ = PrefetchHeadings(matchedCard.Id);
                headings = [];
            }
        }

        return
        [
            .. headings
                .Where(h => h.Text.Trim().Length > 0 && (filter.Length == 0 || h.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase)))
                .Take(MostCards)
                .Select(h => new Choice(h.Text, Glyph.Heading, $"H{h.Level}", null, null, $"{prefix}{h.Text}]]")),
        ];
    }

    private async Task PrefetchHeadings(DocId targetId)
    {
        if (await Model.Attempt(() => Model.Library.Open(targetId, isQuiet: true)) is not { } opened) return;
        cachedTargetHeadings = (targetId, Analysis.Analyze(opened.Text).Headings);
        if (Asking is { Kind: AskingKind.Heading } now)
        {
            Choices = Listed(now);
            Changed?.Invoke();
        }
    }

    private static IReadOnlyList<Choice> ListedDates(string rawWords)
    {
        var moment = AppModel.CurrentMoment();
        var list = new List<Choice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (rawWords.Trim().Length > 0 && TaskDates.Complete(rawWords, moment) is { } direct && seen.Add(direct))
        {
            list.Add(new Choice(direct, Glyph.Today, rawWords.Trim(), null, null, direct));
        }
        foreach (var preset in DatePresets)
        {
            if (rawWords.Length > 0 && !preset.Contains(rawWords.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (TaskDates.Complete(preset, moment) is { } token && seen.Add(token))
            {
                list.Add(new Choice(preset, Glyph.Today, token[1..], null, null, token));
            }
        }
        return list;
    }

    /// <summary>列着东西的时候，上下键、回车、退出键归它用。返回假是没列着。</summary>
    public bool Choose(ChoiceStep step)
    {
        if (Choices.Count == 0) return false;
        switch (step)
        {
            case ChoiceStep.Up: Chosen = (Chosen + Choices.Count - 1) % Choices.Count; break;
            case ChoiceStep.Down: Chosen = (Chosen + 1) % Choices.Count; break;
            case ChoiceStep.Accept: Choose(Choices[Chosen]); return true;
            case ChoiceStep.Cancel: (quietAt, Asking, Choices) = (askAt, null, []); break;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>挑中了这一样，放进去。</summary>
    public void Choose(Choice choice)
    {
        if (surface is null || IsLocked || IsComposing || Asking is not { } asking) return;
        if (choice.Card is { } card) Link(card);
        else if (choice.Replacement is { } replacement) ReplaceAsking(asking, replacement);
        else if (choice.Act is { } act) Put(act, new Span(asking.At, surface.Selection.Start));
        if (Choices.Count == 0) return;
        (Asking, Choices, askAt) = (null, [], -1);
        Changed?.Invoke();
    }

    private void ReplaceAsking(Asking asking, string replacement)
    {
        if (surface is null) return;
        var end = surface.Selection.Start;
        var extraClose = asking.Kind == AskingKind.Heading && string.CompareOrdinal(Draft.Text, end, "]]", 0, 2) == 0 ? 2 : 0;
        var edit = new TextEdit(new Span(asking.At, end + extraClose), replacement);
        Draft.Edit(edit.Range, edit.Text);
        Apply(new TextChange([edit], Span.At(edit.Range.Start + edit.Text.Length)));
        ScheduleSave();
    }

    /// <summary>工具栏上点的。行首正打着 <c>/…</c>，就当是从里面挑了这一样。返回假是没在打。</summary>
    public bool Take(Act act)
    {
        if (Asking is not { IsCommand: true } || Choices.Count == 0) return false;
        Choose(new Choice(act.Name, Glyph.Lines, "", null, act));
        return true;
    }

    /// <summary>打的 <c>/…</c> 去掉，换成挑中的，撤销一次就回到刚打完的样子。</summary>
    private void Put(Act act, Span typed)
    {
        Apply(Draft.Instead(act.Format, typed));
        ScheduleSave();
        if (act.Format is null) Reach(act);
    }

    /// <summary>把正打着的 <c>[[…</c> 换成连到这一篇的链接。</summary>
    public void Link(DocCard card)
    {
        if (surface is null || IsLocked || Linking is not { } words) return;
        var end = surface.Selection.Start;
        var rest = string.CompareOrdinal(Draft.Text, end, "]]", 0, 2) == 0 ? 2 : 0;
        var edit = new TextEdit(new Span(end - words.Length, end + rest), Path.GetFileNameWithoutExtension(card.File) + "]]");
        Draft.Edit(edit.Range, edit.Text);
        Apply(new TextChange([edit], Span.At(edit.Range.Start + edit.Text.Length)));
        ScheduleSave();
    }
}
