using Markio.Text;
using Markio.Writing;

namespace Markio.Chat;

/// <summary>
/// 在一篇里替人做的一件事：改写、翻译、总结……字一边来一边给看，点了才写进去。只在界面线程上用。
/// </summary>
public sealed class Errand
{
    private readonly ChatState chat;

    /// <summary>开始那一刻的整篇。后来正文怎么改，什么不能发都照它来认。</summary>
    private readonly string whole;

    /// <summary>发出去的整句，前面几处密钥是人自己在要求里写的。</summary>
    private Cleaned given = Cleaned.Empty;
    private int spare;
    private CancellationTokenSource? work;

    /// <summary>已经说过的，接着说的时候接在后面。</summary>
    private string raw = "";

    /// <summary>放进去过了，再按一下不再放。</summary>
    private bool isPlaced;

    public Editor Editor { get; }
    public ChatTask Job { get; }
    public string? Language { get; private set; }

    /// <summary>人说的要怎么改。</summary>
    public string Words { get; private set; } = "";

    /// <summary>框里写着、还没说出去的要求。换样子的时候卡片是新的，字要跟过去。</summary>
    public string? Typed { get; set; }

    /// <summary>开始的时候，给它看的那一段在哪里、是什么字。</summary>
    public Span Range { get; }
    public string Before { get; }

    /// <summary>说到哪里了。说完以后是去掉多余的、能换上去的样子。</summary>
    public string Text { get; private set; } = "";
    public bool IsRunning => work is not null;

    /// <summary>空的是还没说完。</summary>
    public EndKind? End { get; private set; }

    /// <summary>没成的原因。</summary>
    public string? Why { get; private set; }

    /// <summary>没给它看的字数，在哪一头；没发出去几处。</summary>
    public int Left { get; private set; }
    public bool IsLeftAhead => Job.On == TaskOn.Before;
    public int Hidden => given.Count;

    /// <summary>旧字新字对着标。说完了才有。</summary>
    public IReadOnlyList<Contrast.Piece> Pieces { get; private set; } = [];

    /// <summary>里面有没发出去的密钥，回来的对不上号，不能直接换。</summary>
    public bool IsOdd { get; private set; }

    /// <summary>占位的字换不回原样，放在哪里都是一句“没有发送”，只能拷贝。</summary>
    public bool IsMarked { get; private set; }

    public event Action? Changed;

    /// <param name="language">翻译成哪种，不说照上次的。</param>
    internal Errand(ChatState chat, Editor editor, ChatTask job, string? language)
    {
        (this.chat, Editor, Job) = (chat, editor, job);
        Language = job.NeedsLanguage ? language ?? chat.Assistant.Setup.Language ?? Shared.Languages[0] : null;
        (whole, Range) = (editor.Draft.Text, Wanted(editor, job.On));
        Before = editor.Draft.Words(Range);
    }

    /// <summary>给它看哪一段。</summary>
    private static Span Wanted(Editor editor, TaskOn on)
    {
        var (text, picked) = (editor.Draft.Text, editor.Selected);
        if (on == TaskOn.Page) return new Span(0, text.Length);
        if (on == TaskOn.Before) return new Span(0, Math.Min(picked.Start, text.Length));
        if (!picked.IsEmpty) return picked;
        var here = Paragraph(text, picked.Start);
        // 刚在空行上打了 / 的，说的是上面那一段。
        return here.IsEmpty && text.AsSpan(0, here.Start).TrimEnd().Length is > 0 and var end ? Paragraph(text, end) : here;
    }

    /// <summary>光标所在的一段：上下到空行为止，头尾的空白不算。</summary>
    private static Span Paragraph(string text, int at)
    {
        var (start, end) = (Aim.LineStart(text, at), Aim.LineEnd(text, at));
        if (text.AsSpan(start, end - start).IsWhiteSpace()) return Span.At(at);
        while (start > 0 && Aim.LineStart(text, start - 1) is var before && !text.AsSpan(before, start - before).IsWhiteSpace()) start = before;
        while (end < text.Length && Aim.LineEnd(text, text.IndexOf('\n', end) + 1) is var after && !text.AsSpan(end, after - end).IsWhiteSpace()) end = after;
        return new Span(start, end);
    }

    /// <summary>没有字可给它看。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Before);

    // 做

