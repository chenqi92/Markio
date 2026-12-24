namespace Markio;

/// <summary>按住不放的回车。它在哪里按下去的就只管那里，焦点换了地方，剩下的几下不能接着落进去。</summary>
public sealed class Holding
{
    private WeakReference<object>? began;

    /// <param name="isRepeat">没松开过，是按住了自己又来的。</param>
    /// <param name="at">键盘这会儿停在谁那里。</param>
    /// <returns>真的就是这一下不要。</returns>
    public bool Drops(bool isRepeat, object? at)
    {
        if (isRepeat) return at is null || began?.TryGetTarget(out var own) != true || !ReferenceEquals(own, at);
        began = at is null ? null : new WeakReference<object>(at);
        return false;
    }

    /// <summary>松开了。</summary>
    public void Rest() => began = null;
}
