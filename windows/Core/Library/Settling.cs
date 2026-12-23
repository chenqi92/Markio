namespace Markio;

/// <summary>处理单独一篇。</summary>
internal sealed partial class Engine
{
    private async Task<Outcome> Settle(Item item, Pass pass, CancellationToken cancel)
    {
        switch (item)
        {
            case { Base: { } agreed, Local: { } local, Remote: { } file }: return await Follow(item, agreed, local, file, pass, cancel);
            case { Base: null, Local: { } local, Remote: { } file }: return await Meet(item, local, file, pass, cancel);
            case { Base: null, Local: { } local }: return await Offer(item.Path, local, pass, cancel);
            case { Base: null, Remote: { } file }: return await Take(file, pass, cancel);
            case { Base: { } agreed, Local: { } local }: return await GoneThere(item, agreed, local, pass, cancel);
            case { Base: { } agreed, Remote: { } file }: return await GoneHere(item, agreed, file, pass, cancel);
            default:
                ledger.Forget(item.Path);
                return new Outcome();
        }
    }

    /// <summary>两边都在：先并入对面的，再写回去。</summary>
    private async Task<Outcome> Follow(Item item, Ledger.Base old, string local, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        var (outcome, agreed, hash) = (new Outcome(), old, item.Hash);
        if (!old.Version.IsSame(file.Version) || !old.Version.IsSettled || old.There != file.Path)
        {
            var (theirs, version) = await remote.Read(file.Path, file.Version, cancel);
            (agreed, hash) = Absorb(item, local, file.Path, theirs, version, pass, outcome);
        }
        else if (pass.SentTo(item.Path) is var sent && sent.Exists(IsOver))
        {
            // 过了这么久还是我写的那一版，没有被谁盖掉。
            ledger.Agree(agreed, null, sent.Where(one => !IsOver(one)));
        }
        if (!IsWriting || hash == agreed.Hash) return outcome;
        await Push(item.Path, local, file.Path, agreed, pass, cancel);
        outcome.DidWork = true;
        return outcome;
    }

    /// <summary>本地的写过去。先记下打算写什么，没等到回音时才说得清成没成。</summary>
    private async Task Push(string path, string local, string there, Ledger.Base? over, Pass pass, CancellationToken cancel)
    {
        var mine = folder.Read(local);
        var hash = Digest.Version(mine);
        if (hash == over?.Hash) return;
        var sent = new Ledger.Sent(path, over?.Hash, hash, Now());
        ledger.Intend(sent, TextOf(mine, path));
        RemoteVersion version;
        try
        {
            version = await remote.Write(mine, there, over?.Version, pass.Traits, cancel);
        }
        catch (Refused)
        {
            ledger.Withdraw(sent);
            throw;
        }
        // 对面挡得住同时写的，说写好就是写好了。挡不住的，过一会儿再看一眼才算。
        var isSure = pass.Traits.Guards(over?.Version) && pass.Traits.Protects(version);
        var agreed = new Ledger.Base(path, there, hash, version);
        ledger.Agree(agreed, TextOf(mine, path), isSure ? [] : [.. ledger.SentTo(path).Where(one => one.IsHeard), sent with { IsHeard = true, At = Now() }]);
    }

    /// <summary>本地的新文件。</summary>
    private async Task<Outcome> Offer(string path, string local, Pass pass, CancellationToken cancel)
    {
        if (!IsWriting) return new Outcome();
        await Push(path, local, Paths.Composed(local), null, pass, cancel);
        return new Outcome { DidWork = true };
    }

    /// <summary>对面的新文件。</summary>
    private async Task<Outcome> Take(RemoteFile file, Pass pass, CancellationToken cancel)
    {
        var path = file.Path;
        var (theirs, version) = await remote.Read(path, file.Version, cancel);
        var agreed = new Ledger.Base(path, path, Digest.Version(theirs), version);
        if (pass.SentTo(path).Exists(one => one.Mine == agreed.Hash))
        {
            // 是我传上去的，没等到回音，后来本地又删了或改了名。记下来，下一趟按删除处理。
            ledger.Agree(agreed, TextOf(theirs, path));
            return new Outcome { Again = path };
        }
        WaitForRest(path, null, theirs, version, pass);
        Land(theirs, path);
        ledger.Agree(agreed, TextOf(theirs, path));
        return new Outcome { Pulled = path, DidWork = true };
    }

