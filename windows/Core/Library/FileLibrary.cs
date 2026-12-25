using Markio.Text;

namespace Markio;

/// <summary>资料库，文件都在本机的文件夹里。</summary>
/// <remarks>
/// <c>home</c> 放目录、索引、历史、同步记录和远端来源在本机的那一份；<c>files</c> 是用户看得见的地方，应用自己建的来源各占一个文件夹。
/// 两处都可以整个挪走再打开：里面只记相对的位置。
/// </remarks>
public sealed class FileLibrary : ILibrary
{
    private readonly Sites sites;
    private readonly Keeper keeper;
    private readonly Joining joining;
    private readonly Docs docs;
    private readonly Lookup lookup;
    private readonly Moving moving;
    private readonly Replacing replacing;
    private readonly Retitle retitle;
    private readonly HandOff handOff;

    /// <param name="network">这台设备现在用的网。不给就都当成不按流量算钱的。</param>
    public FileLibrary(string home, string files, string device, ISecretStore secrets, INetwork? network = null) : this(home, files, device, secrets, null, new Pace(), network)
    {
    }

    /// <param name="transport">给了就都走它，不然每处来源各走各的。</param>
    internal FileLibrary(string home, string files, string device, ISecretStore secrets, ITransport? transport, Pace pace, INetwork? network = null)
    {
        network ??= new PlainNetwork();
        sites = new Sites(Path.GetFullPath(home), Path.GetFullPath(files), device, secrets, transport, pace, network);
        keeper = new Keeper(sites);
        network.Changed += () =>
        {
            if (!network.IsMetered) Quietly(keeper.Freed);
        };
        joining = new Joining(sites, keeper);
        docs = new Docs(sites, keeper);
        lookup = new Lookup(sites, keeper);
        moving = new Moving(sites, keeper, lookup, docs);
        replacing = new Replacing(sites, keeper, lookup, docs);
        retitle = new Retitle(sites, keeper, lookup, replacing);
        handOff = new HandOff(sites, keeper);
    }

    public event Action<LibraryEvent>? Happened
    {
        add => sites.Hub.Happened += value;
        remove => sites.Hub.Happened -= value;
    }

    /// <summary>在单行道上做，不让里面的错误直接漏到界面上。回来的时候不用挤界面的线程。</summary>
    private async Task<T> Do<T>(Func<Task<T>> work)
    {
        try
        {
            return await sites.Lane.Run(work).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DatabaseFailure or Refused or Folder.Changed or IOException or UnauthorizedAccessException)
        {
            throw Trouble.Of(error, "资料库");
        }
    }

    private Task<T> Do<T>(Func<T> work) => Do(() => Task.FromResult(work()));

    private Task Do(Func<Task> work) => Do(async () =>
    {
        await work();
        return 0;
    });

    private Task Do(Action work) => Do(() =>
    {
        work();
        return 0;
    });

    // 来源

    public Task<IReadOnlyList<Place>> Places() => Do(IReadOnlyList<Place> () => sites.Places);

    public Task<PlaceStatus> Status(PlaceId place) => Do(() => sites.Find(place)?.Status ?? new PlaceStatus());

    public Task<string> Location(PlaceId place) => Do(() => sites.FolderOf(place).Root);

    public Task<Place> AddOwn(string name) => Do(() => joining.Own(name));

    public Task<Place> AddFolder(string path, string? name = null) => Do(() => joining.Picked(path, name));

    // 打开网页要在叫的人那条线程上，所以不上单行道。

    public Task<Grant> SignIn(Service service, string? app, Func<Uri, Task> open, CancellationToken cancel = default) => sites.SignIn.Browser(service, app, open, cancel);

    public Task<DeviceCode> AskCode(Service service, string? app, CancellationToken cancel = default) => sites.SignIn.Code(service, app, cancel);

    public Task<Grant> SignIn(DeviceCode code, CancellationToken cancel = default) => sites.SignIn.Wait(code, cancel);

