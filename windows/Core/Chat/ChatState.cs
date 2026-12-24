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
    private readonly Dictionary<Guid, (ReplaceReport Report, IReadOnlyList<Guid> Changes)> reports = [];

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
    public async Task Keep(Guid id)
    {
        if (await Assistant.Open(id, model.Library) is { } one) await Keep(one);
    }

    /// <summary>存成一篇笔记，打开它。</summary>
    public Task Keep(Conversation one) => model.Attempt(async () => await Made(one.Name, one.Written));

    /// <summary>一条回答存成新的一篇。</summary>
    public Task Keep(Turn.Said said) => model.Attempt(async () =>
    {
        var words = Now.Plain(said).Trim();
        await Made(Reading.Opener(words) is { Length: > 0 } name ? name : Now.Name, words + "\n");
    });

    private async Task Made(string name, string text)
    {
        if (model.Writable.FirstOrDefault() is not { } place) throw new Trouble(TroubleCode.Other, "没有能写的来源，先添加一个文件夹");
        // 正看着的那一处写得了，就放在那里。
        var here = model.Doc is { } id && model.Known(id) is { IsLoose: false } card && model.CanWrite(card.Place) ? card : null;
        var made = await model.Library.Create(here?.Place ?? place.Id, here?.Folder ?? "", name, text);
        await model.Refresh();
        model.Show(made.Id);
    }

    /// <summary>放到正开着的那一篇的光标处。</summary>
    public bool Insert(Turn.Said said) => model.EditorOf(model.Doc) is { IsLocked: false } editor && editor.Swap(editor.Selected, Now.Plain(said).Trim());

    public bool CanInsert => model.EditorOf(model.Doc) is { IsLocked: false };

    // 带着什么

    /// <summary>
    /// 带着的几样。平常是正看着的那一篇；停在书架上没有哪一篇，就是整个库。
    /// </summary>
    public IReadOnlyList<Carry> With
    {
        get
        {
            var here = model.Doc is { } id && model.Known(id) is { } card && FileNode.KindOf(card.File) != FileKind.Picture ? new Carry(CarryKind.Here, card.Name, card.Place, card.Path, card.Id) : null;
            List<Carry> all = [.. with.Where(one => one.Kind != CarryKind.Doc || one.Doc != here?.Doc)];
            if (!isBare && here is not null) all.Insert(0, here);
            else if (!isBare && all.Count == 0) all.Add(new Carry(CarryKind.All, "整个库"));
            return all;
        }
    }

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
        with.RemoveAll(old => old == one);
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
        var (own, carried) = (Now, With);
        if (await Ready() is not { } route) return false;
        // 找的、翻的是存进去的，手上写到一半的先存好。
        if (own.Reads || carried.Any(one => one.IsSought)) await model.SaveAll(TimeSpan.FromSeconds(3));
        var texts = await Texts(carried);
        with.RemoveAll(one => one.Kind == CarryKind.Chosen);
        var work = own.Ask(route, Room, words.Trim(), [.. carried.Select(Settled)], texts);
        Changed?.Invoke();
        await work;
        return true;

        // 记下来的是那时候的哪一篇，不是以后正看着的那一篇。
        static Carry Settled(Carry one) => one.Kind == CarryKind.Here ? one with { Kind = CarryKind.Doc } : one;
    }

    private async Task<IReadOnlyList<(string Name, string Text, Span Range)>> Texts(IReadOnlyList<Carry> carried)
    {
        var all = new List<(string, string, Span)>();
        var seen = new HashSet<DocId>();
        // 选中的最要紧，先放。
        foreach (var one in carried.OrderBy(one => one.Kind != CarryKind.Chosen))
        {
            if (one is { Kind: CarryKind.Chosen, Whole: { } whole }) all.Add(($"{one.Path} 里选中的", whole, one.Range));
            else if (one.Kind is CarryKind.Here or CarryKind.Doc && one.Doc is { } id) await Add(id);
            else if (one.Kind == CarryKind.Tabs) foreach (var tab in model.Tabs.List.ToList()) await Add(tab.Id);
        }
        return all;

        async Task Add(DocId id)
        {
            if (!seen.Add(id)) return;
            if (model.Editors.FirstOrDefault(editor => editor.Doc == id && !editor.IsClosed) is { } editor)
            {
                all.Add((editor.Card.Path, editor.Draft.Text, new Span(0, editor.Draft.Length)));
                return;
            }
            try
            {
                var opened = await model.Library.Open(id, isQuiet: true);
                all.Add((opened.Card.Path, opened.Text, new Span(0, opened.Text.Length)));
            }
            catch (Trouble)
            {
                // 已经没了的、打不开的图，跳过去。
            }
        }
    }

    /// <summary>重来一遍。最后那一句的换掉原来的回答；前面的照样再问一次，原来的不动。</summary>
    public async Task Again(Turn.Said said)
    {
        var at = Now.Turns.ToList().FindIndex(turn => turn.Id == said.Id);
        if (at < 1 || Now.IsRunning || Now.Turns[at - 1] is not Turn.Asked asked) return;
        var own = Now;
        if (await Ready() is not { } route) return;
        if (at == own.Turns.Count - 1 && said.From is not null) await own.Again(route, Room);
        else await own.Ask(route, Room, asked.Text, asked.With, await Texts(asked.With));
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
        if (!own.IsRunning && await Ready() is { } route) await own.GoOn(route, Room);
    }

    // 提议的改动

    /// <summary>提议的一处摆出来是什么样：旧字新字对着标，只改了半句的，连着那一整行给人看。</summary>
    public async Task<IReadOnlyList<Contrast.Piece>> Pieces(Proposal one) => pieces.TryGetValue(one.Id, out var ready) ? ready : pieces[one.Id] = await Compared(one);

    /// <summary>写进去以后原来那一行就没了，头一次看到的样子记着。</summary>
    private readonly Dictionary<Guid, IReadOnlyList<Contrast.Piece>> pieces = [];

    private async Task<IReadOnlyList<Contrast.Piece>> Compared(Proposal one)
    {
        if (one.Kind != ProposalKind.Edit) return [new Contrast.Piece(one.New.EvenLines().Trim('\n'), ContrastKind.Fresh)];
        var text = "";
        try
        {
            var id = await model.Library.IdOf(one.Path, one.Place);
            text = model.Editors.FirstOrDefault(editor => editor.Doc == id && !editor.IsClosed)?.Draft.Text ?? (await model.Library.Open(id, isQuiet: true)).Text;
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

    /// <summary>这几处写进去。写了的、没写成的都说出来。</summary>
    public async Task Apply(Turn.Said said, IReadOnlyList<Proposal> changes)
    {
        var own = Now;
        if (await model.Side.Sweep.Apply(changes) is not { } report) return;
        // 整个文件没改成的，里面的几处都没成。
        var missed = report.Skipped.Where(one => one.Proposal is not null).Select(one => one.Proposal!.Value).ToHashSet();
        var broken = report.Skipped.Where(one => one.Proposal is null).Select(one => (one.Place, one.Path)).ToHashSet();
        var done = changes.Where(one => !missed.Contains(one.Id) && !broken.Contains((one.Place, one.Path))).Select(one => one.Id).ToList();
        if (done.Count > 0 && report.CanUndo)
        {
            // 一处一处点的，连成一次才能一起撤。
            var last = reports.GetValueOrDefault(said.Id);
            reports[said.Id] = last.Report is null ? (report, done) : (report.After(last.Report), [.. last.Changes, .. done]);
            own.Settle(said.Id, done, isDone: true);
        }
        if (report.Skipped.Count > 0) model.Say($"{Path.GetFileName(report.Skipped[0].Path)}：{report.Skipped[0].Why}");
        Changed?.Invoke();
    }

    /// <summary>这几处不要。</summary>
    public void Refuse(Turn.Said said, IReadOnlyList<Proposal> changes) => Now.Settle(said.Id, changes.Select(one => one.Id), isDone: false);

    public bool CanUndo(Turn.Said said) => reports.ContainsKey(said.Id);

    /// <summary>这一句里改过的全部改回去。</summary>
    public async Task Undo(Turn.Said said)
    {
        if (!reports.TryGetValue(said.Id, out var last)) return;
        var own = Now;
        if (await model.Side.Sweep.Undo(last.Report) is not { } report) return;
        reports.Remove(said.Id);
        if (report.Skipped.Count > 0) model.Say($"{Path.GetFileName(report.Skipped[0].Path)}：{report.Skipped[0].Why}");
        if (report.Files.Count > 0) own.Unsettle(said.Id, last.Changes);
        Changed?.Invoke();
    }

    // 在一篇里做一件事

    /// <summary>在正开着的那一篇里做这一件，界面拿去摆成一张卡片。没有字可做的返回空。</summary>
    public Errand? Begin(ChatTask job, string? language = null)
    {
        if (model.EditorOf(model.Doc) is not { } editor) return null;
        var made = new Errand(this, editor, job, language);
        if (!made.IsEmpty) return made;
        model.Say(job.On == TaskOn.Selection ? "先选中几个字" : "这一篇还是空的");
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

    /// <summary>去看编号是几的那一段，那一段亮一下。</summary>
    public void Go(int number)
    {
        if (Now.CiteOf(number) is not { } cite) return;
        _ = model.Attempt(async () =>
        {
            // 后来在别处改过名的照编号找，不在了的照位置找。
            var id = model.Known(cite.Doc) is not null ? cite.Doc : await model.Library.IdOf(cite.Path, cite.Place);
            model.Show(id, new Span(cite.Start, cite.End));
        });
    }
}
