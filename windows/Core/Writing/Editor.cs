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

    /// <summary>最上面露着的是原文哪一处。换样子时靠它，新的一页翻到同一行。</summary>
    int Top => 0;

    /// <summary>还停在 <see cref="Turn"/> 说好的地方，人没有翻过。这时 <see cref="Top"/> 可能翻不到那么远，不能当真。</summary>
    bool IsPut => false;

    /// <summary>把这一处摆到最上面。</summary>
    void Turn(int top) { }

    /// <summary><paramref name="focus"/> 以外的画淡，空的就都照平常画。</summary>
    void Dim(Span? focus) { }

    /// <summary>这一处所在的行摆到 <see cref="Editor.Steady"/> 那么高。</summary>
    void Center(int place) { }

    /// <summary>标出找到的几处，<paramref name="now"/> 是停在第几处。</summary>
    void Mark(IReadOnlyList<Span> ranges, int? now) { }

    /// <summary>跳到这一处：离得远先跳到差 0.6 屏，再在 0.32 秒内滑到位，停稳后叫 <paramref name="landed"/>。</summary>
    void Jump(Span range, bool isSection, Action? landed = null)
    {
        if (isSection) Turn(range.Start);
        else Show(range);
        landed?.Invoke();
    }

    /// <summary>从别处跳过来的，这一段亮一下，看得见说的是哪里。</summary>
    void Flash(Span range) { }

    /// <summary>一打字、一滚就立刻撤掉高亮和滑动。</summary>
    void ClearFlash() { }
}

/// <summary>一篇正开着的文档。文字以 <see cref="Draft"/> 为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。只在界面线程上用。</summary>
public sealed partial class Editor
{
    private readonly Action deafen;
    private readonly IRuler ruler;
    private ISurface? surface;
    /// <summary>纸还没铺好就要翻到这里。</summary>
    private (Span Range, bool IsSection)? waiting;

    /// <summary>纸撤走了，选着哪里、最上面是哪里先记着，等新的一张来接。</summary>
    private (Span Select, int Top)? left;
    private CancellationTokenSource? outlining;
    private bool isClosed, isFocused, isComposing, wasLocked;

    /// <summary>
    /// 一对换行符被拆开了，怎么补：中间打了字的，<c>\r</c> 挪到字后面；只删了 <c>\n</c>、只删了 <c>\r</c> 的，两行要接上，剩下的那半个也去掉；连着前面的字一起删掉 <c>\r</c> 的，那一行还在，补回来。
    /// </summary>
    private enum Half { Between, NoLine, NoReturn, Short }

    /// <param name="At">剩下的 <c>\r</c> 在哪里。</param>
    /// <param name="After">剩下的 <c>\n</c> 离末尾多远。它前面也许还在打字，照后面数才不会错。</param>
    private (Half How, int At, int After)? torn;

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

    /// <summary>在这一篇里找和换。</summary>
    public Finding Finding { get; }

    /// <summary>文件是什么编码、怎么换行。</summary>
    public Coding Coding { get => root is null ? field : root.Coding; private set; }

    /// <summary>刚打开时有多少字节。</summary>
    private readonly int size;

    /// <summary>正在写，光标在这里。</summary>
    public bool IsWriting => isFocused && !IsLocked;

    /// <summary>来源是只看不改的，写不了。写法、撤销、勾待办、插图这时候都不管用，选字、查找、点链接照常。</summary>
    public bool IsLocked => !Model.CanWrite(Card);

    /// <summary>输入法里还有没定下来的字，这时候不许换掉屏幕上的字，也不存。</summary>
    public bool IsComposing
    {
        get => isComposing;
        set
        {
            if (isComposing == value) return;
            isComposing = value;
            if (!value && !isClosed && !IsSaved) ScheduleSave();
            if (!value && isFitDue) FitDiagrams();
            if (!value && torn is not null) MendSoon();
            if (!value && !isClosed) Titles.Stirred();
        }
    }