    /// <summary>开始，或者从头再来一遍。答完了、停了、没成都不抛。</summary>
    public Task Start(string? words = null, string? language = null)
    {
        // 正说着的时候换的不算，不然标签上写的和正在来的不是一回事。
        if (IsRunning) return Task.CompletedTask;
        (Words, Language) = (words ?? Words, language ?? Language);
        if (Language is { } own && own != chat.Assistant.Setup.Language) chat.Assistant.Setup = chat.Assistant.Setup with { Language = own };
        return Run(isGoingOn: false);
    }

    /// <summary>太长断了的，接着往下说。</summary>
    public Task GoOn() => Run(isGoingOn: CanGoOn);

    /// <summary>一个字都没有的，没有可接着的，只能重来。</summary>
    public bool CanGoOn => raw.Trim().Length > 0;

    private async Task Run(bool isGoingOn)
    {
        if (IsRunning || IsEmpty || Job.NeedsWords && Words.Trim().Length == 0) return;
        var mine = work = new CancellationTokenSource();
        var before = isGoingOn ? raw : "";
        (End, Why, Pieces, IsOdd, IsMarked) = (null, null, [], false, false);
        if (!isGoingOn) (raw, Text) = ("", "");
        Changed?.Invoke();
        try
        {
            if (await chat.Ready() is not { } route)
            {
                End = EndKind.Stopped;
                return;
            }
            var room = chat.Room;
            // 接着说的还是上次给过的那一份，编号才对得上。
            if (!isGoingOn)
            {
                var told = Cleaned.Of(Job.Told(Language, Words.Trim()) + "\n\n");
                var (part, left) = await Task.Run(() => Fitted(Cleaned.Of(whole, Range), room, Job.On == TaskOn.Before), mine.Token).WaitAsync(mine.Token);
                if (part.IsBare) throw new Trouble(TroubleCode.Other, part.Count > 0 ? "这一段都是账号信息，没有发" : "装得下的这一截里没有字");
                (given, spare, Left) = ((told + part).Numbered(), told.Count, left);
            }
            List<Line> lines = [new Line.Asked(given)];
            if (isGoingOn) lines.AddRange([new Line.Said(route.Speaker, before, []), new Line.Asked(Cleaned.Of("接着上面断掉的地方往下写，不要重复写过的，也不要开场白。"))]);
            var pot = await Say(route, lines);
            if (pot.End.Kind == EndKind.Pause && (pot.Now.Text.Length > 0 || pot.End.Content is not null))
            {
                // 原样接着发一次，它会从停的地方往下说。
                before = raw;
                pot = await Say(route, [.. lines, new Line.Said(route.Speaker, pot.Now.Text, [], pot.End.Content)]);
            }
            // 说到一半停下的，不能当成说完了。
            (End, Why) = pot.End.Kind is EndKind.Pause or EndKind.Tool ? (EndKind.Long, "没说完，停在这里") : (pot.End.Kind, pot.End.Message);
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            End = EndKind.Stopped;
        }
        catch (Exception error)
        {
            (End, Why) = (EndKind.Failed, error is Trouble ? error.Message : $"没做成：{error.Message}");
        }
        finally
        {
            await Settle();
            if (work == mine) work = null;
            Changed?.Invoke();
        }

        async Task<Pot> Say(Route route, IReadOnlyList<Line> lines)
        {
            var pot = new Pot();
            await pot.Fill(chat.Assistant.Outlet.Say(route, new Speech(Cleaned.Of(Shared.TaskSystem), lines), mine.Token), now =>
            {
                raw = Text = before + now.Text;
                Changed?.Invoke();
            }, mine.Token);
            return pot;
        }
    }

    private static (Cleaned, int) Fitted(Cleaned text, int room, bool isTail)
    {
        if (!isTail) return Budget.Fit(text, room);
        // 续写要看的是光标跟前的，装不下就去掉最前面的。
        var tail = text.Tail(Budget.Tail(text.Text, room));
        return (tail, Budget.Count(text.Text.AsSpan(0, text.Text.Length - tail.Text.Length)));
    }

    /// <summary>说完了：多余的去掉，没发出去的密钥换回原样，和原文对着比一遍。</summary>
    private async Task Settle()
    {
        if (raw.Trim().Length == 0) return;
        // 续写的、整篇的，回答的开头和给它看的开头没有关系，不拿来比。
        var (words, before, own, extra, isReplacing, isWhole) = (raw, Job.On == TaskOn.Selection || Job.Put == TaskPut.Replace ? Before : "", given, spare, Job.Put == TaskPut.Replace, IsWhole);
        var (text, isOdd, isMarked, pieces) = await Task.Run(() =>
        {
            var tidy = Tidied.Of(words, before, isAfter: !isReplacing);
            // 换掉原文的一处都不能少；放在后面的少了不要紧，原文还在。
            var (all, some) = (own.Restore(tidy, spare: extra), own.Restore(tidy, isWhole: false));
            // 半截的不对着标，没说到的会像是要删掉。
            return (some ?? tidy, all is null && isReplacing, some is null, isReplacing && isWhole ? Contrast.Of(before.EvenLines(), (some ?? tidy).EvenLines()) : []);
        });
        // 说到一半的少了几处，是还没说到，不是对不上。
        (Text, IsOdd, IsMarked, Pieces) = (text, isOdd && End == EndKind.Done, isMarked && End == EndKind.Done, pieces);
    }

