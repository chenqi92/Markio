using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Markio.Text;

namespace Markio;

/// <summary>第五个节点：笔记导入撤销、网页剪藏与本机回环扩展端口、订阅阅读器、发布图床配置及全库关系图数据。</summary>
public sealed partial class AppModel
{
    public sealed record ImportUndoState(PlaceId Place, IReadOnlyList<string> CreatedPaths, int DocCount, string Summary);

    private ImportUndoState? lastImportUndo;
    private FeedStore? feedStore;
    private ClipInboxQueue? clipInbox;
    private ClipLoopbackServer? clipLoopback;
    private readonly List<PendingClipPairSession> pendingClipPairs = [];

    public event Action? FeedsChanged;
    public event Action? ImportUndoChanged;
    public event Action? ClipLoopbackChanged;

    private AppModel RootModel => main ?? this;

    public string LocalNode5Directory
    {
        get
        {
            var baseDir = Library.HomeDirectory;
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = Path.Combine(Path.GetTempPath(), "MarkioNode5");
            }
            Directory.CreateDirectory(baseDir);
            return baseDir;
        }
    }

    // MARK: - 导入账本与底部整批撤销

    public ImportUndoState? LastImportUndo => RootModel.lastImportUndo;

    public ImportLedger OpenImportLedger() =>
        new(Path.Combine(RootModel.LocalNode5Directory, "import-ledger.json"));

    public void RecordImportUndo(PlaceId place, ImportOutcome outcome)
    {
        var root = RootModel;
        if (outcome.BatchCreatedPaths.Count == 0)
        {
            root.lastImportUndo = null;
        }
        else
        {
            var total = outcome.WrittenCount + outcome.UpdatedCount + outcome.ConflictBesideCount;
            var summary = outcome.WasCancelled
                ? $"导入已停下，刚写进 {Math.Max(1, total)} 篇"
                : $"刚导入 {Math.Max(1, total)} 篇笔记";
            root.lastImportUndo = new ImportUndoState(place, [.. outcome.BatchCreatedPaths], Math.Max(1, total), summary);
        }
        NotifyImportUndo();
    }

    public void DismissImportUndo()
    {
        RootModel.lastImportUndo = null;
        NotifyImportUndo();
    }

    public async Task UndoLastImport()
    {
        var root = RootModel;
        if (root.lastImportUndo is not { } undo) return;
        root.lastImportUndo = null;
        NotifyImportUndo();
        await Attempt(() => Library.UndoImportBatch(undo.CreatedPaths, undo.Place));
        await Refresh();
        Say("刚导入的一批已放进回收站");
    }

    private void NotifyImportUndo()
    {
        RootModel.ImportUndoChanged?.Invoke();
        if (main is not null) ImportUndoChanged?.Invoke();
    }

    // MARK: - 订阅源存储、OPML 与抓取

    public FeedStore Feeds
    {
        get
        {
            var root = RootModel;
            if (root.feedStore is not null) return root.feedStore;
            var dir = Path.Combine(root.LocalNode5Directory, "feeds");
            var store = new FeedStore(dir);
            LoadPersistedFeeds(store, Path.Combine(dir, "subscriptions.json"));
            root.feedStore = store;
            return store;
        }
    }

    public bool HasFeedSubscriptions => Feeds.HasSubscriptions;

    public void NotifyFeedsChanged()
    {
        PersistFeeds();
        RootModel.FeedsChanged?.Invoke();
        if (main is not null) FeedsChanged?.Invoke();
        Changed?.Invoke();
    }

    private void PersistFeeds()
    {
        var store = Feeds;
        var file = Path.Combine(store.StorageDirectory, "subscriptions.json");
        try
        {
            var arr = new JsonArray();
            foreach (var sub in store.AllSubscriptions)
            {
                arr.Add(new JsonObject
                {
                    ["title"] = sub.Title,
                    ["feedUrl"] = sub.FeedUrl,
                    ["siteUrl"] = sub.SiteUrl,
                    ["group"] = sub.Group,
                    ["etag"] = sub.Etag,
                    ["lastModified"] = sub.LastModified,
                });
            }
            File.WriteAllText(file, arr.ToJsonString(), Encoding.UTF8);
        }
        catch
        {
        }
    }

    private static void LoadPersistedFeeds(FeedStore store, string file)
    {
        if (!File.Exists(file)) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is not JsonArray arr) return;
            foreach (var obj in arr.OfType<JsonObject>())
            {
                var feedUrl = obj["feedUrl"]?.GetValue<string>()?.Trim() ?? "";
                if (feedUrl.Length == 0) continue;
                var sub = new FeedSubscription(
                    title: obj["title"]?.GetValue<string>() ?? feedUrl,
                    feedUrl: feedUrl,
                    siteUrl: obj["siteUrl"]?.GetValue<string>() ?? "",
                    group: obj["group"]?.GetValue<string>() ?? "")
                {
                    Etag = obj["etag"]?.GetValue<string>(),
                    LastModified = obj["lastModified"]?.GetValue<string>(),
                };
                store.AddSubscription(sub);
            }
        }
        catch
        {
        }
    }

    public async Task<FeedSubscription?> AddFeedByUrl(string rawUrl, string group = "")
    {
        var clean = rawUrl.Trim();
        if (clean.Length == 0) return null;
        if (!clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            clean = "https://" + clean;
        }

        var (status, headers, body) = await Library.FetchPublicWebData(clean);
        if (status is < 200 or >= 300)
            throw new Trouble(TroubleCode.BadServer, $"无法读取该订阅地址（{status}）");

        var contentType = headers.FirstOrDefault(kv => kv.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value;
        try
        {
            var parsed = FeedEngine.ParseFeed(body, clean, contentType);
            var sub = new FeedSubscription(parsed.Title.Length > 0 ? parsed.Title : clean, clean, parsed.SiteUrl, group.Trim());
            Feeds.AddSubscription(sub);
            Feeds.ApplyFetchResponse(clean, status, headers, body);
            NotifyFeedsChanged();
            return sub;
        }
        catch
        {
            var html = WebCharset.Decode(body, contentType).Text;
            var discovered = FeedEngine.DiscoverFeedUrls(html, clean);
            if (discovered.Count == 0)
                throw new Trouble(TroubleCode.Unreadable, "这个网址既不是 RSS / Atom / JSON 订阅源，网页里也没有找到订阅链接");
            var first = discovered[0];
            var (fStatus, fHeaders, fBody) = await Library.FetchPublicWebData(first.Url);
            var fType = fHeaders.FirstOrDefault(kv => kv.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value;
            var parsed = FeedEngine.ParseFeed(fBody, first.Url, fType);
            var title = parsed.Title.Length > 0 ? parsed.Title : (first.Title.Length > 0 ? first.Title : first.Url);
            var sub = new FeedSubscription(title, first.Url, parsed.SiteUrl, group.Trim());
            Feeds.AddSubscription(sub);
            Feeds.ApplyFetchResponse(first.Url, fStatus, fHeaders, fBody);
            NotifyFeedsChanged();
            return sub;
        }
    }

    public int ImportOpmlText(string rawOpml)
    {
        var subs = FeedEngine.ParseOpml(rawOpml);
        var before = Feeds.AllSubscriptions.Count;
        foreach (var s in subs) Feeds.AddSubscription(s);
        var added = Feeds.AllSubscriptions.Count - before;
        NotifyFeedsChanged();
        return added;
    }

    public async Task<int> RefreshAllFeeds()
    {
        var addedTotal = 0;
        foreach (var sub in Feeds.AllSubscriptions.Where(s => !s.IsGone))
        {
            try
            {
                var hdrs = Feeds.ConditionalHeaders(sub.FeedUrl);
                var (status, respHeaders, body) = await Library.FetchPublicWebData(sub.FeedUrl, hdrs);
                addedTotal += Feeds.ApplyFetchResponse(sub.FeedUrl, status, respHeaders, body);
            }
            catch (Exception ex)
            {
                sub.ConsecutiveFailures++;
                sub.LastError = ex.Message;
            }
        }
        Feeds.PruneOldItems();
        NotifyFeedsChanged();
        return addedTotal;
    }

    public async Task<DocCard?> KeepFeedItemAsNote(FeedItem item)
    {
        if (Writable.FirstOrDefault() is not { } place)
        {
            Nowhere();
            return null;
        }
        var todayIso = TodayCalendarDay().Formatted;
        var (suggestedFile, markdown) = Feeds.RenderNoteMarkdownForKeeping(item, todayIso);
        var stem = StaticSiteExporter.StripExt(suggestedFile);
        var created = await Attempt(() => Library.Create(place.Id, "剪藏", stem, markdown));
        if (created is not null)
        {
            RecordClipBodyHash(place.Id, created.Path, markdown);
            await Refresh();
            Show(created.Id);
        }
        return created;
    }

    // MARK: - 网页剪藏、重复网址判定、落盘与本机扩展回环端口

    public ClipInboxQueue ClipInbox =>
        RootModel.clipInbox ??= new ClipInboxQueue(Path.Combine(RootModel.LocalNode5Directory, "clip-inbox"));

    public IReadOnlyList<PendingClipPairSession> PendingClipPairs
    {
        get
        {
            var root = RootModel;
            lock (root.pendingClipPairs)
            {
                root.pendingClipPairs.RemoveAll(s => s.ExpiresAt <= DateTimeOffset.UtcNow || s.Approved);
                return [.. root.pendingClipPairs];
            }
        }
    }

    public ClipLoopbackServer ClipLoopback
    {
        get
        {
            var root = RootModel;
            if (root.clipLoopback is not null) return root.clipLoopback;
            var stateFile = Path.Combine(root.LocalNode5Directory, "clip-paired.json");
            root.clipLoopback = new ClipLoopbackServer(
                onSaveClip: item =>
                {
                    root.ClipInbox.Enqueue(item);
                    void Drain() => _ = root.DrainClipInboxAsync();
                    if (root.stage is { } ui) ui.Post(_ => Drain(), null);
                    else Drain();
                    var clipName = ImportNames.CleanSegment(item.Title, "网页剪藏");
                    return $"剪藏/{clipName}.md";
                },
                stateFilePath: stateFile,
                onPairRequested: session =>
                {
                    lock (root.pendingClipPairs)
                    {
                        root.pendingClipPairs.RemoveAll(s => s.ExpiresAt <= DateTimeOffset.UtcNow || s.PairId == session.PairId);
                        root.pendingClipPairs.Add(session);
                    }
                    if (root.stage is { } ui) ui.Post(_ => root.NotifyClipLoopback(), null);
                    else root.NotifyClipLoopback();
                });
            return root.clipLoopback;
        }
    }

    public bool SetClipLoopbackEnabled(bool enabled)
    {
        var server = ClipLoopback;
        if (enabled)
        {
            try
            {
                server.Start();
                memory.ClipLoopbackEnabled = true;
            }
            catch (Exception ex)
            {
                memory.ClipLoopbackEnabled = false;
                Say(ex.Message);
            }
        }
        else
        {
            server.Stop();
            memory.ClipLoopbackEnabled = false;
        }
        NotifyClipLoopback();
        return server.IsRunning;
    }

    public void ApproveClipPairing(string pairId)
    {
        ClipLoopback.ApprovePairing(pairId);
        lock (RootModel.pendingClipPairs)
        {
            RootModel.pendingClipPairs.RemoveAll(s => s.PairId == pairId);
        }
        NotifyClipLoopback();
    }

    public void DismissClipPairing(string pairId)
    {
        lock (RootModel.pendingClipPairs)
        {
            RootModel.pendingClipPairs.RemoveAll(s => s.PairId == pairId);
        }
        NotifyClipLoopback();
    }

    public void RevokePairedClipExtension(string id)
    {
        ClipLoopback.RevokePairedExtension(id);
        NotifyClipLoopback();
    }

    private void NotifyClipLoopback()
    {
        RootModel.ClipLoopbackChanged?.Invoke();
        if (main is not null) ClipLoopbackChanged?.Invoke();
    }

    public async Task DrainClipInboxAsync()
    {
        var pending = ClipInbox.PendingItems();
        if (pending.Count == 0 || Writable.FirstOrDefault() is not { } place) return;
        foreach (var item in pending)
        {
            try
            {
                var extracted = WebClipper.Extract(
                    url: item.Url,
                    status: 200,
                    html: item.Html,
                    baseUrl: item.Base.Length > 0 ? item.Base : item.Url,
                    selectionHtml: item.Selection.Length > 0 ? item.Selection : null);
                if (extracted.Title.Length == 0 && item.Title.Length > 0)
                {
                    extracted = extracted with { Title = item.Title };
                }
                var dup = await CheckDuplicateClip(place.Id, extracted.NormalizedUrl);
                await SaveExtractedClip(place.Id, extracted, dup, replaceExisting: false, downloadImages: false, openAfterSave: false);
                ClipInbox.MarkProcessed(item.ItemId);
            }
            catch
            {
            }
        }
        await Refresh();
    }

    public async Task<DuplicateClipDecision> CheckDuplicateClip(PlaceId place, string normalizedUrl)
    {
        var existing = new List<(string Path, string Markdown)>();
        foreach (var card in Docs.Where(d => d.Place == place && d.IsDoc))
        {
            if (await Attempt(() => Library.Open(card.Id, isQuiet: true)) is { } opened)
            {
                existing.Add((card.Path, opened.Text));
            }
        }
        return WebClipper.CheckDuplicate(normalizedUrl, existing, LoadClipBodyHashes(place));
    }

    public async Task<DocCard?> SaveExtractedClip(
        PlaceId place,
        ClipExtraction clip,
        DuplicateClipDecision duplicate,
        bool replaceExisting,
        bool downloadImages,
        bool openAfterSave = true)
    {
        var workingClip = clip;
        if (downloadImages && clip.Images.Count > 0)
        {
            var body = clip.MarkdownBody;
            var index = 0;
            foreach (var imgUrl in clip.Images.Take(WebClipper.MaxImagesPerClip))
            {
                try
                {
                    var (st, _, raw) = await Library.FetchPublicWebData(imgUrl);
                    if (st is >= 200 and < 300 && raw.Length > 0 && raw.Length <= 15 * 1024 * 1024)
                    {
                        var clean = ImportCrypto.StripJpegGpsExif(raw);
                        if (ImportCrypto.SniffImageType(clean) is var (ext, _))
                        {
                            index++;
                            var rel = await Library.Attach(clean, $"clip-{index}.{ext}", "剪藏", place);
                            var localName = rel.StartsWith("剪藏/", StringComparison.Ordinal) ? rel["剪藏/".Length..] : rel;
                            body = body.Replace(imgUrl, localName, StringComparison.Ordinal);
                        }
                    }
                }
                catch
                {
                }
            }
            workingClip = clip with { MarkdownBody = body };
        }

        var todayIso = TodayCalendarDay().Formatted;
        var markdown = WebClipper.FormatClippedMarkdown(workingClip, todayIso);

        if (replaceExisting && duplicate is DuplicateClipDecision.CanReplace(var existingPath))
        {
            DocId? existingId = null;
            if (await Attempt(async () => { existingId = await Library.IdOf(existingPath, place); }) && existingId is { } docId && await Attempt(() => Library.Open(docId, isQuiet: true)) is { } opened)
            {
                await Attempt(() => Library.Save(docId, markdown, opened.Version, opened.Coding));
                RecordClipBodyHash(place, existingPath, markdown);
                await Refresh();
                if (openAfterSave) Show(docId);
                return Card(docId);
            }
        }

        var stem = ImportNames.CleanSegment(workingClip.Title.Length > 0 ? workingClip.Title : DeriveTitleFromUrlString(workingClip.NormalizedUrl), "网页剪藏");
        var created = await Attempt(() => Library.Create(place, "剪藏", stem, markdown));
        if (created is not null)
        {
            RecordClipBodyHash(place, created.Path, markdown);
            await Refresh();
            if (openAfterSave) Show(created.Id);
        }
        return created;
    }

    private static string DeriveTitleFromUrlString(string rawUrl) =>
        Uri.TryCreate(rawUrl, UriKind.Absolute, out var u) ? u.Host : "网页剪藏";

    private string ClipHashesFilePath => Path.Combine(RootModel.LocalNode5Directory, "clip-hashes.json");

    private Dictionary<string, string> LoadClipBodyHashes(PlaceId place)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var file = ClipHashesFilePath;
        if (!File.Exists(file)) return result;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is JsonObject root &&
                root[place.ToString()] is JsonObject sub)
            {
                foreach (var (k, v) in sub)
                {
                    if (v?.GetValue<string>() is { Length: > 0 } h) result[k] = h;
                }
            }
        }
        catch
        {
        }
        return result;
    }

    private void RecordClipBodyHash(PlaceId place, string path, string fullMarkdown)
    {
        var file = ClipHashesFilePath;
        try
        {
            JsonObject root = File.Exists(file) && JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is JsonObject r ? r : [];
            var key = place.ToString();
            var sub = root[key] as JsonObject ?? [];
            root[key] = sub;
            sub[path] = Digest.Hex(StripFrontAndH1ForHash(fullMarkdown));
            File.WriteAllText(file, root.ToJsonString(), Encoding.UTF8);
        }
        catch
        {
        }
    }

    private static string StripFrontAndH1ForHash(string md)
    {
        var s = md;
        if (s.StartsWith("---\n", StringComparison.Ordinal))
        {
            var close = s.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (close >= 0) s = s[(close + 5)..];
        }
        s = s.Trim();
        if (s.StartsWith("# ", StringComparison.Ordinal))
        {
            var nl = s.IndexOf('\n');
            s = nl >= 0 ? s[(nl + 1)..].Trim() : "";
        }
        return s;
    }

    // MARK: - 关系图构建

    public async Task<(NoteGraph Graph, Dictionary<string, DocId> PathToId, string? CenterKey)> BuildNoteGraphAsync(DocId? centerDoc)
    {
        var multiPlace = Places.Count > 1;
        var docsMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var pathToId = new Dictionary<string, DocId>(StringComparer.Ordinal);
        string? centerKey = null;

        foreach (var card in Docs.Where(d => d.IsDoc))
        {
            var placeName = PlaceOf(card.Place)?.Name ?? "资料库";
            var key = multiPlace ? $"{placeName}/{card.Path}" : card.Path;
            string text;
            if (EditorOf(card.Id) is { } openEd)
            {
                text = openEd.Draft.Text;
            }
            else if (await Attempt(() => Library.Open(card.Id, isQuiet: true)) is { } opened)
            {
                text = opened.Text;
            }
            else
            {
                continue;
            }
            docsMap[key] = text;
            pathToId[key] = card.Id;
            if (centerDoc == card.Id) centerKey = key;
        }

        var posFile = Path.Combine(RootModel.LocalNode5Directory, "graph-positions.json");
        var graph = NoteGraph.FromMarkdown(docsMap, posFile);
        return (graph, pathToId, centerKey);
    }

    // MARK: - 节点六：自建服务端 `/api/v1/site` 自动探测与待回复问题角标（普通 WebDAV 不入表，静默隐藏“公开”与“问题”）

    private Dictionary<PlaceId, ServerSiteInfo> serverSites = [];

    public event Action? ServerSitesChanged;

    public IReadOnlyDictionary<PlaceId, ServerSiteInfo> ServerSites => RootModel.serverSites;

    public ServerSiteInfo? ServerSiteOf(PlaceId place) => RootModel.serverSites.GetValueOrDefault(place);

    public PlaceId? FirstServerPlace => Places.FirstOrDefault(p => RootModel.serverSites.ContainsKey(p.Id))?.Id;

    public int TotalWaitingQuestions => RootModel.serverSites.Values.Sum(s => s.Waiting);

    public async Task ProbeServerSitesAsync(PlaceId? only = null)
    {
        var root = RootModel;
        var currentPlaces = Places;
        var validIds = currentPlaces.Select(p => p.Id).ToHashSet();
        var next = new Dictionary<PlaceId, ServerSiteInfo>(root.serverSites.Where(kv => validIds.Contains(kv.Key)));
        var changed = next.Count != root.serverSites.Count;

        foreach (var place in currentPlaces)
        {
            if (only is { } target && place.Id != target) continue;
            if (place.Origin is not Origin.WebDav)
            {
                if (next.Remove(place.Id)) changed = true;
                continue;
            }
            try
            {
                var info = await Library.ServerProbeSite(place.Id);
                if (info is not null)
                {
                    if (!next.TryGetValue(place.Id, out var prev) || prev != info)
                    {
                        next[place.Id] = info;
                        changed = true;
                    }
                }
                else if (next.Remove(place.Id))
                {
                    changed = true;
                }
            }
            catch
            {
                if (next.Remove(place.Id)) changed = true;
            }
        }

        if (changed)
        {
            root.serverSites = next;
            root.ServerSitesChanged?.Invoke();
            if (main is not null) ServerSitesChanged?.Invoke();
            Changed?.Invoke();
        }
    }
}