    /// <summary>能不能撤销、正在连哪一篇、大纲、存进去没有、锁没锁上，这些变了。</summary>
    public event Action? Changed;

    public Editor(AppModel model, OpenedDoc opened, PageStyle page, IRuler ruler)
    {
        (Model, Card, Page, this.ruler) = (model, opened.Card, page, ruler);
        Doc = opened.Card.Id;
        // 上次没存进去的，接着那时候写。
        var rescue = opened.Rescue;
        var text = rescue?.Text ?? opened.Text;
        (size, Language, Coding) = (System.Text.Encoding.UTF8.GetByteCount(text), LanguageOf(opened.Card), opened.Coding);
        Draft = new Draft(text, isPlain: !opened.Card.IsDoc || size > MostPage, Language);
        brush = Draft.NewBrush();
        Count = opened.Card.Words;
        saved = new Saved(rescue?.Base ?? opened.Text, rescue?.Version ?? opened.Version);
        Finding = new Finding(this);
        titles = new Titling(this, saved.Text);
        var last = model.Tabs.Views.GetValueOrDefault(Doc);
        Restore(last?.View ?? (model.IsDesk || Draft.IsPlain ? model.OpensIn : ViewMode.Page), last);
        IsKept = hasRescue = rescue is not null;
        wasLocked = IsLocked;
        Pictures = new Pictures(model.Library, opened.Card, () => Page.Width, model.IsImageDomainAllowed);
        Pictures.Arrived += FitPicture;
        deafen = model.Listen(Doc, () => _ = model.Attempt(CatchUp));
        model.Changed += Look;
        model.RemoteImagesChanged += ReloadRemotePictures;
        model.Hold(this);
        if (!Draft.IsPlain && size <= Long) Headings = Analysis.Analyze(text).Headings;
        Outline();
        if (rescue is not null) _ = model.Attempt(() => Resume(opened));
    }

    /// <summary>铺到这张纸上。换样子时，旧纸上选着的、翻到的地方也跟过来。</summary>
    public void Attach(ISurface now)
    {
        surface = now;
        var before = left;
        (left, IsLoose) = (null, false);
        Redo(before?.Select);
        if (before is { Top: var topmost }) surface.Turn(top = topmost);
        if (waiting is not { } place) return;
        waiting = null;
        Reveal(place.Range, place.IsSection);
    }

    /// <summary>纸撤走了，等着新的一张来接，见 <see cref="AppModel.Edit"/>。</summary>
    internal bool IsLoose { get; private set; }

    /// <summary>
    /// 换样子：这张纸不要了，这一篇还开着，文字、撤销都在。新的一页用 <see cref="AppModel.Edit"/> 接过去，再 <see cref="Attach(ISurface)"/>。
    /// </summary>
    public void Detach()
    {
        if (isClosed) return;
        Leave();
        IsLoose = true;
        _ = Save();
    }

    private void Leave()
    {
        if (surface is not null || code is not null) KeepPlace();
        if (surface is not null && !IsCoding) left = (surface.Selection, top);
        (surface, code) = (null, null);
        // 旧纸不会再说拼音打完了。
        isComposing = false;
    }

    /// <summary>锁上或者打开了。</summary>
    private void Look()
    {
        if (IsLocked == wasLocked) return;
        wasLocked = !wasLocked;
        Repaint();
        if (!wasLocked && !IsSaved) _ = Save();
        Changed?.Invoke();
    }

    /// <summary>改了名字、挪了地方。</summary>
    public void Note(DocCard card)
    {
        if (card == Card) return;
        (Card, Language) = (card, LanguageOf(card));
        Changed?.Invoke();
    }

    private Maths? maths;

    /// <summary>排过的公式，换了字体才重来。</summary>
    public Maths Maths => maths?.Fits(Page) == true ? maths : maths = new Maths(ruler, Page.Font(Voice.Text), Page.Font(Voice.Mono));

