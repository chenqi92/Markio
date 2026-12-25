using System.Collections.Concurrent;
using Markio.Text;

namespace Markio;

/// <summary>把对面的新内容并进本地。</summary>
internal sealed partial class Engine
{
    /// <summary>像是只传了一半的，第一次看见是什么时候。</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> suspects = [];

    /// <summary>
    /// 把对面这一版并进本地，然后记成说好的。返回新的说好的，和本地现在的内容。
    /// </summary>
    private (Ledger.Base, string?) Absorb(Item item, string local, string there, byte[] theirs, RemoteVersion version, Pass pass, Outcome outcome)
    {
        var (sent, hash) = (pass.SentTo(item.Path), item.Hash);
        var agreed = new Ledger.Base(item.Path, there, Digest.Version(theirs), version);
        var isMine = agreed.Hash == hash || agreed.Hash == item.Base?.Hash || sent.Exists(one => one.Mine == agreed.Hash && !IsBack(one) || IsHalf(one, theirs, pass));
        if (!isMine)
        {
            // 没有说好的那一版可比，就拿本地的比。
            var before = (item.Base is { } old ? ledger.Text(old.Hash) : null) ?? folder.Read(local);
            WaitForRest(there, before, theirs, version, pass);
            hash = Weave(item, local, theirs, StartOf(item, theirs, sent, pass), outcome);
            outcome.DidWork = true;
        }
        List<Ledger.Sent> remaining = Remaining(sent, version, pass);
        // 本地没有换过内容的，可以攒一会儿再记。
        if (isMine) Note(pass, () => ledger.Agree(agreed, TextOf(theirs, item.Path), remaining));
        else ledger.Agree(agreed, TextOf(theirs, item.Path), remaining);
        if (outcome.Pulled is not null) Journal?.Add(StepKind.Taken, item.Path);
        if (outcome.Clash is { } clash) Journal?.Add(StepKind.Split, clash);
        return (agreed, hash);

        // 我写好以后又收过别处的，现在对面正好和我那一次写的一字不差：是别处把后来添的删掉了，不是还停在我那一次。对面挡得住同时写的才敢这么说。
        bool IsBack(Ledger.Sent one) => one.IsHeard && pass.Traits.Protects(version) && item.Base is { } old && !sent.Exists(other => other.Mine == old.Hash);
    }

    /// <summary>断在半路的那一次，对面留下了前半截。整个写好才换上去的不会有一半：短了就是真的有人删了结尾。</summary>
    private bool IsHalf(Ledger.Sent sent, byte[] theirs, Pass pass) =>
        !remote.IsExact && pass.Traits.MayTear && !sent.IsHeard && ledger.Text(sent.Mine) is { } mine && mine.Length > theirs.Length && mine.AsSpan().StartsWith(theirs);

    /// <summary>挡不住同时写的服务器上，还得继续盯着的那几次。</summary>
    private List<Ledger.Sent> Remaining(List<Ledger.Sent> sent, RemoteVersion version, Pass pass)
    {
        var isGuarded = pass.Traits.Protects(version);
        // 没有回音，也许写成了：从现在起也要防着被盖掉。
        return [.. sent.Where(one => one.IsHeard ? !IsOver(one) : !isGuarded).Select(one => one.IsHeard ? one : one with { IsHeard = true, At = Now() })];
    }

    /// <summary>写完够久了，和我同时写的早该写完了。</summary>
    private bool IsOver(Ledger.Sent sent) => sent.IsHeard && Now() - sent.At >= Crossing;

    /// <summary>合并从哪一版算起。</summary>
    private Traces.Start StartOf(Item item, byte[] theirs, List<Ledger.Sent> sent, Pass pass)
    {
        var now = Words(theirs);
        foreach (var (at, one) in sent.Index())
        {
            if (!one.IsHeard) continue;
            // 看不懂的没法逐字比，宁可多留一份。
            if (Old(one.Before) is not { } before || Old(one.Mine) is not { } mine || now is null) return new Traces.Start.Overrun(one.Before);
            // 后来我自己又写过去、已经没有那一行了的，是我换掉的，不是被盖掉的：当成盖掉，换掉的又会回来。那一次有没有回音都一样，本来就是不要它了。
            if (Traces.Missing(before, mine, now).Keys.Any(line => sent[(at + 1)..].TrueForAll(later => Old(later.Mine) is not { } next || Traces.Holds(next, line)))) return new Traces.Start.Overrun(one.Before);
        }
        var unheard = sent.FindAll(one => !one.IsHeard);
        foreach (var one in unheard.AsEnumerable().Reverse())
        {
            if (Old(one.Before) is not { } before || Old(one.Mine) is not { } mine || now is null) continue;
            // 可能只传了一半，又被别人接着改过：少掉的分不清是没传到还是被删了，要整篇都在才算写成了。
            if (pass.Traits.MayTear && Traces.Missing("", mine, now).Count > 0) continue;
            if (Traces.Landed(before, mine, now)) return new Traces.Start.Agreed(one.Mine);
        }
        if (unheard.Count > 0 && pass.Traits.MayTear) return new Traces.Start.Unfinished(item.Base?.Hash);
        return item.Base is { } agreed ? new Traces.Start.Agreed(agreed.Hash) : new Traces.Start.Nowhere();
    }

