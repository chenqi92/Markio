using Markio.Text;
using Tint = Markio.Design.Use;

namespace Markio.Writing;

/// <summary>编辑器要靠源码那一面做的几件事。它自己不留一份文字，要画哪几行就来问 <see cref="Editor.Draft"/>。</summary>
public interface ICodeSurface
{
    /// <summary>整篇重新摆：刚铺上来，或者换了一篇。</summary>
    void Renew();

    /// <summary>字已经改好了，从后往前排的。</summary>
    void Rewrite(IReadOnlyList<TextEdit> edits, Carets carets);

    /// <summary>只挪光标。</summary>
    void Hold(Carets carets);

    /// <summary>翻到这里，看得见。</summary>
    void Show(Span range);

    /// <summary>能折的、折着的变了，见 <see cref="Editor.Folds"/>、<see cref="Editor.HiddenLines"/>。</summary>
    void Refold() { }

    /// <summary>标出找到的几处，<paramref name="now"/> 是停在第几处。</summary>
    void Mark(IReadOnlyList<Span> ranges, int? now) { }

    /// <summary>跳到这一处：离得远先跳到差 0.6 屏，再在 0.32 秒内滑到位，停稳后叫 <paramref name="landed"/>。</summary>
    void Jump(Span range, bool isSection, Action? landed = null)
    {
        if (isSection) Turn(range.Start);
        else Show(range);
        landed?.Invoke();
    }

    /// <summary>从别处跳过来的，这一段亮一下。</summary>
    void Flash(Span range) { }

    /// <summary>一打字、一滚就立刻撤掉高亮和滑动。</summary>
    void ClearFlash() { }

    /// <summary>最上面露着的是原文哪一处。</summary>
    int Top => 0;

    /// <summary>还停在 <see cref="Turn"/> 说好的地方，人没有翻过。</summary>
    bool IsPut => false;

    void Turn(int top) { }
}

/// <summary>光标在第几行第几个字，都从 1 数起。</summary>
/// <param name="Picked">选中了多少字，不算换行。</param>
/// <param name="Count">几个光标。</param>
public readonly record struct CaretPlace(int Line, int Column, int Picked, int Count);

/// <summary>源码那一面：几个光标、一行一行的事、第几行、什么颜色、折叠、书签。</summary>
public sealed partial class Editor
{
    /// <summary>超过这么大的不解析，只当一串字。</summary>
    private const int MostPage = 5 << 20;

    /// <summary>超过这么大的先看源码，想看排好的自己换。</summary>
    private const int MostStart = 2 << 20;

    /// <summary>超过这么多字的放到后台去算。</summary>
    private const int Long = 200_000;

    private ICodeSurface? code;
    private CancellationTokenSource? working;

    /// <summary>成对、缩进、加注释、折叠照哪门语言来。</summary>
    public string? Language { get; private set; }

    /// <summary>用哪一种看法。</summary>
    public ViewMode Mode { get; private set; } = ViewMode.Page;

    /// <summary>能用哪几种看法。不是 Markdown 的、太大的只有源码。</summary>
    public IReadOnlyList<ViewMode> Modes => Card.IsDoc && !Draft.IsPlain ? [ViewMode.Source, ViewMode.Both, ViewMode.Page] : [ViewMode.Source];

    /// <summary>光标在源码那一面。</summary>
    public bool IsCoding { get; private set; }

    /// <summary>源码那一面的光标。纸撤走了也还记着。</summary>
    public Carets Carets { get; private set; } = Carets.At(0);

    private static string? LanguageOf(DocCard card) => card.IsDoc ? "markdown" : Paths.Extension(card.File) is { Length: > 0 } extension ? extension.ToLowerInvariant() : card.File.ToLowerInvariant();

    // 换看法

    /// <summary>换一种看法。界面照着铺好那一面再 <see cref="Attach(ISurface)"/>、<see cref="Attach(ICodeSurface)"/>，光标和翻到的地方都接得上。</summary>
    public void Turn(ViewMode next)
    {
        if (next == Mode || !Modes.Contains(next)) return;
        KeepPlace();
        Mode = next;
        IsCoding = next == ViewMode.Source || next == ViewMode.Both && IsCoding;
        Changed?.Invoke();
    }

    /// <summary>键盘到了哪一面。</summary>
    public void Lead(bool isCoding)
    {
        if (Mode != ViewMode.Both || isCoding == IsCoding) return;
        IsCoding = isCoding;
        Changed?.Invoke();
    }

