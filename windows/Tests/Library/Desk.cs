using Xunit;

namespace Markio.Tests.Library;

/// <summary>一个来源、一处资料库。</summary>
internal sealed class Desk(FileLibrary library, PlaceId place, Scratch home, Scratch folder)
{
    public FileLibrary Library => library;
    public PlaceId Place => place;
    public Scratch Home => home;
    public Scratch Folder => folder;

    public async Task<DocCard> Card(string path) => (await library.Docs()).FirstOrDefault(card => card.Path == path) ?? throw new InvalidOperationException($"没有 {path}");

    public async Task<DocId> Id(string path) => (await Card(path)).Id;

    public async Task<List<string>> All() => [.. (await library.Docs()).Select(card => card.Path).Order(Paths.Sorting)];

    /// <summary>打开、改、存，像编辑器那样。</summary>
    public async Task Edit(string path, string text) => await Edit(library, await Id(path), text);

    public static async Task Edit(FileLibrary library, DocId id, string text) =>
        Assert.IsType<SaveResult.Written>(await library.Save(id, text, (await library.Open(id)).Version));

    public async Task<List<string>> Search(string query) => [.. (await library.Search(query)).Select(found => found.Card.Path)];
}

/// <summary>要开资料库的测试。先关资料库，再收文件夹。</summary>
public abstract class LibraryBench : Bench
{
    private sealed class Closing(FileLibrary library) : IDisposable
    {
        public void Dispose() => Task.Run(() => library.DisposeAsync().AsTask()).Wait();
    }

    /// <summary>不看着文件夹、也不自己同步，全由测试来推。</summary>
    private protected static Pace Still { get; } = new() { Look = TimeSpan.FromHours(1), LookBlindly = TimeSpan.FromHours(1), Sync = TimeSpan.FromHours(1) };

    private protected FileLibrary Library(string home, string files, ISecretStore? secrets = null, ITransport? transport = null, Pace? pace = null)
    {
        var library = new FileLibrary(home, files, "书房", secrets ?? new Secrets(), transport ?? new Nowhere(), pace ?? Still);
        Own(new Closing(library));
        return library;
    }

    private protected FileLibrary Library(Scratch home, ISecretStore? secrets = null, ITransport? transport = null, Pace? pace = null) =>
        Library(home.File("库"), home.File("文稿"), secrets, transport, pace);

    private protected async Task<Desk> Desk(params (string Path, string Text)[] files)
    {
        var (home, folder) = (Scratch(), Scratch());
        foreach (var (path, text) in files) folder.Put(text, path);
        var library = Library(home);
        var place = (await library.AddFolder(folder.Root, "资料")).Id;
        await library.Refresh(place);
        return new Desk(library, place, home, folder);
    }

    /// <summary>说不成，返回说的什么。</summary>
    private protected static async Task<Trouble> Refuses(Func<Task> work) => await Assert.ThrowsAsync<Trouble>(work);

    /// <summary>记下发生过的事。</summary>
    private protected static Func<LibraryEvent, bool> Listen(FileLibrary library)
    {
        var heard = new List<LibraryEvent>();
        library.Happened += what =>
        {
            lock (heard) heard.Add(what);
        };
        return what =>
        {
            lock (heard) return heard.Contains(what);
        };
    }
}
