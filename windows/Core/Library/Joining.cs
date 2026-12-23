namespace Markio;

/// <summary>连上、断开一处来源。</summary>
internal sealed class Joining(Sites sites, Keeper keeper)
{
    private static string Label(string name) => name.Trim() is { Length: > 0 } label ? label : throw new Trouble(TroubleCode.InvalidName, "要有个名字");

    private Place Join(Roster.Entry entry)
    {
        var place = sites.Join(entry);
        keeper.Mind(place.Id);
        return place;
    }

    /// <summary>应用自己管的文件夹，建在 <c>files</c> 下面，就叫这个名字，撞了加编号。</summary>
    public Place Own(string name)
    {
        var label = Label(name);
        if (sites.Left.FirstOrDefault(entry => entry.Place.Name == label && entry.Place.Origin is Origin.Own) is { } old) return Join(old);
        return Join(new Roster.Entry(new Place(Guid.NewGuid(), label, new Origin.Own()), Paths.CleanWhole(label) is { Length: > 0 } folder ? folder : "资料"));
    }

    /// <summary>用户选的文件夹。</summary>
    public async Task<Place> Picked(string path, string? name)
    {
        var picked = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var real = Real(picked);
        foreach (var place in sites.Places)
        {
            var there = Real(sites.FolderOf(place.Id).Root);
            if (there.Equals(real, Comparison)) throw new Trouble(TroubleCode.Exists, $"已经加过了，就是“{place.Name}”");
            if (IsInside(there, real) || IsInside(real, there)) throw new Trouble(TroubleCode.Exists, $"和“{place.Name}”是套在一起的两个文件夹，同一篇会出现两次");
        }
        var old = sites.Left.FirstOrDefault(entry => entry.Place.Origin is Origin.Folder folder && Real(folder.Path).Equals(real, Comparison));
        var label = Label(name ?? (Path.GetFileName(picked) is { Length: > 0 } own ? own : picked.TrimEnd('\\', '/')));
        // 看得到才加进来。
        await new Folder(picked).Run(folder => folder.Peek());
        return Join(new Roster.Entry(new Place(old?.Place.Id ?? Guid.NewGuid(), label, new Origin.Folder(picked))));
    }

    private static StringComparison Comparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static bool IsInside(string inner, string outer) => inner.StartsWith(Path.TrimEndingDirectorySeparator(outer) + Path.DirectorySeparatorChar, Comparison);

    /// <summary>自己是链接的，看它指到哪里。</summary>
    private static string Real(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    /// <summary>先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。</summary>
    public async Task<Place> Remote(string name, Origin origin, string secret)
    {
        var remote = sites.Remote(origin, secret) ?? throw new Trouble(TroubleCode.BadServer, "没有填服务器地址");
        var label = Label(name);
        RemoteTraits traits;
        try
        {
            traits = await remote.Probe(isWriting: true, CancellationToken.None);
        }
        catch (Refused refused)
        {
            throw refused.Trouble;
        }
        // 试的这会儿也可能又点了一次。
        if (sites.Places.Find(IsSame) is { } there) throw new Trouble(TroubleCode.Exists, $"已经连着了，就是“{there.Name}”");
        var id = sites.Left.FirstOrDefault(entry => IsSame(entry.Place))?.Place.Id ?? Guid.NewGuid();
        sites.SetSecret(secret, id);
        using (var ledger = sites.OpenLedger(id))
        {
            ledger.Belong(remote.Identity);
            ledger.Traits = traits;
        }
        return Join(new Roster.Entry(new Place(id, label, origin)));

        bool IsSame(Place place) => sites.Remote(place.Origin, "")?.Identity == remote.Identity;
    }

    public void Rename(PlaceId place, string name)
    {
        sites.Change(sites.Place(place) with { Name = Label(name) });
        sites.Hub.DocsChanged(place);
    }

    public void SetReadOnly(PlaceId place, bool isReadOnly)
    {
        sites.Change(sites.Place(place) with { IsReadOnly = isReadOnly });
        // 能不能写是连接时定下的，换了要重新连。
        sites.Site(place).Engine = null;
        sites.Hub.DocsChanged(place);
        if (!isReadOnly) keeper.SyncSoon(place);
    }

    /// <summary>只断开，原件和本地文件都不删。</summary>
    public async Task Remove(PlaceId place)
    {
        if (sites.Drop(place) is not { } site) return;
        await site.Rest();
        // 停的这会儿又连回来了，就别把它的东西清掉。
        if (sites.Find(place) is not null) return;
        try
        {
            sites.SetSecret(null, place);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 清不掉的留在凭据管理器里，来源已经断开了。
        }
        site.Ledger?.Dispose();
        sites.Records.Shelf.Close(place);
        Passing.Try(() => sites.Records.Index.RemoveAll(place));
        sites.Hub.Tell(new LibraryEvent.Docs(place));
    }
}