    /// <summary>对面的放到本地，那里该是空的。</summary>
    private void Land(byte[] theirs, string path)
    {
        try
        {
            folder.Write(theirs, path, version: null);
        }
        catch (Folder.Changed) when (folder.Find(path) is not null && !folder.Has(path))
        {
            // 不分大小写的磁盘上，Tea.md 和 tea.md 只放得下一个。
            throw new Trouble(TroubleCode.Exists, "和另一个文件只差大小写，这台设备上放不下");
        }
    }

    /// <summary>两边各有一个同名的，没有说好过。</summary>
    private async Task<Outcome> Meet(Item item, string local, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        var outcome = new Outcome();
        var (theirs, version) = await remote.Read(file.Path, file.Version, cancel);
        Absorb(item, local, file.Path, theirs, version, pass, outcome);
        // 登记好了，合出来的下一趟再写过去。
        if (outcome.DidWork) outcome.Again = item.Path;
        return outcome;
    }

    /// <summary>对面删了。本地没动过就跟着删，动过的重新传上去。</summary>
    private async Task<Outcome> GoneThere(Item item, Ledger.Base agreed, string local, Pass pass, CancellationToken cancel)
    {
        // 刚写过去就不见了，多半是删的人没看见我写的。
        var isUntouched = item.Hash == agreed.Hash && pass.SentTo(item.Path).Count == 0;
        if (!isUntouched)
        {
            if (!IsWriting) return new Outcome();
            ledger.Forget(item.Path);
            return await Offer(item.Path, local, pass, cancel);
        }
        if (pass.Held.Contains(item.Path)) return new Outcome();
        if (await remote.Look(agreed.There, cancel) is not null) throw Refused.Changed();
        // 先忘掉再扔。反过来的话断在中间，后来同名的新文件会被当成是从这一篇改出来的。
        ledger.Forget(item.Path);
        folder.Trash(local, agreed.Hash);
        return new Outcome { Pulled = item.Path, DidWork = true };
    }

    /// <summary>本地删了。对面没动过就跟着删，动过的拿回来。</summary>
    private async Task<Outcome> GoneHere(Item item, Ledger.Base agreed, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        if (pass.Held.Contains(item.Path)) return new Outcome();
        if (!IsWriting)
        {
            // 只读的来源是对面的样子，少了就补回来。
            ledger.Forget(item.Path);
            return await Take(file, pass, cancel);
        }
        var version = file.Version;
        if (!agreed.Version.IsSame(version) || !agreed.Version.IsSettled)
        {
            (var theirs, version) = await remote.Read(file.Path, file.Version, cancel);
            var hash = Digest.Version(theirs);
            if (hash != agreed.Hash && !pass.SentTo(item.Path).Exists(one => one.Mine == hash))
            {
                WaitForRest(file.Path, ledger.Text(agreed.Hash), theirs, version, pass);
                Land(theirs, file.Path);
                ledger.Agree(new Ledger.Base(item.Path, file.Path, hash, version), TextOf(theirs, file.Path));
                return new Outcome { Pulled = item.Path, DidWork = true };
            }
        }
        // 只看大小写也一样的：改名只改了大小写时，旧名字问起来还是“在”。
        if (folder.Has(item.Path)) throw Refused.Changed();
        if (ledger.Text(agreed.Hash) is { } old) Keep(item.Path, old);
        ledger.Leave(item.Path);
        try
        {
            await remote.Remove(file.Path, version, pass.Traits, cancel);
        }
        catch (Refused)
        {
            ledger.Stay(item.Path);
            throw;
        }
        ledger.Forget(item.Path);
        return new Outcome { DidWork = true };
    }
}
