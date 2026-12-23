using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>编辑器要靠文本框做的几件事。位置都和原文对得上。</summary>
public interface ISurface
{
    Span Selection { get; }

    /// <summary>整篇换掉。</summary>
    void Renew(string text, Sheet sheet, PageStyle page, Span select);

    /// <summary>改文字，从后往前排好的。</summary>
    void Rewrite(IReadOnlyList<TextEdit> edits, Span select);

    /// <summary>这几行换了样子，文字没动。</summary>
    void Dress(IReadOnlyCollection<int> rows);

    /// <summary>翻到这里，看得见。</summary>
    void Show(Span range);
}

/// <summary>一篇正开着的文档。文字以 <see cref="Draft"/> 为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。只在界面线程上用。</summary>
public sealed class Editor
{
    private readonly record struct Saved(string Text, string Version);

    private readonly Action deafen;
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly IRuler ruler;
    private ISurface? surface;
    /// <summary>纸还没铺好就要翻到这里。</summary>
    private Span? waiting;

    /// <summary>磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。</summary>
    private Saved saved;
    private CancellationTokenSource? saving, outlining;
    private bool isClosed;

    /// <summary>屏幕上涂的是哪一次，那时光标在哪里。</summary>
    private int ticket;
    private Span openAt = Nowhere;

    public AppModel Model { get; }
    public DocId Doc { get; }
    public DocCard Card { get; private set; }
    public Draft Draft { get; }
    public Sheet Sheet { get; } = new();
    public Pictures Pictures { get; }
    public PageStyle Page { get; private set; }
    public IReadOnlyList<Heading> Headings { get; private set; } = [];
    public int Count { get; private set; }

    /// <summary>光标前面打了 <c>[[</c>，后面跟着写了什么。</summary>
    public string? Linking { get; private set; }

    /// <summary>正在写，光标在这里。</summary>
    public bool IsWriting { get; private set; }

    /// <summary>输入法里还有没定下来的字，这时候不许换掉屏幕上的字。</summary>
    public bool IsComposing { get; set; }

    /// <summary>能不能撤销、正在连哪一篇、大纲，这些变了。</summary>
    public event Action? Changed;

    public Editor(AppModel model, OpenedDoc opened, PageStyle page, IRuler ruler)
    {
        (Model, Card, Page, this.ruler) = (model, opened.Card, page, ruler);
        Doc = opened.Card.Id;
        Draft = new Draft(opened.Text);
        Count = opened.Card.Words;
        saved = new Saved(opened.Text, opened.Version);
        Pictures = new Pictures(model.Library, opened.Card, () => Page.Width);
        Pictures.Arrived += FitPicture;
        deafen = model.Listen(Doc, () => _ = CatchUp());
        Outline();
    }

    public void Attach(ISurface now)
    {
        surface = now;
        Redo();
        if (waiting is not { } range) return;
        waiting = null;
        Reveal(range);
    }

    /// <summary>改了名字、挪了地方。</summary>
    public void Note(DocCard card) => Card = card;

    /// <summary>关掉之前把最后几个字存好。</summary>
    public async Task Close()
    {
        if (isClosed) return;
        isClosed = true;
        surface = null;
        IsComposing = false;
        deafen();
        saving?.Cancel();
        outlining?.Cancel();
        await Save();
        // 没存成的留着原样，下次打开还认得。
        if (saved.Text == Draft.Text) await Model.Tidy(Card.Id);
    }

    private Styler Styler => new(Page, ruler, Pictures.Of);

    // 从头摆好

    private void Redo()
    {
        if (surface is null) return;
        var (text, select) = (Draft.Text, surface.Selection);
        select = new Span(Math.Min(select.Start, text.Length), Math.Min(select.End, text.Length));
        var paint = Draft.Paint(0, IsWriting ? select : null);
        ticket = paint.Ticket;
        Sheet.Renew(text);
        openAt = IsWriting ? select : Nowhere;
        Styler.Lay(paint.Lines, Sheet, text, openAt);
        surface.Renew(text, Sheet, Page, select);
    }

