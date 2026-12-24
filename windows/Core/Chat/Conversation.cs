using Markio.Text;

namespace Markio.Chat;

/// <summary>
/// 正开着的一次对话。几个窗口看的是同一个，谁也盖不掉谁：一边问了，另一边当场看见。只在界面线程上用。
/// </summary>
public sealed class Conversation
{
    /// <summary>自己翻笔记的，一次最多这么多轮。</summary>
    public const int MostRounds = 16;

    /// <summary>前面说过的最多占装得下的几成，剩下的留给这一次带着的。</summary>
    private const double Past = 0.6;

    private readonly Assistant assistant;
    private readonly ILibrary library;
    private readonly List<Turn> turns;
    private readonly DateTimeOffset made;
    private DateTimeOffset changed;
    private bool isNamed, reads;
    private CancellationTokenSource? work;

    public Guid Id { get; }
    public string Name { get; private set; }
    public IReadOnlyList<Turn> Turns => turns;

    /// <summary>说了几个字、又说完了，改了名字，改动定下来了。</summary>
    public event Action? Changed;

    /// <summary>正在问。</summary>
    public bool IsRunning => work is not null;

    /// <summary>自己翻笔记的，这会儿在做哪一步。</summary>
    public string? Doing { get; private set; }

    /// <summary>已经删掉了，看着它的窗口换一个新的。</summary>
    public bool IsGone { get; private set; }

    internal Conversation(Assistant assistant, ILibrary library, ChatFile? file = null)
    {
        (this.assistant, this.library, Id, Name) = (assistant, library, file?.Id ?? Guid.NewGuid(), file?.Name ?? "新的对话");
        (made, changed, isNamed, reads) = (file?.Made ?? DateTimeOffset.Now, file?.Changed ?? DateTimeOffset.Now, file?.IsNamed ?? false, file?.Reads ?? false);
        turns = [.. file?.Turns ?? []];
    }

    /// <summary>让它自己翻笔记。</summary>
    public bool Reads
    {
        get => reads;
        set
        {
            if (reads == value) return;
            reads = value;
            Changed?.Invoke();
            _ = Save();
        }
    }

    /// <summary>一共用了多少。</summary>
    public (int In, int Out) Used => (turns.OfType<Turn.Said>().Sum(it => it.In), turns.OfType<Turn.Said>().Sum(it => it.Out));

    public Cite? CiteOf(int number) => turns.OfType<Turn.Asked>().SelectMany(it => it.Cites).FirstOrDefault(it => it.Number == number);

    /// <summary>到这一句为止，编过哪些号。</summary>
    public IReadOnlyCollection<int> Numbers => turns.OfType<Turn.Asked>().SelectMany(it => it.Cites).Select(it => it.Number).ToHashSet();

    public Task Rename(string name)
    {
        if (name.Trim() is not { Length: > 0 } clean || clean == Name) return Task.CompletedTask;
        (Name, isNamed) = (clean, true);
        Changed?.Invoke();
        return Save();
    }

    internal void Forget()
    {
        Stop();
        IsGone = true;
        Changed?.Invoke();
    }

    // 存

    private ChatFile File => new(Id, Name, made, changed) { IsNamed = isNamed, Reads = reads, Turns = [.. turns] };

    private readonly SemaphoreSlim saving = new(1, 1);