    /// <summary>两面的光标、翻到的地方对成一样：照正在写的那一面。</summary>
    private void KeepPlace()
    {
        if (IsCoding)
        {
            if (code is { IsPut: false } own) top = own.Top;
            left = (Carets.All[Carets.Main].Range, top);
        }
        else
        {
            top = surface is { IsPut: false } own ? own.Top : surface is null ? left?.Top ?? top : top;
            Carets = new Carets([Draft.Whole(surface?.Selection ?? left?.Select ?? Carets.Ranges[Carets.Main])]);
        }
    }

    private int top;

    /// <summary>源码那一面铺好了。</summary>
    public void Attach(ICodeSurface now)
    {
        (code, IsLoose) = (now, false);
        now.Renew();
        now.Hold(Carets);
        now.Turn(top);
        Outline();
        if (Mode == ViewMode.Source && waiting is { } place)
        {
            waiting = null;
            Reveal(place.Range, place.IsSection);
        }
    }

    /// <summary>源码那一面撤走了。</summary>
    public void Detach(ICodeSurface old)
    {
        if (code != old) return;
        if (IsCoding) KeepPlace();
        code = null;
    }

    /// <summary>现在停在哪里、用哪种看法，关了再开照着放回来。</summary>
    public Session.Tab Stance
    {
        get
        {
            var chosen = IsCoding ? (IReadOnlyList<Span>)[.. Carets.Ranges] : [Picked];
            var at = IsCoding ? code is { IsPut: false } own ? own.Top : top : surface is { IsPut: false } page ? page.Top : surface is null ? left?.Top ?? top : top;
            return new Session.Tab(Doc, Card.IsLoose ? null : Card.Place, Card.Path) { View = Mode, Select = chosen, Top = at, Folded = [.. shut] };
        }
    }

    /// <summary>照上次停的地方放。这一篇用不了的看法，换成用得了的；太大的先看源码。</summary>
    private void Restore(ViewMode mode, Session.Tab? last)
    {
        Mode = !Modes.Contains(mode) || mode != ViewMode.Source && size > MostStart ? ViewMode.Source : mode;
        IsCoding = Mode != ViewMode.Page;
        if (last is null) return;
        var most = Draft.Length;
        Carets = Draft.Sound(new Carets(last.Select.Select(it => new Span(Math.Clamp(it.Start, 0, most), Math.Clamp(it.End, 0, most)))));
        top = Math.Clamp(last.Top, 0, most);
        left = (Carets.Ranges[Carets.Main], top);
        shut.UnionWith(last.Folded.Where(place => place >= 0 && place < most));
    }

    // 几个光标

    /// <summary>鼠标点的、拖的，光标到了哪里。</summary>
    public void Hold(Carets now)
    {
        (Carets, IsCoding) = (Draft.Sound(now), true);
        code?.Hold(Carets);
        Settle();
    }

    /// <summary>源码那一面做一个动作。返回真的做了没有：只看不改的不改字。</summary>
    public bool Act(CaretAction action)
    {
        if (IsLocked && action.IsWriting) return false;
        var carets = Carets;
        var change = Draft.Act(action, ref carets);
        (Carets, IsCoding) = (carets, true);
        if (change.Edits.Count == 0)
        {
            code?.Hold(Carets);
            code?.Show(Carets.All[Carets.Main].Range);
            Settle();
            return true;
        }
        Apply(change);
        code?.Show(Carets.All[Carets.Main].Range);
        ScheduleSave();
        return true;
    }

    /// <summary>输入法在源码那一面改了一处，光标跟着走。</summary>
    public void Wrote(Span range, string words)
    {
        if (IsLocked) return;
        Draft.Edit(range, words);
        Carets = Carets.At(range.Start + words.Length);
        IsCoding = true;
        Apply(new TextChange([new TextEdit(range, words)], [.. Carets.Ranges]));
        ScheduleSave();
    }

    /// <summary>别处算好的一处或几处改动，算一步撤销。</summary>
    public void Change(TextChange change)
    {
        if (IsLocked || IsComposing || change.Edits.Count == 0) return;
        Draft.Edit(change, IsCoding ? Carets.Ranges : [Picked]);
        Apply(change);
        ScheduleSave();
    }

    // 一行一行的事

    /// <summary>后台正算着一件大事。</summary>
    public bool IsBusy => working is not null;

    /// <summary>不算了。</summary>
    public void StopWork() => working?.Cancel();