    private Styler Styler => new(Page, ruler, Pictures.Of, Maths, (source, isOpen) => IsGrowing ? DiagramState.Broken.It : Model.Diagrams?.State(source, Page.Skin, Page.Size, isOpen, FitDiagrams) ?? DiagramState.Broken.It);

    // 从头摆好

    /// <param name="chosen">选着哪里。不说就是纸上现在选着的。</param>
    private void Redo(Span? chosen = null)
    {
        if (surface is null) return;
        var (text, select) = (Draft.Text, chosen ?? surface.Selection);
        select = new Span(Math.Min(select.Start, text.Length), Math.Min(select.End, text.Length));
        var paint = Draft.Paint(0, IsWriting ? select : null, brush: brush);
        ticket = paint.Ticket;
        Sheet.Renew(text);
        openAt = IsWriting ? select : Nowhere;
        Styler.Lay(paint.Lines, Sheet, text, openAt);
        surface.Renew(text, Sheet, Page, select);
        // 新的一张纸还不知道哪一段该清楚。
        Focus = null;
        Shade();
    }

    /// <summary>窗口宽窄、主题变了，整篇重排。</summary>
    public void Use(PageStyle page)
    {
        if (page == Page) return;
        Page = page;
        Redo();
    }

    /// <summary>不在写的时候，哪一行都不用露出原文。</summary>
    private static readonly Span Nowhere = Span.At(-1);

    // 屏幕上改了什么

    /// <summary>已经撤走的那张纸后来的动静，不算数。</summary>
    private bool IsOld(ISurface? from) => surface is null || from is not null && from != surface;

    /// <summary>屏幕上现在是 <paramref name="now"/> 这些字，和原文比一比，把变了的那一段记下来。</summary>
    /// <param name="from">哪张纸说的。换过样子以后，旧纸说的不听。</param>
    public void Heard(string now, ISurface? from = null)
    {
        var old = Draft.Text;
        if (now == old || IsOld(from)) return;
        if (IsLocked)
        {
            Redo();
            return;
        }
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
        // 已经拆开的，补好以前打的都算同一步。
        var isHalf = torn is not null;
        torn = Torn(old, range, with) ?? torn;
        Draft.Edit(range, with, isTied: isHalf);
        Sheet.Edit(range, with.Length, now);
        typedAt = range.Start + with.Length;
        openAt = Moved(openAt, new TextEdit(range, with));
        Told([new TextEdit(range, with)], []);
        Repaint();
        Hold();
        Share([new TextEdit(range, with)]);
        ScheduleSave();
        if (torn is not null) MendSoon();
    }

    /// <summary>这一处改动把一对换行符拆成了两半。</summary>
    private static (Half, int At, int After)? Torn(string old, Span range, string with)
    {
        // 光标报得早一步晚一步，头上会多算一个没变的字。
        var same = old.AsSpan(range.Start, range.Length).CommonPrefixLength(with);
        var (from, to, words) = (range.Start + same, range.End, with[same..]);
        var (isAhead, isBehind) = (IsPair(old, from - 1), IsPair(old, to - 1));
        // 拆开的两半又碰到一起了，还是一对。
        if (isAhead && (words is ['\n', ..] || words.Length == 0 && to < old.Length && old[to] == '\n') || isBehind && words is [.., '\r']) return null;
        var (at, rest) = (from - 1, old.Length - to);
        if (isAhead) return (from == to || isBehind ? Half.Between : Half.NoLine, at, rest);
        if (!isBehind || from == to) return null;
        return (words.Length == 0 && to - from == 1 ? Half.NoReturn : Half.Short, at, rest);
    }

    private static bool IsPair(string text, int at) => at >= 0 && at + 1 < text.Length && text[at] == '\r' && text[at + 1] == '\n';

    /// <summary>屏幕正说着字变了，这时候不能回头改它，等它说完。</summary>
    private async void MendSoon()
    {
        await Task.Yield();
        if (!isClosed) Mend();
    }

