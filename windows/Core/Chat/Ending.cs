namespace Markio.Chat;

/// <summary>说完了没有、差在哪里，界面上怎么写。面板和卡片说的是一样的话。</summary>
public static class Ending
{
    /// <summary>接着能做什么。</summary>
    public enum Next { Nothing, GoOn, Again, Redo }

    /// <param name="canGoOn">有说过的、翻过的可以接着。什么都没有的只能重来。</param>
    public static (string? Words, Next Next) Of(EndKind end, string? why, bool canGoOn = true) => end switch
    {
        EndKind.Long => (why ?? "太长，到这里断了", canGoOn ? Next.GoOn : Next.Redo),
        EndKind.Refused => ("这一段它不肯答", Next.Nothing),
        EndKind.Failed => (why ?? "没做成", Next.Again),
        EndKind.Cut => (why ?? "连接断了", Next.Again),
        _ => (null, Next.Nothing),
    };

    /// <summary>写在一条回答底下的几句。</summary>
    public static IEnumerable<string> Notes(Turn.Said said) => [.. Of(said.End, said.Why).Words is { } words ? [words] : Array.Empty<string>(), .. Notes(said.Hidden, 0, dropped: said.Dropped, bared: said.Bared)];

    /// <summary>没给它看的、没发出去的，不能不说。</summary>
    public static IEnumerable<string> Notes(int hidden, int left, bool isAhead = false, int dropped = 0, int bared = 0)
    {
        if (hidden > 0) yield return $"{hidden} 处账号、密钥没有发送";
        if (left > 0) yield return $"{(isAhead ? "前面" : "后面")} {left:N0} 字没给它看";
        if (dropped > 0) yield return $"太长，前面 {dropped} 次问答没带上";
        if (bared > 0) yield return $"太长，前面 {bared} 次附着的正文没带上";
    }
}
