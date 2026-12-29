using Markio.Text;

namespace Markio;

/// <summary>待办那一栏：勾了当场划掉，停一下再写进文件、从名单里拿走；这期间再点一下就是反悔。只在界面线程上用。</summary>
public sealed class Chores(AppModel model)
{
    private readonly Dictionary<(DocId, int), CancellationTokenSource> ticked = [];

    /// <summary>停多久才算数。</summary>
    internal TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(1.6);

    public event Action? Changed;

    /// <summary>没做完的，空的是还没取来。</summary>
    public IReadOnlyList<Todo>? All { get; private set; }

    public bool IsDone(Todo todo) => ticked.ContainsKey(KeyOf(todo));

    private static (DocId, int) KeyOf(Todo todo) => (todo.Card.Id, todo.Mark);

    public async Task Load()
    {
        if (await model.Attempt(model.Library.Todos) is not { } found) return;
        All = found;
        Changed?.Invoke();
    }

    public async Task Tick(Todo todo)
    {
        var key = KeyOf(todo);
        if (ticked.Remove(key, out var before))
        {
            await before.CancelAsync();
            Changed?.Invoke();
            return;
        }
        var mine = ticked[key] = new CancellationTokenSource();
        Changed?.Invoke();
        try
        {
            await Task.Delay(Grace, mine.Token);
        }
        catch (OperationCanceledException)
        {
            // 反悔了；要是不看了、要退出了，由 Finish 写。
            return;
        }
        await Write(todo);
    }

    private async Task Write(Todo todo)
    {
        await model.Complete(todo);
        // 名单先换过再拿走勾，不然会闪一下没做完的样子。
        await Load();
        ticked.Remove(KeyOf(todo));
        Changed?.Invoke();
    }

    /// <summary>换去看别的了，勾着的马上写，不再等。</summary>
    public async Task Finish()
    {
        var left = (All ?? []).Where(IsDone).ToList();
        foreach (var todo in left) await ticked[KeyOf(todo)].CancelAsync();
        foreach (var todo in left) await model.Complete(todo);
        ticked.Clear();
    }

    public sealed record DatedTodo(Todo Todo, TaskDates.ParsedTask Parsed, TaskDates.Bucket Bucket);

    /// <summary>按“过了、今天、以后、没定日子”四组排列全部待办，无 200 条上限。</summary>
    public IReadOnlyList<(TaskDates.Bucket Bucket, string Title, IReadOnlyList<DatedTodo> Items)> Grouped(Templates.Moment? moment = null)
    {
        var now = moment ?? AppModel.CurrentMoment();
        var buckets = new Dictionary<TaskDates.Bucket, List<DatedTodo>>
        {
            [TaskDates.Bucket.Over] = [],
            [TaskDates.Bucket.Today] = [],
            [TaskDates.Bucket.Later] = [],
            [TaskDates.Bucket.None] = [],
        };
        foreach (var todo in All ?? [])
        {
            var parsed = TaskDates.Parse(todo.Text);
            var bucket = TaskDates.Group(parsed.Day, parsed.At, now);
            buckets[bucket].Add(new DatedTodo(todo, parsed, bucket));
        }

        foreach (var key in (TaskDates.Bucket[])[TaskDates.Bucket.Over, TaskDates.Bucket.Today, TaskDates.Bucket.Later])
        {
            buckets[key].Sort((a, b) =>
            {
                var cmp = Nullable.Compare(a.Parsed.Day, b.Parsed.Day);
                if (cmp != 0) return cmp;
                var ta = a.Parsed.At ?? "99:99";
                var tb = b.Parsed.At ?? "99:99";
                var tcmp = string.CompareOrdinal(ta, tb);
                return tcmp != 0 ? tcmp : NaturalCompare(a.Todo, b.Todo);
            });
        }

        (TaskDates.Bucket Bucket, string Title)[] order =
        [
            (TaskDates.Bucket.Over, "过了"),
            (TaskDates.Bucket.Today, "今天"),
            (TaskDates.Bucket.Later, "以后"),
            (TaskDates.Bucket.None, "没定日子"),
        ];
        return [.. order.Where(o => buckets[o.Bucket].Count > 0).Select(o => (o.Bucket, o.Title, (IReadOnlyList<DatedTodo>)buckets[o.Bucket]))];
    }

    private static int NaturalCompare(Todo a, Todo b)
    {
        var cmp = Text.Natural.Compare(a.Card.Name, b.Card.Name);
        return cmp != 0 ? cmp : a.Mark.CompareTo(b.Mark);
    }

    /// <summary>直接改某一条待办的日期与提醒时间（最小改动写回原文）。</summary>
    public async Task SetDate(Todo todo, Text.CalendarDay? day, string? at = null)
    {
        await model.Attempt(async () =>
        {
            if (!model.CanWrite(todo.Card)) return;
            var id = todo.Card.Id;
            if (model.EditorOf(id) is { } open) await open.Save();
            var opened = await model.Library.Open(id, isQuiet: true);
            if (todo.Mark < 1 || todo.Mark >= opened.Text.Length) return;
            var lineStart = todo.Mark;
            while (lineStart > 0 && opened.Text[lineStart - 1] is not ('\n' or '\r')) lineStart--;
            var lineEnd = todo.Mark;
            while (lineEnd < opened.Text.Length && opened.Text[lineEnd] is not ('\n' or '\r')) lineEnd++;
            var lineText = opened.Text[lineStart..lineEnd];
            if (TaskDates.SetDate(lineText, day, at) is not { } updatedLine || updatedLine == lineText) return;
            var newText = opened.Text[..lineStart] + updatedLine + opened.Text[lineEnd..];
            if (await model.Library.Save(id, newText, opened.Version, opened.Coding) is SaveResult.Written)
            {
                if (model.EditorOf(id) is { } ed) ed.Replace(newText);
            }
        });
        await model.Refresh();
        await Load();
    }
}
