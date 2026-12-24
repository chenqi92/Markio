using System.Collections.Concurrent;
using Markio.Design;
using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Look = Markio.Design.Look;

namespace Markio.Tests.Writing;

/// <summary>量字的尺子：汉字一个字宽，别的半个。</summary>
internal sealed class EvenRuler : IRuler
{
    private static double Wide(char one) => Scripts.Of(one) == Script.Han || one > 0x2E80 ? 1 : 0.5;

    public double Width(string words, Values<Dressed> runs) =>
        runs.Where(it => !it.Look.IsHidden).Sum(it => words[Math.Min(it.Range.Start, words.Length)..Math.Min(it.Range.End, words.Length)].Sum(one => Wide(one) * it.Look.Size + it.Look.Spacing));

    public double Height(string words, Values<Dressed> runs, double width, double line) => Math.Max(1, Math.Ceiling(Width(words, runs) / width)) * line;
}

internal static class Skins
{
    public static IReadOnlyList<(string File, Skin Skin)> All { get; } =
        [.. Directory.GetFiles(Path.Combine(Root, "design", "themes"), "*.json").Order().Select(it => (Path.GetFileNameWithoutExtension(it), Skin.Parse(File.ReadAllText(it))))];

    public static string Root
    {
        get
        {
            var at = new DirectoryInfo(AppContext.BaseDirectory);
            while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "design", "themes"))) at = at.Parent;
            return at?.FullName ?? throw new DirectoryNotFoundException("找不到 design/themes");
        }
    }

    public static Skin Named(string id) => All.First(it => it.Skin.Id == id).Skin;

    public static PageStyle Page(string skin = "native", double room = 760) => new(new Look(Named(skin), false), room, false, 1, names => names[0]);
}

/// <summary>像界面线程那样，一件一件地做。</summary>
internal sealed class Loop : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Act, object? State)> waiting = [];

    public override void Post(SendOrPostCallback act, object? state)
    {
        try
        {
            waiting.Add((act, state));
        }
        catch (InvalidOperationException)
        {
            // 测试已经完了，迟到的不管。
        }
    }

    public static void Run(Func<Task> work)
    {
        var (before, loop) = (Current, new Loop());
        SetSynchronizationContext(loop);
        try
        {
            var whole = work();
            whole.ContinueWith(_ => loop.waiting.CompleteAdding(), TaskScheduler.Default);
            foreach (var (act, state) in loop.waiting.GetConsumingEnumerable()) act(state);
            whole.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(before);
        }
    }
}

/// <summary>假的文本框：记着字和选区，记着哪几行重新穿过。</summary>
internal sealed class Paper(Editor editor) : ISurface
{
    public string Text { get; private set; } = "";
    public Span Selection { get; private set; }
    public Sheet Sheet { get; private set; } = null!;
    public Span? Shown { get; private set; }

    private int top;

    /// <summary>最上面露着的是哪一处。直接改就是人翻的。</summary>
    public int Top { get => top; set => (top, IsPut) = (value, false); }

    public bool IsPut { get; private set; }

    /// <summary>最多翻到这里。底下没有字了，再往下翻不动。</summary>
    public int Most { get; init; } = int.MaxValue;
    public HashSet<int> Dressed { get; } = [];

    public void Renew(string text, Sheet sheet, PageStyle page, Span select) => (Text, Sheet, Selection) = (text, sheet, select);

    public void Rewrite(IReadOnlyList<TextEdit> edits, Span select)
    {
        foreach (var edit in edits) Text = Text[..edit.Range.Start] + edit.Text + Text[edit.Range.End..];
        Selection = select;
    }

    public void Dress(IReadOnlyCollection<int> rows) => Dressed.UnionWith(rows);

    public void Show(Span range) => Shown = range;

    public void Turn(int goal) => (top, IsPut) = (Math.Min(goal, Most), true);

    /// <summary>清楚的是哪一段；最后一次摆到老地方的是哪一处。</summary>
    public Span? Focus { get; private set; }
    public int? Centered { get; set; }

    public void Dim(Span? focus) => Focus = focus;

    public void Center(int place) => Centered = place;

    /// <summary>有的文本框先说字变了，光标过一下才动。</summary>
    public bool IsLate { get; set; }

    /// <summary>一个字一个字地打。回车先问编辑器。</summary>
    public void Type(string words)
    {
        foreach (var one in words)
        {
            if (one == '\n' && editor.Press(TextKey.Enter)) continue;
            Put(one.ToString());
        }
    }

    public void Put(string words)
    {
        var at = Selection.Start;
        (Text, var select) = (Text[..at] + words + Text[Selection.End..], Span.At(at + words.Length));
        if (!IsLate) Selection = select;
        editor.Heard(Text);
        if (IsLate) Selection = select;
        editor.SelectionChanged();
    }

    public void Erase()
    {
        if (editor.Press(TextKey.Backspace)) return;
        if (Selection.IsEmpty) Selection = new Span(Selection.Start - 1, Selection.End);
        Put("");
    }

    public void Choose(int start, int? end = null)
    {
        Selection = new Span(start, end ?? start);
        editor.SelectionChanged();
    }

    private int composed;

    /// <summary>输入法里正打着的字，换成 <paramref name="words"/>。</summary>
    public void Compose(string words)
    {
        editor.IsComposing = true;
        Selection = new Span(Selection.Start - composed, Selection.Start);
        composed = words.Length;
        Put(words);
    }

    public void Commit(string words)
    {
        Compose(words);
        composed = 0;
        editor.IsComposing = false;
        editor.SelectionChanged();
    }

    public LineLook Look(int place) => Sheet.Rows[Sheet.At(place)].Look;

    /// <summary>看不见的几段字，一行一行数。</summary>
    public List<string> Hidden() =>
    [
        .. Sheet.Rows.SelectMany(row => row.Look.Runs.Where(it => it.Look.IsHidden && it.Range.Start < row.Length)
            .Select(it => Text[(row.Start + it.Range.Start)..Math.Min(Text.Length, row.Start + Math.Min(it.Range.End, row.Length))].TrimEnd('\n'))),
    ];
}

public abstract class DesktopBench : LibraryBench
{
    private protected sealed class Memory : IMemory
    {
        public string Skin { get; set; } = "native";
        public Shade Shade { get; set; }
        public IReadOnlyDictionary<string, int> BookColors { get; set; } = new Dictionary<string, int>();
        public bool ShowsSide { get; set; } = true;
        public bool SavesItself { get; set; } = true;
        public IReadOnlyList<int>? Window { get; set; }
    }

    private protected sealed record Open(AppModel Model, Desk Desk, Editor Editor, Paper Paper)
    {
        public string Disk => Desk.Folder.Text("记.md") ?? "没有";
    }

    /// <summary>打开一篇来写。</summary>
    private protected void Writing(string text, Func<Open, Task> work, PageStyle? page = null, params (string, string)[] others) => Loop.Run(async () =>
    {
        var desk = await Desk([("记.md", text), .. others]);
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        var editor = new Editor(model, await desk.Library.Open(await desk.Id("记.md")), page ?? Skins.Page(), new EvenRuler());
        var paper = new Paper(editor);
        editor.Attach(paper);
        editor.Write(true);
        await work(new Open(model, desk, editor, paper));
        await editor.Close();
    });

    private protected void Writing(string text, Action<Open> work, PageStyle? page = null) => Writing(text, open =>
    {
        work(open);
        return Task.CompletedTask;
    }, page);
}
