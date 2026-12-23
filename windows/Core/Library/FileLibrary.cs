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

    public FileLibrary(string home, string files, string device, ISecretStore secrets) : this(home, files, device, secrets, new Web(), new Pace())
    {
    }

    internal FileLibrary(string home, string files, string device, ISecretStore secrets, ITransport transport, Pace pace)
    {
        sites = new Sites(Path.GetFullPath(home), Path.GetFullPath(files), device, secrets, transport, pace);
        keeper = new Keeper(sites);
        joining = new Joining(sites, keeper);
        docs = new Docs(sites, keeper);
        lookup = new Lookup(sites, keeper);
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

    public Task<Place> AddRemote(string name, Origin origin, string secret) => Do(() => joining.Remote(name, origin, secret));

    public Task Reconnect(PlaceId place, Origin origin, string? secret) => Do(() => joining.Reconnect(place, origin, secret));

    public Task<Overlap> Overlap(PlaceId place, string path) => Do(() => joining.Overlap(place, path));

    public Task Relocate(PlaceId place, string path) => Do(() => joining.Relocate(place, path));

    public Task Rename(PlaceId place, string name) => Do(() => joining.Rename(place, name));

    public Task SetReadOnly(PlaceId place, bool isReadOnly) => Do(() => joining.SetReadOnly(place, isReadOnly));

    public Task Remove(PlaceId place) => Do(() => joining.Remove(place));

    public Task Refresh(PlaceId place) => Do(() => keeper.Refresh(place));

    public Task<int> Unsent(PlaceId place) => Do(() => keeper.Unsent(place));

    public Task AnswerHeld(PlaceId place, bool isGone) => Do(() => keeper.AnswerHeld(place, isGone));

    // 文档

    public Task<IReadOnlyList<DocCard>> Docs() => Do(() => sites.Records.Shelf.Cards());

    public Task<DocCard> Create(PlaceId place, string folder, string name, string text) => Do(() => docs.Create(place, folder, name, text));

    public Task<OpenedDoc> Open(DocId id) => Do(() => docs.Open(id));

    public Task<SaveResult> Save(DocId id, string text, string version) => Do(() => docs.Save(id, text, version));

    public Task<IReadOnlyList<Rescue>> Rescues() => Do(() => sites.Rescues.All);

    public Task Keep(Rescue one) => Do(() => docs.Keep(one));

    public Task Discard(DocId id) => Do(() => docs.Discard(id));

    public Task<DocCard> Rebuild(Rescue one, PlaceId place) => Do(() => docs.Rebuild(one, place));

    public Task<DocCard> SetAside(DocId id, string text) => Do(() => docs.SetAside(id, text));

    public Task<int> Move(DocId id, string path) => Do(() => new Moving(sites, keeper, lookup, id).Run(path));

    public Task Trash(DocId id) => Do(() => docs.Trash(id));

    public Task Tidy(DocId id) => Do(() => docs.Tidy(id, path => new Moving(sites, keeper, lookup, id).Run(path)));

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

    // 查

    public Task<string?> Locate(string target, DocId from) => Do(() => lookup.Locate(target, from));

    public Task<IReadOnlyList<DocCard>> Follow(string target, DocId from) => Do(() => lookup.Follow(target, from));

    public Task<IReadOnlyList<Found>> Search(string query, int limit = 50) => Do(() => lookup.Search(query, limit));

    public Task<IReadOnlyList<Found>> Backlinks(DocId id) => Do(() => lookup.Backlinks(id));

    public Task<IReadOnlyList<TagCount>> Tags() => Do(lookup.Tags);

    public Task<IReadOnlyList<DocCard>> Docs(string tag) => Do(() => lookup.Docs(tag));

    public Task<IReadOnlyList<Todo>> Todos() => Do(() => lookup.Todos());

    // 跟上外面的变化

    public void Start() => Quietly(keeper.Start);

    public void Wake() => Quietly(keeper.Wake);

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

    /// <summary>等不及了只是不再等：传着的那一趟照样走完。</summary>
    public Task Flush(TimeSpan? most = null) => Crowd.Ended(Do(keeper.Flush).WaitAsync(most ?? Timeout.InfiniteTimeSpan));

    public Task Stop() => Do(keeper.Stop);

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
