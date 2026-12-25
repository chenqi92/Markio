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
}
