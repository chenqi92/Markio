using System.Diagnostics;

namespace Markio;

/// <summary>处理单独一篇。</summary>
internal sealed partial class Engine
{
    /// <summary>对面放不下的大文件，下一趟再试一次；还是放不下，隔得越来越久，最多这么久。不到 <see cref="Bulky"/> 的一篇字，多试几次不要紧。</summary>
    private const int Rarest = 15;
    private const int Bulky = 1 << 20;

    /// <summary>对面放不下多大的，哪一趟、什么时候说的，连着说了几趟。</summary>
    private sealed record Fullness(long Size, int Turn, long At, int Times, Trouble Why)
    {
        public TimeSpan Wait => TimeSpan.FromMinutes(Times < 2 ? 0 : Math.Min(Rarest, 1 << Math.Min(Times - 1, 10)));
    }

    private Fullness? full;

    /// <summary>第几趟。</summary>
    private int turn;

    private bool IsCrowded(long size) => full is { } last && size >= last.Size && (last.Turn == turn || Stopwatch.GetElapsedTime(last.At, Ticks()) < last.Wait);

    /// <summary>人点了再试一次：也许刚腾出地方，也许服务器肯收大的了。</summary>
    public void Retry()
    {
        full = null;
        ledger.Lighten();
        // 会说哪里变了的，这一次也从头到尾看一遍。
        (remote as WebDav)?.LookWhole();
    }

