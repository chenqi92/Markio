namespace Markio.Chat;

/// <summary>
/// 字面不一样、意思相近的也找得到。每一段让模型算成一串数存在本机，问的时候和字面的分数合着排。
/// 打开就是答应把整个库发给那一家，所以默认关着，打开前要问。只在界面线程上用，重活在后台。
/// </summary>
public sealed class Sensing
{
    /// <summary>一段最多给这么多，长的后面多半是同一件事。</summary>
    private const int MostSize = 1_500;

    /// <summary>一次最多几段、一共多少。</summary>
    private const int MostParts = 32, MostBatch = 12_000;

    /// <summary>连着这么多段都不肯，就不是哪一段的事了。</summary>
    private const int MostRefused = 3;

    /// <summary>问的时候最多等它这么久，等不到就照字面的来。</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>改完歇一会儿再算，正写着的一段不用改一个字算一次。</summary>
    internal TimeSpan Calm { get; set; } = TimeSpan.FromSeconds(20);

    private readonly Assistant assistant;
    private readonly Vectors vectors;
    private readonly string file;
    private ILibrary? library;
    private CancellationTokenSource? work;
    private Task running = Task.CompletedTask;
    private bool isDue, isWaiting;
    private int done, total;

    internal Sensing(Assistant assistant, string home)
    {
        this.assistant = assistant;
        file = Path.Combine(home, "vectors.db");
        vectors = new Vectors(file);
    }

    /// <summary>算到哪里了、停了、出错了。</summary>
    public event Action? Changed;

    public bool IsOn => assistant.Setup.Senses is not null;
    public bool IsRunning => work is not null;

    /// <summary>算好的、一共的段数。</summary>
    public (int Done, int Total) Progress => (Volatile.Read(ref done), Volatile.Read(ref total));

    /// <summary>停在半路的原因。</summary>
    public string? Fault { get; private set; }

    /// <summary>断网、对面忙，过一会儿自己会好。密钥、余额、换过地址的要等人来管。</summary>
    private bool isPassing;

    /// <summary>人按了停。记着的，重开以后也不自己接着传。</summary>
    public bool IsPaused => assistant.Setup.SensesPaused;

    private void Hold(bool isPaused)
    {
        if (IsPaused != isPaused) assistant.Setup = assistant.Setup with { SensesPaused = isPaused };
    }

    // 开、停、清

    /// <summary>库好了：上次开着的接着算没算完的。</summary>
    public void Begin(ILibrary shelves)
    {
        if (library is not null) return;
        library = shelves;
        var home = SynchronizationContext.Current;
        shelves.Happened += what =>
        {
            if (what is LibraryEvent.Docs && home is not null) home.Post(_ => _ = Soon(), null);
        };
        _ = IsPaused ? Tally(shelves) : Go();
    }

    /// <summary>停着的，数一遍算到了哪里，设置里说得出。什么都不发。</summary>
    private async Task Tally(ILibrary shelves)
    {
        if (assistant.Setup.Senses is not { } pick) return;
        try
        {
            var key = KeyOf(await assistant.Route(pick));
            var now = await Task.Run(async () => (await shelves.Parts().ConfigureAwait(false)).Select(mark => mark.Hash).ToHashSet());
            var left = File.Exists(file) ? await Task.Run(() => vectors.Lacks(key, now)) : now.Count;
            if (IsRunning || !IsPaused) return;
            (done, total) = (now.Count - left, now.Count);
            Changed?.Invoke();
        }
        catch (Exception error) when (error is Trouble or DatabaseFailure or IOException)
        {
            // 数不出来的，接着算的时候会说为什么。
        }
    }

    /// <summary>网又通了、切回来了：上次断在半路的自己接上，不等人再写什么。</summary>
    public void Resume()
    {
        if (IsOn && !IsPaused && !IsRunning && Fault is not null && isPassing) _ = Go();
    }