    /// <summary>以前那一版的文字。本来就没有的算空的，原文没留下的是空值。</summary>
    private string? Old(string? hash) => hash is null ? "" : ledger.Text(hash) is { } text ? Words(text) : null;

    /// <summary>
    /// 合到一起，写进本地。合不上的，本地那份另存，原来的位置放对面的。返回本地现在的内容。
    /// </summary>
    private string Weave(Item item, string local, byte[] theirs, Traces.Start start, Outcome outcome)
    {
        var mine = folder.Read(local);
        var (hash, result) = (Digest.Version(mine), theirs);
        if (start != new Traces.Start.Agreed(hash))
        {
            if (Merged(item.Path, mine, theirs, start) is { } both) result = both;
            else (outcome.Clash, outcome.Again) = (SetAside(local, mine), item.Path);
        }
        if (!result.AsSpan().SequenceEqual(mine))
        {
            Keep(item.Path, mine);
            folder.Write(result, local, hash);
            outcome.Pulled = item.Path;
        }
        return Digest.Version(result);
    }

    private byte[]? Merged(string path, byte[] mine, byte[] theirs, Traces.Start start)
    {
        if (!Paths.IsDoc(path) || Math.Max(mine.Length, theirs.Length) > Ledger.MostText) return null;
        if (Reading.TryDecode(mine) is not { } own || Words(theirs) is not { } their) return null;
        var before = start switch
        {
            Traces.Start.Agreed(var hash) => Old(hash),
            Traces.Start.Overrun(var hash) => Old(hash),
            Traces.Start.Unfinished(var hash) => Old(hash),
            _ => null,
        };
        // 起点本来该有，可是没留下原文，只能当各写各的。
        if (Traces.Weave(before is null ? new Traces.Start.Nowhere() : start, before, own.Text, their) is not { } text) return null;
        try
        {
            return TextCodec.Encode(text, own.Encoding);
        }
        catch (CodecException)
        {
            // 对面的字，这边的编码写不下。
            return TextCodec.Encode(text, TextEncoding.Utf8);
        }
    }

    /// <summary>本地这份原样存在旁边。断了重来时认出已经存过的，不存两份。</summary>
    private string SetAside(string local, byte[] mine)
    {
        var (name, extension) = (Clash.Name(local, device, Now()), Paths.Extension(local));
        var original = Clash.Original(local) ?? local;
        var ready = folder.List().Items.Find(item =>
            item.Path != local && item.Size == mine.Length && !item.IsAway && Paths.Same(Clash.Original(item.Path), original) && IsIt(item.Path));
        return ready?.Path ?? folder.Add(mine, Paths.Join(Paths.Folder(local), extension.Length == 0 ? name : $"{name}.{extension}"));

        bool IsIt(string path)
        {
            try
            {
                return folder.Read(path).AsSpan().SequenceEqual(mine);
            }
            catch (Trouble)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 别的设备正传到一半，或者断在了半路。取了就会以为后半篇被删掉了，所以等一等。
    /// </summary>
    private void WaitForRest(string path, byte[]? before, byte[] theirs, RemoteVersion version, Pass pass)
    {
        if (remote.IsExact || !pass.Traits.MayTear && IsWriting || !Paths.IsDoc(path) || !Traces.LooksCut(before, theirs)) return;
        // 对面的钟可能快，那样永远显得刚写不久，所以也从第一次看见时算起。
        var now = Now();
        var first = suspects.GetOrAdd($"{path} {Digest.Version(theirs)}", now);
        if (now - first < HalfSent && now - (version.Modified ?? first) < HalfSent) throw new Trouble(TroubleCode.Other, "对面那份像是只传了一半，等传完再取");
    }

    // 文字

    /// <summary>要留原文的才给。别的合不了，留着没用。</summary>
    private static byte[]? TextOf(byte[] data, string path) => Paths.IsDoc(path) && data.Length <= Ledger.MostText ? data : null;

    private static string? Words(byte[] data) => Reading.TryDecode(data)?.Text;
}