    /// <summary>拆开的一对换行符补好，不然存的时候会从这里断成两行，或者把接上的两行又断开。拼着字的等拼完。</summary>
    private void Mend()
    {
        if (torn is not var (how, at, rest) || IsComposing) return;
        torn = null;
        var (text, end) = (Draft.Text, Draft.Length - rest);
        var isAt = how is Half.Between or Half.NoLine && at >= 0 && at < text.Length && text[at] == '\r' && !IsPair(text, at);
        var isEnd = how is not Half.NoLine && end >= 0 && end < text.Length && text[end] == '\n' && !IsPair(text, end - 1);
        TextEdit? edit = how switch
        {
            Half.Between when isAt && isEnd && at < end => new TextEdit(new Span(at, end), text[(at + 1)..end] + "\r"),
            Half.NoLine when isAt => new TextEdit(new Span(at, at + 1), ""),
            Half.NoReturn when isEnd => new TextEdit(new Span(end, end + 1), ""),
            Half.Short when isEnd => new TextEdit(Span.At(end), "\r"),
            _ => null,
        };
        if (edit is not { } fix) return;
        int Back(int place) => place > at && place <= end ? place - 1 : place;
        var select = how == Half.Between ? new Span(Back(PageChosen.Start), Back(PageChosen.End)) : Follow(PageChosen, fix);
        // 光标还停在补回来的那半个前面，接着写才在这一行里。
        if (how == Half.Short && PageChosen == Span.At(end)) select = Span.At(end);
        Draft.Edit(fix.Range, fix.Text, isTied: true);
        Apply(new TextChange([fix], select));
    }

    public void SelectionChanged(ISurface? from = null)
    {
        if (IsOld(from)) return;
        Repaint();
        Titles.Stirred();
        Model.Touched();
    }

    /// <summary>改过几处：源码那一面、找到的、折着的、带书签的都跟上。</summary>
    /// <param name="now">改完以后源码那一面的光标，空的就跟着原来的字走。</param>
    private void Told(Values<TextEdit> edits, Values<Span> now)
    {
        if (now.Count > 0) Carets = new Carets(now);
        else if (edits.Count > 0)
        {
            var trail = new Trail(edits.Reverse().ToList());
            top = trail.Place(top);
            Carets = new Carets(Carets.All.Select(it => new Carets.Caret(trail.Place(it.Anchor), trail.Place(it.Head))), Carets.Main);
        }
        Follow(edits);
        surface?.ClearFlash();
        code?.ClearFlash();
        code?.Rewrite(edits.ToList(), Carets);
        Finding.Edited(edits);
    }

    /// <summary>光标进来了、出去了。</summary>
    public void Write(bool isWriting, ISurface? from = null)
    {
        if (isWriting == isFocused || IsOld(from)) return;
        isFocused = isWriting;
        Repaint();
        Changed?.Invoke();
        if (!isWriting) _ = Save();
    }

    // 让屏幕改什么

    /// <summary>回车、退格、加粗这一类。返回假就照系统平常的来。<paramref name="place"/> 说的是别处而不是光标那里。</summary>
    public bool Press(TextKey key, int? place = null)
    {
        if (IsLocked) return false;
        if (Draft.Press(key, place is { } at ? Span.At(at) : Picked) is not { } change) return place is null && key == TextKey.Backspace && EraseBack();
        Apply(place is null ? change : change with { Select = null });
        ScheduleSave();
        return true;
    }

