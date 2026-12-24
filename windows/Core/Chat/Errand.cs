using Markio.Text;
using Markio.Writing;

namespace Markio.Chat;

/// <summary>
/// 在一篇里替人做的一件事：改写、翻译、总结……字一边来一边给看，点了才写进去。只在界面线程上用。
/// </summary>
public sealed class Errand
{
    private readonly ChatState chat;
    private Cleaned given = Cleaned.Empty;
    private CancellationTokenSource? work;

    /// <summary>已经说过的，接着说的时候接在后面。</summary>
    private string raw = "";

    public Editor Editor { get; }
    public ChatTask Job { get; }
    public string? Language { get; private set; }

    /// <summary>人说的要怎么改。</summary>
    public string Words { get; private set; } = "";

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

    public event Action? Changed;

    /// <param name="language">翻译成哪种，不说照上次的。</param>
    internal Errand(ChatState chat, Editor editor, ChatTask job, string? language)
    {
        (this.chat, Editor, Job) = (chat, editor, job);
        Language = job.NeedsLanguage ? language ?? chat.Assistant.Setup.Language ?? Shared.Languages[0] : null;
        Range = Wanted(editor, job.On);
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
        var (start, end) = (LineStart(text, at), LineEnd(text, at));
        if (text.AsSpan(start, end - start).IsWhiteSpace()) return Span.At(at);
        while (start > 0 && LineStart(text, start - 1) is var before && !text.AsSpan(before, start - before).IsWhiteSpace()) start = before;
        while (end < text.Length && LineEnd(text, end + 1) is var after && !text.AsSpan(end, after - end).IsWhiteSpace()) end = after;
        return new Span(start, end);
    }

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    private static int LineEnd(string text, int at) => at >= text.Length ? text.Length : text.IndexOf('\n', at) is >= 0 and var end ? end > at && text[end - 1] == '\r' ? end - 1 : end : text.Length;

    /// <summary>没有字可给它看。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Before);

    // 做

    /// <summary>开始，或者从头再来一遍。答完了、停了、没成都不抛。</summary>
    public Task Start(string? words = null, string? language = null)
    {
        (Words, Language) = (words ?? Words, language ?? Language);
        if (Language is { } own && own != chat.Assistant.Setup.Language) chat.Assistant.Setup = chat.Assistant.Setup with { Language = own };
        return Run(isGoingOn: false);
    }

    /// <summary>太长断了的，接着往下说。</summary>
    public Task GoOn() => Run(isGoingOn: true);