    private async Task<Outcome> Settle(Item item, Pass pass, CancellationToken cancel)
    {
        if (!IsTaking) return await Hand(item, pass, cancel);
        switch (item)
        {
            case { Base: { } agreed, Local: { } local, Remote: { } file }: return await Follow(item, agreed, local, file, pass, cancel);
            case { Base: null, Local: { } local, Remote: { } file }: return await Meet(item, local, file, pass, cancel);
            case { Base: null, Local: { } local }: return await Offer(item, local, pass, cancel);
            case { Base: null, Remote: { } file }: return await Take(item, file, pass, cancel);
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
        if (IsTaking && !old.IsAt(file))
        {
            var (theirs, version) = await Fetch(item, file, pass, cancel);
            (agreed, hash) = Absorb(item, local, file.Path, theirs, version, pass, outcome);
        }
        else if (pass.SentTo(item.Path) is var sent && sent.Exists(IsOver))
        {
            // 过了这么久还是我写的那一版，没有被谁盖掉。
            ledger.Agree(agreed, null, sent.Where(one => !IsOver(one)));
        }
        else if (remote.IsExact && pass.SentTo(item.Path).Exists(one => Now() - one.At > HalfSent))
        {
            // 那一次没有回音，过了这么久对面还是老样子，不会再来了。
            ledger.Agree(agreed, null);
        }
        if (!IsWriting || hash == agreed.Hash) return outcome;
        if (pass.IsHolding || IsFresh(item, pass)) outcome.IsWaiting = true;
        else
        {
            // 刚并进来的先记下：等这一趟完了才记的话，会反过来盖掉推完记的那一版。
            if (batch is null) Record(pass);
            await Push(item, local, file.Path, agreed, pass, cancel);
            outcome.DidWork = true;
        }
        return outcome;
    }

    /// <summary>刚写过，多半还没写完，这一趟先不传。时间写在以后的说不准，不等它。</summary>
    private bool IsFresh(Item item, Pass pass) => pass.Pause > TimeSpan.Zero && item.Written is { } written && Now() - written is var age && age >= TimeSpan.Zero && age < pass.Pause;

    /// <summary>本地的写过去。先记下打算写什么，没等到回音时才说得清成没成。</summary>
    private async Task Push(Item item, string local, string there, Ledger.Base? over, Pass pass, CancellationToken cancel)
    {
        var path = item.Path;
        if (remote.Objection(there, item.Size) is { } no) throw no;
        var mine = folder.Read(local);
        var hash = Digest.Version(mine);
        if (hash == over?.Hash) return;
        if (pass.Heavy.GetValueOrDefault(path) == hash) throw new Trouble(TroubleCode.TooLarge, TooHeavy);
        // 刚说过放不下这么大的，隔一阵再试。小一点的也许还放得下。
        if (IsCrowded(mine.Length)) throw full!.Why;
        var sent = new Ledger.Sent(path, over?.Hash, hash, Now());
        var undo = Withdrawing(sent, pass);
        if (batch is not null)
        {
            var next = new Ledger.Base(path, there, hash, await remote.Write(mine, there, over?.Version, pass.Traits, cancel));
            var text = TextOf(mine, path);
            lock (pass.Basket) pass.Basket.Add(new Staged(path, () => ledger.Intend(sent, text), () =>
            {
                ledger.Agree(next, text);
                Journal?.Add(StepKind.Sent, path);
            }, undo) { There = there, Hash = hash });
            return;
        }
        ledger.Intend(sent, TextOf(mine, path));
        RemoteVersion version;
        try
        {
            version = await remote.Write(mine, there, over?.Version, pass.Traits, cancel);
        }
        catch (Refused refused)
        {
            undo();
            if (refused.Trouble.Code == TroubleCode.TooLarge) ledger.SetHeavy(path, hash);
            if (refused.Trouble.Code == TroubleCode.Full && mine.Length >= Bulky)
            {
                // 几个一起说的，算一趟。
                full = new Fullness(Math.Min(mine.Length, full?.Size ?? long.MaxValue), turn, Ticks(), full is null ? 1 : full.Turn == turn ? full.Times : full.Times + 1, refused.Trouble);
            }
            throw;
        }
        // 这么大的收下了，就是有地方了。
        if (mine.Length >= full?.Size) full = null;
        // 对面挡得住同时写的，说写好就是写好了。挡不住的，过一会儿再看一眼才算。
        var isSure = pass.Traits.Guards(over?.Version) && pass.Traits.Protects(version);
        var agreed = new Ledger.Base(path, there, hash, version);
        ledger.Agree(agreed, TextOf(mine, path), isSure ? [] : [.. ledger.SentTo(path).Where(one => one.IsHeard), sent with { IsHeard = true, At = Now() }]);
        Journal?.Add(StepKind.Sent, path);
    }

    /// <summary>本地的新文件。</summary>
    private async Task<Outcome> Offer(Item item, string local, Pass pass, CancellationToken cancel)
    {
        var there = PlaceOf(item, local);
        if (!IsWriting || IsIgnored(item, pass)) return new Outcome();
        if (pass.IsHolding || IsFresh(item, pass)) return new Outcome { IsWaiting = true };
        await Push(item, local, there, null, pass, cancel);
        return new Outcome { DidWork = true };
    }

    /// <summary>写到对面的哪里。对面不分大小写的，文件夹照它已经有的写。</summary>
    private string PlaceOf(Item item, string local) => Paths.Composed(remote.IsCaseBlind ? item.Path : local);

    /// <summary>对面的新文件。</summary>
    private async Task<Outcome> Take(Item item, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        var path = file.Path;
        if (IsLater(item, pass)) return PutOff(file, pass);
        CheckRoom(path);
        var (theirs, version) = await Fetch(item, file, pass, cancel);
        var agreed = new Ledger.Base(path, path, Digest.Version(theirs), version);
        if (pass.SentTo(path).Exists(one => one.Mine == agreed.Hash))
        {
            // 是我传上去的，没等到回音，后来本地又删了或改了名。记下来，下一趟按删除处理。
            ledger.Agree(agreed, TextOf(theirs, path));
            return new Outcome { Again = path };
        }
        WaitForRest(path, null, theirs, version, pass);
        Land(theirs, path);
        Note(pass, () => ledger.Agree(agreed, TextOf(theirs, path)));
        Journal?.Add(StepKind.Taken, path);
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
            throw Twin();
        }
    }