    // 大仓库光是把目录读一遍也要一会儿，别的不能跟着等。
    public Task<GitRepo> Survey(Origin.Git origin, string secret, CancellationToken cancel = default) =>
        Do(() => sites.Briefly(origin, sites.KeyFor(secret), remote => Task.Run(() => ((GitRemote)remote).Survey(cancel), cancel)));

    public Task<IReadOnlyList<CloudFolder>> Folders(Origin at, string secret, CancellationToken cancel = default) => Do(() => sites.Browse(at, sites.KeyFor(secret), remote => remote.Folders(cancel)));

    public Task<CloudFolder> MakeFolder(string name, Origin at, string secret, CancellationToken cancel = default) => Do(() => sites.Browse(at, sites.KeyFor(secret), remote => remote.MakeFolder(name.Trim(), cancel)));

    public Task<IReadOnlyList<CloudFolder>> Folders(Origin at, PlaceId place, CancellationToken cancel = default) => Do(() => sites.Browse(at, sites.KeyFor(place), remote => remote.Folders(cancel)));

    public Task<CloudFolder> MakeFolder(string name, Origin at, PlaceId place, CancellationToken cancel = default) => Do(() => sites.Browse(at, sites.KeyFor(place), remote => remote.MakeFolder(name.Trim(), cancel)));

    public Task Retry(PlaceId place) => Do(() => joining.Retry(place));

    public Task<Place> AddRemote(string name, Origin origin, string secret, Habits? habits = null) => Do(() => joining.Remote(name, origin, secret, habits));

    public Task Trust(CertificateQuestion question, PlaceId? place = null) => Do(() => joining.Trust(question, place));

    public Task<Likeness> Compare(PlaceId place, Origin origin, string? secret) => Do(() => joining.Compare(place, origin, secret));

    public Task Reconnect(PlaceId place, Origin origin, string? secret) => Do(() => joining.Reconnect(place, origin, secret));

    public Task<Overlap> Overlap(PlaceId place, string path) => Do(() => joining.Overlap(place, path));

    public Task Relocate(PlaceId place, string path) => Do(() => joining.Relocate(place, path));

    public Task Rename(PlaceId place, string name) => Do(() => joining.Rename(place, name));

    public Task SetReadOnly(PlaceId place, bool isReadOnly) => Do(() => joining.SetReadOnly(place, isReadOnly));

    public Task SetHabits(PlaceId place, Habits habits) => Do(() => joining.SetHabits(place, habits));

    public Task<FolderChoices> FolderChoices(PlaceId place) => Do(async () =>
    {
        await keeper.Surveyed(place);
        var (habits, there, shelf) = (sites.Place(place).Habits, sites.LedgerOf(place)?.Folders(), sites.Records.Shelf);
        return await Task.Run(() => Markio.FolderChoices.Of(habits.Folders, shelf.Tree(place), there));
    });

    public Task Fetch(string path, PlaceId place, IProgress<Fetched>? progress = null, CancellationToken cancel = default) => Fetch([path], place, progress, cancel);

    public Task Fetch(IReadOnlyList<string> paths, PlaceId place, IProgress<Fetched>? progress = null, CancellationToken cancel = default) => Do(() => keeper.Fetch(paths, place, progress, cancel));

    public Task<IReadOnlyList<SyncPass>> SyncLog(PlaceId place, int most = 100, long? before = null) => Do(IReadOnlyList<SyncPass> () => sites.LedgerOf(place)?.Passes(most, before) ?? []);

    public Task<IReadOnlyList<SyncStep>> SyncLog(PlaceId place, SyncPass pass) => Do(IReadOnlyList<SyncStep> () => sites.LedgerOf(place)?.Steps(pass.Id) ?? []);

    public Task<string> SyncLogText(PlaceId place) => Do(() =>
    {
        var (name, ledger) = (sites.Place(place).Name, sites.LedgerOf(place));
        return Task.Run(() => ledger is null ? "" : SyncText.Of(name, ledger));
    });

    public Task<PeerHostSnapshot> StartPeerHost(PlaceId place, int port = 0) => Do(() =>
    {
        var about = sites.Place(place);
        if (sites.PeerServers.TryGetValue(place, out var existing))
        {
            existing.UpdatePlaceName(about.Name);
            return existing.Snapshot();
        }
        var server = MakePeerServer(place, about.Name);
        server.Start(port);
        sites.PeerServers[place] = server;
        return server.Snapshot();
    });

