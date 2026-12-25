namespace Markio;

/// <summary>递给对面的凭据：人填的密码，或者会过期的令牌。一处来源只有这一个，所以同时只有一个人在换。</summary>
internal sealed class Key(string secret, SignIn signIn)
{
    private readonly Lock gate = new();
    private Grant? grant = Grant.Of(secret);

    /// <summary>正在换的那一次，换的是哪一张。不管哪一张都要用掉续期令牌，所以一次只换一张。</summary>
    private (string? Host, Task<bool> Task)? renewing;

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
    public async Task<string> Ready(CancellationToken cancel) => await Take(null, null, cancel) ?? secret;

    /// <summary>对面不认 <paramref name="refused"/>：换一次，或者用别人刚换好的。没得换就是空的。</summary>
    public Task<string?> Again(string refused, CancellationToken cancel) => Take(null, refused, cancel);

    /// <summary>说过不带令牌不行的那台 SharePoint。没有就是空的。</summary>
    public string? Host
    {
        get
        {
            lock (gate) return grant?.Inside.Site?.Host;
        }
    }

    /// <summary>只给那一台 SharePoint 用的。没得换就是空的。</summary>
    /// <param name="host">要先查过就是这个账号的盘在的那一台。</param>
    /// <param name="refused">它刚不认的那一张。</param>
    public Task<string?> For(string host, string? refused, CancellationToken cancel) => Take(host, refused, cancel);

    /// <param name="host">空的是接口用的那一张。</param>
    private async Task<string?> Take(string? host, string? refused, CancellationToken cancel)
    {
        for (var isDone = false; ;)
        {
            (string? Host, Task<bool> Task) turn;
            string? spare;
            lock (gate)
            {
                if (grant is not { Inside: var inside }) return null;
                var now = signIn.Now().ToUnixTimeSeconds();
                var (access, until) = host is null ? (inside.Access, inside.Until) : inside.Site is { } site && site.Host == host ? (site.Access, site.Until) : (null, null);
                if (renewing is null && !isUnsaved)
                {
                    if (access is not null && (isDone || access != refused && !Tokens.IsDue(until, now))) return access;
                    if (inside.Refresh is null) return refused is null ? access : null;
                }
                spare = refused is null && !isUnsaved && until > now ? access : null;
                turn = renewing ??= (host, Renew(host));
            }
            try
            {
                isDone = await turn.Task.WaitAsync(cancel) && turn.Host == host;
            }
            // 没换成，旧的还有几分钟。
            catch (Trouble trouble) when (spare is not null && (trouble.IsAway || trouble.Code == TroubleCode.BadServer))
            {
                return spare;
            }
            // 没换成的是另外那一张，和这里要的没有关系。
            catch (Exception) when (turn.Host != host && !cancel.IsCancellationRequested)
            {
                isDone = false;
            }
        }
    }

    /// <summary>正在换的那一次有了结果、新的存好了。没有在换的马上就好。</summary>
    public async Task Settled()
    {
        Task? turn;
        lock (gate) turn = renewing?.Task;
        if (turn is not null) await Crowd.Ended(turn);
    }

    /// <summary>开始换了就换到底，等的人走了也不停：对面一换，旧的两个都作废，回音不能丢。</summary>
    /// <returns>真的换了一次；上次换好没存上的，这次只是补存。</returns>
    private async Task<bool> Renew(string? host)
    {
        await Task.Yield();
        try
        {
            var isFresh = !isUnsaved;
            if (isFresh)
            {
                var fresh = await signIn.Renew(grant!, CancellationToken.None, host).ConfigureAwait(false);
                lock (gate) (grant, isUnsaved) = (fresh, true);
            }
            Store?.Invoke(Secret);
            lock (gate) isUnsaved = false;
            return isFresh;
        }
        finally
        {
            lock (gate) renewing = null;
        }
    }
}
