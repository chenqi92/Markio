namespace Markio.Chat;

/// <summary>一次说完了，念给读屏听的那一句。看的是这一次对话，不是屏幕上的哪一条：重来没成的，旧的那一条是放回来的。</summary>
public sealed class Reporting
{
    private (Conversation Own, bool IsRunning)? last;

    /// <summary>这一下该念什么。不是刚说完的是空的。</summary>
    public string? Of(Conversation now)
    {
        var isEnded = last == (now, true) && !now.IsRunning;
        last = (now, now.IsRunning);
        // 没有发的那一次，为什么已经在别处说了。
        if (!isEnded || now.IsUnsent || now.Turns is not [.., Turn.Said said]) return null;
        List<string> all = [.. now.IsStopped ? ["停下了"] : Array.Empty<string>(), .. Ending.Notes(said)];
        return all.Count > 0 ? string.Join("，", all) : "说完了";
    }
}
