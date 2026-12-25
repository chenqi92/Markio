namespace Markio;

/// <summary>要取，可是这会儿不取：按流量算钱，或者说好了点开再取。</summary>
internal sealed class Postponed : Exception;

/// <summary>先不取的附件。对面有、本地没有，另外记着，不能当成是本地删了。</summary>
internal sealed partial class Engine
{
    /// <summary>文档总是取。文字文件平常也取，太大的才算附件。</summary>
    private static bool IsAttachment(string path, long size) => FileNode.KindOf(path) switch { FileKind.Doc => false, FileKind.Text => size > Habits.Big, _ => true };

    /// <summary>这会儿能不能去取它的内容。不知道多大的，按流量算钱时当成大的。</summary>
    private bool MayFetch(string path, long size) =>
        !IsAttachment(path, size) || habits.Attachments == Attaching.All || size is >= 0 and <= Habits.Big || !IsMetered();

    /// <summary>对面新有的一个，先不取。手边就有一样的，不用取也有。</summary>
    private bool IsLater(Item item, Pass pass) => item is { Base: null, Local: null, Remote: { Version: var version } file } && IsAttachment(file.Path, version.Size)
        && (habits.Attachments == Attaching.Asked || !MayFetch(file.Path, version.Size)) && !(version.Hash is { } hash && pass.Twins.ContainsKey(hash));

    /// <summary>以前说好先不取的，和这一趟看到的对一遍。</summary>
    private void SettleLaters(Dictionary<string, Item> items, RemoteListing there, Pass pass, Report report)
    {
        if (ledger.Laters() is not { Count: > 0 } all) return;
        var (files, gone) = (Paths.Table<RemoteVersion>(), new List<string>());
        foreach (var file in there.Files) files.TryAdd(file.Path, file.Version);
        foreach (var later in all)
        {
            var isManaged = pass.Holds(later.Path) || later.IsMoved && pass.Holds(later.There);
            // 对面没有了、不归这里管了、那个位置本地自己有了一个的，都不再是“没取”。
            var isGone = !isManaged || items.GetValueOrDefault(later.Path)?.Local is not null || !files.ContainsKey(later.There) && there.Why(later.There) is null;
            if (isGone) gone.Add(later.Path);
            else pass.Laters[later.There] = later;
            if (!isGone && files.TryGetValue(later.There, out var version)) pass.Pending[later.There] = version;
        }
        if (gone.Count == 0) return;
        ledger.Dismiss(gone);
        report.DidWork = true;
    }

    /// <summary>先不取，记下对面是哪一版。</summary>
    private Outcome PutOff(RemoteFile file, Pass pass)
    {
        var (fresh, isNew) = (new Ledger.Later(file.Path, file.Path, file.Version with { Hash = null }), false);
        lock (pass.Laters)
        {
            if (pass.Laters.GetValueOrDefault(file.Path) == fresh) return new Outcome();
            isNew = !pass.Laters.ContainsKey(file.Path);
            pass.Laters[file.Path] = fresh;
        }
        Note(pass, () => ledger.Postpone(fresh), isLoose: true);
        if (isNew) Journal?.Add(StepKind.Later, file.Path);
        return new Outcome { DidWork = true };
    }

    // 没取的也会挪地方

    /// <summary>应用里挪过、还没告诉对面的；在别处整夹改了名，里面没取的那几个也该跟着走。</summary>
    private async Task MoveLaters(List<Item> items, Pass pass, Report report, HashSet<string> again, CancellationToken cancel)
    {
        if (pass.Laters.Count == 0) return;
        var moved = new List<(Ledger.Later Later, string Goal)>();
        // 这一趟没看见的先不动。
        foreach (var later in pass.Laters.Values.Where(later => pass.Pending.ContainsKey(later.There))) if ((later.IsMoved ? later.Path : Carried(later.Path, pass)) is { } goal) moved.Add((later, goal));
        if (moved.Count == 0) return;
        var settled = Paths.Set(moved.Select(one => one.Later.There));
        items.RemoveAll(item => item is { Base: null, Local: null } && settled.Contains(item.Path));
        if (!IsWriting) return;
        if (pass.IsHolding)
        {
            report.IsWaiting = true;
            return;
        }
        foreach (var (later, goal) in moved.OrderBy(one => one.Goal, Paths.Sorting))
        {
            if (!later.IsMoved) ledger.MoveLaters([(later.Path, goal)]);
            var now = later with { Path = goal };
            try
            {
                if (await Shift(now, pass, cancel)) again.Add(goal);
            }
            catch (Refused refused)
            {
                // 那里已经有别的了，放回原处；对面刚变过的，再看一趟。
                if (refused.IsChanged && await remote.Look(goal, cancel) is null) again.Add(goal);
                else
                {
                    ledger.MoveLaters([(goal, later.There)]);
                    report.Troubles[goal] = "那里已经有一个了，没有挪过去";
                    report.DidWork = true;
                }
            }
            catch (Trouble trouble) when (trouble.Code != TroubleCode.BadCredentials)
            {
                report.Troubles[goal] = trouble.Message;
            }
        }
    }

