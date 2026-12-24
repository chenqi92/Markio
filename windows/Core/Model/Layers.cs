namespace Markio;

/// <summary>系统同一时候只许开一个对话框。后开的先请前一个收起来，自己关了，再把它摆回去。只在界面线程上用。</summary>
public sealed class Layers
{
    private sealed class Layer(object box, Action hide)
    {
        public object Box => box;
        public Action Hide => hide;
        public bool IsOpen { get; set; }

        /// <summary>收起来是给别的让路，还要回来。</summary>
        public bool IsCovered { get; set; }

        /// <summary>盖着的时候就已经办完了，不用再回来。</summary>
        public bool IsDone { get; set; }
    }

    private readonly List<Layer> all = [];
    private TaskCompletionSource moved = Next();

    private static TaskCompletionSource Next() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>一个都不剩了，键盘才好还回去。</summary>
    public bool IsEmpty => all.Count == 0;

    /// <summary>开一个，等人答完。盖着别的，自己就在最上面；被别的盖着，先收起来，轮到了再开。</summary>
    /// <param name="box">认它用的。</param>
    /// <param name="show">真的打开。没有作答，返回的是零。</param>
    /// <param name="hide">收起来，算没有作答。</param>
    public async Task<T> Show<T>(object box, Func<Task<T>> show, Action hide) where T : struct
    {
        var mine = new Layer(box, hide);
        all.Add(mine);
        if (all.Find(it => it.IsOpen) is { } below)
        {
            below.IsCovered = true;
            below.Hide();
        }
        try
        {
            while (!mine.IsDone)
            {
                if (all[^1] != mine || all.Exists(it => it.IsOpen))
                {
                    await moved.Task;
                    continue;
                }
                (mine.IsOpen, mine.IsCovered) = (true, false);
                T answer;
                try
                {
                    answer = await show();
                }
                finally
                {
                    mine.IsOpen = false;
                    Move();
                }
                // 让路的同时人已经答了，就按答的算。
                if (!mine.IsCovered || !answer.Equals(default(T))) return answer;
            }
            return default;
        }
        finally
        {
            all.Remove(mine);
            Move();
        }
    }

    /// <summary>办完了，自己关上。</summary>
    public void Close(object box)
    {
        if (all.Find(it => it.Box == box) is not { } mine) return;
        mine.IsDone = true;
        if (mine.IsOpen) mine.Hide();
        else Move();
    }

    private void Move()
    {
        var last = moved;
        moved = Next();
        last.SetResult();
    }
}