    /// <summary>
    /// 停在一对换行符前面、中间的，往回删的是这一行最后那个字，自己删。照系统的来，中间的删掉的是看不见的半个换行，按了像没按；
    /// 最后是空格的，也分不清删的是空格还是画成空格的 <c>\r</c>。
    /// </summary>
    private bool EraseBack()
    {
        if (IsCoding || Picked is not { IsEmpty: true, Start: > 0 } own || Draft.Words(new Span(own.Start, own.Start + 2)) != "\r\n") return false;
        var near = Draft.Words(new Span(Math.Max(0, own.Start - 64), own.Start));
        var range = new Span(own.Start - near.Length + new Units(near).Before(near.Length), own.Start);
        Draft.Edit(range, "");
        Apply(new TextChange([new TextEdit(range, "")], Span.At(range.Start)));
        ScheduleSave();
        return true;
    }

    /// <summary>勾上，或者去掉勾。光标留在原来的地方。</summary>
    public void Check(int place) => Press(TextKey.Check, place);

    /// <summary>粘贴、拖进来的字。</summary>
    public void Insert(string words)
    {
        if (surface is null || IsLocked) return;
        var (range, clean) = (Draft.Whole(surface.Selection), Lined(words));
        Draft.Edit(range, clean);
        Apply(new TextChange([new TextEdit(range, clean)], Span.At(range.Start + clean.Length)));
        ScheduleSave();
    }

    /// <summary>换行照这一篇的来。写成别的，存盘时还要再改一遍，撤销就要多按一下。</summary>
    private string Lined(string words) => Coding.Newline == Newline.Mixed ? words.EvenLines().Replace("\n", Draft.Newline, StringComparison.Ordinal) : Coding.Unify(words);

    /// <summary>这一段换成别的字，算一步撤销，返回新字在哪里。正拼着字、锁着的时候不换，返回空。</summary>
    public Span? Swap(Span range, string words)
    {
        if (IsLocked || IsAnyComposing || range.Start < 0 || range.End > Draft.Length) return null;
        var edit = new TextEdit(range, Lined(words));
        var change = new TextChange([edit], Span.At(range.Start + edit.Text.Length));
        Draft.Edit(change, [Picked]);
        Apply(change);
        ScheduleSave();
        return new Span(range.Start, range.Start + edit.Text.Length);
    }

    public void Undo() => Step(Draft.Undo);

    public void RedoStep() => Step(Draft.Redo);

    private void Step(Func<TextChange?> go)
    {
        var (isDone, select) = (false, (Span?)null);
        while (!IsLocked && (!isDone || Draft.IsHalfway) && go() is { } change)
        {
            Apply(change, isFresh: false);
            (isDone, select) = (true, change.Select ?? select);
        }
        if (!isDone) return;
        if (select is { } here)
        {
            surface?.Show(here);
            code?.Show(here);
        }
        ScheduleSave();
    }

    /// <summary>放回旧版本。</summary>
    public void Replace(string text)
    {
        if (IsLocked || Draft.Replace(text) is not { } change) return;
        Apply(change);
        ScheduleSave();
    }

    /// <summary>翻到这一节。没有这一节就不动。大纲要过一会儿才有，所以现找。</summary>
    public void Reveal(string? anchor)
    {
        if (string.IsNullOrEmpty(anchor)) return;
        var headings = Analysis.Analyze(Draft.Text).Headings;
        if (Links.Heading(anchor, headings) is { } at) Reveal(Span.At(headings[at].Range.Start), isSection: true);
    }

    /// <summary>从搜索、待办、指到某一节的链接点进来的，翻到那里。返回是不是说过要翻到哪里。纸还没铺好也可以叫，铺好了再翻。</summary>
    public bool Arrive()
    {
        var (place, anchor) = (Model.Place, Model.Anchor);
        (Model.Place, Model.Anchor) = (null, null);
        if (place is { } range) Reveal(range);
        else Reveal(anchor);
        return place is not null || anchor is not null;
    }

