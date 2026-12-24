namespace Markio;

/// <summary>写回去：先攒着，再做成一个提交推过去。</summary>
internal sealed partial class GitRemote
{
    /// <summary>再大的不推：GitHub 拒收 100 MB 的，Gitee 只收 50 MB。</summary>
    internal const long Largest = 50 << 20;

    /// <summary>篮子里的一样。</summary>
    /// <param name="Id">空的是拿掉。</param>
    /// <param name="Data">改名的、抄来的没有，内容对面已经有了。</param>
    private sealed record Staged(string? Id, string Mode, byte[]? Data);

    private readonly Dictionary<string, Staged> basket = [];

    /// <summary>推上去以后就是这样。</summary>
    private GitSight? next;

    public long Load { get; private set; }

    public long Weight(string path)
    {
        lock (gate) return basket.GetValueOrDefault(Full(path))?.Data?.Length ?? 0;
    }

    public void Drop()
    {
        lock (gate)
        {
            basket.Clear();
            (Load, next) = (0, null);
        }
    }

    public Trouble? Objection(string path, long size)
    {
        if (size > Largest) return new Trouble(TroubleCode.TooLarge, $"超过 {Largest >> 20} MB，Git 仓库放不下");
        return marks.IsLfs(Full(path)) ? new Trouble(TroubleCode.Other, "仓库里写明了这种文件要放进 Git LFS，这里还不会放") : null;
    }

    /// <summary>这一趟改到现在，这个位置上是什么。</summary>
    private (string Id, string Mode)? At(string full)
    {
        if (basket.TryGetValue(full, out var staged)) return staged.Id is { } id ? (id, staged.Mode) : null;
        return sight.Find(full) is { } entry ? (entry.Id, entry.Mode) : null;
    }

    /// <summary>新名字上放不放得下。放不下的说清楚，不让它连累整个提交。</summary>
    private void CheckRoom(string full)
    {
        if (At(full) is { } there) throw there.Mode.StartsWith("100", StringComparison.Ordinal) ? Refused.Changed() : Taken(full);
        for (var folder = Paths.Folder(full); folder.Length > 0; folder = Paths.Folder(folder))
        {
            if (At(folder) is { } above && above.Mode.TrimStart('0') != GitEntry.Folder) throw Taken(folder);
        }

        static Refused Taken(string path) => Refused.No(TroubleCode.Exists, $"对面的“{Paths.Name(path)}”已经是别的东西了，放不进去");
    }

    /// <summary>要动的那一份，还得是说好的那一版。</summary>
    private (string Id, string Mode) Same(string full, RemoteVersion version) => At(full) is { } there && there.Id == version.Tag ? there : throw Refused.Changed();

    public Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel)
    {
        lock (gate)
        {
            var (full, mode) = (Full(path), GitEntry.Plain);
            if (old is null) CheckRoom(full);
            else mode = Same(full, old).Mode;
            var id = HashOf(data);
            // 仓库里别处就有一样的，写上编号就行，不用再传一遍。
            var isThere = sight.HasFile(id);
            basket[full] = new Staged(id, mode, isThere ? null : data);
            if (!isThere) Load += data.Length;
            return Task.FromResult(new RemoteVersion(id, Size: data.Length, IsSettled: true));
        }
    }

    public Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        lock (gate)
        {
            var full = Full(path);
            basket[full] = new Staged(null, Same(full, version).Mode, null);
            return Task.CompletedTask;
        }
    }

    public Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        lock (gate)
        {
            var (old, fresh) = (Full(from), Full(to));
            var (id, mode) = Same(old, version);
            CheckRoom(fresh);
            basket[old] = new Staged(null, mode, null);
            basket[fresh] = new Staged(id, mode, null);
            return Task.FromResult(version);
        }
    }

    public async Task<GitVerdict> Submit(CancellationToken cancel)
    {
        var (made, about) = (new Dictionary<string, byte[]>(), (Origin.Git)Settled);
        var root = sight.With(basket.ToDictionary(one => one.Key, one => new GitSight.Change(one.Value.Id, one.Value.Mode)), made);
        // 改来改去又回到原样的，没有什么可推。
        if (root == sight.Root)
        {
            next = sight;
            return new GitVerdict(true);
        }
        bool Was(string full) => sight.Find(full) is not null;
        var message = GitMessage.Of([.. basket.Where(one => one.Value.Id is not null && Was(one.Key)).Select(one => one.Key)],
            [.. basket.Where(one => one.Value.Id is not null && !Was(one.Key)).Select(one => one.Key)], [.. basket.Where(one => one.Value.Id is null).Select(one => one.Key)]);
        var commit = new GitCommit(root, sight.Commit, about.Author, about.Mail, now(), message).Bytes();
        var id = sight.Format.Id("commit", commit);
        List<GitItem> items = [new("commit", commit), .. made.Values.Select(tree => new GitItem("tree", tree)),
            .. basket.Values.Where(one => one.Data is not null).DistinctBy(one => one.Id).Select(one => new GitItem("blob", one.Data!))];
        next = Trimmed(new GitSight(sight.Format, id, root, sight.Objects.Concat(made).ToDictionary())) ?? throw new Trouble(TroubleCode.BadServer, "手上的目录不全，下次再来");

        // 先看看分支还在不在原处，省得白传一趟。
        var (refs, offered) = GitWire.ReadPushing((await Greet(Send, home!.Address, cancel)).Body);
        if (refs.GetValueOrDefault(Branch) != sight.Commit) return new GitVerdict(false) { IsMoved = true };
        var ask = GitWire.AskPush(sight.Format, Branch, sight.Commit, id, sight.Commit, GitPack.Write(items, sight.Format), offered);
        var verdict = await Pushed(ask, cancel);
        // 没等到回音，去看看分支头是不是我们的提交。
        if (verdict.IsTaken is null && await Tip(cancel) == id) return new GitVerdict(true);
        return verdict;
    }

    /// <summary>推过去。说不清成没成的，回应是空的那一种。</summary>
    private async Task<GitVerdict> Pushed(byte[] ask, CancellationToken cancel)
    {
        HttpReply reply;
        try
        {
            reply = await Speak(new HttpAsk("POST", new Uri($"{home!.Address}/{Send}"),
                HttpAsk.Table(("Content-Type", $"application/x-{Send}-request"), ("Accept", $"application/x-{Send}-result")), ask), cancel);
        }
        catch (Trouble trouble) when (trouble.IsAway)
        {
            return new GitVerdict(null) { Why = trouble };
        }
        if (reply.IsDone) return GitWire.ReadPushed(reply.Body, Branch);
        // 对面明说不收，肯定没写进去。
        if (reply.Status is >= 400 and < 500 and not 408 || reply.Status is >= 300 and < 400) throw Refused.No(Failed(reply, "推送"));
        return new GitVerdict(null) { Why = Failed(reply, "推送") };
    }

    public void Accept()
    {
        if (next is null) return;
        sight = next;
        Remember();
        Drop();
    }
}
