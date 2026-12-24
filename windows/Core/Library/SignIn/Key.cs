namespace Markio;

/// <summary>递给对面的凭据：人填的密码，或者会过期的令牌。一处来源只有这一个，所以同时只有一个人在换。</summary>
internal sealed class Key(string secret, SignIn signIn)
{
    private readonly Lock gate = new();
    private Grant? grant = Grant.Of(secret);
    private Task<string>? renewing;

    /// <summary>换到了新的，还没存进密钥库。旧的已经作废，丢了就要重新登录，所以先留着，存好才用。</summary>
    private bool isUnsaved;

    /// <summary>换到了新的存到哪里。还没定下是哪一处来源的时候没有。</summary>
    public Action<string>? Store { get; set; }

    /// <summary>是登录换来的。</summary>
    public bool IsGrant => grant is not null;

    /// <summary>登录的是哪一家。人自己填的是空的。</summary>
    public string? ServiceId => grant?.ServiceId;

    /// <summary>登录的是谁，对面给的编号。人自己填的、对面没说的是空的。</summary>
    public string? Account => grant?.Inside.Account;

    /// <summary>要存进密钥库的那一份。</summary>
    public string Secret
    {
        get
        {
            lock (gate) return grant?.Secret ?? secret;
        }
    }

    /// <summary>不认了以后说什么。</summary>
    public Trouble Rejected() => IsGrant ? Tokens.Expired() : new Trouble(TroubleCode.BadCredentials, "账号或令牌不对");

    /// <summary>这会儿能用的。快到期的先换好。</summary>
    public async Task<string> Ready(CancellationToken cancel)
    {
        Task<string> turn;
        string? spare;
        lock (gate)
        {
            if (grant is not { Inside: var inside }) return secret;
            var now = signIn.Now().ToUnixTimeSeconds();
            if (renewing is null && !isUnsaved && (!Tokens.IsDue(inside.Until, now) || inside.Refresh is null)) return inside.Access;
            spare = !isUnsaved && inside.Until > now ? inside.Access : null;
            turn = renewing ??= Renew();
        }
        try
        {
            return await turn.WaitAsync(cancel);
        }
        catch (Trouble trouble) when (spare is not null && (trouble.IsAway || trouble.Code == TroubleCode.BadServer))
        {
            // 没换成，旧的还有几分钟。
            return spare;
        }
    }

    /// <summary>对面不认 <paramref name="refused"/>：换一次，或者用别人刚换好的。没得换就是空的。</summary>
    public async Task<string?> Again(string refused, CancellationToken cancel)
    {
        Task<string> turn;
        lock (gate)
        {
            if (grant is not { Inside: var inside }) return null;
            if (renewing is null && !isUnsaved)
            {
                if (inside.Access != refused) return inside.Access;
                if (inside.Refresh is null) return null;
            }
            turn = renewing ??= Renew();
        }
        return await turn.WaitAsync(cancel);
    }

    /// <summary>正在换的那一次有了结果、新的存好了。没有在换的马上就好。</summary>
    public async Task Settled()
    {
        Task? turn;
        lock (gate) turn = renewing;
        if (turn is not null) await Crowd.Ended(turn);
    }

    /// <summary>开始换了就换到底，等的人走了也不停：对面一换，旧的两个都作废，回音不能丢。</summary>
    private async Task<string> Renew()
    {
        await Task.Yield();
        try
        {
            if (!isUnsaved)
            {
                var fresh = await signIn.Renew(grant!, CancellationToken.None).ConfigureAwait(false);
                lock (gate) (grant, isUnsaved) = (fresh, true);
            }
            Store?.Invoke(Secret);
            lock (gate)
            {
                isUnsaved = false;
                return grant!.Inside.Access;
            }
        }
        finally
        {
            lock (gate) renewing = null;
        }
    }
}