    private async Task Run(bool isGoingOn)
    {
        if (IsRunning || IsEmpty || Job.NeedsWords && Words.Trim().Length == 0) return;
        var mine = work = new CancellationTokenSource();
        var before = isGoingOn ? raw : "";
        (End, Why, Pieces, IsOdd) = (null, null, [], false);
        if (!isGoingOn) (raw, Text) = ("", "");
        Changed?.Invoke();
        try
        {
            if (await chat.Ready() is not { } route)
            {
                End = EndKind.Stopped;
                return;
            }
            var (text, range, room) = (Editor.Draft.Text, Range, chat.Room);
            // 等着人点“发”的时候又写了字，位置对不上了，照原来那几个字来。
            var whole = range.End <= text.Length && text.AsSpan(range.Start, range.Length).SequenceEqual(Before) ? text : null;
            var (cleaned, left) = await Task.Run(() => Fitted(Cleaned.Of(whole ?? Before, whole is null ? new Span(0, Before.Length) : range), room, Job.On == TaskOn.Before), mine.Token);
            (given, Left) = (cleaned, left);
            if (cleaned.Text.Replace(Cleaned.Account, "").Replace(Cleaned.Key, "").Trim().Length == 0) throw new Trouble(TroubleCode.Other, "这一段都是账号信息，没有发");
            List<Line> lines = [new Line.Asked(Cleaned.Of(Job.Told(Language, Words.Trim()) + "\n\n") + given)];
            if (isGoingOn) lines.AddRange([new Line.Said(route.Speaker, before, []), new Line.Asked(Cleaned.Of("接着上面断掉的地方往下写，不要重复写过的，也不要开场白。"))]);
            var pot = new Pot();
            await pot.Fill(chat.Assistant.Outlet.Say(route, new Speech(Cleaned.Of(Shared.TaskSystem), lines), mine.Token), now =>
            {
                (raw, Text) = (before + now.Text, before + now.Text);
                Changed?.Invoke();
            }, mine.Token);
            (End, Why) = (pot.End.Kind is EndKind.Pause or EndKind.Tool ? EndKind.Done : pot.End.Kind, pot.End.Message);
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
    }

    private static (Cleaned, int) Fitted(Cleaned text, int room, bool isTail)
    {
        if (!isTail || Budget.Size(text) <= room) return Budget.Fit(text, room);
        // 续写要看的是光标跟前的，装不下就去掉最前面的。
        var from = text.Text.Length;
        for (var size = 0; from > 0 && size < room; from--) size += text.Text[from - 1] >= 0x2E80 ? 4 : 1;
        from = Math.Max(from, text.Text.Length - room);
        var line = text.Text.IndexOf('\n', from);
        if (line >= 0) from = line + 1;
        return (Cleaned.Of(text.Text, new Span(from, text.Text.Length)), Budget.Count(text.Text.AsSpan(0, from)));
    }

    /// <summary>说完了：多余的去掉，没发出去的密钥换回原样，和原文对着比一遍。</summary>
    private async Task Settle()
    {
        if (raw.Trim().Length == 0) return;
        var (words, before, own, isReplacing) = (raw, Before, given, Job.Put == TaskPut.Replace);
        var (text, isOdd, pieces) = await Task.Run(() =>
        {
            var tidy = Tidied.Of(words, isReplacing ? before : "");
            var back = own.Restore(tidy);
            return (back ?? tidy, back is null && isReplacing, isReplacing ? Contrast.Of(before, back ?? tidy) : []);
        });
        (Text, IsOdd, Pieces) = (text, isOdd, pieces);
    }

    public void Stop() => work?.Cancel();

    // 放进去

    /// <summary>原来那一段现在在哪里。等的时候改过前面的字，照原来的字找最近的一处；找不到就是空的，只能拷贝。</summary>
    public Span? Place
    {
        get
        {
            var text = Editor.Draft.Text;
            if (Job.On == TaskOn.Page) return new Span(0, text.Length);
            // 光标前面的那一大段，后来在里面改过字也不要紧，认得出光标跟前那几句就行。
            var (words, at) = Job.On == TaskOn.Before && Before.Length > 160 ? (Before[^160..], Range.End - 160) : (Before, Range.Start);
            if (at + words.Length <= text.Length && text.AsSpan(at, words.Length).SequenceEqual(words)) return new Span(at, at + words.Length);
            var best = -1;
            for (var found = text.IndexOf(words, StringComparison.Ordinal); found >= 0; found = text.IndexOf(words, found + 1, StringComparison.Ordinal))
            {
                if (best < 0 || Math.Abs(found - at) < Math.Abs(best - at)) best = found;
                if (found > at) break;
            }
            return best < 0 ? null : new Span(best, best + words.Length);
        }
    }

    private bool IsReady => !IsRunning && Text.Trim().Length > 0 && !Editor.IsLocked && !Editor.IsClosed;

    /// <summary>能不能换上、放在后面。锁着的、原文找不到了的都不能。</summary>
    public bool CanReplace => IsReady && !IsOdd && Job.Put == TaskPut.Replace && Place is not null;
    public bool CanPut => IsReady && !IsNothing && Place is not null;

    /// <summary>找待办的，一件都没有。</summary>
    public bool IsNothing => Job.Id == "tasks" && Text.Trim(' ', '\n', '。', '.', '“', '”') == "没有";

    /// <summary>原文变得找不到了，只能拷贝。</summary>
    public bool IsLost => !IsRunning && Text.Length > 0 && !Editor.IsLocked && Job.Put != TaskPut.Show && Place is null;

    /// <summary>换上，算一步撤销。</summary>
    public bool Replace() => CanReplace && Place is { } at && Put(at, Text);

    /// <summary>放在后面，另起一段。续写的直接接在光标那里。</summary>
    public bool PutAfter()
    {
        if (!CanPut || Place is not { } own) return false;
        var text = Editor.Draft.Text;
        if (Job.On == TaskOn.Before && own.End > LineStart(text, own.End) && !StartsBlock(Text)) return Put(Span.At(own.End), Text.TrimStart('\n'));
        // 选到了下一行开头的，末尾是上一行。
        var end = own.End;
        while (end > own.Start && text[end - 1] is '\n' or '\r') end--;
        end = LineEnd(text, end);
        var isBlank = text.AsSpan(LineStart(text, end), end - LineStart(text, end)).IsWhiteSpace();
        var after = end < text.Length && LineEnd(text, NextLine(text, end)) is var next && !text.AsSpan(end, next - end).IsWhiteSpace() ? "\n" : "";
        return Put(Span.At(end), (isBlank ? "" : "\n\n") + Text.Trim('\n') + after);
    }

    private static int NextLine(string text, int end) => text.IndexOf('\n', end) is >= 0 and var at ? at + 1 : text.Length;

    private static bool StartsBlock(string words) => words.TrimStart() is ['#' or '>' or '|' or '`' or '$', ..] or ['-' or '*' or '+', ' ', ..] || words.TrimStart().TakeWhile(char.IsAsciiDigit).Count() is > 0 and var count && words.TrimStart().AsSpan(count).StartsWith(". ");

    private bool Put(Span at, string words)
    {
        if (!Editor.Swap(at, words)) return false;
        // 放好了看得见是哪里。
        Editor.Reveal(new Span(at.Start, at.Start + words.EvenLines().Length), isAfter: true);
        return true;
    }
}