    public Task<PeerHostSnapshot> StopPeerHost(PlaceId place) => Do(() =>
    {
        if (sites.PeerServers.Remove(place, out var server)) server.Stop();
        return InactivePeerSnapshot(place);
    });

    public Task<PeerHostSnapshot> PeerHostStatus(PlaceId place) => Do(() =>
        sites.PeerServers.TryGetValue(place, out var server) ? server.Snapshot() : InactivePeerSnapshot(place));

    public Task<PeerHostSnapshot> OpenPeerPairing(PlaceId place, int port = 0) => Do(() =>
    {
        var about = sites.Place(place);
        if (!sites.PeerServers.TryGetValue(place, out var server))
        {
            server = MakePeerServer(place, about.Name);
            server.Start(port);
            sites.PeerServers[place] = server;
        }
        else
        {
            server.UpdatePlaceName(about.Name);
        }
        return server.OpenPairing();
    });

    public Task<PeerHostSnapshot> ClosePeerPairing(PlaceId place) => Do(() =>
        sites.PeerServers.TryGetValue(place, out var server) ? server.ClosePairing() : InactivePeerSnapshot(place));

    public Task<PeerHostSnapshot> ApprovePeerPairing(PlaceId place, string session, bool matched) => Do(() =>
    {
        if (!sites.PeerServers.TryGetValue(place, out var server)) throw new Trouble(TroubleCode.NotFound, "正本直连服务没有开着");
        return server.ApprovePairing(session, matched);
    });

    public Task<PeerHostSnapshot> RemovePairedPeer(string spki, PlaceId place) => Do(() =>
    {
        if (sites.PeerServers.TryGetValue(place, out var server)) return server.RemovePeer(spki);
        using var temp = MakePeerServer(place, sites.Place(place).Name);
        return temp.RemovePeer(spki);
    });

    public Task<PeerPairingSession> BeginPeerPairing(string host, string? expectedSpki = null, string ticket = "", CancellationToken cancel = default) =>
        PeerClient.BeginPairing(host, expectedSpki, ticket, sites.Device, sites.Wires, cancel);

    public Task<Origin.Peer?> ConfirmPeerPairing(PeerPairingSession pairing, bool matched, CancellationToken cancel = default) =>
        PeerClient.ConfirmPairing(pairing, matched, sites.Wires, cancel);

    private PeerServer MakePeerServer(PlaceId place, string placeName) => new(
        home: sites.Home,
        placeId: place,
        placeName: placeName,
        deviceName: sites.Device,
        folder: sites.FolderOf(place),
        identity: sites.Wires.DeviceIdentity(),
        onChanged: () => Quietly(() => keeper.Survey(place)));

    private PeerHostSnapshot InactivePeerSnapshot(PlaceId place)
    {
        var saved = PeerServer.LoadPeers(sites.Home, place).Values.OrderByDescending(p => p.Added).ToList();
        var spki = "";
        try
        {
            spki = sites.Wires.DeviceIdentity().SpkiHex;
        }
        catch (Exception)
        {
        }
        return new PeerHostSnapshot(IsRunning: false, Spki: spki, Peers: saved);
    }

    public Task Remove(PlaceId place) => Do(() => joining.Remove(place));

    public Task Refresh(PlaceId place) => Do(() => keeper.Refresh(place));

    public Task<int> Unsent(PlaceId place) => Do(() => keeper.Unsent(place));

    public Task AnswerHeld(PlaceId place, bool isGone) => Do(() => keeper.AnswerHeld(place, isGone));

    // 文档

    public Task<IReadOnlyList<DocCard>> Docs() => Do(() => sites.Records.Shelf.Cards());

    public Task<DocCard> Create(PlaceId place, string folder, string name, string text) => Do(() => docs.Create(place, folder, name, text));

    public Task<DocCard> Card(DocId id) => Do(() => docs.Find(id));