    /// <summary>用这个模型算。</summary>
    /// <param name="route">人刚答应把整个库发到这里。以后换了地址，要重新答应一次。</param>
    public Task Use(Pick pick, Route route)
    {
        // 换了模型，照旧的算出来的都用不上，别再花钱算下去。
        if (assistant.Setup.Senses is { } old && (old.Provider, old.Id) != (pick.Provider, pick.Id)) work?.Cancel();
        assistant.Setup = assistant.Setup with { Senses = pick, SensesAt = route.Door, SensesPaused = false };
        return Go();
    }

    /// <summary>停在这里，算好的留着。</summary>
    public void Pause()
    {
        Hold(true);
        work?.Cancel();
        Changed?.Invoke();
    }

    public Task Restart()
    {
        Hold(false);
        return Go();
    }

    /// <summary>关掉了：正算着的也停。算好的留着，再打开用同一个模型的不用重来。</summary>
    internal void Halt()
    {
        work?.Cancel();
        (Fault, isPassing) = (null, false);
        Changed?.Invoke();
    }

    /// <summary>不要了：关掉，算好的也都删掉。</summary>
    public async Task Clear()
    {
        assistant.Setup = assistant.Setup with { Senses = null, SensesAt = null, SensesPaused = false };
        await Leave();
        await Task.Run(vectors.Clear);
        (done, total, Fault) = (0, 0, null);
        Changed?.Invoke();
    }

    internal async Task Leave()
    {
        work?.Cancel();
        await running;
        await Task.Run(vectors.Dispose);
    }

    /// <summary>有什么改了。过一会儿一起算。</summary>
    private async Task Soon()
    {
        if (!IsOn || IsPaused || isWaiting) return;
        isWaiting = true;
        await Task.Delay(Calm);
        isWaiting = false;
        if (IsOn && !IsPaused) await Go();
    }

    private Task Go()
    {
        if (library is null || !IsOn) return Task.CompletedTask;
        if (IsRunning)
        {
            // 正算着的这一趟停下来以后再来一趟，换了模型的、又改了的都赶得上。
            isDue = true;
            return running;
        }
        return running = Work(library);
    }

    private async Task Work(ILibrary shelves)
    {
        do
        {
            isDue = false;
            var mine = work = new CancellationTokenSource();
            (Fault, isPassing) = (null, false);
            Changed?.Invoke();
            try
            {
                var pick = assistant.Setup.Senses!;
                var route = await assistant.Route(pick);
                mine.Token.ThrowIfCancellationRequested();
                // 答应的是那个地址，换了地址的要重新打开一次。聊天答应过的不算。
                if (route.Door != assistant.Setup.SensesAt) throw new Trouble(TroubleCode.Other, "地址换过了，要重新打开一次");
                var filling = Task.Run(() => Fill(shelves, route, mine.Token), CancellationToken.None);
                for (var last = Progress; !filling.IsCompleted;)
                {
                    await Task.WhenAny(filling, Task.Delay(300));
                    if (last == Progress) continue;
                    last = Progress;
                    Changed?.Invoke();
                }
                await filling;
            }
            catch (OperationCanceledException) when (mine.IsCancellationRequested)
            {
                // 人停的。
            }
            catch (Exception error)
            {
                (Fault, isPassing) = (error is Trouble ? error.Message : $"没做成：{error.Message}", error is Trouble { Code: TroubleCode.Busy });
            }
            finally
            {
                work = null;
                mine.Dispose();
                Changed?.Invoke();
            }
        } while (isDue && IsOn && !IsPaused);
    }

    /// <summary>算这些数的是谁，段落是照什么样子发的。</summary>
    private static string KeyOf(Route route) => $"1 {route.Provider.Id} {route.Base} {route.Model}";