    /// <summary>在后台写。别处也写过的合进来。</summary>
    internal async Task Save()
    {
        if (turns.Count == 0 || IsGone) return;
        await saving.WaitAsync();
        try
        {
            var file = File;
            var kept = await Task.Run(() => assistant.Chats.Save(file));
            if (kept is null) IsGone = true;
            // 写的时候没有人动过，才换成合好的。
            else if (kept.Turns.Count > file.Turns.Count && turns.SequenceEqual(file.Turns) && !IsRunning)
            {
                turns.Clear();
                turns.AddRange(kept.Turns);
                Name = kept.Name;
                Changed?.Invoke();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 记不下来，话还在屏幕上，下一句再存。
        }
        finally
        {
            saving.Release();
        }
    }

    // 问

    /// <summary>问一句。答完了、停下了、没成，都在 <see cref="Turns"/> 里，不抛。</summary>
    /// <param name="texts">整篇给它看的，洗之前的。</param>
    internal async Task Ask(Route route, int room, string words, IReadOnlyList<Carry> with, IReadOnlyList<(string Name, string Text, Span Range)> texts)
    {
        if (IsRunning || IsGone) return;
        var mine = work = new CancellationTokenSource();
        var asked = new Turn.Asked(Guid.NewGuid(), DateTimeOffset.Now, words) { With = with };
        try
        {
            var (before, old, first, isSeeking) = (turns.OfType<Turn.Asked>().LastOrDefault()?.Text, turns.ToList(), Numbers.Count == 0 ? 1 : Numbers.Max() + 1, reads);
            assistant.Hold(this);
            turns.Add(asked);
            turns.Add(new Turn.Said(Guid.NewGuid(), Later(asked.At), route.Speaker));
            if (!isNamed && turns.Count == 2) Name = Titled(words);
            changed = DateTimeOffset.Now;
            Changed?.Invoke();
            // 越说越长，都在后台备。
            var (past, dropped, ready, rest, hidden) = await Task.Run(async () =>
            {
                var (past, dropped) = History(old, room);
                var question = Cleaned.Of(words);
                var rest = room - past.Sum(Size) - Budget.Size(question);
                // 前面给过、一个字没变的不再给一遍。
                var given = past.OfType<Line.Asked>().Select(it => it.Text.Text).ToList();
                var fresh = texts.Where(one => Cleaned.Of(one.Text, one.Range).Text is var text && !given.Exists(it => it.Contains(text, StringComparison.Ordinal))).ToList();
                var ready = await Gathered.Of(library, Seek(mine.Token), words, before, fresh, with, rest, first, isSeeking, mine.Token).ConfigureAwait(false);
                return (past, dropped, ready, rest - Budget.Size(ready.Given), ready.Hidden + question.Count);
            }, mine.Token);
            Put(asked = asked with { Given = ready.Given.Text, Left = ready.Left, Hidden = hidden, Cites = ready.Cites });
            Put(Last with { Dropped = dropped });
            _ = Save();
            if (ready.Given.Text.Length == 0 && !isSeeking && with.Any(one => one.IsSought))
            {
                // 一段都没找到，直说，不发。
                Put(Last with { From = null, Rounds = [new Round("笔记里没有写过这个。", "")] });
                return;
            }
            var butler = isSeeking ? new Butler(library, Math.Max(0, rest), scope: Gathered.ScopeOf(with, await Gathered.Within(library, with)), seek: Seek(mine.Token)) : null;
            await Talk(route, [.. past, await Task.Run(() => new Line.Asked(Told(asked)))], butler, mine.Token);
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            Put(Last with { End = EndKind.Stopped });
        }
        catch (Exception error)
        {
            Fail(error);
        }
        finally
        {
            Settle(mine);
        }
    }

    private Seeking Seek(CancellationToken cancel) => (question, most, scope) => assistant.Sensing.Ask(library, question, most, scope, cancel);

    /// <summary>最后那一问再问一遍，原来的回答换掉。带着的照当时的。</summary>
    internal Task Again(Route route, int room) => Resume(route, room, isGoingOn: false);

    /// <summary>太长断了的，接着往下说。</summary>
    internal Task GoOn(Route route, int room) => Resume(route, room, isGoingOn: true);

    private async Task Resume(Route route, int room, bool isGoingOn)
    {
        if (IsRunning || IsGone || turns.Count < 2 || turns[^2] is not Turn.Asked asked || turns[^1] is not Turn.Said said) return;
        var mine = work = new CancellationTokenSource();
        try
        {
            var old = turns[..^2];
            turns[^1] = isGoingOn ? said with { End = EndKind.Done, Why = null } : new Turn.Said(Guid.NewGuid(), Later(asked.At), route.Speaker);
            changed = DateTimeOffset.Now;
            Changed?.Invoke();
            var (lines, dropped, rest) = await Task.Run(() =>
            {
                var (past, dropped) = History(old, room);
                past.Add(new Line.Asked(Told(asked)));
                return (past, dropped, room - past.Sum(Size));
            });
            Put(Last with { Dropped = dropped });
            if (isGoingOn) lines.AddRange([new Line.Said(said.From, said.Text, []), new Line.Asked(Cleaned.Of("接着上面断掉的地方往下说，不要重复说过的，也不要开场白。"))]);
            var butler = reads && !isGoingOn ? new Butler(library, Math.Max(0, rest), scope: Gathered.ScopeOf(asked.With, await Gathered.Within(library, asked.With)), seek: Seek(mine.Token)) : null;
            await Talk(route, lines, butler, mine.Token, isGoingOn);
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            Put(Last with { End = EndKind.Stopped });
        }
        catch (Exception error)
        {
            Fail(error);
        }
        finally
        {
            Settle(mine);
        }
    }

    /// <summary>停。已经出来的字留着。</summary>
    public void Stop() => work?.Cancel();

    private Turn.Said Last => (Turn.Said)turns[^1];

    /// <summary>同一个编号的换成现在的样子。</summary>
    private void Put(Turn now)
    {
        var at = turns.FindLastIndex(turn => turn.Id == now.Id);
        if (at < 0) return;
        turns[at] = now;
        Changed?.Invoke();
    }

    private void Fail(Exception error) => Put(Last with { End = EndKind.Failed, Why = error is Trouble ? error.Message : $"没做成：{error.Message}" });

    private void Settle(CancellationTokenSource mine)
    {
        if (work == mine) (work, Doing) = (null, null);
        changed = DateTimeOffset.Now;
        Changed?.Invoke();
        _ = Save();
    }

    /// <summary>排在问的后面，合并的时候先后才不会乱。</summary>
    private static DateTimeOffset Later(DateTimeOffset asked) => DateTimeOffset.Now is var now && now > asked ? now : asked.AddTicks(1);

    private static string Titled(string words)
    {
        var line = words.Trim().Split('\n')[0].Trim();
        var all = Graphemes.Split(line);
        return all.Count > 24 ? string.Concat(all.Take(24)) + "…" : line.Length > 0 ? line : "新的对话";
    }

    // 说

    private static Cleaned System(bool isSeeking) => Cleaned.Of($"{Shared.TaskSystem}今天是 {DateTimeOffset.Now.Precise().Split(' ')[0]}。" + (isSeeking ? "\n" + Shared.ToolSystem : ""));

    /// <summary>带着的放前面，问的放后面。</summary>
    private static Cleaned Told(Turn.Asked asked) => asked.Given.Length == 0 ? Cleaned.Of(asked.Text) : Cleaned.Of($"下面是我的笔记，回答的时候照它们来。\n\n{asked.Given}\n\n———\n\n{asked.Text}");

    private static int Size(Line line) => line switch
    {
        Line.Asked it => Budget.Size(it.Text),
        Line.Said it => Budget.Size(it.Text) + (it.Content is { } whole ? Budget.Size(whole.ToJsonString()) / 2 : 0),
        Line.Found it => it.Results.Sum(one => Budget.Size(one.Text)),
        _ => 0,
    };

    /// <summary>前面说过的，从近到远，放得下几句放几句。返回没带上的有几句。</summary>
    private static (List<Line> Lines, int Dropped) History(List<Turn> turns, int room)
    {
        var (output, left, dropped) = (new List<Line>(), room * Past, 0);
        for (var at = turns.Count - 2; at >= 0; at -= 2)
        {
            if (turns[at] is not Turn.Asked asked || turns[at + 1] is not Turn.Said said)
            {
                // 合并过的，一问一答可能错开了，挪一格再对。
                at++;
                continue;
            }
            // 没问过模型的、一个字没答的，不用带。
            if (said.From is null || said.Text.Trim().Length == 0) continue;
            // 用过工具的那几轮只带最后说的，翻到的不再带一遍。
            var whole = said.Rounds is [{ Calls.Count: 0, Follows: false } only] && said.End is EndKind.Done or EndKind.Long ? only : null;
            Line[] both = [new Line.Asked(Told(asked)), new Line.Said(said.From, said.Text, [], whole?.Content?.DeepClone().AsArray(), whole?.Keep?.DeepClone().AsObject())];
            var size = both.Sum(Size);
            if (dropped > 0 || size > left)
            {
                dropped++;
                continue;
            }
            left -= size;
            output.InsertRange(0, both);
        }
        return (output, dropped);
    }

    /// <summary>说一轮，要用工具就去用，用完接着说，直到说完。</summary>
    private async Task Talk(Route route, List<Line> lines, Butler? butler, CancellationToken cancel, bool follows = false)
    {
        var (system, tools, hasPaused, rounds) = (System(butler is not null), butler is null ? null : Shared.Tools, false, 0);
        while (true)
        {
            var (start, pot) = (Last, new Pot());
            var isJoined = follows;
            Round Made(Pot.Scoop now) => new(now.Text, now.Thinking) { Follows = isJoined };
            await pot.Fill(assistant.Outlet.Say(route, new Speech(system, [.. lines], tools), cancel), now => Put(start with { Rounds = [.. start.Rounds, Made(now)], Seconds = start.Seconds + now.Seconds }), cancel);
            var end = pot.End;
            var round = Made(pot.Now) with { Content = end.Content, Keep = end.Keep, Calls = [.. pot.Calls] };
            var said = Last with
            {
                Rounds = [.. start.Rounds, round], End = end.Kind is EndKind.Pause ? EndKind.Done : end.Kind, Why = end.Kind is EndKind.Failed or EndKind.Cut ? end.Message : null,
                In = start.In + (pot.Usage?.In ?? 0), Out = start.Out + (pot.Usage?.Out ?? 0),
            };
            Put(said);
            if (end.Kind == EndKind.Pause && !hasPaused)
            {
                // 原样接着发一次，它会从停的地方往下说。
                (hasPaused, follows) = (true, true);
                lines.Add(new Line.Said(route.Speaker, round.Text, [], end.Content));
                continue;
            }
            if (end.Kind != EndKind.Tool) return;
            if (butler is null)
            {
                Put(said with { End = EndKind.Done });
                return;
            }
            if (++rounds == MostRounds)
            {
                Put(said with { End = EndKind.Long, Why = $"翻了 {MostRounds} 次，先停在这里" });
                return;
            }
            lines.Add(new Line.Said(route.Speaker, round.Text, round.Calls, end.Content, end.Keep));
            var results = new List<CallResult>();
            foreach (var call in round.Calls)
            {
                cancel.ThrowIfCancellationRequested();
                var deed = await Task.Run(() => butler.Run(call.Name, call.Input, cancel), cancel);
                results.Add(new CallResult(call.Id, deed.Text, deed.IsError));
                Doing = deed.Step;
                round = round with { Results = [.. round.Results, new Round.Result(call.Id, deed.Text.Text, deed.IsError)], Steps = [.. round.Steps, deed.Step] };
                Put(said = said with { Rounds = [.. start.Rounds, round], Changes = [.. butler.Proposals] });
            }
            lines.Add(new Line.Found(results));
            follows = false;
        }
    }

    // 提议的改动

    /// <summary>这几处定下来了：改好了，或者不要。</summary>
    internal void Settle(Guid turn, IEnumerable<Guid> changes, bool isDone)
    {
        if (turns.Find(it => it.Id == turn) is not Turn.Said said) return;
        var settled = new Dictionary<Guid, bool>(said.Settled);
        foreach (var one in changes) settled[one] = isDone;
        Put(said with { Settled = settled });
        _ = Save();
    }

    /// <summary>撤销了，又成了没定的。</summary>
    internal void Unsettle(Guid turn, IEnumerable<Guid> changes)
    {
        if (turns.Find(it => it.Id == turn) is not Turn.Said said) return;
        var settled = new Dictionary<Guid, bool>(said.Settled);
        foreach (var one in changes) settled.Remove(one);
        Put(said with { Settled = settled });
        _ = Save();
    }

    // 存成一篇

    /// <summary>整个对话写成 Markdown。编号换成指到那一篇的链接。</summary>
    public string Written
    {
        get
        {
            var output = new System.Text.StringBuilder($"# {Name}\n");
            foreach (var turn in turns)
            {
                if (turn is Turn.Asked asked) output.Append($"\n## {asked.Text.Trim().ReplaceLineEndings(" ")}\n");
                else if (turn is Turn.Said said && said.Text.Trim().Length > 0) output.Append($"\n{Plain(said).Trim()}\n");
            }
            return output.ToString();
        }
    }

    /// <summary>一条回答拿出去用的样子。</summary>
    public string Plain(Turn.Said said) => Citing.Plain(said.Text, Numbers, Linked);

    /// <summary>从屏幕上选出来的一段，拿出去用的样子。</summary>
    public string Plain(string shown) => Citing.Back(shown, Linked);

    private string Linked(int number) => CiteOf(number) is { } cite ? $" [[{Path.GetFileNameWithoutExtension(cite.Path)}]]" : "";
}