    public Task<OpenedDoc> Open(DocId id, bool isQuiet = false) => Do(() => docs.Open(id, isQuiet));

    public Task<OpenedDoc> Open(string path, PlaceId place, TextEncoding? encoding = null) => Do(() => docs.Open(path, place, encoding));

    public Task<OpenedDoc> Reopen(DocId id, TextEncoding encoding) => Do(() => docs.Reopen(id, encoding));

    public Task<DocId> IdOf(string path, PlaceId place) => Do(() => docs.IdOf(path, place));

    public Task<SaveResult> Save(DocId id, string text, string version, Coding? coding = null) => Do(() => docs.Save(id, text, version, coding));

    public Task<DocCard> OpenFile(string file, TextEncoding? encoding = null) => Do(() => docs.OpenFile(file, encoding));

    public Task<DocId?> Find(string file) => Do(() => docs.Find(file));

    public Task<DocCard> Bring(string file, PlaceId place, string folder) => Do(() => docs.Bring(file, place, folder));

    public Task<DocCard> SaveAs(string text, Coding coding, string file, bool isReplacing = false) => Do(() => docs.SaveAs(text, coding, file, isReplacing));

    public Task LookAgain() => Do(docs.LookAgain);

    public Task<IReadOnlyList<Rescue>> Rescues() => Do(() => sites.Rescues.All);

    public Task Keep(Rescue one) => Do(() => docs.Keep(one));

    public Task Discard(DocId id) => Do(() => docs.Discard(id));

    public Task<DocCard> Rebuild(Rescue one, PlaceId place) => Do(() => docs.Rebuild(one, place));

    public Task<DocCard> SetAside(DocId id, string text) => Do(() => docs.SetAside(id, text));

    public Task<int> Move(DocId id, string path) => Do(() => moving.Move(id, path));

    public Task Trash(DocId id) => Do(() => docs.Trash(id));

    public Task Depart(DocId id) => Do(() =>
    {
        if (sites.Records.Shelf.KnownOf(id) is { } known) keeper.Depart(known.Place);
    });

    public Task Tidy(DocId id) => Do(() => docs.Tidy(id, path => moving.Move(id, path)));

    public Task<IReadOnlyList<Binned>> Binned() => Do(docs.Binned);

    public Task Restore(Binned one) => Do(() => docs.Restore(one.Path, one.Place, one.Date));

    public Task EmptyBin() => Do(docs.EmptyBin);

    internal Task<List<Folder.Thrown>> Trashed(PlaceId place) => Do(() => docs.Trashed(place));

    internal Task Restore(string path, PlaceId place) => Do(() => docs.Restore(path, place, null));

    public Task<IReadOnlyList<OldVersion>> History(DocId id) => Do(() => docs.History(id));

    public Task Settle(DocId copy, bool keepCopy) => Do(() => docs.Settle(copy, keepCopy));

    public Task<string> Attach(byte[] data, string name, string folder, PlaceId place) => Do(() => docs.Attach(data, name, folder, place));

    public Task Write(byte[] data, string path, PlaceId place) => Do(() => docs.Write(data, path, place));

    public Task<byte[]> Read(string path, PlaceId place) => Do(() => docs.Read(path, place));

    // 文件树

    public Task<FileTree> Tree(PlaceId place) => Do(async () =>
    {
        sites.Site(place);
        var shelf = sites.Records.Shelf;
        // 几万个文件要摆一会儿，不占着资料库。
        var tree = await Task.Run(() => shelf.Tree(place));
        // 没人在看磁盘的话，去看一遍。
        if (tree.IsPartial) _ = Crowd.Ended(keeper.Surveyed(place));
        return tree;
    });

    public Task<string> FileOf(DocId id) => Do(() =>
        sites.LooseOf(id)?.File ?? (sites.Records.Shelf.KnownOf(id) is { IsGone: false } known ? sites.FolderOf(known.Place).Full(known.Path) : throw Sites.Gone()));

    public Task<string> MakeFolder(string path, PlaceId place) => Do(() => moving.MakeFolder(path, place));