    private async Task Fill(ILibrary shelves, Route route, CancellationToken cancel)
    {
        var marks = await shelves.Parts().ConfigureAwait(false);
        vectors.Belong(KeyOf(route));
        var missing = vectors.Missing([.. marks.Select(mark => mark.Hash)]);
        // 新写的先算，一样的段落只算一次。
        var left = new Queue<PartMark>(marks.Where(mark => missing.Contains(mark.Hash)).OrderByDescending(mark => mark.Key).DistinctBy(mark => mark.Hash));
        var whole = marks.Select(mark => mark.Hash).Distinct().Count();
        (total, done) = (whole, whole - left.Count);
        var most = MostParts;
        // 单独一段也不肯的。这一趟里有别的算成了，才知道是它的事，不是账户的事。
        var (refused, isAble) = (new List<long>(), false);
        while (left.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var parts = await shelves.Parts([.. left.Take(most).Select(mark => mark.Key)]).ConfigureAwait(false);
            // 刚被改掉的那几段不在了，下一趟再说。
            var (batch, size) = (new List<(long Hash, Cleaned Words)>(), 0);
            var isWhole = true;
            foreach (var part in parts)
            {
                var words = Budget.Fit(Cleaned.Of($"{part.Title}{(part.Section.Length > 0 ? $" › {part.Section}" : "")}\n") + Cleaned.Stored(part.Text, part.Sent), MostSize).Kept;
                if (batch.Count > 0 && size + Budget.Size(words) > MostBatch)
                {
                    isWhole = false;
                    break;
                }
                size += Budget.Size(words);
                batch.Add((part.Hash, words));
            }
            if (batch.Count > 0)
            {
                try
                {
                    var made = await assistant.Outlet.Vectors(route, batch.ConvertAll(one => one.Words), cancel).ConfigureAwait(false);
                    vectors.Put([.. batch.Select((one, at) => (one.Hash, made[at])), .. refused.Select(hash => (hash, Array.Empty<float>()))]);
                    refused.Clear();
                    isAble = true;
                }
                catch (Outlet.TooMany wrong)
                {
                    // 各家一次收几段不一样，嫌多就少给一点。一段也不肯的，跳过它。
                    if (batch.Count > 1)
                    {
                        most = Math.Max(1, batch.Count / 2);
                        continue;
                    }
                    // 头一段就不肯，是它不会算这个，不是这一段有什么不对。
                    if (vectors.IsBlank) throw new Trouble(TroubleCode.BadServer, "它不会算这个，换一个模型" + (wrong.More is { } more ? $"：{more}" : ""));
                    refused.Add(batch[0].Hash);
                    if (refused.Count == MostRefused) throw new Trouble(TroubleCode.BadServer, wrong.Message);
                }
            }
            for (var taken = isWhole ? Math.Min(most, left.Count) : batch.Count; taken > 0; taken--) left.Dequeue();
            Volatile.Write(ref done, whole - left.Count - refused.Count);
        }
        if (!isAble || refused.Count == 0) return;
        // 不肯的排在最后，后面没有别的了，前面算成的也算数。
        vectors.Put([.. refused.Select(hash => (hash, Array.Empty<float>()))]);
        Volatile.Write(ref done, whole);
    }

    // 问

    /// <summary>找能回答这句话的几段。没开、连不上、太慢，就只照字面的来。</summary>
    internal async Task<Sought> Ask(ILibrary shelves, string question, int most, Scope? scope, CancellationToken cancel) =>
        await shelves.Ask(question, most, scope, await Near(question, cancel).ConfigureAwait(false)).ConfigureAwait(false);

    private async Task<IReadOnlyDictionary<long, double>?> Near(string question, CancellationToken cancel)
    {
        if (assistant.Setup.Senses is not { } pick || question.Trim().Length == 0 || !File.Exists(file)) return null;
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        clock.CancelAfter(Patience);
        try
        {
            var route = await assistant.Route(pick).ConfigureAwait(false);
            if (route.Door != assistant.Setup.SensesAt) return null;
            var vector = await assistant.Outlet.Vectors(route, [Cleaned.Of(question)], clock.Token, isPatient: false).ConfigureAwait(false);
            // 等回话的时候关掉了、清掉了，或者换了模型：旧的一串数没法比。
            if (assistant.Setup.Senses != pick) return null;
            return await Task.Run(() => vectors.Near(KeyOf(route), vector[0], 60), cancel).ConfigureAwait(false);
        }
        catch (Exception error) when (error is Trouble or Outlet.TooMany or DatabaseFailure or IOException || error is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            return null;
        }
    }
}
