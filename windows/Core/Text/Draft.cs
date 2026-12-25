using System.Runtime.InteropServices;

namespace Markio.Text;

/// <summary>一篇正在写的文字：原文、撤销，和它现在的样子。只在一个线程上用。</summary>
public sealed class Draft
{
    /// <summary>连着打的字算一步，停下这么久就另起一步。</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private const int MostSteps = 2000;

    /// <summary>大文件整篇排一次序就是几千万个字，记得太多会把内存用完。</summary>
    private const int MostWeight = 1 << 27;

    private readonly Source source;
    private string? known;
    private LineIndex? lines;

    private readonly List<Step> done = [];
    private readonly List<Step> undone = [];

    /// <summary>上次打字是什么时候，几个光标各停在哪里。空的是另起一步。</summary>
    private (TimeSpan Time, int[] Carets)? typed;

    /// <summary>一个窗口涂到了哪里。几个窗口开着同一篇的，一个窗口一份。</summary>
    public sealed class Brush
    {
        /// <summary>界面说过已经涂到屏幕上的，和刚给出去、还不知道涂了没有的。</summary>
        internal Screen? Applied { get; set; }
        internal Screen? Offered { get; set; }
    }

    private readonly Brush own = new();
    private readonly List<Brush> brushes;
    private int tickets;
    private long states;

    /// <param name="isPlain">只当一串字：不是 Markdown 的文件、太大的文件。不解析，也没有样子可涂。</param>
    /// <param name="language">文件的扩展名或者语言的名字，成对、缩进、加注释照它来。</param>
    public Draft(string text, bool isPlain = false, string? language = null)
    {
        (known, brushes) = (text, [own]);
        Document = new Document(text, isPlain);
        Language = language ?? (isPlain ? null : "markdown");
        source = new Source(Language);
    }

    internal Document Document { get; }

    public bool IsPlain => Document.IsPlain;

    public string? Language { get; }