    /// <summary>排序、去重这一类。长的在后台算，算的时候字又变了就重来。返回改了没有。</summary>
    /// <param name="onlyMarked">只管带书签的行。</param>
    public async Task<bool> Run(LineTool tool, bool onlyMarked = false)
    {
        if (IsLocked || IsComposing || IsBusy) return false;
        if (onlyMarked && bookmarks.Count == 0) return false;
        if (Draft.Length <= Long)
        {
            if (tool.Change(Draft.Text, Goals(), Language) is not { } change) return false;
            Change(change);
            return true;
        }
        var mine = working = new CancellationTokenSource();
        Changed?.Invoke();
        try
        {
            while (true)
            {
                var (text, state, carets) = (Draft.Text, Draft.State, Goals());
                var change = await Task.Run(() => tool.Change(text, carets, Language, mine.Token), mine.Token);
                // 刚算完就说不要了的，也不改。
                if (isClosed || change is null || mine.IsCancellationRequested) return false;
                if (Draft.State != state) continue;
                Change(change);
                return true;
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            working = null;
            Changed?.Invoke();
        }

        IReadOnlyList<Span> Goals() => onlyMarked ? [.. bookmarks.Select(mark => Span.At(mark.Start))] : IsCoding ? Carets.Ranges : [Picked];
    }

    // 第几行

    /// <summary>光标在哪里。</summary>
    public CaretPlace Caret
    {
        get
        {
            var ranges = IsCoding ? Carets.Ranges : [Picked];
            var at = IsCoding ? Carets.All[Carets.Main].Head : Picked.End;
            var line = Draft.Lines.LineAt(at);
            return new CaretPlace(line + 1, Letters(new Span(Draft.Lines.Start(line), at)) + 1, ranges.Sum(Letters), ranges.Count);
        }
    }

    /// <summary>有几个字，不算换行。太长的不一个个认，免得选中整篇要等。</summary>
    private int Letters(Span range)
    {
        if (range.Length > 100_000) return range.Length;
        var (words, count) = (Draft.Words(range), 0);
        for (var at = 0; at < words.Length; at = Graphemes.Next(words, at)) if (words[at] is not ('\n' or '\r')) count++;
        return count;
    }

    /// <summary>跳到第几行第几个字，都从 1 数起。过了头就停在末尾。</summary>
    public void Go(int line, int column = 1)
    {
        var lines = Draft.Lines;
        if (line > lines.Count)
        {
            Jump(Span.At(Draft.Length));
            return;
        }
        var range = lines.Range(Math.Max(line, 1) - 1);
        var (words, at) = (Draft.Words(range), 0);
        for (var left = column - 1; left > 0 && at < words.Length && words[at] is not ('\n' or '\r'); left--) at = Graphemes.Next(words, at);
        Jump(Span.At(range.Start + at));
    }

    /// <summary>在同一篇里跳走，记下从哪里来的，退得回来。</summary>
    public void Jump(Span range, bool isSection = false)
    {
        Model.Leaving();
        Reveal(range, isSection);
    }

    // 上色

    /// <summary><paramref name="range"/> 这几行里哪几个字是什么颜色，没说的照平常的来。只算看得见的几屏。</summary>
    public IReadOnlyList<(Span Range, Tint Use)> Inks(Span range)
    {
        if (!Card.IsDoc)
        {
            return SourceInk.Language(Card.File) is { } language ? [.. SourceInk.Runs(Draft, range, language).Select(run => (run.Range, Tint.K1 + (int)run.Ink))] : [];
        }
        if (!Draft.IsPlain)
        {
            var looks = Draft.Looks(range);
            return [.. looks.SelectMany(InksOf), .. InksInFences(looks)];
        }
        // 太大的没有整篇解析，就这几屏单看。
        var lines = Draft.Lines;
        var whole = new Span(lines.Start(lines.LineAt(Math.Clamp(range.Start, 0, Draft.Length))), lines.Range(lines.LineAt(Math.Clamp(range.End, 0, Draft.Length))).End);
        return [.. new Draft(Draft.Words(whole)).Looks(new Span(0, whole.Length)).SelectMany(InksOf).Select(it => (it.Item1.Shifted(whole.Start), it.Item2))];
    }

    /// <summary>代码块里的字，照开头那一行写的语言上色。</summary>
    private IEnumerable<(Span, Tint)> InksInFences(Values<PaintLine> looks)
    {
        for (var at = 0; at < looks.Count; at++)
        {
            if (looks[at].Kind is not PaintKind.Code) continue;
            var last = at;
            while (last + 1 < looks.Count && looks[last + 1].Kind is PaintKind.Code) last++;
            var (from, to) = (looks[at].Range.Start, looks[last].Range.End);
            at = last;
            if (Opener(from) is not var (language, start)) continue;
            // 往前多看一段，跨行的注释、字符串才接得上。
            var begin = Math.Max(start, Draft.Lines.Start(Draft.Lines.LineAt(Math.Max(start, from - 20_000))));
            foreach (var run in SourceInk.Runs(Draft.Words(new Span(begin, to)), language))
            {
                var own = run.Range.Shifted(begin);
                if (own.End > from) yield return (own, Tint.K1 + (int)run.Ink);
            }
        }
    }

    /// <summary>这一行代码所在的代码块，开头写着什么语言，里面从哪里开始。缩进的代码没有开头。</summary>
    private (string Language, int Start)? Opener(int place)
    {
        var lines = Draft.Lines;
        for (var line = lines.LineAt(place) - 1; line >= 0; line--)
        {
            var words = Draft.Words(lines.Range(line)).Trim().TrimStart('>', ' ', '-', '*');
            if (!words.StartsWith("```", StringComparison.Ordinal) && !words.StartsWith("~~~", StringComparison.Ordinal)) continue;
            // 里面也可能有一行看着像开头的，问一问才算。
            if (Draft.Looks(lines.Range(line)) is not [{ Kind: PaintKind.Fence }, ..]) continue;
            var name = words.TrimStart('`', '~').Trim().Split(' ', '{', ',')[0].ToLowerInvariant();
            return CodeLanguage.Named(name) is null ? null : (name, lines.Range(line).End);
        }
        return null;
    }

    private static IEnumerable<(Span, Tint)> InksOf(PaintLine line)
    {
        if (line.Kind is PaintKind.Heading) yield return (line.Range, Tint.Link);
        else if (line.Kind is PaintKind.Fence or PaintKind.Rule or PaintKind.TableRule or PaintKind.Front or PaintKind.Drawing { IsFence: true }) yield return (line.Range, Tint.Syn);
        foreach (var run in line.Runs.ToList())
        {
            Tint? use = run.Kind switch
            {
                RunKind.Code or RunKind.Math or RunKind.Formula => Tint.K2,
                RunKind.Link or RunKind.Image => Tint.Link,
                RunKind.Tag => Tint.K1,
                RunKind.Html or RunKind.Footnote => Tint.Syn,
                RunKind.Strong or RunKind.Emphasis => Tint.Heading,
                _ => null,
            };
            if (use is { } own) yield return (run.Range, own);
        }
        if (line.Bullet is { } bullet) yield return (bullet.Range, Tint.K3);
        // 画成图的公式、图表整行都算收着的，源码里要看的就是这些字。
        if (line.Kind is PaintKind.Drawing) yield break;
        var formulas = line.Runs.Where(it => it.Kind is RunKind.Formula).Select(it => it.Range).ToList();
        foreach (var sign in line.Hidden.Concat(line.Shown))
        {
            var from = sign.Start;
            foreach (var formula in formulas.Where(it => it.Start < sign.End && sign.Start < it.End))
            {
                if (formula.Start > from) yield return (new Span(from, formula.Start), Tint.Syn);
                from = formula.End;
            }
            if (from < sign.End) yield return (new Span(from, sign.End), Tint.Syn);
        }
    }

    // 折叠

    /// <summary>折着的几节，各从第几个字开始。</summary>
    private readonly SortedSet<int> shut = [];

    /// <summary>全部能折叠的，按行号排。改过字以后要过一会儿才重新数好。</summary>
    public IReadOnlyList<Folding> Folds { get; private set; } = [];

    public bool IsShut(Folding fold) => fold.Line < Draft.Lines.Count && shut.Contains(Draft.Lines.Start(fold.Line));

    /// <summary>收着不显示的行，几段从前往后，互不重叠。</summary>
    public IReadOnlyList<Span> HiddenLines
    {
        get
        {
            var hidden = new List<Span>();
            foreach (var fold in Folds)
            {
                if (IsShut(fold) && (hidden.Count == 0 || fold.First >= hidden[^1].End)) hidden.Add(new Span(fold.First, fold.Last + 1));
            }
            return hidden;
        }
    }

    public void Fold(Folding fold, bool isShut)
    {
        var start = Draft.Lines.Start(fold.Line);
        if (!(isShut ? shut.Add(start) : shut.Remove(start))) return;
        // 光标收进去了就看不见了，挪到露着的那一行。
        if (isShut && Carets.Ranges.Any(it => Draft.Lines.LineAt(it.Start) >= fold.First && Draft.Lines.LineAt(it.Start) <= fold.Last))
        {
            Carets = Carets.At(Draft.Lines.Start(fold.Line));
            code?.Hold(Carets);
        }
        code?.Refold();
        Model.Touched();
    }

    public void FoldAll(bool isShut)
    {
        shut.Clear();
        if (isShut) shut.UnionWith(Folds.Select(fold => Draft.Lines.Start(fold.Line)));
        code?.Refold();
        Model.Touched();
    }

    /// <summary>光标到了收着的几行里，那几节打开。</summary>
    private void Settle()
    {
        if (shut.Count > 0)
        {
            var lines = Carets.Ranges.Select(it => Draft.Lines.LineAt(it.Start)).Concat(Carets.Ranges.Select(it => Draft.Lines.LineAt(it.End))).ToHashSet();
            var inside = Folds.Where(fold => IsShut(fold) && lines.Any(line => line >= fold.First && line <= fold.Last)).ToList();
            foreach (var fold in inside) shut.Remove(Draft.Lines.Start(fold.Line));
            if (inside.Count > 0) code?.Refold();
        }
        Titles.Stirred();
        Model.Touched();
    }

    // 书签

    /// <summary>带书签的行，从前往后。<c>Line</c> 是那一行写着什么，整行挪走了靠它找。</summary>
    private List<(int Start, string Line)> bookmarks = [];

    /// <summary>带书签的是第几行，从 0 数起。</summary>
    public IReadOnlyList<int> Bookmarks => bookmarks.ConvertAll(mark => Draft.Lines.LineAt(mark.Start));

    /// <summary>这一行加上书签，有了就去掉。不说是哪一行，就是光标在的那几行。</summary>
    public void Bookmark(int? line = null)
    {
        var lines = Draft.Lines;
        IEnumerable<int> goals = line is { } one ? [one] : (IsCoding ? Carets.Ranges : [Picked]).Select(it => lines.LineAt(it.Start)).Distinct();
        foreach (var goal in goals.Where(it => it >= 0 && it < lines.Count))
        {
            var start = lines.Start(goal);
            if (bookmarks.RemoveAll(mark => mark.Start == start) == 0) bookmarks.Add((start, Draft.Words(lines.Range(goal)).TrimEnd('\n', '\r')));
        }
        bookmarks.Sort((a, b) => a.Start - b.Start);
        code?.Refold();
        Changed?.Invoke();
    }

    public void ForgetBookmarks()
    {
        bookmarks.Clear();
        code?.Refold();
        Changed?.Invoke();
    }

    /// <summary>去下一个书签，到底了绕回去。</summary>
    public void NextBookmark(bool isBackward = false)
    {
        if (bookmarks.Count == 0) return;
        var here = Draft.Lines.Start(Draft.Lines.LineAt(IsCoding ? Carets.All[Carets.Main].Head : Picked.Start));
        var at = isBackward ? bookmarks.FindLastIndex(mark => mark.Start < here) : bookmarks.FindIndex(mark => mark.Start > here);
        Jump(Span.At(bookmarks[at >= 0 ? at : isBackward ? ^1 : 0].Start));
    }

    /// <summary>改过几处，折着的、带书签的跟着挪。</summary>
    /// <param name="edits">从后往前。</param>
    private void Follow(Values<TextEdit> edits)
    {
        if (shut.Count == 0 && bookmarks.Count == 0) return;
        var ordered = edits.Reverse().ToList();
        var (trail, lines) = (new Trail(ordered), Draft.Lines);
        var starts = shut.Select(place => lines.Start(lines.LineAt(Math.Min(trail.Place(place), Draft.Length)))).ToList();
        shut.Clear();
        shut.UnionWith(starts);
        var marks = new SortedDictionary<int, string>();
        foreach (var (start, words) in bookmarks)
        {
            var (own, end) = (Finder.FirstPast(ordered, it => it.Range.End > start), start + words.Length);
            // 只换了这一行里的字，还是这一行。
            if (own == ordered.Count || ordered[own] is var edit && (edit.Range.Start > start || edit.Range.End < end || edit.Range == new Span(start, end)))
            {
                Put(lines.LineAt(Math.Min(trail.Place(start), Draft.Length)));
                continue;
            }
            // 整行换过了：换上去的里面有一样的一行，就是它挪了地方；没有，那一行就是没了。
            var last = trail.Place(edit.Range.End);
            var (from, to) = (lines.LineAt(last - edit.Text.Length), lines.LineAt(last));
            for (var line = from; line <= to; line++)
            {
                if (marks.ContainsKey(lines.Start(line)) || WordsOf(line) != words) continue;
                Put(line);
                break;
            }
        }
        bookmarks = [.. marks.Select(mark => (mark.Key, mark.Value))];

        void Put(int line) => marks[lines.Start(line)] = WordsOf(line);

        string WordsOf(int line) => Draft.Words(lines.Range(line)).TrimEnd('\n', '\r');
    }
}