    /// <summary>两边各有一个同名的，没有说好过。</summary>
    private async Task<Outcome> Meet(Item item, string local, RemoteFile file, Pass pass, CancellationToken cancel)
    {
        var outcome = new Outcome();
        var (theirs, version) = await Fetch(item, file, pass, cancel);
        var (agreed, hash) = Absorb(item, local, file.Path, theirs, version, pass, outcome);
        // 登记好了，合出来的下一趟再写过去。本地接着改过的也别等到下次。
        if (outcome.DidWork || remote.IsExact && IsWriting && hash != agreed.Hash) outcome.Again = item.Path;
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
            // 还不到推的时候、整个都没了还在问人的，先记着它原来是有的。
            if (pass.IsHolding || pass.Held.Contains(item.Path) || IsFresh(item, pass)) return new Outcome { IsWaiting = true };
            // 等对面收下了再换：没传成就忘了的话，对面又放回来时没有原来的可比，一句会写成两句。
            if (batch?.Ignores(Paths.Composed(local)) == true) ledger.Forget(item.Path);
            return await Offer(item, local, pass, cancel);
        }
        if (pass.Held.Contains(item.Path)) return new Outcome();
        if (await remote.Look(agreed.There, cancel) is not null) throw Refused.Changed();
        // 先忘掉再扔。反过来的话断在中间，后来同名的新文件会被当成是从这一篇改出来的。
        ledger.Forget(item.Path);
        folder.Trash(local, agreed.Hash);
        folder.Tidy(Paths.Folder(local));
        Journal?.Add(StepKind.Trashed, item.Path);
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
            return await Take(item, file, pass, cancel);
        }
        if (pass.IsHolding || pass.IsPausing) return new Outcome { IsWaiting = true };
        var version = file.Version;
        if (IsTaking && (!agreed.Version.IsSame(version) || !agreed.Version.IsSettled))
        {
            CheckRoom(file.Path);
            (var theirs, version) = await Fetch(item, file, pass, cancel);
            var hash = Digest.Version(theirs);
            if (hash != agreed.Hash && !pass.SentTo(item.Path).Exists(one => one.Mine == hash))
            {
                WaitForRest(file.Path, ledger.Text(agreed.Hash), theirs, version, pass);
                Land(theirs, file.Path);
                ledger.Agree(new Ledger.Base(item.Path, file.Path, hash, version), TextOf(theirs, file.Path));
                Journal?.Add(StepKind.Taken, item.Path);
                return new Outcome { Pulled = item.Path, DidWork = true };
            }
        }
        // 只看大小写也一样的：改名只改了大小写时，旧名字问起来还是“在”。
        if (folder.Has(item.Path)) throw Refused.Changed();
        if (pass.Kept.TryGetValue(item.Path, out var now)) throw new Trouble(TroubleCode.Other, $"挪到了“{now}”，那里{(!pass.Holds(now) ? "不同步，对面" : batch is null ? "没传上去，对面" : "推不上去，仓库里")}原来那份还留着");
        var old = ledger.Text(agreed.Hash);
        // 上次去删也没有回音的，这一次没删，不等于那一次没删成。
        var isOld = pass.Leaving.Contains(item.Path);
        if (batch is not null)
        {
            await remote.Remove(file.Path, version, pass.Traits, cancel);
            lock (pass.Basket) pass.Basket.Add(new Staged(item.Path, Leave, () =>
            {
                ledger.Forget(item.Path);
                Journal?.Add(StepKind.Removed, item.Path);
            }, () =>
            {
                if (!isOld) ledger.Stay(item.Path);
            }));
            return new Outcome { DidWork = true };
        }
        Leave();
        try
        {
            await remote.Remove(file.Path, version, pass.Traits, cancel);
        }
        catch (Refused)
        {
            if (!isOld) ledger.Stay(item.Path);
            throw;
        }
        ledger.Forget(item.Path);
        Journal?.Add(StepKind.Removed, item.Path);
        return new Outcome { DidWork = true };

        void Leave()
        {
            if (old is not null) Keep(item.Path, old);
            ledger.Leave(item.Path);
        }
    }
}