    /// <summary>现在几点。测试里换成假的。</summary>
    internal Func<TimeSpan> Clock { get; set; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>现在的原文。改过以后第一次取要抄一份，别每打一个字都来取。</summary>
    public string Text => known ??= Document.Text.Text(0, Document.Text.Count);

    /// <summary>一共多少个字，不用抄一份就知道。</summary>
    public int Length => Document.Text.Count;

    /// <summary>这一篇头一个换行是哪种，新写的照它来。</summary>
    public string Newline => Document.Text.Newline;

    /// <summary>几个字，不用抄整篇。出界的收回来。</summary>
    public string Words(Span range)
    {
        range = Clamped(range);
        return known is null ? Document.Text.Text(range) : known[range.Start..range.End];
    }

    /// <summary>排好的那一面会停在一对换行符中间，两头都退到它们前面，不把一对拆开。</summary>
    public Span Whole(Span range)
    {
        var text = Document.Text;
        int Back(int at) => at > 0 && at < Length && text[at - 1] == '\r' && text[at] == '\n' ? at - 1 : at;
        return new Span(Back(range.Start), Back(range.End));
    }

    /// <summary>每一行从哪里开始，头一次用到时才算，以后跟着改。要拿到别的线程上去的先 <see cref="LineIndex.Copy"/>。</summary>
    public LineIndex Lines => lines ??= new LineIndex(Document.Text.Slice(0, Length));

    /// <summary>现在是哪一份文字：改一次换一个数，撤销回来的还是原来那个。两个数一样，文字就一样。</summary>
    public long State { get; private set; }

    /// <summary>是不是正好 <paramref name="text"/> 这些字，不用抄整篇。</summary>
    public bool Holds(string text) => ReferenceEquals(text, known) || text.Length == Length && Document.Text.Slice(0, Length).SequenceEqual(text);

    private Span Clamped(Span range)
    {
        var start = Math.Clamp(range.Start, 0, Length);
        return new Span(start, Math.Clamp(range.End, start, Length));
    }

    // 改

    /// <summary>屏幕上已经改了，来说一声。连着打的字合成一步撤销。</summary>
    /// <param name="isTied">上一步改到一半，这一次是接着补的，撤销的时候一起撤。</param>
    public void Edit(Span range, string with, bool isTied = false)
    {
        range = Clamped(range);
        if (range.IsEmpty && with.Length == 0) return;
        Type(new Step([new Step.Patch(range.Start, Document.Text.Text(range), with)]) { IsTied = isTied });
    }

    /// <summary>几处一起改，算一步撤销。</summary>
    /// <param name="change">几处不分先后，互相不能重叠。</param>
    /// <param name="before">改之前的光标，撤销时放回去。</param>
    public void Edit(TextChange change, IEnumerable<Span>? before = null) => Commit(change.Edits, before is null ? [] : [.. before], change.Carets);

    /// <summary>出界的光标收回来；从别处跳过来、停在一对换行符中间的退到前面去，删的时候才不会剩下半个。</summary>
    public Carets Sound(Carets carets)
    {
        var own = carets.Clamped(Length);
        return own.All.Any(it => Whole(it.Range) != it.Range) ? new Carets(own.All.Select(it => new Carets.Caret(Whole(Span.At(it.Anchor)).Start, Whole(Span.At(it.Head)).Start)), own.Main) : own;
    }

    /// <summary>源码视图里做一个动作：打字、退格、走动、加光标。<paramref name="carets"/> 跟着变，只挪光标的没有要改的地方。</summary>
    public TextChange Act(CaretAction action, ref Carets carets)
    {
        var from = Sound(carets);
        var before = from.Ranges;
        if (Markdown(action, before) is { } own)
        {
            carets = new Carets([own.Select]);
            return Commit(own.Edits, before, carets.Ranges);
        }
        (var edits, carets) = from.Act(action, Document.Text, source, () => Lines);
        if (action is not (CaretAction.Type or CaretAction.Delete) || edits.Count == 0) return Commit(edits, before, carets.Ranges);
        var step = StepOf(edits, before, carets.Ranges);
        Type(step);
        return new TextChange(step.Edits, carets.Ranges);
    }

    /// <summary>Markdown 的列表、引用里只有一个光标时，回车和制表键照排版视图的规矩。</summary>
    private Page.Typed? Markdown(CaretAction action, Values<Span> carets)
    {
        if (!source.IsMarkdown || carets.Count != 1) return null;
        var key = action == CaretAction.Enter ? TextKey.Enter : action == CaretAction.Tab ? TextKey.Tab : action == CaretAction.BackTab ? TextKey.BackTab : null;
        if (key is null) return null;
        // 没有语法树的，只看光标前后连着的几行。
        var near = IsPlain ? Document.Text.Paragraph(carets[0]) : default;
        var page = IsPlain ? new Page(new Document(Document.Text.Text(near)), Document.Text.Newline) : new Page(Document);
        var select = carets[0].Shifted(-near.Start);
        if (!page.Holds(select)) return null;
        var line = page[page.LineAt(select.Start)];
        if (line.IsTable || (key == TextKey.Enter ? line.Row.Bullet is null && line.Quote == 0 : line.Level == 0 || line.IsVerbatim)) return null;
        if (page.Press(key, select) is not { } typed) return null;
        return new Page.Typed(typed.Edits.ConvertAll(it => it with { Range = it.Range.Shifted(near.Start) }), typed.Select.Shifted(near.Start));
    }

    /// <summary>按键或者点了按钮。空的就照系统平常的来。</summary>
    public TextChange? Press(TextKey key, Span select)
    {
        if (IsPlain) return PressPlain(key, Clamped(select));
        return new Page(Document).Press(key, select) is { } typed ? Commit(typed.Edits, [select], [typed.Select]) : null;
    }

    /// <summary>先去掉 <paramref name="typed"/> 那几个字，再在那里按 <paramref name="key"/>，算一步撤销。空的按键就只去掉字。</summary>
    public TextChange Instead(TextKey? key, Span typed)
    {
        typed = Clamped(typed);
        var rest = Text.Remove(typed.Start, typed.Length);
        var made = key is null ? null : new Page(new Document(rest)).Press(key, Span.At(typed.Start));
        foreach (var (range, text) in made?.Edits ?? []) rest = string.Concat(rest.AsSpan(0, range.Start), text, rest.AsSpan(range.End));
        var step = Step.Between(Text, rest);
        return Commit(step.Edits.ToList(), [Span.At(typed.End)], [made?.Select ?? Span.At(typed.Start)]);
    }

    /// <summary>一串字里只有回车接缩进、退格删掉空的一对特别。</summary>
    private TextChange? PressPlain(TextKey key, Span select)
    {
        var carets = new Carets([select]);
        if (key == TextKey.Enter) return Act(CaretAction.Enter, ref carets);
        return key == TextKey.Backspace && select.IsEmpty && Source.IsPair(select.Start, Document.Text) ? Act(new CaretAction.Delete(CaretStep.Left), ref carets) : null;
    }

    /// <summary>整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。</summary>
    /// <param name="isTied">和上一步算在一起。</param>
    public TextChange? Replace(string with, bool isTied = false)
    {
        if (Holds(with)) return null;
        var step = new Step(Step.Between(Text, with).Patches) { IsTied = isTied };
        Commit(step);
        return new TextChange(step.Edits);
    }

    private Step StepOf(IEnumerable<TextEdit> edits, Values<Span> before, Values<Span> after) =>
        new([.. edits.OrderBy(it => it.Range.Start).ThenBy(it => it.Range.End).Select(it => new Step.Patch(it.Range.Start, Document.Text.Text(it.Range), it.Text))], before, after);

    /// <summary>几处一起改算一步。没有要改的不算，撤销的时候才不会按了没反应。</summary>
    private TextChange Commit(IReadOnlyCollection<TextEdit> edits, Values<Span> before, Values<Span> after)
    {
        var step = StepOf(edits, before, after);
        if (edits.Count > 0) Commit(step);
        return new TextChange(step.Edits, after);
    }

    // 撤销

    public bool CanUndo => done.Count > 0;

    public bool CanRedo => undone.Count > 0;

    /// <summary>刚撤的、刚重做的只是一步里的一截，还要接着往下走。</summary>
    public bool IsHalfway => undone.Count > 0 && undone[^1].IsTied;

    public TextChange? Undo() => Go(done, undone, isBack: true);

    public TextChange? Redo() => Go(undone, done, isBack: false);

    private TextChange? Go(List<Step> from, List<Step> to, bool isBack)
    {
        if (from.Count == 0) return null;
        var own = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(own);
        var step = isBack ? own.Inverse : own;
        Change(step.Patches);
        (State, typed) = (step.States.To, null);
        // 补的那一截没有自己的光标，跟着字走。
        return new TextChange(step.Edits, own.IsTied ? [] : step.Carets);
    }

    /// <summary>打的字、退的格，接得上就和上一步算在一起。</summary>
    private void Type(Step step)
    {
        Turn(step);
        var (now, last, shift) = (Clock(), typed, 0);
        var ends = new int[step.Patches.Count];
        for (var at = 0; at < ends.Length; at++)
        {
            shift += step.Patches[at].Grown;
            // 补了另一半括号的，光标不在新字的后面。
            ends[at] = step.After.Count == ends.Length ? step.After[at].End : step.Patches[at].Range.End + shift;
        }
        typed = (now, ends);
        if (done.Count > 0 && last is { } before && now - before.Time < Pause && IsNear(before.Carets, step.Patches) && done[^1].Join(step)) return;
        Remember(step);
    }

    private static bool IsNear(int[] carets, List<Step.Patch> patches)
    {
        if (carets.Length != patches.Count) return false;
        for (var at = 0; at < carets.Length; at++)
        {
            if (carets[at] < patches[at].At || carets[at] > patches[at].Range.End) return false;
        }
        return true;
    }

    private void Commit(Step step)
    {
        Turn(step);
        typed = null;
        Remember(step);
    }

    private void Turn(Step step)
    {
        Change(step.Patches);
        undone.Clear();
        step.States = (State, ++states);
        State = states;
    }

    private void Remember(Step step)
    {
        done.Add(step);
        if (done.Count > MostSteps) done.RemoveAt(0);
        if (step.Weight <= 1 << 20) return;
        var (weight, keeps) = (0L, 0);
        while (keeps < done.Count && ((weight += done[^(keeps + 1)].Weight) <= MostWeight || keeps == 0)) keeps++;
        done.RemoveRange(0, done.Count - keeps);
    }

    private void Change(List<Step.Patch> patches)
    {
        known = null;
        Document.Edit(patches);
        if (lines is not null)
        {
            var changes = patches.ConvertAll(it => new Splice.Change(it.Range, it.New.Length));
            lines.Edit(CollectionsMarshal.AsSpan(changes), Document.Text.Slice(0, Length));
        }
        for (var at = patches.Count - 1; at >= 0; at--)
        {
            foreach (var brush in brushes)
            {
                brush.Applied?.Edit(patches[at].Range, patches[at].New.Length);
                if (brush.Offered != brush.Applied) brush.Offered?.Edit(patches[at].Range, patches[at].New.Length);
            }
        }
    }

    public Brush NewBrush()
    {
        var brush = new Brush();
        brushes.Add(brush);
        return brush;
    }

    public void Drop(Brush brush) => brushes.Remove(brush);

    // 样子

    /// <summary>从 <paramref name="ticket"/> 那一次到现在，哪几行要重新涂。0 是整篇。</summary>
    /// <param name="select">空的表示没在写，这时标记全收着。</param>
    /// <param name="first">从头涂的时候，长文先要这一段，别的用 <see cref="LinesIn"/> 慢慢取。</param>
    /// <param name="brush">哪个窗口来要的，不说就是头一个。</param>
    public Paint Paint(int ticket, Span? select, Span? first = null, Brush? brush = null)
    {
        brush ??= own;
        if (brush.Offered?.Ticket == ticket) brush.Applied = brush.Offered;
        if (brush.Applied?.Ticket != ticket) brush.Applied = null;
        tickets++;
        if (IsPlain) return new Paint(tickets, []);
        var now = new Screen(Document, tickets, select);
        brush.Offered = now;
        if (brush.Applied is { } applied) return new Paint(tickets, now.Since(applied, Document.Text));
        return new Paint(tickets, first is { } part ? now.Within(Clamped(part), Document.Text) : now.All(Document.Text));
    }

    /// <summary>上一次给出去的样子里，<paramref name="range"/> 碰到的几行。那以后又改过的不给，等下一次涂。</summary>
    public Values<PaintLine> LinesIn(Span range) => own.Offered is { IsFresh: true } screen ? screen.Within(Clamped(range), Document.Text) : [];

    /// <summary><paramref name="range"/> 碰到的几行是什么。和屏幕上涂到哪一次没有关系，随时能问。</summary>
    public Values<PaintLine> Looks(Span range) => IsPlain ? [] : new Screen(Document, 0, null).Within(Clamped(range), Document.Text);
}

internal readonly partial struct Units
{
    /// <summary>光标所在的连着几行，前后隔着空行。再长也只要这么多行。</summary>
    public Span Paragraph(Span range)
    {
        const int most = 200;
        var (from, to) = (LineStart(range.Start), LineEnd(range.End));
        for (var row = 0; row < most && from > 0; row++)
        {
            var line = LineStart(Before(from));
            if (SkipBlanks(line, LineEnd(line)) == LineEnd(line)) break;
            from = line;
        }
        for (var row = 0; row < most && LineAfter(to) is { } line && SkipBlanks(line, LineEnd(line)) < LineEnd(line); row++) to = LineEnd(line);
        return new Span(from, to);
    }
}