    /// <summary>没让发、也没写过什么的，卡片不用留着。写好的要求得留着。</summary>
    public bool IsMoot => !IsRunning && End == EndKind.Stopped && Text.Length == 0 && !Job.NeedsWords;

    public void Stop() => work?.Cancel();

    // 放进去

    /// <summary>找过一遍的，正文没变就不再找。</summary>
    private (string Text, Span? At)? found;

    /// <summary>原来那一段现在在哪里。等的时候正文改过、说不清是哪一处的，就是空的，只能拷贝。</summary>
    public Span? Place
    {
        get
        {
            var text = Editor.Draft.Text;
            if (found is not { } known || !ReferenceEquals(known.Text, text)) found = known = (text, Job switch
            {
                { On: TaskOn.Page, Put: not TaskPut.Replace } => new Span(0, text.Length),
                // 光标前面的那一大段，后来在里面改过字也不要紧，认得出光标跟前那几句就行。
                { On: TaskOn.Before } => Aim.Place(whole, Range with { Start = Math.Max(0, Range.End - 160) }, text),
                _ => Aim.Place(whole, Range, text),
            });
            return known.At;
        }
    }

    /// <summary>全给它看过，也好好说完了。</summary>
    public bool IsWhole => End == EndKind.Done && Left == 0;

    private bool IsReady => !IsRunning && End == EndKind.Done && !isPlaced && Text.Trim().Length > 0 && !Editor.IsLocked && !Editor.IsClosed;

    /// <summary>能不能换上、放在后面。锁着的、没说完的、原文说不清在哪里的都不能；没全给它看过的不能换。</summary>
    public bool CanReplace => IsReady && IsWhole && !IsOdd && Job.Put == TaskPut.Replace && Place is not null;
    public bool CanPut => IsReady && !IsNothing && !IsMarked && Place is not null;

    /// <summary>一个字都没改。</summary>
    public bool IsSame => !IsRunning && Pieces.Count > 0 && Pieces.All(it => it.Kind == ContrastKind.Same);

    /// <summary>回车做的那一件。要换上的换不了就什么也不做，不改成放在后面。</summary>
    public bool CanMain => Job.Put switch { TaskPut.Replace => CanReplace && !IsSame, TaskPut.After => CanPut, _ => false };

    public bool Main() => CanMain && (Job.Put == TaskPut.Replace ? Replace() : PutAfter());

    /// <summary>找待办的，一件都没有。</summary>
    public bool IsNothing => Job.Id == "tasks" && Text.Trim(' ', '\n', '。', '.', '“', '”') == "没有";

    /// <summary>原文变得找不到了，只能拷贝。</summary>
    public bool IsLost => !IsRunning && End == EndKind.Done && Text.Length > 0 && !Editor.IsLocked && Job.Put != TaskPut.Show && Place is null;

    /// <summary>换上，算一步撤销。</summary>
    public bool Replace() => CanReplace && Place is { } at && Put(at, Text);

    /// <summary>放在后面，另起一段。续写的直接接在光标那里。</summary>
    public bool PutAfter()
    {
        if (!CanPut || Place is not { } own) return false;
        var (text, isPlain) = (Editor.Draft.Text, Editor.Draft.IsPlain);
        if (Job.On == TaskOn.Before && Aim.Joins(text, own.End, Text, isPlain)) return Put(Span.At(own.End), Text.TrimStart('\n'));
        // 整篇的事放在最后面。
        var end = Job.On == TaskOn.Page ? Aim.LineEnd(text, text.AsSpan().TrimEnd().Length) : Aim.After(text, own, isPlain);
        var edit = Aim.Apart(text, end, Text);
        return Put(edit.Range, edit.Text);
    }

    private bool Put(Span at, string words)
    {
        if (Editor.Swap(at, words) is not { } there) return false;
        isPlaced = true;
        // 放好了看得见是哪里。
        Editor.Reveal(there, isAfter: true);
        return true;
    }
}
