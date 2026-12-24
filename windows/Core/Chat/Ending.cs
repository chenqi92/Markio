namespace Markio.Chat;

/// <summary>说完了没有、差在哪里，界面上怎么写。面板和卡片说的是一样的话。</summary>
public static class Ending
{
    /// <summary>接着能做什么。</summary>
    public enum Next { Nothing, GoOn, Again }

    public static (string? Words, Next Next) Of(EndKind end, string? why) => end switch
    {
        EndKind.Long => (why ?? "太长，到这里断了", Next.GoOn),
        EndKind.Refused => ("这一段它不肯答", Next.Nothing),
        EndKind.Failed => (why ?? "没做成", Next.Again),
        EndKind.Cut => ("连接断了", Next.Again),
        _ => (null, Next.Nothing),
    };

    /// <summary>没给它看的、没发出去的，不能不说。</summary>
    public static IEnumerable<string> Notes(int hidden, int left, bool isAhead = false, int dropped = 0)
    {
        if (hidden > 0) yield return $"{hidden} 处账号、密钥没有发送";
        if (left > 0) yield return $"{(isAhead ? "前面" : "后面")} {left:N0} 字没给它看";
        if (dropped > 0) yield return $"太长，前面 {dropped} 次问答没带上";
    }
}
