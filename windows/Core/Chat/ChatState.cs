using Markio.Text;

namespace Markio.Chat;

/// <summary>一个窗口里的面板：开着没有，看着哪一次对话，带着什么，写到一半的话。只在界面线程上用。</summary>
public sealed class ChatState
{
    public const double Least = 300, Most = 640;

    private readonly AppModel model;
    private readonly List<Carry> with = [];

    /// <summary>不带正看着的那一篇。</summary>
    private bool isBare;

    /// <summary>改过、还能撤的那几次，按哪一句记。关了应用就没有了，旧的一版还在“以前的版本”里。</summary>
    private readonly Dictionary<Guid, ReplaceReport> reports = [];

    public Assistant Assistant { get; }

    /// <summary>正看着的对话。</summary>
    public Conversation Now { get; private set; }

    /// <summary>换了对话、换了带着的、开了关了。对话里说了什么听 <see cref="Conversation.Changed"/>。</summary>
    public event Action? Changed;

    /// <summary>头一次往一个地址发，问人发不发。界面来答。没有界面就是不发。</summary>
    public Func<Route, Task<bool>> Consent { get; set; } = _ => Task.FromResult(false);

    internal ChatState(AppModel model, Assistant assistant, bool isMain)
    {
        (this.model, Assistant, IsShown) = (model, assistant, isMain && assistant.Setup.IsShown);
        Now = assistant.New(model.Library);
        Now.Changed += Look;
        model.Moved += Tell;
    }

    internal void Leave()
    {
        Now.Changed -= Look;
        model.Moved -= Tell;
        foreach (var one in errands.Values.ToList()) Drop(one);
    }

    private void Tell() => Changed?.Invoke();

    /// <summary>看着的这一次在别的窗口里删掉了，换一个新的。</summary>
    private void Look()
    {
        if (Now.IsGone) Start();
    }

    // 开着没有

    public bool IsShown { get; private set; }
    public double Width => Math.Clamp(Assistant.Setup.Width, Least, Most);

    public void Show(bool isShown)
    {
        if (IsShown == isShown) return;
        IsShown = isShown;
        Assistant.Setup = Assistant.Setup with { IsShown = isShown };
        Changed?.Invoke();
    }

    public void Resize(double width)
    {
        Assistant.Setup = Assistant.Setup with { Width = Math.Clamp(width, Least, Most) };
        Changed?.Invoke();
    }

    /// <summary>写到一半的话，换样子、关上面板都还在。</summary>
    public string Words { get; set; } = "";

    // 换对话

    private void Turn(Conversation next)
    {
        if (next == Now) return;
        Now.Changed -= Look;
        Now = next;
        Now.Changed += Look;
        Changed?.Invoke();
    }

    /// <summary>新的对话。带着的回到平常那样。</summary>
    public void Start()
    {
        (isBare, var reads) = (false, Now.Reads);
        with.Clear();
        var next = Assistant.New(model.Library);
        next.Reads = reads;
        Turn(next);
        Changed?.Invoke();
    }

    public async Task Open(Guid id)
    {
        if (await Assistant.Open(id, model.Library) is { } one) Turn(one);
    }

    /// <summary>名单上的一次存成一篇笔记。</summary>
    public async Task<bool> Keep(Guid id) => await Assistant.Open(id, model.Library) is { } one && await Keep(one);

    /// <summary>存成一篇笔记，打开它。返回存成没有。</summary>
    public Task<bool> Keep(Conversation one) => Once(one.Id, () => Made(one.Name, one.Written));

    /// <summary>一条回答存成新的一篇。</summary>
    public Task<bool> Keep(Turn.Said said) => Once(said.Id, () =>
    {
        var words = Now.Plain(said).Trim();
        return Made(Reading.Opener(words) is { Length: > 0 } name ? name : Now.Name, words + "\n");
    });

    /// <summary>正存着的，按哪一句、哪一次记；刚存好的是哪一个。</summary>
    private readonly HashSet<Guid> keeping = [];
    private (Guid What, TimeSpan At)? kept;

