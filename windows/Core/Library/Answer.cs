namespace Markio;

/// <summary>试本领时的一个回答。</summary>
internal enum Answer
{
    Done,
    Refused,

    /// <summary>出了别的毛病，说明不了它会不会。</summary>
    Unclear,
}

internal static class Answers
{
    public static Answer Answer(this HttpReply reply)
    {
        if (reply.IsDone) return Markio.Answer.Done;
        return reply.Status is >= 400 and < 500 && !IsBusy(reply) ? Markio.Answer.Refused : Markio.Answer.Unclear;
    }

    public static async Task<bool> Is(this Task<HttpReply> asking, Answer answer) => (await asking).Answer() == answer;

    public static Trouble Unreadable() => new(TroubleCode.BadServer, "写进去的文件读不回来，这个地址没法用来同步");

    /// <summary>
    /// 那里现在是不是 <paramref name="data"/>。读回来的不是试着写的任何一份，多半是登录页，这一次试的都不算数。
    /// </summary>
    public static bool Holds(this HttpReply reply, byte[] data, params ReadOnlySpan<byte[]> all)
    {
        if (reply.Status is 404 or 410) return false;
        var isOurs = false;
        foreach (var one in all) isOurs |= reply.Body.AsSpan().SequenceEqual(one);
        if (reply.Status != 200 || !isOurs) throw Unreadable();
        return reply.Body.AsSpan().SequenceEqual(data);
    }

    /// <summary>
    /// 样样都会的一次就算数。有不会的，要两次试出来一样才信：碰上一回登录页，也会显得它不会。
    /// </summary>
    public static async Task<RemoteTraits> Agreed(Func<RemoteTraits, bool> isWhole, Func<Task<RemoteTraits>> trial)
    {
        var last = await trial();
        for (var turn = 0; turn < 4 && !isWhole(last); turn++)
        {
            var next = await trial();
            if (next == last) return next;
            last = next;
        }
        return last;
    }

    /// <summary>一时忙不过来的，歇一下再试两次。试错了会一直记着，以后都用没有保护的写法。</summary>
    public static async Task<HttpReply> Settled(Func<Task<HttpReply>> ask, CancellationToken cancel)
    {
        foreach (var pause in (int[])[100, 400])
        {
            var reply = await ask();
            if (!IsBusy(reply)) return reply;
            await Task.Delay(pause, cancel);
        }
        return await ask();
    }

    private static bool IsBusy(HttpReply reply) => reply.Status is >= 500 and not 501 or 408 or 423 or 425 or 429;
}