    public Task<string> MoveFolder(string path, string goal, PlaceId place) => Do(() => moving.MoveFolder(path, goal, place));

    public Task TrashFolder(string path, PlaceId place) => Do(() => docs.TrashFolder(path, place));

    public Task<Moved> Move(string path, string goal, PlaceId place) => Do(() => moving.Move(path, goal, place));

    public Task Trash(string path, PlaceId place) => Do(() => docs.Trash(path, place));

    public Task<string> Duplicate(string path, PlaceId place) => Do(() => moving.Duplicate(path, place));

    // 全库查找和替换

    public IAsyncEnumerable<FileHits> Grep(Query query, Scope? scope = null, Glob? only = null, CancellationToken cancel = default) =>
        replacing.Grep(query, scope ?? Scope.All.It, only ?? Glob.All, cancel);

    public Task<ReplaceReport> Replace(IReadOnlyList<FileHits> files, Query query, string words, CancellationToken cancel = default) =>
        Do(() => replacing.Replace(files, query, words, cancel));

    public Task<ReplaceReport> Apply(IReadOnlyList<Proposal> all, CancellationToken cancel = default) => Do(() => replacing.Apply(all, cancel));

    public Task<ReplaceReport> Undo(ReplaceReport report, CancellationToken cancel = default) => Do(() => replacing.Undo(report, cancel));

    public Task<ReplaceReport> RenameTag(string old, string now, CancellationToken cancel = default) => Do(() => replacing.RenameTag(old, now, cancel));

    // 标题换说法、带走几篇

    public Task<Retitling> Retitling(DocId id, int heading, string name) => Do(() => retitle.Look(id, heading, name));

    public Task<Retitling> Retitling(DocId id, IReadOnlyList<Heading> was) => Do(() => retitle.Look(id, was));

    public Task<ReplaceReport> Retitle(Retitling plan, IReadOnlySet<string>? leaving = null, CancellationToken cancel = default) =>
        Do(() => retitle.Apply(plan, leaving ?? new HashSet<string>(), cancel));

    public Task<Outgoing> Outgoing(IReadOnlyList<DocId> docs, bool withLinked = false, CancellationToken cancel = default) => Do(() => handOff.Look(docs, withLinked, cancel));

    public Task<string> HandOff(Outgoing plan, string folder, string name, IReadOnlySet<string>? leaving = null, IProgress<(int Done, int All)>? progress = null,
        CancellationToken cancel = default) => Do(() => handOff.Copy(plan, leaving ?? new HashSet<string>(), folder, name, progress, cancel));

    // 收藏、最近打开、上次开着什么

    public Task<IReadOnlyList<Star>> Stars() => Do(IReadOnlyList<Star> () => lookup.Stars());

    public Task SetStar(bool isOn, string path, PlaceId place) => Do(async () =>
    {
        var isFolder = await sites.FolderOf(place).Run(folder => folder.IsFolder(Paths.Check(path)));
        var star = new Star(place, path, isFolder, isFolder ? null : await docs.IdOf(path, place));
        var rest = sites.Marks.Stars.Where(one => one.Place != place || one.Path != path && (one.Doc is null || one.Doc != star.Doc));
        sites.Marks.SetStars(isOn ? [.. rest, star] : [.. rest]);
        sites.Hub.DocsChanged(place);
    });

    public Task<IReadOnlyList<Recent>> Recents() => Do(IReadOnlyList<Recent> () => lookup.Recents());

    public Task ForgetRecent(DocId? id = null) => Do(() => sites.Marks.SetEntries(id is null ? [] : sites.Marks.Entries.FindAll(one => one.Id != id)));

    public Task<Session?> LastSession() => Do(() => lookup.LastSession());

    public Task Remember(Session now) => Do(() => sites.Sessions.Remember(now));

    // 查

    public Task<string?> Locate(string target, DocId from) => Do(() => lookup.Locate(target, from));

    public Task<IReadOnlyList<DocCard>> Follow(string target, DocId from) => Do(() => lookup.Follow(target, from));

    public Task<IReadOnlyList<Found>> Search(string query, int limit = 50) => Do(() => lookup.Search(query, limit));