    /// <summary>翻到这一处，光标也过去。</summary>
    /// <param name="isSection">去的是一节的开头，摆到最上面，底下整节都看得见；别的看得见就行。</param>
    /// <param name="isAfter">刚放进去的字：光标停在它后面，接着写不会盖掉它。</param>
    public void Reveal(Span range, bool isSection = false, bool isAfter = false)
    {
        var most = Draft.Length;
        var here = new Span(Math.Min(range.Start, most), Math.Min(range.End, most));
        var flash = isAfter ? (Span?)null : FlashRange(here, isSection);
        if (IsCoding && code is not null)
        {
            Carets = Draft.Sound(new Carets([isAfter ? Span.At(here.End) : here]));
            code.Hold(Carets);
            var activeCode = code;
            activeCode.Jump(here, isSection, flash is { IsEmpty: false } lit ? () => activeCode.Flash(lit) : null);
            Settle();
        }
        if (surface is null)
        {
            if (!IsCoding || code is null) waiting = (range, isSection);
            return;
        }
        surface.Rewrite([], Span.At(isAfter ? here.End : here.Start));
        var activeSurface = surface;
        activeSurface.Jump(here, isSection, flash is { IsEmpty: false } pageLit ? () => activeSurface.Flash(pageLit) : null);
    }

