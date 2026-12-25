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

    /// <summary>上一问一答再长也要留着，可以多占一点。</summary>
    private const double Nearest = 0.8;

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

    /// <summary>最近这一次是人按停的。</summary>
    public bool IsStopped { get; private set; }

    /// <summary>自己翻笔记的，这会儿在做哪一步。</summary>
    public string? Doing { get; private set; }

    /// <summary>已经删掉了，看着它的窗口换一个新的。</summary>
    public bool IsGone { get; private set; }

    /// <summary>没存进去，为什么。空的是都存好了。</summary>
    public string? Unsaved { get; private set; }

    /// <summary>没存进去的不要了，走的时候不再问。又说了一句就不算。</summary>
    public bool IsGivenUp { get; private set; }

    public void GiveUp() => IsGivenUp = true;

    internal Conversation(Assistant assistant, ILibrary library, ChatFile? file = null)
    {
        (this.assistant, this.library, Id, Name) = (assistant, library, file?.Id ?? Guid.NewGuid(), file?.Name ?? Unnamed);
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

    /// <summary>最近这一次一个字也没有发，一问一答都是原来的样子。</summary>
    public bool IsUnsent { get; private set; }

    /// <summary>重来还没出字的时候，存的还是旧的那句。</summary>
    internal ChatFile File => new(Id, Name, made, changed) { IsNamed = isNamed, Reads = reads, Turns = IsRunning && former is var (asked, old) && IsBlank(Last) ? [.. turns[..^2], asked, old] : [.. turns] };

    private readonly SemaphoreSlim saving = new(1, 1);

    /// <summary>在后台写。别处也写过的合进来。没存进去的写在 <see cref="Unsaved"/>，再叫一次就是再试。</summary>
    public async Task Save()
    {
        if (turns.Count == 0 || IsGone) return;
        await saving.WaitAsync();
        try
        {
            var file = File;
            var kept = await Task.Run(() => assistant.Chats.Save(file));
            Tell(null);
            if (kept is null) IsGone = true;
            // 写的时候没有人动过，才换成合好的。
            else if (kept.Turns.Count > file.Turns.Count && turns.SequenceEqual(file.Turns) && !IsRunning)
            {
                former = null;
                turns.Clear();
                turns.AddRange(kept.Turns);
                Name = kept.Name;
                Changed?.Invoke();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Trouble)
        {
            // 话还在屏幕上，说一声，能再试。
            var why = Trouble.Of(error, "这次对话").Message;
            Tell(why.Contains("没存进去") ? why : $"没存进去，{why}");
        }
        finally
        {
            saving.Release();
        }

        void Tell(string? why)
        {
            if (why == Unsaved) return;
            Unsaved = why;
            Changed?.Invoke();
        }
    }

    // 问

    /// <summary>问一句。答完了、停下了、没成，都在 <see cref="Turns"/> 里，不抛。</summary>
    /// <param name="texts">整篇给它看的，洗之前的。</param>
    /// <exception cref="Unsent">带着的不在了，没有发，也没有多出这一问。</exception>
    internal Task Ask(Route route, int room, string words, IReadOnlyList<Carry> with, IReadOnlyList<Shown> texts)
    {
        if (IsRunning || IsGone) return Task.CompletedTask;
        var (asked, old) = (new Turn.Asked(Guid.NewGuid(), DateTimeOffset.Now, words) { With = with, IsRaw = true }, turns.ToList());
        (IsGivenUp, former) = (false, null);
        turns.AddRange([asked, new Turn.Said(Guid.NewGuid(), Later(asked.At), route.Speaker)]);
        if (!isNamed && turns.Count == 2) Name = Titled(words);
        return Work(route, room, asked, old, null, _ => Task.FromResult(texts), () =>
        {
            turns.RemoveRange(turns.Count - 2, 2);
            if (!isNamed && turns.Count == 0) Name = Unnamed;
        });
    }

    private Seeking Seek(CancellationToken cancel) => (question, most, scope) => assistant.Sensing.Ask(library, question, most, scope, cancel);

    /// <summary>重来的时候旧的一问一答，新的出了字才真的换掉。</summary>
    private (Turn.Asked Asked, Turn.Said Said)? former;

    private static bool IsBlank(Turn.Said said) => said.Text.Trim().Length == 0 && said.Changes.Count == 0;

    /// <summary>重来的一个字都没有，旧的放回去。自己按停的就和没重来过一样，没成的说一声为什么。</summary>
    private void PutBack()
    {
        if (former is not var (asked, old)) return;
        former = null;
        if (!IsBlank(Last) || IsBlank(old)) return;
        if (Last is { End: EndKind.Long, CanGoOn: true })
        {
            // 还没出字，可是翻了好几轮的，留着给人接着说。旧的那句也还在前面，接着问别的、关了应用都丢不了。
            var again = (Turn.Asked)turns[^2] with { Id = Guid.NewGuid(), At = Later(old.At) };
            var said = Last with { At = Later(again.At) };
            turns.RemoveRange(turns.Count - 2, 2);
            turns.AddRange([asked, old, again, said]);
            return;
        }
        var (end, why) = (Last.End, Last.Why);
        turns[^2] = asked;
        turns[^1] = end == EndKind.Stopped ? old : old with { End = end is EndKind.Done or EndKind.Long ? EndKind.Failed : end, Why = why ?? (end == EndKind.Done ? "这次什么也没说" : null) };
    }

    /// <summary>最后那一问再问一遍，新的出了字就把原来的回答换掉。带着的照当时的。</summary>
    /// <param name="read">带着的那几样，洗之前的。当时没备好的、现在带不上了的才要。</param>
    /// <exception cref="Unsent">当时带着的不在了、没有记下来，没有发，原来的一问一答没有动。</exception>
    internal Task Again(Route route, int room, Fetching read) => Resume(route, room, read, isGoingOn: false);

    /// <summary>太长断了的，接着往下说。</summary>
    internal Task GoOn(Route route, int room, Fetching read) => Resume(route, room, read, isGoingOn: true);

    private Task Resume(Route route, int room, Fetching read, bool isGoingOn)
    {
        if (IsRunning || IsGone || turns.Count < 2 || turns[^2] is not Turn.Asked asked || turns[^1] is not Turn.Said said) return Task.CompletedTask;
        isGoingOn &= said.CanGoOn;
        if (!isGoingOn) former = (asked, said);
        turns[^1] = isGoingOn ? said with { End = EndKind.Done, Why = null } : new Turn.Said(Guid.NewGuid(), Later(asked.At), route.Speaker);
        return Work(route, room, asked, turns[..^2], isGoingOn ? said : null, read, () => (turns[^2], turns[^1], former) = (asked, said, null));
    }

    /// <summary>一问一答已经摆上了：备齐，问，收尾。</summary>
    /// <param name="old">前面说过的。</param>
    /// <param name="half">接着说的，是说到一半的那一句。</param>
    /// <param name="undo">没有发的，恢复成没问过的样子。</param>
    private async Task Work(Route route, int room, Turn.Asked asked, List<Turn> old, Turn.Said? half, Fetching read, Action undo)
    {
        var mine = work = new CancellationTokenSource();
        var (unsent, before) = ((Unsent?)null, changed);
        (IsStopped, IsUnsent, changed) = (false, false, DateTimeOffset.Now);
        try
        {
            assistant.Hold(this);
            Changed?.Invoke();
            await Answer(route, room, asked, old, half, read, mine.Token);
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            Put(Last with { End = EndKind.Stopped });
        }
        catch (Unsent why)
        {
            undo();
            (work, Doing, IsUnsent, changed, unsent) = (null, null, true, before, why);
            Changed?.Invoke();
        }
        catch (Exception error)
        {
            Put(Last with { End = EndKind.Failed, Why = error is Trouble ? error.Message : $"没做成：{error.Message}" });
        }
        if (unsent is not null) throw unsent;
        IsStopped = Last.End == EndKind.Stopped;
        PutBack();
        (work, Doing, changed) = (null, null, DateTimeOffset.Now);
        Changed?.Invoke();
        _ = Save();
        if (turns[^2] is Turn.Asked { IsRaw: true } raw) _ = Wash(raw, room);
    }

    private async Task Answer(Route route, int room, Turn.Asked asked, List<Turn> old, Turn.Said? half, Fetching read, CancellationToken cancel)
    {
        // 不知道当时能翻哪里的，不能让它翻整个库：重来的不发，接着说的不给工具。
        if (reads && half is null && asked.IsUntold) throw Unsent.Untold();
        var isSeeking = reads && !asked.IsUntold;
        // 越说越长，都在后台备。人按了停就不等它洗完。
        var ((past, dropped, bare), gone) = await Task.Run(() => (History(old, room), Gone()), cancel).WaitAsync(cancel);
        // 当时让它自己翻的没有先找，现在不翻了就要找。
        var isUnsought = !isSeeking && half is null && asked.Cites.Count == 0 && asked.Carried.Any(one => one.IsSought);
        if (asked.IsRaw || isUnsought || !Leaning(asked).All(name => Has(name, past)) || asked is { Seen: null, IsUntold: true, Given.Length: 0 })
        {
            if (asked.IsUntold) throw Unsent.Untold();
            var texts = await read(asked.Carried).WaitAsync(cancel);
            // 说到一半的那几轮也占地方。
            Put(asked = await Task.Run(() => Filled(asked, old, past, texts, room - gone.Sum(Size), isSeeking || !asked.IsRaw && !isUnsought, cancel), cancel).WaitAsync(cancel));
        }
        var (lines, rest, lost) = await Task.Run(() =>
        {
            List<Line> all = [.. past, new Line.Asked(Told(asked)), .. gone];
            return (all, room - all.Sum(Size), bare.Count(one => !IsBack(one, asked, past)));
        }, cancel).WaitAsync(cancel);
        var reach = isSeeking ? await Gathered.ReachOf(library, asked.Carried).WaitAsync(cancel) : null;
        Put(Last with { Dropped = dropped, Bared = lost });
        _ = Save();
        if (asked.Given.Length == 0 && !isSeeking && half is null && asked.Carried.Any(one => one.IsSought))
        {
            // 一段都没找到，直说，不发。
            Put(Last with { From = null, Rounds = [new Round("笔记里没有写过这个。", "")] });
            return;
        }
        var butler = isSeeking ? new Butler(library, Math.Max(0, rest), scope: reach, seek: Seek(cancel), home: asked.Carried.FirstOrDefault(one => one.Kind == CarryKind.Folder)?.Place) : null;
        if (butler is not null && half is not null) await butler.Recall(Last.Waiting);
        await Talk(route, lines, butler, cancel, half is not null && lines[^1] is Line.Asked);

        // 说到一半的那几轮。换了模型、这次又不许翻的，不带用工具的记录：带了就要有工具单子，有的模型看见单子整句都不收。
        List<Line> Gone() => half is null ? [] : isSeeking || half.From == route.Speaker ? Carried(half) : Flat(half);
    }

    /// <summary>靠前面给过的是哪几篇，前面的还在才行。头一版没有记，照带着的里面这一问没给的算。</summary>
    private static IReadOnlyList<string> Leaning(Turn.Asked asked) =>
        asked.Seen ?? [.. asked.Carried.Where(one => one.Kind == CarryKind.Doc).Select(one => one.Path).OfType<string>().Where(path => !asked.Given.Contains(Gathered.Head(path), StringComparison.Ordinal))];

    /// <summary>要给它看的备齐，记在这一问上。已经备过的只补前面带不上了的。</summary>
    private async Task<Turn.Asked> Filled(Turn.Asked asked, List<Turn> old, List<Line> past, IReadOnlyList<Shown> texts, int room, bool isSeeking, CancellationToken cancel)
    {
        var (before, first) = (old.OfType<Turn.Asked>().LastOrDefault()?.Text, old.OfType<Turn.Asked>().SelectMany(it => it.Cites).Select(it => it.Number).DefaultIfEmpty().Max() + 1);
        var (fresh, seen) = (new List<Shown>(), new List<string>());
        foreach (var one in texts)
        {
            cancel.ThrowIfCancellationRequested();
            if (asked.IsRaw ? one.IsChosen || !IsSame(one) : !one.IsChosen && !Has(one.Name, [.. past, new Line.Asked(Told(asked))])) fresh.Add(one);
            else if (Has(one.Name, past)) seen.Add(one.Name);
        }
        var ready = await Gathered.Of(library, Seek(cancel), asked.Text, before, fresh, asked.Carried, room - past.Sum(Size) - Budget.Size(Told(asked)), first, isSeeking, cancel).ConfigureAwait(false);
        return asked with
        {
            IsRaw = false, Seen = seen, With = ready.Chosen is var (sent, less) ? [.. asked.With!.Select(one => one.Kind == CarryKind.Chosen ? one with { Sent = sent, Left = less } : one)] : asked.With,
            Given = string.Join("\n\n", ((string[])[ready.Given.Text, asked.Given]).Where(it => it.Length > 0)), Cites = [.. asked.Cites, .. ready.Cites],
            Left = asked.Left + ready.Left, Hidden = asked.Hidden + ready.Hidden + (asked.IsRaw ? Cleaned.Of(asked.Text).Count : 0),
        };

        // 前面给过、一个字没变的不再给一遍。长得一次给不完的不用比，也就不用整个洗一遍。
        bool IsSame(Shown one) => Has(one.Name, past) && one.Range.Length <= Gathered.Most(room) && Cleaned.Of(one.Text, one.Range).Text is var text && past.Exists(line => line is Line.Asked it && it.Text.Text.Contains(text, StringComparison.Ordinal));
    }

    /// <summary>这几句里给过这一篇。</summary>
    private static bool Has(string name, List<Line> lines) => lines.Exists(line => line is Line.Asked it && it.Text.Text.Contains(Gathered.Head(name), StringComparison.Ordinal));

    /// <summary>前面只带了问答的一问，附着的正文这次是不是又给了。</summary>
    private static bool IsBack(Turn.Asked bare, Turn.Asked now, List<Line> past) =>
        now.Given.Contains(bare.Given, StringComparison.Ordinal) || past.Exists(line => line is Line.Asked it && it.Text.Text.Contains(bare.Given, StringComparison.Ordinal))
        || !bare.IsUntold && bare.Carried.All(one => one.Kind == CarryKind.Doc ? now.Carried.Any(it => it.Kind == one.Kind && it.Doc == one.Doc) : one.Sent is { Length: > 0 } sent && now.Given.Contains(sent, StringComparison.Ordinal));

    /// <summary>没备好就停下的，选中的字补洗一份存着，不然关了再开就不知道说的是哪一段了。</summary>
    private async Task Wash(Turn.Asked raw, int room)
    {
        if (raw.With is null) return;
        var with = await Task.Run(() => raw.With.Select(one => Gathered.Washed(one, room)).ToList());
        if (with.SequenceEqual(raw.With) || turns.Find(turn => turn.Id == raw.Id) is not Turn.Asked { IsRaw: true } now) return;
        Put(now with { With = with });
        await Save();
    }

    /// <summary>做完的那几轮连翻到的一起带着；说到一半的，请它从断的地方接上。</summary>
    private static List<Line> Carried(Turn.Said said)
    {
        var (lines, words) = (new List<Line>(), "");
        foreach (var round in said.Rounds)
        {
            if (!round.IsDone)
            {
                words = round.Follows || words.Length == 0 ? words + round.Text : $"{words}\n\n{round.Text}";
                continue;
            }
            Join();
            lines.Add(new Line.Said(said.From, round.Text, round.Calls, round.Content?.DeepClone().AsArray(), round.Keep?.DeepClone().AsObject()));
            lines.Add(new Line.Found([.. round.Results.Select(one => new CallResult(one.Id, Cleaned.Of(one.Text), one.IsError))]));
        }
        Join();
        return lines;

        void Join()
        {
            if (words.Trim().Length > 0) lines.AddRange([new Line.Said(said.From, words, []), new Line.Asked(Onward)]);
            words = "";
        }
    }

    /// <summary>说到一半的那一句，不带用工具的记录：翻到的当成附带的笔记给它。</summary>
    private static List<Line> Flat(Turn.Said said)
    {
        var found = said.Rounds.Where(round => round.IsDone).SelectMany(round => round.Results).Where(one => !one.IsError).Select(one => Cleaned.Of(one.Text)).ToList();
        List<Line> lines = found.Count > 0 ? [new Line.Asked(Cleaned.Of("下面是刚才从我的笔记里翻到的，照它们接着回答。\n\n") + Cleaned.Join("\n\n", found))] : [];
        if (said.Text.Trim().Length > 0) lines.AddRange([new Line.Said(said.From, said.Text, []), new Line.Asked(Onward)]);
        return lines;
    }

    private static readonly Cleaned Onward = Cleaned.Of("接着上面断掉的地方往下说，不要重复说过的，也不要开场白。");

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

    /// <summary>排在问的后面，合并的时候先后才不会乱。</summary>
    private static DateTimeOffset Later(DateTimeOffset asked) => DateTimeOffset.Now is var now && now > asked ? now : asked.AddTicks(1);

    private static string Titled(string words)
    {
        var line = words.Trim().Split('\n')[0].Trim();
        var all = Graphemes.Split(line);
        return all.Count > 24 ? string.Concat(all.Take(24)) + "…" : line.Length > 0 ? line : Unnamed;
    }

    private const string Unnamed = "新的对话";

    // 说

    private static Cleaned System(bool isSeeking) => Cleaned.Of($"{Shared.TaskSystem}今天是 {DateTimeOffset.Now.Precise().Split(' ')[0]}。" + (isSeeking ? "\n" + Shared.ToolSystem : ""));

    /// <summary>带着的放前面，问的放后面。</summary>
    private static Cleaned Told(Turn.Asked asked) => asked.Given.Length == 0 ? Cleaned.Of(asked.Text) : Cleaned.Of($"下面是我的笔记，回答的时候照它们来。\n\n{asked.Given}\n\n———\n\n{asked.Text}");

    private static int Size(Line line) => line switch
    {
        Line.Asked it => Budget.Size(it.Text),
        Line.Said it => Budget.Size(it.Text) + it.Calls.Sum(call => Budget.Size(call.Input.ToJsonString())) + (it.Content is { } whole ? Budget.Size(whole.ToJsonString()) / 2 : 0),
        Line.Found it => it.Results.Sum(one => Budget.Size(one.Text)),
        _ => 0,
    };

    /// <summary>
    /// 前面说过的，从近到远，放得下几句放几句，返回没带上的有几句、哪几句没带附着的正文。先放问答，还有地方才带上正文：
    /// 正文这次能再给，问过什么、答过什么丢了，“第二点”就不知道说的是什么。
    /// </summary>
    private static (List<Line> Lines, int Dropped, List<Turn.Asked> Bare) History(List<Turn> turns, int room)
    {
        var (pairs, left, dropped) = (new List<(Turn.Asked Asked, Line[] Bare, Line[] Whole)>(), room * Past, 0);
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
            Line[] bare = [new Line.Asked(Cleaned.Of(asked.Text)), new Line.Said(said.From, said.Text, [])];
            var size = bare.Sum(Size);
            if (dropped > 0 || size > (pairs.Count == 0 ? room * Nearest : left))
            {
                dropped++;
                continue;
            }
            left -= size;
            pairs.Add((asked, bare, both));
        }
        var (output, bares) = (new List<Line>(), new List<Turn.Asked>());
        foreach (var (asked, bare, both) in pairs)
        {
            var more = both.Sum(Size) - bare.Sum(Size);
            var fits = more <= left;
            if (fits) left -= more;
            else bares.Add(asked);
            output.InsertRange(0, fits ? both : bare);
        }
        return (output, dropped, bares);
    }

    /// <summary>说一轮，要用工具就去用，用完接着说，直到说完。</summary>
    private async Task Talk(Route route, List<Line> lines, Butler? butler, CancellationToken cancel, bool follows = false)
    {
        // 前面翻过的，不带工具单子对面不认。
        var tools = butler is null && !lines.Exists(line => line is Line.Found) ? null : Shared.Tools;
        var (system, kept, isOwn, hasPaused, rounds) = (System(butler is not null), Last.Changes, Last.From == route.Speaker, false, 0);
        while (true)
        {
            var (start, pot) = (Last, new Pot());
            var isJoined = follows;
            Round Made(Pot.Scoop now) => new(now.Text, now.Thinking) { Follows = isJoined };
            await pot.Fill(assistant.Outlet.Say(route, new Speech(system, [.. lines], tools, IsMute: butler is null && tools is not null), cancel), now => Put(Last with { Rounds = [.. start.Rounds, Made(now)], Seconds = start.Seconds + now.Seconds }), cancel);
            var end = pot.End;
            // 换了模型接着说的，原样那一份只有它自己认得，不记在原来那个名下。
            var round = Made(pot.Now) with { Content = isOwn ? end.Content : null, Keep = isOwn ? end.Keep : null, Calls = [.. pot.Calls] };
            var said = Last with
            {
                Rounds = [.. start.Rounds, round], End = end.Kind is EndKind.Pause ? EndKind.Long : end.Kind, Why = end.Kind switch { EndKind.Failed or EndKind.Cut => end.Message, EndKind.Pause => "没说完，停在这里", _ => null },
                In = start.In + (pot.Usage?.In ?? 0), Out = start.Out + (pot.Usage?.Out ?? 0),
            };
            Put(said);
            if (end.Kind == EndKind.Pause && !hasPaused && (round.Text.Length > 0 || end.Content is not null))
            {
                // 原样接着发一次，它会从停的地方往下说。
                (hasPaused, follows) = (true, true);
                lines.Add(new Line.Said(route.Speaker, round.Text, [], end.Content));
                continue;
            }
            if (end.Kind != EndKind.Tool) return;
            if (butler is null)
            {
                // 说好了不许用还要用的，这一句没说完。
                Put(said with { End = EndKind.Long, Why = "没说完，停在这里" });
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
                Put(Last with { Rounds = [.. start.Rounds, round], Changes = [.. kept, .. butler.Proposals], Hidden = Last.Hidden + deed.Text.Count });
            }
            // 最后一轮翻到的也留着，接着说的时候不用重翻。
            if (++rounds == MostRounds)
            {
                Put(Last with { End = EndKind.Long, Why = $"翻了 {MostRounds} 次，先停在这里" });
                return;
            }
            lines.Add(new Line.Found(results));
            follows = false;
        }
    }

    // 提议的改动

    /// <summary>正往笔记里写、正撤回来的几处。几个窗口认的是同一份，点两遍也只写一遍。</summary>
    private readonly HashSet<Guid> taken = [];

    public bool IsTaken(Guid change) => taken.Contains(change);

    /// <summary>占住还没人动的几处。用完要 <see cref="Free"/>。</summary>
    internal List<Guid> Take(IEnumerable<Guid> changes)
    {
        var mine = changes.Where(taken.Add).ToList();
        if (mine.Count > 0) Changed?.Invoke();
        return mine;
    }

    internal void Free(IReadOnlyList<Guid> mine)
    {
        taken.ExceptWith(mine);
        if (mine.Count > 0) Changed?.Invoke();
    }

    /// <summary>
    /// 写之前先把“正在写”记到盘上，写到一半应用没了，重开以后也不会再写一遍。返回记下来没有，没记下来的不能写。
    /// </summary>
    internal async Task<bool> Mark(Guid turn, IReadOnlyList<Guid> mine)
    {
        if (SaidOf(turn) is not { } said) return false;
        Put(said with { Writing = [.. said.Writing.Union(mine)] });
        await Save();
        return Unsaved is null;
    }

    /// <summary>写完了、没写成，都不再是正在写。</summary>
    internal void Unmark(Guid turn, IReadOnlyList<Guid> mine)
    {
        if (SaidOf(turn) is not { } said || !said.Writing.Intersect(mine).Any()) return;
        Put(said with { Writing = [.. said.Writing.Except(mine)] });
        _ = Save();
    }

    /// <summary>这一句现在的样子。界面手上的可能是上一刻的。</summary>
    internal Turn.Said? SaidOf(Guid turn) => turns.Find(it => it.Id == turn) as Turn.Said;

    /// <summary>这几处定下来了：改好了，或者不要。</summary>
    internal void Settle(Guid turn, IEnumerable<Guid> changes, bool isDone)
    {
        if (turns.Find(it => it.Id == turn) is not Turn.Said said) return;
        var settled = new Dictionary<Guid, bool>(said.Settled);
        foreach (var one in changes) settled[one] = isDone;
        Put(said with { Settled = settled, Writing = [.. said.Writing.Except(settled.Keys)] });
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