    public Task<Sought> Ask(string question, int most = 12, Scope? scope = null, IReadOnlyDictionary<long, double>? near = null) => Do(() => lookup.Answers(question, most, scope, near));

    public Task<IReadOnlyList<PartMark>> Parts() => Do(lookup.Parts);

    public Task<IReadOnlyList<PartText>> Parts(IReadOnlyList<long> keys) => Do(() => lookup.Parts(keys));

    public Task<IReadOnlyList<Found>> Backlinks(DocId id) => Do(() => lookup.Backlinks(id));

    public Task<IReadOnlyList<TagCount>> Tags() => Do(lookup.Tags);

    public Task<IReadOnlyList<DocCard>> Docs(string tag) => Do(() => lookup.Docs(tag));

    public Task<IReadOnlyList<Todo>> Todos() => Do(() => lookup.Todos());

    public Task<IReadOnlyList<AttachmentUsage>> Attachments(PlaceId place, IReadOnlyDictionary<DocId, string>? openDrafts = null) =>
        Do(() => Node4LibraryHelpers.ScanAttachments(sites, keeper, place, openDrafts));

    public Task<DocCard> MoveAcrossPlaces(DocId id, PlaceId targetPlace, string targetFolder = "") =>
        Do(() => Node4LibraryHelpers.MoveAcrossPlaces(this, sites, docs, keeper, id, targetPlace, targetFolder));

    public Task<IReadOnlyList<MonthlyWriting>> MonthlyWritingStats() =>
        Do(() => Node4LibraryHelpers.ComputeMonthlyWriting(sites));

    public string? HomeDirectory => sites.Home;

    public Task<ImportOutcome> ExecuteImport(ImportPlan plan, PlaceId place, ImportLedger ledger, Func<bool>? isCancelled = null) =>
        Do(() => Node5LibraryHelpers.ExecuteImport(sites, docs, plan, place, ledger, isCancelled));

    public async Task UndoImportBatch(IReadOnlyList<string> createdPaths, PlaceId place)
    {
        for (var i = createdPaths.Count - 1; i >= 0; i--)
        {
            try { await Trash(createdPaths[i], place); }
            catch (Exception) { }
        }
    }