    /// <summary>标题和待办亮整行，只有落点没有长度的也亮整行；搜到的具体词只亮那几个字。</summary>
    private Span FlashRange(Span here, bool isSection)
    {
        if (Draft.Length == 0) return default;
        var lineIndex = Draft.Lines.LineAt(Math.Clamp(here.Start, 0, Draft.Length));
        var lineRange = Draft.Lines.Range(lineIndex);
        var lineWords = Draft.Words(lineRange).TrimEnd('\r', '\n');
        var trimmedLine = new Span(lineRange.Start, lineRange.Start + lineWords.Length);
        if (isSection || here.IsEmpty) return trimmedLine;
        var trimmed = lineWords.TrimStart();
        var isHeadingOrTask = trimmed.StartsWith('#')
            || trimmed.StartsWith("- [ ]", StringComparison.Ordinal)
            || trimmed.StartsWith("- [x]", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("* [ ]", StringComparison.Ordinal)
            || trimmed.StartsWith("* [x]", StringComparison.OrdinalIgnoreCase);
        return isHeadingOrTask ? trimmedLine : here;
    }

    /// <param name="isFresh">刚写上去的。撤销、重做回来的不算，不再问要连哪一篇。</param>
    /// <param name="isOwn">这个窗口里改的。别的窗口改的只跟上，光标照原来的字走。</param>
    private void Apply(TextChange change, bool isFresh = true, bool isOwn = true)
    {
        // 别的几边先跟上：这一边排的时候出了错，也不会一边一个样。
        if (isOwn) Share(change.Edits);
        // 没说选中哪里，光标就跟着原来的字走。在源码那一面写的，排好的这一面也只是跟着。
        var select = !IsCoding && change.Select is { } chosen ? chosen : change.Edits.Aggregate(PageChosen, Follow);
        if (left is { } before) left = (select, change.Edits.Aggregate(Span.At(before.Top), Follow).Start);
        Told(change.Edits, IsCoding ? change.Carets : []);
        if (surface is null)
        {
            // 再铺上来的时候从头涂。
            ticket = 0;
            Changed?.Invoke();
            return;
        }
        var (text, edits) = (Draft.Text, Merged(change.Edits));
        if (edits.Count == 1) Sheet.Edit(edits[0].Range, edits[0].Text.Length, text);
        else if (edits.Count > 1) ticket = 0;
        surface.Rewrite(edits, select);
        openAt = edits.Aggregate(openAt, Moved);
        // 几处一起改的不多见，样子从头理一遍，不一处处对。
        if (ticket == 0) Sheet.Renew(text);
        if (!isFresh) typedAt = askAt = -1;
        else if (change.Select is { IsEmpty: true } caret) typedAt = caret.Start;
        Repaint();
        if (isOwn) Hold();
    }

    /// <summary>几百处一起改的，并成一大段换一次，比一处处挪快得多。</summary>
    private Values<TextEdit> Merged(Values<TextEdit> edits)
    {
        if (edits.Count <= 200) return edits;
        var (first, last, grown) = (edits[^1].Range.Start, edits[0].Range.End, edits.Sum(it => it.Text.Length - it.Range.Length));
        return [new TextEdit(new Span(first, last), Draft.Words(new Span(first, last + grown)))];
    }

    private Span PageChosen => surface?.Selection ?? left?.Select ?? default;

    /// <summary>选着哪里，看是哪一面在写。纸撤走了，就是撤走那时候选着的。</summary>
    private Span Picked => IsCoding ? Carets.All[Carets.Main].Range : Draft.Whole(PageChosen);

    /// <summary>选着哪里。</summary>
    public Span Selected => Picked;

    /// <summary>标出找到的几处。</summary>
    internal void Mark(IReadOnlyList<Span> ranges, int? now)
    {
        surface?.Mark(ranges, now);
        code?.Mark(ranges, now);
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
        var paint = Draft.Paint(ticket, IsWriting ? select : null, brush: brush);
        ticket = paint.Ticket;
        var (styler, caret) = (Styler, IsWriting ? select : Nowhere);
        var changed = styler.Lay(paint.Lines, Sheet, text, caret);
        var (last, now) = (Opened(openAt), Opened(caret));
        if (!last.SetEquals(now)) foreach (var row in last.Union(now)) styler.Reopen(Sheet.Rows[row].Start, Sheet, text, caret, changed);
        openAt = caret;
        if (changed.Count > 0) surface.Dress(changed);
        Shade();
        NoteAsking(text, select);
    }

    private void FitPicture(string target)
    {
        if (surface is null) return;
        var changed = Styler.Fit(target, Sheet);
        if (changed.Count > 0) surface.Dress(changed);
    }

    private bool isFitDue;

    /// <summary>有图表画好了、画不出来，那几行重新摆。</summary>
    private void FitDiagrams()
    {
        // 正拼着字的时候不能换，等拼完。
        isFitDue = IsComposing;
        if (surface is null || isClosed || IsComposing) return;
        var (text, select) = (Draft.Text, surface.Selection);
        var paint = Draft.Paint(0, IsWriting ? select : null, brush: brush);
        ticket = paint.Ticket;
        var changed = Styler.Lay([.. paint.Lines.Where(it => it.Kind is PaintKind.Drawing { IsDiagram: true })], Sheet, text, IsWriting ? select : Nowhere);
        if (changed.Count > 0) surface.Dress(changed);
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
        // 写着写着这一页关了，没有人再来存。
        if (surface is null) await Save();
        return path;
    }

    private async void Outline()
    {
        outlining?.Cancel();
        var mine = outlining = new CancellationTokenSource();
        try
        {
            // 大文件停久一点再数，不和打字抢。
            await Task.Delay(size > 1 << 20 ? 1500 : 300, mine.Token);
            var (text, state, isPlain, lines, language) = (Draft.Text, Draft.State, Draft.IsPlain, code is null ? null : Draft.Lines.Copy(), Language);
            var first = titles?.First is { } opened && !isPlain && opened != text ? opened : null;
            var (found, before, words, folds) = await Task.Run(() => (
                isPlain ? [] : Analysis.Analyze(text).Headings, first is null ? (IReadOnlyList<Heading>?)null : Analysis.Analyze(first).Headings, text.Count(it => !char.IsWhiteSpace(it) && !char.IsLowSurrogate(it)),
                lines is null ? null : Folding.All(text, lines, language, mine.Token)), mine.Token);
            if (mine.IsCancellationRequested) return;
            (Headings, Count) = (found, words);
            if (folds is not null)
            {
                Folds = folds;
                // 折着的那一行不能再折了的，就不算了。
                shut.IntersectWith(folds.Select(fold => Draft.Lines.Start(fold.Line)));
                code?.Refold();
            }
            Changed?.Invoke();
            titles?.Counted(found, state, before);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