    /// <summary>建文件要等一会儿，按钮还亮着。连着点的第二下不再建一篇。</summary>
    private async Task<bool> Once(Guid what, Func<Task> work)
    {
        if (kept is var (last, at) && last == what && Clock() - at < Twice || !keeping.Add(what)) return false;
        try
        {
            if (!await model.Attempt(work)) return false;
            kept = (what, Clock());
            return true;
        }
        finally
        {
            keeping.Remove(what);
        }
    }

    /// <summary>隔这么久再点，才是又要一份。</summary>
    private static readonly TimeSpan Twice = TimeSpan.FromSeconds(1.5);

    /// <summary>现在几点。测试里换成假的。</summary>
    internal Func<TimeSpan> Clock { get; set; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private async Task Made(string name, string text)
    {
        if (model.Writable.FirstOrDefault() is not { } place) throw new Trouble(TroubleCode.Other, "没有能写的来源，先添加一个文件夹");
        // 正看着的那一处写得了，就放在那里。
        var here = model.Doc is { } id && model.Known(id) is { IsLoose: false } card && model.CanWrite(card.Place) ? card : null;
        var made = await model.Library.Create(here?.Place ?? place.Id, here?.Folder ?? "", name, text);
        await model.Refresh();
        model.Show(made.Id);
    }

    /// <summary>放到正开着的那一篇的光标处。选着字的放在它后面，不盖掉。</summary>
    public bool Insert(Turn.Said said)
    {
        if (model.EditorOf(model.Doc) is not { IsLocked: false } editor || Now.Plain(said).Trim() is not { Length: > 0 } words) return false;
        // 刚放过、正文没再动过的，连着点的第二下不算又要一份。
        if (placed is var (turn, doc, state, at) && (turn, doc, state) == (said.Id, editor.Doc, editor.Draft.State) && Clock() - at < Twice) return true;
        var edit = Aim.Insert(editor.Draft.Text, editor.Selected, words, editor.Draft.IsPlain);
        if (editor.Swap(edit.Range, edit.Text) is not { } there) return false;
        placed = (said.Id, editor.Doc, editor.Draft.State, Clock());
        editor.Reveal(there, isAfter: true);
        return true;
    }

    private (Guid Turn, DocId Doc, long State, TimeSpan At)? placed;

    public bool CanInsert => model.EditorOf(model.Doc) is { IsLocked: false };

    // 带着什么

    /// <summary>
    /// 带着的几样。平常是正看着的那一篇；停在书架上没有哪一篇，就是整个库。
    /// </summary>
    public IReadOnlyList<Carry> With
    {
        get
        {
            // 在别处刚删掉的，书架上没有了，手上的字还在，带的还是它。
            var card = model.Doc is { } id ? model.Known(id) ?? model.EditorOf(id)?.Card : null;
            var here = card is not null && FileNode.KindOf(card.File) != FileKind.Picture ? new Carry(CarryKind.Here, card.Name, card.Place, card.Path, card.Id) : null;
            var opened = Opened.Count;
            List<Carry> all = [.. with.Where(one => one.Kind == CarryKind.Tabs ? opened > 0 : one.Kind != CarryKind.Doc || one.Doc != here?.Doc).Select(one => one.Kind == CarryKind.Tabs ? Tabs(opened) : one)];
            if (!isBare && here is not null) all.Insert(0, here);
            else if (!isBare && all.Count == 0 && model.Doc is null) all.Add(new Carry(CarryKind.All, "整个库"));
            return all;
        }
    }

    /// <summary>开着的几篇，图不算。</summary>
    private List<Tab> Opened => [.. model.Tabs.List.Where(tab => FileNode.KindOf(tab.Path) != FileKind.Picture)];

    private static Carry Tabs(int count) => new(CarryKind.Tabs, $"开着的 {count} 篇");

    /// <summary>开着好几篇的，能一起带上。</summary>
    public Carry? Several => Opened.Count is > 1 and var count ? Tabs(count) : null;

    public void Add(Carry one)
    {
        if (one.Kind == CarryKind.Here) isBare = false;
        else
        {
            // 选中的只带一份，换了就换掉；整个库都要了，就不用再说哪个文件夹。
            with.RemoveAll(old => old.Kind == one.Kind && (one.Kind is CarryKind.Chosen or CarryKind.Tabs or CarryKind.All || old == one) || one.Kind == CarryKind.All && old.IsSought);
            with.Add(one);
        }
        Changed?.Invoke();
    }

    public void Drop(Carry one)
    {
        if (one.Kind == CarryKind.Here || one.Kind == CarryKind.All && with.Count == 0) isBare = true;
        with.RemoveAll(old => old == one || one.Kind == CarryKind.Tabs && old.Kind == one.Kind);
        Changed?.Invoke();
    }

    /// <summary>挑哪几篇、哪个文件夹、哪个标签：名字里有这几个字的，在后台找。</summary>
    public async Task<IReadOnlyList<Carry>> Offer(CarryKind kind, string words, int most = 200)
    {
        var (docs, goal) = (model.Docs, words.Trim());
        var places = model.Places.ToDictionary(place => place.Id, place => place.Name);
        var tags = model.Tags;
        return await Task.Run(IReadOnlyList<Carry> () =>
        {
            bool Has(string name) => goal.Length == 0 || name.Contains(goal, StringComparison.CurrentCultureIgnoreCase);
            if (kind == CarryKind.Tag) return [.. tags.Where(tag => Has(tag.Name)).Take(most).Select(tag => new Carry(kind, "#" + tag.Name, Path: tag.Name))];
            if (kind == CarryKind.Doc) return [.. docs.Where(card => card.Original is null && Has(card.Path)).OrderByDescending(card => card.Modified).Take(most).Select(card => new Carry(kind, card.Name, card.Place, card.Path, card.Id))];
            var folders = new HashSet<(PlaceId Place, string Path)>();
            foreach (var card in docs) for (var path = card.Folder; path.Length > 0 && folders.Add((card.Place, path)); path = path.Contains('/') ? path[..path.LastIndexOf('/')] : "") { }
            // 一处来源整个也算。
            if (places.Count > 1) foreach (var place in places.Keys) folders.Add((place, ""));
            return [.. folders.Select(one => new Carry(kind, one.Path.Length > 0 ? one.Path : places.GetValueOrDefault(one.Place, ""), one.Place, one.Path)).Where(one => Has(one.Name)).OrderBy(one => one.Name, Paths.Sorting).Take(most)];
        });
    }

    /// <summary>正看着的那一篇里选中的字。没选就是空的。</summary>
    public Carry? Chosen
    {
        get
        {
            if (model.EditorOf(model.Doc) is not { } editor || editor.Selected is not { IsEmpty: false } range) return null;
            var words = editor.Draft.Words(range);
            return words.Trim().Length == 0 ? null : new Carry(CarryKind.Chosen, $"选中的 {Budget.Count(words)} 字", editor.Card.Place, editor.Card.Path, editor.Doc) { Words = words, Range = range, Whole = editor.Draft.Text };
        }
    }

    // 发

    public int Room => Budget.Room(Assistant.Now?.Context);

    /// <summary>往哪里发，都备好了、也问过人了才给。空的是人不让发，或者还差什么（已经说过了）。</summary>
    internal async Task<Route?> Ready()
    {
        if (await model.Attempt(() => Assistant.Route()) is not { } route) return null;
        if (!Assistant.NeedsAsking(route)) return route;
        if (!await Consent(route)) return null;
        Assistant.Allow(route);
        return route;
    }

    /// <summary>问一句。人没让发，返回假，写好的话留着。</summary>
    public async Task<bool> Send(string words)
    {
        if (words.Trim().Length == 0 || Now.IsRunning) return false;
        // 记下来的是那时候的哪一篇、开着哪几篇，不是以后正看着的。
        IReadOnlyList<Carry> carried = [.. With.Select(one => one.Kind switch
        {
            CarryKind.Here => one with { Kind = CarryKind.Doc },
            CarryKind.Tabs => one with { Among = [.. Opened.Select(tab => new Carry(CarryKind.Doc, model.Known(tab.Id)?.Name ?? tab.Name, tab.Place, tab.Path, tab.Id))] },
            _ => one,
        })];
        var own = Now;
        if (await Ready() is not { } route) return false;
        return await Sent(async () =>
        {
            await Stored(own, carried);
            var texts = await Texts([.. carried.SelectMany(one => one.Among ?? [one])]);
            // 等的时候别的窗口先问了，或者删掉了。
            if (own.IsRunning || own.IsGone) return false;
            var chosen = with.Where(one => one.Kind == CarryKind.Chosen).ToList();
            with.RemoveAll(one => one.Kind == CarryKind.Chosen);
            var work = own.Ask(route, Room, words.Trim(), carried, texts);
            Changed?.Invoke();
            try
            {
                await work;
            }
            catch (Unsent)
            {
                with.AddRange(chosen);
                throw;
            }
            return true;
        });
    }

    /// <summary>带着的不在了、没有记下来，就说一声，不发。</summary>
    private async Task<bool> Sent(Func<Task<bool>> work)
    {
        try
        {
            return await work();
        }
        catch (Unsent why)
        {
            model.Say(why.Message);
            return false;
        }
    }

    /// <summary>找的、翻的是存进去的，手上写到一半的先存好。</summary>
    private Task Stored(Conversation own, IReadOnlyList<Carry> carried) => own.Reads || carried.Any(one => one.IsSought) ? model.SaveAll(TimeSpan.FromSeconds(3)) : Task.CompletedTask;

    /// <exception cref="Unsent">有一样已经不在了。不能悄悄少带一样，模型会编一个答案出来。</exception>
    private async Task<IReadOnlyList<Shown>> Texts(IReadOnlyList<Carry> carried)
    {
        var all = new List<Shown>();
        var seen = new HashSet<DocId>();
        await Gathered.Within(model.Library, carried);
        // 选中的最要紧，先放。
        foreach (var one in carried.OrderBy(one => one.Kind != CarryKind.Chosen))
        {
            if (one is { Kind: CarryKind.Chosen, Whole: { } whole }) all.Add(new($"{one.Path} 里选中的", whole, one.Range, IsChosen: true));
            else if (one is { Kind: CarryKind.Chosen, Sent: { } sent }) all.Add(new($"{one.Path} 里选中的", sent, new Span(0, sent.Length), IsChosen: true, IsWashed: true, one.Left));
            else if (one is { Kind: CarryKind.Doc, Doc: { } id }) await Add(id, one.Name);
        }
        return all;

        async Task Add(DocId id, string name)
        {
            if (!seen.Add(id)) return;
            if (model.Editors.FirstOrDefault(editor => editor.Doc == id && !editor.IsClosed) is { } editor)
            {
                all.Add(new(editor.Card.Path, editor.Draft.Text, new Span(0, editor.Draft.Length)));
                return;
            }
            try
            {
                var opened = await model.Library.Open(id, isQuiet: true);
                all.Add(new(opened.Card.Path, opened.Text, new Span(0, opened.Text.Length)));
            }
            catch (Trouble trouble)
            {
                throw new Unsent(trouble.Code == TroubleCode.NotFound && model.Known(id) is null ? $"带着的“{name}”不在了，没有发" : $"带着的“{name}”打不开，没有发：{trouble.Message}");
            }
        }
    }

    /// <summary>重来一遍。最后那一句的换掉原来的回答；前面的、改动已经写进笔记的，照样再问一次，原来的不动。</summary>
    public async Task Again(Turn.Said said)
    {
        var at = Now.Turns.ToList().FindIndex(turn => turn.Id == said.Id);
        if (at < 1 || Now.IsRunning || Now.Turns[at - 1] is not Turn.Asked asked) return;
        var own = Now;
        if (await Ready() is not { } route) return;
        await Sent(async () =>
        {
            await Stored(own, asked.Carried);
            var isWritten = own.SaidOf(said.Id) is not { } now || now.Writing.Count > 0 || now.Changes.Any(one => own.IsTaken(one.Id) || now.Settled.GetValueOrDefault(one.Id));
            if (at == own.Turns.Count - 1 && said.From is not null && !isWritten) await own.Again(route, Room, Texts);
            else if (asked.IsUntold) throw Unsent.Untold();
            else await own.Ask(route, Room, asked.Text, asked.With!, await Texts(asked.Carried));
            return true;
        });
    }

    /// <summary>笔记里没找到的，不带笔记再问一次。</summary>
    public async Task Bare(Turn.Said said)
    {
        var (own, at) = (Now, Now.Turns.ToList().FindIndex(turn => turn.Id == said.Id));
        if (at < 1 || own.IsRunning || own.Turns[at - 1] is not Turn.Asked asked) return;
        if (await Ready() is { } route) await own.Ask(route, Room, asked.Text, [], []);
    }

    public async Task GoOn()
    {
        var own = Now;
        // 什么都没有的，没有可接着的，就是重来。
        if (own.Turns is [.., Turn.Said { CanGoOn: false } said]) await Again(said);
        else if (!own.IsRunning && own.Turns is [.., Turn.Asked asked, _] && await Ready() is { } route)
        {
            await Sent(async () =>
            {
                await Stored(own, asked.Carried);
                await own.GoOn(route, Room, Texts);
                return true;
            });
        }
    }

    // 提议的改动

    /// <summary>提议的一处摆出来是什么样：旧字新字对着标，只改了半句的，连着那一整行给人看。</summary>
    public async Task<IReadOnlyList<Contrast.Piece>> Pieces(Proposal one) => pieces.TryGetValue(one.Id, out var ready) ? ready : pieces[one.Id] = await Compared(one);

    /// <summary>写进去以后原来那一行就没了，头一次看到的样子记着。</summary>
    private readonly Dictionary<Guid, IReadOnlyList<Contrast.Piece>> pieces = [];

    /// <summary>这一篇现在的样子。开着的照手上的。</summary>
    private async Task<string> TextOf(DocId id) => model.Editors.FirstOrDefault(editor => editor.Doc == id && !editor.IsClosed)?.Draft.Text ?? (await model.Library.Open(id, isQuiet: true)).Text;

    private async Task<IReadOnlyList<Contrast.Piece>> Compared(Proposal one)
    {
        if (one.Kind != ProposalKind.Edit) return [new Contrast.Piece(one.New.EvenLines().Trim('\n'), ContrastKind.Fresh)];
        var text = "";
        try
        {
            var id = await model.Library.IdOf(one.Path, one.Place);
            text = await TextOf(id);
        }
        catch (Trouble)
        {
            // 那一篇不在了，就摆它自己说的那几个字。
        }
        return await Task.Run(() =>
        {
            var at = text.IndexOf(one.Old, StringComparison.Ordinal);
            if (at < 0) return Contrast.Of(one.Old.EvenLines(), one.New.EvenLines());
            var (from, to) = (at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1, at + one.Old.Length);
            if (!one.Old.EndsWith('\n')) to = text.IndexOf('\n', to) is >= 0 and var stop ? stop : text.Length;
            var (head, tail) = (text[from..at], text[(at + one.Old.Length)..to]);
            return Contrast.Of((head + one.Old + tail).EvenLines(), (head + one.New + tail).EvenLines());
        });
    }

    /// <summary>这几处写进去。写了的、没写成的都说出来。一点就占住，再点不会写两遍。</summary>
    public async Task Apply(Turn.Said said, IReadOnlyList<Proposal> changes)
    {
        var own = Now;
        var mine = own.Take(own.SaidOf(said.Id)?.Waiting.Select(one => one.Id).Intersect(changes.Select(one => one.Id)) ?? []);
        if (mine.Count == 0) return;
        writing++;
        var isUnsure = false;
        try
        {
            isUnsure = !await Write(own, said, [.. changes.Where(one => mine.Contains(one.Id))]);
        }
        finally
        {
            if (!isUnsure) own.Unmark(said.Id, mine);
            own.Free(mine);
            writing--;
        }
        Changed?.Invoke();
    }

    /// <summary>正写着、正撤着的有几次。</summary>
    private int writing;
    private bool isLeaving;

    /// <summary>要走了：正写着的写完手上这一篇就停，记下写成了哪几处再走。</summary>
    internal async Task Settled()
    {
        isLeaving = true;
        foreach (var one in errands.Values.ToList()) one.Stop();
        if (model.Side.Sweep.IsWriting) model.Side.Sweep.Stop();
        while (writing > 0) await Task.Delay(20);
    }

    /// <summary>前面点的还在写，排着，不丢掉这一下。</summary>
    private async Task Turned()
    {
        while (model.Side.Sweep.IsWriting) await Task.Delay(20);
    }

    /// <returns>假是半路出了没料到的错，说不准写进去没有。</returns>
    private async Task<bool> Write(Conversation own, Turn.Said said, IReadOnlyList<Proposal> changes)
    {
        if (!await own.Mark(said.Id, [.. changes.Select(one => one.Id)]))
        {
            model.Say($"{own.Unsaved ?? "这次对话已经删了"}，笔记没有动");
            return true;
        }
        await Turned();
        if (isLeaving) return true;
        if (await model.Side.Sweep.Apply(changes) is not { } report) return false;
        // 真写进去的是哪几处，照编号认。同一篇里几处只成了一处的，照位置认就标反了。
        var done = report.Undo.SelectMany(step => step.Proposals).ToList();
        if (done.Count > 0)
        {
            // 一处一处点的，连成一次才能一起撤。
            reports[said.Id] = reports.TryGetValue(said.Id, out var last) ? report.After(last) : report;
            own.Settle(said.Id, done, isDone: true);
        }
        if (report.Skipped.Count > 0) model.Say($"{Path.GetFileName(report.Skipped[0].Path)}：{report.Skipped[0].Why}");
        return true;
    }

    /// <summary>这几处不要。已经定了的、正写着的不算。</summary>
    public void Refuse(Turn.Said said, IReadOnlyList<Proposal> changes)
    {
        var own = Now;
        var left = own.SaidOf(said.Id)?.Waiting.Select(one => one.Id).Intersect(changes.Select(one => one.Id)).Where(one => !own.IsTaken(one)).ToList();
        if (left is { Count: > 0 }) own.Settle(said.Id, left, isDone: false);
    }

    public bool CanUndo(Turn.Said said) => reports.ContainsKey(said.Id);

    /// <summary>这一句里改过的全部改回去。没撤成的还算改了，留着能再试。</summary>
    public async Task Undo(Turn.Said said)
    {
        if (!reports.Remove(said.Id, out var last)) return;
        var (own, left) = (Now, last);
        var mine = own.Take(last.Undo.SelectMany(step => step.Proposals));
        writing++;
        Changed?.Invoke();
        try
        {
            await Turned();
            if (isLeaving || await model.Side.Sweep.Undo(last) is not { } report) return;
            left = last with { Undo = report.Stuck };
            var stuck = report.Stuck.SelectMany(step => step.Proposals).ToHashSet();
            own.Unsettle(said.Id, last.Undo.SelectMany(step => step.Proposals).Where(one => !stuck.Contains(one)));
            if (report.Skipped.Count > 0) model.Say($"{Path.GetFileName(report.Skipped[0].Path)}：{report.Skipped[0].Why}");
        }
        finally
        {
            // 撤的时候又写进去了别的几处，接在一起。
            if (left.CanUndo) reports[said.Id] = reports.TryGetValue(said.Id, out var fresh) ? fresh.After(left) : left;
            own.Free(mine);
            writing--;
            Changed?.Invoke();
        }
    }

    // 在一篇里做一件事

    /// <summary>
    /// 每一篇手上的那张卡片。去看别的一篇、换主题、藏得太久拆掉了那一页，事情都还接着做，回来还在；那一篇关了、删了才一起收掉。
    /// </summary>
    private readonly Dictionary<DocId, Errand> errands = [];

    public Errand? ErrandOf(DocId id) => errands.GetValueOrDefault(id);

    /// <summary>这几篇里写好了还没用上的，关掉就没了，要先问。</summary>
    public IReadOnlyList<Errand> Unused(IEnumerable<DocId> ids) => [.. ids.Select(ErrandOf).OfType<Errand>().Where(one => one.IsUnused)];

    /// <summary>窗口要关了，还有哪几张写好了没用上。</summary>
    public IReadOnlyList<Errand> Unused() => Unused(errands.Keys);

    /// <summary>
    /// 摆出来，这一篇从此不会被下一次单击换掉。手上那张写好了还没用上的，先问 <paramref name="sure"/> 换不换，不换返回假。
    /// </summary>
    public async Task<bool> Take(Errand fresh, Func<Errand, Task<bool>> sure)
    {
        var id = fresh.Editor.Doc;
        if (ErrandOf(id) is { IsUnused: true } old && !await sure(old) || fresh.Editor.IsClosed) return false;
        if (ErrandOf(id) is { } last) Drop(last);
        errands[id] = fresh;
        model.Tabs.Keep(id);
        return true;
    }

    /// <summary>不要了：正写着的停下，卡片收起来。</summary>
    public void Drop(Errand one)
    {
        if (ErrandOf(one.Editor.Doc) == one) errands.Remove(one.Editor.Doc);
        one.Drop();
    }

    /// <summary>刚收起来的又要拿回来。那一篇关了、又摆着别的一张的，拿不回来了。</summary>
    public bool Return(Errand one)
    {
        if (one.Editor.IsClosed || ErrandOf(one.Editor.Doc) is not null) return false;
        errands[one.Editor.Doc] = one;
        one.Return();
        return true;
    }

    /// <summary>这一篇关了、删了。同名再建的是新的一篇，不能接着旧的写。</summary>
    internal void Drop(DocId id)
    {
        if (ErrandOf(id) is { } one) Drop(one);
    }

    /// <summary>在别处删掉的那几篇，手上的也一起收。</summary>
    internal void Sift()
    {
        foreach (var id in errands.Keys.Where(id => model.Known(id) is null).ToList()) Drop(id);
    }

    /// <summary>在正开着的那一篇里做这一件，界面拿去摆成一张卡片。没有字可做的返回空。</summary>
    public Errand? Begin(ChatTask job, string? language = null)
    {
        if (model.EditorOf(model.Doc) is not { } editor) return null;
        var made = new Errand(this, editor, job, language);
        if (!made.IsEmpty) return made;
        // 光标在最前面的，不是这一篇空着。
        model.Say(job.On == TaskOn.Selection ? "先选中几个字" : editor.Draft.Text.Trim().Length > 0 ? "光标前面还没有字" : "这一篇还是空的");
        return null;
    }

    // 跳过去

    /// <summary>回答里写的双链指哪几篇。先照正看着的那一篇认，认不出来的照名字找。</summary>
    public async Task<IReadOnlyList<DocCard>> Follow(string target)
    {
        if (model.Doc is { } id && model.Known(id) is { IsLoose: false } && await model.Library.Follow(target, id) is { Count: > 0 } found) return found;
        var name = Path.GetFileNameWithoutExtension(target.Replace('\\', '/').Split('/')[^1]);
        return [.. model.Docs.Where(card => card.Original is null && (Paths.Same(Path.GetFileNameWithoutExtension(card.File), name) || Paths.Same(card.Name, name)))];
    }

    /// <summary>去看编号是几的那一段，那一段亮一下。那一篇后来改过的，照开头那几个字找它挪到了哪里。</summary>
    public void Go(int number)
    {
        if (Now.CiteOf(number) is not { } cite) return;
        _ = model.Attempt(async () =>
        {
            // 后来在别处改过名的照编号找，不在了的照位置找。
            var id = model.Known(cite.Doc) is not null ? cite.Doc : await model.Library.IdOf(cite.Path, cite.Place);
            var text = await TextOf(id);
            // 老的对话没记开头，只看位置还在不在。
            var at = cite.Opening.Length > 0 ? await Task.Run(() => Citing.Find(cite, text)) : cite.End <= text.Length ? new Span(cite.Start, cite.End) : null;
            model.Show(id, at);
            if (at is null) model.Say("这一段后来改过了");
        });
    }
}