    private (string BaseUrl, string Below, string Token, Origin Origin)? ResolveServerEndpoint(PlaceId place)
    {
        Place about;
        try { about = sites.Place(place); }
        catch { return null; }
        if (about.Origin is not Origin.WebDav dav) return null;
        if (!Uri.TryCreate(dav.Address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("dav", StringComparison.OrdinalIgnoreCase))
            return null;
        var hostPart = uri.Host.Contains(':') && !uri.Host.StartsWith('[') ? $"[{uri.Host}]" : uri.Host;
        var portPart = uri.IsDefaultPort ? "" : $":{uri.Port}";
        var baseUrl = $"{uri.Scheme.ToLowerInvariant()}://{hostPart}{portPart}";
        var below = string.Join('/', parts.Skip(1).Select(Uri.UnescapeDataString));
        var token = sites.KeyOf(place)?.Secret ?? "";
        return token.Length > 0 ? (baseUrl, below, token, about.Origin) : null;
    }

    private (string BaseUrl, string Token)? ResolveServerBaseAndToken(PlaceId place) =>
        ResolveServerEndpoint(place) is var (baseUrl, _, token, _) ? (baseUrl, token) : null;

    private ServerApiClient? ResolveServerApiClient(PlaceId place)
    {
        if (ResolveServerEndpoint(place) is not var (baseUrl, below, token, origin)) return null;
        var site = sites.Site(place);
        if (site.ServerApi is { } existing && existing.SiteBase == baseUrl && existing.Below == below)
            return existing;
        var wire = sites.Wires.For(place, origin);
        var client = new ServerApiClient(baseUrl, below, new ServerApiClient.AuthStyle.Bearer(token), wire);
        site.ServerApi = client;
        return client;
    }

    private async Task<ServerApiClient> RequireServerApiClientAsync(PlaceId place) =>
        await Do(() => ResolveServerApiClient(place)).ConfigureAwait(false)
        ?? throw new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端");

    public async Task<ServerSiteInfo?> ServerProbeSite(PlaceId place, CancellationToken cancel = default)
    {
        var client = await Do(() => ResolveServerApiClient(place)).ConfigureAwait(false);
        return client is null ? null : await client.ProbeSite(cancel: cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ServerBookSummary>> ServerListBooks(PlaceId place, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return (await client.ListBooks(cancel: cancel).ConfigureAwait(false)).Books;
    }

    public async Task<ServerBookDetail> ServerGetBook(PlaceId place, string localFolder, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.GetBook(client.ServerFolder(localFolder), cancel: cancel).ConfigureAwait(false);
    }

    public async Task<ServerBookDetail> ServerPutBook(
        PlaceId place,
        string localFolder,
        IReadOnlyList<string>? docs = null,
        bool? auto = null,
        bool? few = null,
        string? ifMatch = null,
        CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.PutBook(client.ServerFolder(localFolder), docs, auto, few, ifMatch, cancel).ConfigureAwait(false);
    }

    public async Task ServerDeleteBook(PlaceId place, string localFolder, string? ifMatch = null, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        await client.DeleteBook(client.ServerFolder(localFolder), ifMatch, cancel: cancel).ConfigureAwait(false);
    }

    public async Task<ServerNoteDetail> ServerGetNote(PlaceId place, string localPath, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.GetNote(client.ServerPath(localPath), cancel: cancel).ConfigureAwait(false);
    }

    public async Task<ServerNoteDetail> ServerPutNote(PlaceId place, string localPath, bool? few = null, string? ifMatch = null, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.PutNote(client.ServerPath(localPath), few, ifMatch, cancel).ConfigureAwait(false);
    }

    public async Task<ServerNoteDetail> ServerDeleteNote(PlaceId place, string localPath, string? ifMatch = null, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.DeleteNote(client.ServerPath(localPath), ifMatch, cancel).ConfigureAwait(false);
    }

    public async Task<ServerQuestionsPage> ServerListQuestions(PlaceId place, string? state = null, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.ListQuestions(state, cancel: cancel).ConfigureAwait(false);
    }

    public async Task<ServerQuestionThread> ServerGetQuestion(PlaceId place, string id, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.GetQuestion(id, cancel: cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ServerQuestionRef>> ServerGetQuestionRefs(PlaceId place, string id, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.GetQuestionRefs(id, cancel: cancel).ConfigureAwait(false);
    }

    public async Task<ServerQuestionThread> ServerReplyQuestion(PlaceId place, string id, string text, string? ifMatch = null, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.ReplyQuestion(id, text, ifMatch, cancel).ConfigureAwait(false);
    }

    public async Task<ServerQuestionThread> ServerSetQuestionState(PlaceId place, string id, string state, string? ifMatch = null, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.SetQuestionState(id, state, ifMatch, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ServerGapItem>> ServerListGaps(PlaceId place, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        return await client.ListGaps(cancel: cancel).ConfigureAwait(false);
    }

    public async Task ServerDeleteGap(PlaceId place, string question, CancellationToken cancel = default)
    {
        var client = await RequireServerApiClientAsync(place).ConfigureAwait(false);
        await client.DeleteGap(question, cancel: cancel).ConfigureAwait(false);
    }

    public async Task<bool> CheckServerWeChatEnabled(PlaceId place, CancellationToken cancel = default)
    {
        var resolved = await Do(() => ResolveServerBaseAndToken(place)).ConfigureAwait(false);
        if (resolved is not var (baseUrl, token)) return false;
        return await NotePublisher.CheckServerWeChatEnabled(baseUrl, token, sites.Wires.Plain, cancel).ConfigureAwait(false);
    }

    public async Task<string> SaveToServerWeChatDraft(
        PlaceId place,
        WeChatRenderedArticle article,
        string author = "",
        string digest = "",
        string sourceUrl = "",
        string coverDataUrl = "",
        string? existingMediaId = null,
        CancellationToken cancel = default)
    {
        var resolved = await Do(() => ResolveServerBaseAndToken(place)).ConfigureAwait(false);
        if (resolved is not var (baseUrl, token))
            throw new Trouble(TroubleCode.BadServer, "当前来源未连接自建 Markio 服务端");
        return await NotePublisher.SaveToServerWeChatDraft(
            baseUrl, token, article, sites.Wires.Plain, author, digest, sourceUrl, coverDataUrl, existingMediaId, cancel).ConfigureAwait(false);
    }

    public async Task<(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)> FetchPublicWebData(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken cancel = default)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var current) || current.Scheme is not ("http" or "https"))
            throw new Trouble(TroubleCode.Other, "请输入完整的 http 或 https 网址");
        if (WebClipper.IsPrivateOrLoopbackHost(current.Host))
            throw new Trouble(TroubleCode.NoPermission, "不允许抓取本机或内网地址");

        var reqHeaders = HttpAsk.Table(
            ("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Markio/2.0"),
            ("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"),
            ("Accept-Encoding", "identity"));
        if (headers is not null)
        {
            foreach (var (k, v) in headers) reqHeaders[k] = v;
        }

        for (var hop = 0; hop < 5; hop++)
        {
            var reply = await sites.Wires.Plain.Send(new HttpAsk("GET", current, reqHeaders) { Patience = TimeSpan.FromSeconds(20) }, cancel).ConfigureAwait(false);
            if (reply.Status is 301 or 302 or 303 or 307 or 308 && reply.Header("Location") is { Length: > 0 } loc)
            {
                if (!Uri.TryCreate(current, loc, out var next) || next.Scheme is not ("http" or "https"))
                    return (reply.Status, reply.Headers, reply.Body);
                if (WebClipper.IsPrivateOrLoopbackHost(next.Host))
                    throw new Trouble(TroubleCode.NoPermission, "网页跳转到了本机或内网地址，已拦截");
                current = next;
                continue;
            }
            return (reply.Status, reply.Headers, reply.Body);
        }
        throw new Trouble(TroubleCode.BadServer, "网页跳转次数过多");
    }

    public Task<bool> ProbePicGo(ImageBedPicGoConfig config, CancellationToken cancel = default) =>
        ImageBedClient.ProbePicGo(config, sites.Wires.Plain, cancel);

    public Task<string> UploadToPicGo(byte[] imageData, ImageBedPicGoConfig config, CancellationToken cancel = default) =>
        ImageBedClient.UploadToPicGo(imageData, config, sites.Wires.Plain, cancel);

    public Task<(string PublicUrl, ImageBedVerifyDiagnostic Diagnostic)> UploadToS3ImageBed(
        byte[] imageData,
        ImageBedS3Config config,
        CancellationToken cancel = default) =>
        ImageBedClient.UploadToS3(imageData, config, sites.Wires.Plain, null, cancel);

    // 跟上外面的变化

    public void Start() => Quietly(keeper.Start);

    public void Wake() => Quietly(keeper.Wake);

    public void Front(bool isFront) => Quietly(() => keeper.Front(isFront));

    private async void Quietly(Action work)
    {
        try
        {
            await Do(work);
        }
        catch (Trouble)
        {
            // 打不开的，界面取列表时会说原因。
        }
    }

    private async void Quietly(Func<Task> work)
    {
        try
        {
            await Do(work);
        }
        catch (Trouble)
        {
        }
    }

    /// <summary>等不及了只是不再等：传着的那一趟照样走完。</summary>
    public Task Flush(TimeSpan? most = null) => Crowd.Ended(Do(keeper.Flush).WaitAsync(most ?? Timeout.InfiniteTimeSpan));

    public Task Stop() => Do(() =>
    {
        sites.Sessions.Write();
        return keeper.Stop();
    });

    /// <summary>停下来，关上所有的文件。之后再叫都会说已经关上了。</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Stop().ConfigureAwait(false);
        }
        catch (Trouble)
        {
            // 本来就没打开成，或者已经关过一次。
        }
        await sites.Lane.Close().ConfigureAwait(false);
        sites.Close();
    }
}
