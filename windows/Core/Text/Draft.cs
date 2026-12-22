namespace Markio.Text;

/// <summary>一篇正在写的文字：原文、撤销，和它现在的样子。只在一个线程上用。</summary>
public sealed class Draft(string text)
{
    /// <summary>连着打的字算一步，停下这么久就另起一步。</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private const int MostSteps = 2000;

    private string? known = text;

    private readonly List<Step> done = [];
    private readonly List<Step> undone = [];

    /// <summary>上次打字是什么时候，光标停在哪里。空的是另起一步。</summary>
    private (TimeSpan Time, int Caret)? typed;

    /// <summary>界面说过已经涂到屏幕上的，和刚给出去、还不知道涂了没有的。</summary>
    private Screen? applied;
    private Screen? offered;
    private int tickets;

    internal Document Document { get; } = new(text);

    /// <summary>现在几点。测试里换成假的。</summary>
    internal Func<TimeSpan> Clock { get; set; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>现在的原文。改过以后第一次取要抄一份，别每打一个字都来取。</summary>
    public string Text => known ??= Document.Text.Text(0, Document.Text.Count);

    /// <summary>屏幕上已经改了，来说一声。连着打的字合成一步撤销。</summary>
    public void Edit(Span range, string with)
    {
        var count = Document.Text.Count;
        var start = Math.Clamp(range.Start, 0, count);
        range = new Span(start, Math.Clamp(range.End, start, count));
        if (range.IsEmpty && with.Length == 0) return;
        var patch = new Step.Patch(range.Start, Document.Text.Text(range), with);
        Change([patch]);
        undone.Clear();
        var (now, caret) = (Clock(), range.Start + with.Length);
        var isSoon = typed is { } last && now - last.Time < Pause && range.Start <= last.Caret && last.Caret <= range.End;
        typed = (now, caret);
        if (isSoon && done.Count > 0 && done[^1].Join(patch)) return;
        Remember(new Step(patch));
    }

    /// <summary>按键或者点了按钮。空的就照系统平常的来。</summary>
    public TextChange? Press(TextKey key, Span select)
    {
        if (new Page(Document).Press(key, select) is not { } change) return null;
        if (change.Edits.Count == 0) return new TextChange([], change.Select);
        var step = new Step([.. change.Edits.Select(it => new Step.Patch(it.Range.Start, Document.Text.Text(it.Range), it.Text))]);
        Commit(step);
        return new TextChange(step.Edits, change.Select);
    }

    /// <summary>整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。</summary>
    public TextChange? Replace(string with)
    {
        var step = Step.Between(Text, with);
        if (step.Patches.Count == 0) return null;
        Commit(step);
        return new TextChange(step.Edits);
    }

    public bool CanUndo => done.Count > 0;

    public bool CanRedo => undone.Count > 0;

    public TextChange? Undo()
    {
        if (done.Count == 0) return null;
        var step = done[^1];
        done.RemoveAt(done.Count - 1);
        undone.Add(step);
        return Go(step.Inverse);
    }

    public TextChange? Redo()
    {
        if (undone.Count == 0) return null;
        var step = undone[^1];
        undone.RemoveAt(undone.Count - 1);
        done.Add(step);
        return Go(step);
    }

    private TextChange Go(Step step)
    {
        Change(step.Patches);
        typed = null;
        return new TextChange(step.Edits, step.Caret);
    }

    private void Commit(Step step)
    {
        Change(step.Patches);
        undone.Clear();
        typed = null;
        Remember(step);
    }

    private void Remember(Step step)
    {
        done.Add(step);
        if (done.Count > MostSteps) done.RemoveAt(0);
    }

    private void Change(List<Step.Patch> patches)
    {
        known = null;
        Document.Edit(patches);
        for (var at = patches.Count - 1; at >= 0; at--)
        {
            applied?.Edit(patches[at].Range, patches[at].New.Length);
            offered?.Edit(patches[at].Range, patches[at].New.Length);
        }
    }

    /// <summary>从 <paramref name="ticket"/> 那一次到现在，哪几行要重新涂。0 是整篇。</summary>
    /// <param name="select">空的表示没在写，这时标记全收着。</param>
    public Paint Paint(int ticket, Span? select)
    {
        if (offered?.Ticket == ticket) applied = offered;
        if (applied?.Ticket != ticket) applied = null;
        var now = new Screen(Document, ++tickets, select);
        offered = now;
        return new Paint(tickets, applied is null ? now.All(Document.Text) : now.Since(applied, Document.Text));
    }
}