    /// <summary>窗口宽窄、主题变了，整篇重排。</summary>
    public void Use(PageStyle page)
    {
        if (page == Page) return;
        Page = page;
        Redo();
    }

    /// <summary>刚打的字到哪里为止，和正在写的那个 <c>[[</c> 在哪里。</summary>
    private int typedAt = -1, linkAt = -1;

    /// <summary>不在写的时候，哪一行都不用露出原文。</summary>
    private static readonly Span Nowhere = Span.At(-1);

    // 屏幕上改了什么

    /// <summary>屏幕上现在是 <paramref name="now"/> 这些字，和原文比一比，把变了的那一段记下来。</summary>
    public void Heard(string now)
    {
        var old = Draft.Text;
        if (now == old) return;
        var most = Math.Min(old.Length, now.Length);
        var head = old.AsSpan().CommonPrefixLength(now);
        // 连着几个一样的字，中间插一个，从前面数和从后面数都行；照光标来，撤销的时候停得对。
        if (surface is { } paper && now.Length > old.Length) head = Math.Min(head, Math.Max(0, paper.Selection.Start - (now.Length - old.Length)));
        var tail = 0;
        while (tail < most - head && old[old.Length - 1 - tail] == now[now.Length - 1 - tail]) tail++;
        // 一个字拆成两半的（表情、生僻字），要整个换。
        if (head > 0 && char.IsHighSurrogate(old[head - 1])) head--;
        if (tail > 0 && char.IsLowSurrogate(old[old.Length - tail])) tail--;
        var (range, with) = (new Span(head, old.Length - tail), now[head..(now.Length - tail)]);
        Draft.Edit(range, with);
        Sheet.Edit(range, with.Length, now);
        typedAt = range.Start + with.Length;
        openAt = Moved(openAt, new TextEdit(range, with));
        Repaint();
        ScheduleSave();
    }

    public void SelectionChanged() => Repaint();

    public void Write(bool isWriting)
    {
        if (isWriting == IsWriting) return;
        IsWriting = isWriting;
        Repaint();
        Changed?.Invoke();
        if (!isWriting) _ = Save();
    }

    // 让屏幕改什么

    /// <summary>回车、退格、加粗这一类。返回假就照系统平常的来。<paramref name="place"/> 说的是别处而不是光标那里。</summary>
    public bool Press(TextKey key, int? place = null)
    {
        if (surface is null || Draft.Press(key, place is { } at ? Span.At(at) : surface.Selection) is not { } change) return false;
        Apply(place is null ? change : change with { Select = null });
        ScheduleSave();
        return true;
    }

    /// <summary>勾上，或者去掉勾。光标留在原来的地方。</summary>
    public void Check(int place) => Press(TextKey.Check, place);

