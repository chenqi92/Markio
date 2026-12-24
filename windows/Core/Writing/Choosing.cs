using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>正打着的 <c>[[…</c>，或者行首的 <c>/…</c>。</summary>
/// <param name="At">记号从哪里开始。</param>
/// <param name="Words">记号后面跟着写了什么。</param>
public sealed record Asking(bool IsCommand, int At, string Words);

/// <summary>光标旁边列出来的一样。</summary>
/// <param name="Note">在哪个文件夹，同名的几篇才分得清。</param>
public sealed record Choice(string Name, Glyph Glyph, string Note, DocCard? Card, Act? Act);

public enum ChoiceStep { Up, Down, Accept, Cancel }

/// <summary>边写边挑：<c>[[</c> 连到哪一篇，行首的 <c>/</c> 变成什么。</summary>
public sealed partial class Editor
{
    private const int MostCards = 12;

    /// <summary>刚打的字到哪里为止；正问着的那个记号在哪里；按过退出键的记号在哪里。</summary>
    private int typedAt = -1, askAt = -1, quietAt = -1;

    public Asking? Asking { get; private set; }

    /// <summary>光标前面打了 <c>[[</c>，后面跟着写了什么。</summary>
    public string? Linking => Asking is { IsCommand: false } asking ? asking.Words : null;

    /// <summary>列出来给人挑的。</summary>
    public IReadOnlyList<Choice> Choices { get; private set; } = [];

    /// <summary>停在第几样。</summary>
    public int Chosen { get; private set; }

    /// <summary>挑了图片、手写这种要界面来做的。</summary>
    public Action<Act> Reach { get; set; } = _ => { };

    /// <summary>刚打的字才问；光标路过写好的链接、在代码里写 <c>[[</c>，都不问。</summary>
    private void NoteAsking(string text, Span select)
    {
        Asking? found = null;
        if (select.IsEmpty && IsWriting && Sheet.Rows[Sheet.At(select.Start)] is var row && row.Look.Block is not (Block.Code or Block.Credential or Block.Front))
        {
            found = Opened(text, select.Start) is >= 0 and var open ? new Asking(false, open, text[(open + 2)..select.Start]) : Commanded(text, row.Start, select.Start);
        }
        askAt = found is not null && (select.Start == typedAt || found.At == askAt) ? found.At : -1;
        if (askAt != quietAt) quietAt = -1;
        var now = askAt < 0 || quietAt >= 0 ? null : found;
        if (now == Asking) return;
        (Asking, Chosen) = (now, 0);
        Choices = now is null ? [] : Listed(now);
        Changed?.Invoke();
    }

    /// <summary>光标前面还没收尾的 <c>[[</c> 在哪里。</summary>
    private static int Opened(string text, int end)
    {
        if (end < 2) return -1;
        var open = text.LastIndexOf("[[", end - 1, Math.Min(end, 42), StringComparison.Ordinal);
        return open >= 0 && open + 2 <= end && text.AsSpan(open + 2, end - open - 2).IndexOfAny("\n]|") < 0 ? open : -1;
    }

    /// <summary>一行的开头打的 <c>/</c>，中文输入法里也可能是 <c>、</c>。</summary>
    private static Asking? Commanded(string text, int start, int end)
    {
        while (start < end && " \t>-*+0123456789.[]".Contains(text[start])) start++;
        if (start >= end || text[start] is not ('/' or '、') || end - start > 12) return null;
        var words = text[(start + 1)..end];
        return words.Any(it => char.IsWhiteSpace(it) || it == '/') ? null : new Asking(true, start, words);
    }

    private IReadOnlyList<Choice> Listed(Asking asking)
    {
        if (!asking.IsCommand)
        {
            return [.. Model.Docs.Where(it => it.Id != Doc && it.Original is null && it.Name.Contains(asking.Words, StringComparison.CurrentCultureIgnoreCase)).Take(MostCards).Select(it => new Choice(it.Name, Glyph.Doc, it.Folder, it, null))];
        }
        // 说得正好的排在前面。
        return [.. Acts.Commands.Where(it => it.IsLike(asking.Words) && (it.Job is null || Model.Assistant?.Now is not null)).OrderBy(it => !it.IsExactly(asking.Words)).Select(it => new Choice(it.Name, it.Glyph ?? Glyph.Lines, "", null, it))];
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
        else if (choice.Act is { } act) Put(act, new Span(asking.At, surface.Selection.Start));
        if (Choices.Count == 0) return;
        (Asking, Choices, askAt) = (null, [], -1);
        Changed?.Invoke();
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