    /// <summary>对面跟着挪。不会换名字的，只好先取下来，再照平常挪过地方的那样传过去。</summary>
    private async Task<bool> Shift(Ledger.Later later, Pass pass, CancellationToken cancel)
    {
        if (pass.Traits.CanMove)
        {
            var version = await remote.Move(later.There, later.Path, pass.Pending[later.There], pass.Traits, cancel);
            void Settle()
            {
                ledger.Dismiss(later.Path);
                if (pass.Holds(later.Path)) ledger.Postpone(new Ledger.Later(later.Path, later.Path, version));
            }
            Journal?.Add(StepKind.Moved, later.There, later.Path);
            if (batch is null)
            {
                ledger.Together(Settle);
                return true;
            }
            pass.Basket.Add(new Staged(later.Path, () => { }, () => Settle(), () => { }));
            return false;
        }
        if (!MayFetch(later.There, pass.Pending[later.There].Size)) return false;
        if (await remote.Look(later.Path, cancel) is not null) throw Refused.Changed();
        await Bring(later with { Version = pass.Pending[later.There] }, cancel);
        return true;
    }

    /// <summary>所在的那一夹在别处整个改了名：里面取过的都到了哪里，它也该在哪里。说不准的是空的。</summary>
    private string? Carried(string path, Pass pass)
    {
        if (pass.Shifts.Count == 0) return null;
        for (var folder = Paths.Folder(path); folder.Length > 0; folder = Paths.Folder(folder))
        {
            if (pass.IsHere(folder)) return null;
            var goals = Paths.Set();
            foreach (var (old, now) in pass.Shifts)
            {
                if (!Paths.IsInside(old, folder)) continue;
                var rest = old[folder.Length..];
                goals.Add(now.EndsWith(rest, StringComparison.Ordinal) ? now[..^rest.Length] : "");
            }
            if (goals.Count > 0) return goals.Count == 1 && goals.First() is { Length: > 0 } goal ? goal + path[folder.Length..] : null;
        }
        return null;
    }

    // 点开了才取

    /// <summary>现在就取这一个，不等哪一趟，也不管是不是按流量算钱。返回放在了哪里；已经有了的、对面没有了的说清楚。</summary>
    public async Task<string> Bring(string path, CancellationToken cancel)
    {
        Meet();
        if (ledger.Traits is { } traits) remote.Recall(traits);
        for (var turn = 0; turn < 3; turn++)
        {
            if (ledger.LaterAt(path) is not { } later) return folder.Has(path) ? path : throw new Trouble(TroubleCode.NotFound, $"“{Paths.Name(path)}”在对面已经没有了");
            try
            {
                await Bring(later, cancel);
                if (!isBusy) Journal?.Close();
                return path;
            }
            catch (Refused refused)
            {
                // 对面刚换过一版、刚删掉。问清楚现在是哪一版再取。
                if (await remote.Look(later.There, cancel) is not { } now) ledger.Dismiss(path);
                else if (refused.IsChanged) ledger.Postpone(later with { Version = now with { Hash = null } });
                else throw;
            }
        }
        throw new Trouble(TroubleCode.Other, $"“{Paths.Name(path)}”一直有人在改，过一会儿再取");
    }

    /// <summary>只发的时候，人说这几个不是真删的：专门去取回来这一次。对面也没有了的不算。</summary>
    public async Task Reclaim(IEnumerable<string> paths, CancellationToken cancel)
    {
        foreach (var path in paths)
        {
            if (folder.Find(path) is not null || await remote.Look(path, cancel) is not { } now) continue;
            ledger.Postpone(new Ledger.Later(path, path, now with { Hash = null }));
            await Bring(path, cancel);
        }
    }

    private async Task Bring(Ledger.Later later, CancellationToken cancel)
    {
        folder.Full(later.Path);
        var (data, version) = await remote.Read(later.There, later.Version.Tag is null && later.Version.Size < 0 ? null : later.Version, cancel);
        var hash = Digest.Version(data);
        try
        {
            folder.Write(data, later.Path, version: null);
        }
        catch (Folder.Changed changed) when (changed.Now is { } now && Digest.Version(now) == hash)
        {
            // 同步的那一趟正好也取来了。
        }
        catch (Folder.Changed)
        {
            throw new Trouble(TroubleCode.Exists, $"那里已经有一个叫“{Paths.Name(later.Path)}”的了");
        }
        ledger.Together(() =>
        {
            ledger.Dismiss(later.Path);
            // 挪过、还没告诉对面的：说好的记在对面现在的位置上，下一趟照改了名的跟上。
            ledger.Agree(new Ledger.Base(later.There, later.There, hash, version), TextOf(data, later.There));
            if (later.IsMoved) ledger.Move([(later.There, later.Path)]);
        });
        Journal?.Add(StepKind.Taken, later.Path);
    }
}