    /// <summary>粘贴、拖进来的字。</summary>
    public void Insert(string words)
    {
        if (surface is null) return;
        var (range, clean) = (surface.Selection, words.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
        Draft.Edit(range, clean);
        Apply(new TextChange([new TextEdit(range, clean)], Span.At(range.Start + clean.Length)));
        ScheduleSave();
    }

    public void Undo() => Step(Draft.Undo());

    public void RedoStep() => Step(Draft.Redo());

    private void Step(TextChange? change)
    {
        if (change is null) return;
        Apply(change);
        if (change.Select is { } select) surface?.Show(select);
        ScheduleSave();
    }

    /// <summary>放回旧版本。</summary>
    public void Replace(string text)
    {
        if (Draft.Replace(text) is not { } change) return;
        Apply(change);
        ScheduleSave();
    }

    /// <summary>把正打着的 <c>[[…</c> 换成连到这一篇的链接。</summary>
    public void Link(DocCard card)
    {
        if (surface is null || Linking is not { } words) return;
        var end = surface.Selection.Start;
        var rest = string.CompareOrdinal(Draft.Text, end, "]]", 0, 2) == 0 ? 2 : 0;
        var edit = new TextEdit(new Span(end - words.Length, end + rest), Path.GetFileNameWithoutExtension(card.File) + "]]");
        Draft.Edit(edit.Range, edit.Text);
        Apply(new TextChange([edit], Span.At(edit.Range.Start + edit.Text.Length)));
        ScheduleSave();
    }

    /// <summary>翻到这个标题。</summary>
    public void Reveal(string? anchor)
    {
        if (anchor is not null && Links.Heading(anchor, Headings) is { } at) Reveal(Span.At(Headings[at].Range.Start));
    }

    /// <summary>翻到这一处，光标也过去。</summary>
    public void Reveal(Span range)
    {
        if (surface is null)
        {
            waiting = range;
            return;
        }
        var most = Draft.Text.Length;
        var here = new Span(Math.Min(range.Start, most), Math.Min(range.End, most));
        surface.Rewrite([], Span.At(here.Start));
        surface.Show(here);
    }

    private void Apply(TextChange change)
    {
        // 没说选中哪里，光标就跟着原来的字走。
        var select = change.Select ?? change.Edits.Aggregate(surface?.Selection ?? default, Follow);
        var text = Draft.Text;
        if (change.Edits.Count == 1) Sheet.Edit(change.Edits[0].Range, change.Edits[0].Text.Length, text);
        else if (change.Edits.Count > 1) ticket = 0;
        surface?.Rewrite(change.Edits, select);
        openAt = change.Edits.Aggregate(openAt, Moved);
        // 几处一起改的不多见，样子从头理一遍，不一处处对。
        if (ticket == 0) Sheet.Renew(text);
        if (change.Select is { IsEmpty: true } caret) typedAt = caret.Start;
        Repaint();
    }

    /// <summary>前面的字多了少了，选区跟着挪；选中的字被换掉了，就停在换过的后面。</summary>
    private static Span Follow(Span span, TextEdit edit)
    {
        var (start, end) = (edit.Range.Start, edit.Range.End);
        int Move(int place) => place <= start ? place : place >= end ? place + edit.Text.Length - (end - start) : start + edit.Text.Length;
        return new Span(Move(span.Start), Math.Max(Move(span.Start), Move(span.End)));
    }

    /// <summary>这一处原来的字，改过以后到了哪里。</summary>
    private static Span Moved(Span old, TextEdit edit)
    {
        int Move(int place) => place >= edit.Range.End ? place + edit.Text.Length - edit.Range.Length : Math.Min(place, edit.Range.Start + edit.Text.Length);
        return new Span(Move(old.Start), Move(old.End));
    }

    /// <summary>光标两头在哪几行，放不下的表格里这几行露着原文。</summary>
    private HashSet<int> Opened(Span caret) => caret.Start < 0 ? [] : [Sheet.At(caret.Start), Sheet.At(caret.End)];

    // 涂

    private void Repaint()
    {
        if (surface is null || IsComposing) return;
        var (text, select) = (Draft.Text, surface.Selection);
        // 只看不写的时候，记号全收着。
        var paint = Draft.Paint(ticket, IsWriting ? select : null);
        ticket = paint.Ticket;
        var (styler, caret) = (Styler, IsWriting ? select : Nowhere);
        var changed = styler.Lay(paint.Lines, Sheet, text, caret);
        var (last, now) = (Opened(openAt), Opened(caret));
        if (!last.SetEquals(now)) foreach (var row in last.Union(now)) styler.Reopen(Sheet.Rows[row].Start, Sheet, text, caret, changed);
        openAt = caret;
        if (changed.Count > 0) surface.Dress(changed);
        NoteLinking(text, select);
    }

    private void FitPicture(string target)
    {
        if (surface is null) return;
        var changed = Styler.Fit(target, Sheet);
        if (changed.Count > 0) surface.Dress(changed);
    }

    /// <summary>刚打的字才问要连哪一篇；光标路过写好的链接、在代码里写 <c>[[</c>，都不问。</summary>
    private void NoteLinking(string text, Span select)
    {
        var open = select.IsEmpty && IsWriting && Sheet.Rows[Sheet.At(select.Start)].Look.Block is not (Block.Code or Block.Credential or Block.Front) ? Opened(text, select.Start) : -1;
        if (select.Start != typedAt && open != linkAt) open = -1;
        linkAt = open;
        var now = open < 0 ? null : text[(open + 2)..select.Start];
        if (now == Linking) return;
        Linking = now;
        Changed?.Invoke();
    }

    /// <summary>光标前面还没收尾的 <c>[[</c> 在哪里。</summary>
    private static int Opened(string text, int end)
    {
        if (end < 2) return -1;
        var open = text.LastIndexOf("[[", end - 1, Math.Min(end, 42), StringComparison.Ordinal);
        return open >= 0 && open + 2 <= end && text.AsSpan(open + 2, end - open - 2).IndexOfAny("\n]|") < 0 ? open : -1;
    }

    // 图和手写

    /// <summary>图改过了，重新取一遍。</summary>
    public void RefreshPictures()
    {
        Pictures.Forget();
        Redo();
    }

    /// <summary>先把文件放好，再在光标那里写上一行。附件放在这一篇旁边，引用照相对路径写，换别的软件打开也看得到。</summary>
    public async Task<string> Attach(byte[] data, string name, string folder)
    {
        var path = await Model.Library.Attach(data, name, Card.Folder.Length == 0 ? folder : $"{Card.Folder}/{folder}", Card.Place);
        Press(TextKey.Insert(Links.Picture(path, Card.Path)));
        return path;
    }

    // 存

    private async void ScheduleSave()
    {
        Changed?.Invoke();
        Outline();
        saving?.Cancel();
        var mine = saving = new CancellationTokenSource();
        try
        {
            await Task.Delay(800, mine.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        // 存到一半不许被下一次打字取消。
        await Save();
    }

    /// <summary>一次只存一份，存的时候又写了字就接着再存。</summary>
    public async Task Save()
    {
        await writing.WaitAsync();
        try
        {
            await Model.Attempt(async () =>
            {
                while (Draft.Text != saved.Text)
                {
                    var text = Draft.Text;
                    switch (await Model.Library.Save(Doc, text, saved.Version))
                    {
                        case SaveResult.Written written:
                            saved = new Saved(text, written.Version);
                            break;
                        // 正打着拼音，这时候把字换了，输入法就乱了。
                        case SaveResult.ChangedOnDisk when IsComposing:
                            return;
                        case SaveResult.ChangedOnDisk disk:
                            await TakeIn(disk.Text, disk.Version);
                            break;
                    }
                }
            });
        }
        finally
        {
            writing.Release();
        }
        if (!isClosed && IsComposing && Draft.Text != saved.Text) ScheduleSave();
    }

    /// <summary>别处改过这一篇，并进来。</summary>
    private async Task CatchUp()
    {
        Pictures.Forget();
        while (IsComposing) await Task.Delay(300);
        await writing.WaitAsync();
        try
        {
            if (isClosed) return;
            await Model.Attempt(async () =>
            {
                var fresh = await Model.Library.Open(Doc);
                Card = fresh.Card;
                if (fresh.Version != saved.Version) await TakeIn(fresh.Text, fresh.Version);
            });
        }
        finally
        {
            writing.Release();
        }
        ScheduleSave();
    }

    /// <summary>两边改的合成一份。合不到一起，我写的留在这里，别处的另存一份，两份都在。</summary>
    private async Task TakeIn(string theirs, string version)
    {
        if (Merge.Text(saved.Text, Draft.Text, theirs) is { } merged)
        {
            saved = new Saved(theirs, version);
            if (Draft.Replace(merged) is { } change) Apply(change);
            return;
        }
        await Model.Library.SetAside(Doc, theirs);
        saved = new Saved(theirs, version);
    }

    private async void Outline()
    {
        outlining?.Cancel();
        var mine = outlining = new CancellationTokenSource();
        try
        {
            await Task.Delay(300, mine.Token);
            var text = Draft.Text;
            var (found, words) = await Task.Run(() => (Analysis.Analyze(text).Headings, text.Count(it => !char.IsWhiteSpace(it) && !char.IsLowSurrogate(it))), mine.Token);
            if (mine.IsCancellationRequested) return;
            (Headings, Count) = (found, words);
            Changed?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
    }
}
