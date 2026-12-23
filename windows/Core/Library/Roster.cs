using System.Text.Json;

namespace Markio;

/// <summary>连着哪些来源，存成 <c>home</c> 里的一个小文件。</summary>
internal sealed class Roster
{
    /// <param name="Name">应用自己建的，在 <c>files</c> 下面叫什么。只记名字：两处都可以整个挪走再打开。</param>
    public sealed record Entry(Place Place, string? Name = null);

    /// <param name="Left">断开了的。文件还在原处，再连上时接着用，没同步出去的字也就回来了。</param>
    public sealed record Page(List<Entry> Entries, List<Entry> Left);

    /// <summary>应用自己建的文件夹里放着它的编号。用户给它改了名，也还认得是哪一处。</summary>
    private const string Mark = ".markio/编号";

    private readonly string home, files;
    private Page page;

    /// <summary>远端来源在这台设备上的那一份，按编号放在这下面。</summary>
    private string Copies => Path.Combine(home, "Files");

    private string Book => Path.Combine(home, "places.json");

    public IReadOnlyList<Entry> Entries => page.Entries;
    public IReadOnlyList<Entry> Left => page.Left;

    public Roster(string home, string files)
    {
        (this.home, this.files) = (home, files);
        if (!File.Exists(Book))
        {
            page = Recovered();
            return;
        }
        try
        {
            page = JsonSerializer.Deserialize(Disk.Read(Book, "来源的名单"), Shapes.Default.Page) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            File.Move(Book, Path.Combine(home, $"places.坏的-{Guid.NewGuid().ToString("N")[..8]}.json"));
            page = Recovered();
        }
    }

    /// <summary>名单没了，写过的东西还在：把剩下的文件夹都找回来。</summary>
    private Page Recovered()
    {
        var found = new List<Entry>();
        foreach (var name in Names(Copies))
        {
            if (Guid.TryParse(name, out var id)) found.Add(new Entry(new Place(id, "找回来的资料", new Origin.Folder(Path.Combine(Copies, name)))));
        }
        var seen = found.Select(entry => entry.Place.Id).ToHashSet();
        foreach (var name in Names(files))
        {
            // 没有编号的是用户自己的文件夹，不去碰它。整个复制过一份的会有两个一样的编号，只认一个。
            if (MarkOf(Path.Combine(files, name)) is { } id && seen.Add(id)) found.Add(new Entry(new Place(id, name, new Origin.Own()), name));
        }
        return new Page(found, []);
    }

    private static List<string> Names(string folder) => !Directory.Exists(folder)
        ? []
        : [.. Directory.EnumerateDirectories(folder).Select(path => Path.GetFileName(path)).Where(name => !name.StartsWith('.')).Order(StringComparer.Ordinal)];

    private static PlaceId? MarkOf(string folder)
    {
        try
        {
            return Guid.TryParse(File.ReadAllText(Path.Combine(folder, Mark)), out var id) ? id : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // 改名单

    public void Add(Entry entry) => Save(new Page([.. page.Entries, entry], [.. page.Left.Where(one => one.Place.Id != entry.Place.Id)]));

    public void Change(Entry entry) => Save(page with { Entries = page.Entries.ConvertAll(one => one.Place.Id == entry.Place.Id ? entry : one) });

    public void Drop(PlaceId place) =>
        Save(new Page(page.Entries.FindAll(one => one.Place.Id != place), [.. page.Left, .. page.Entries.Where(one => one.Place.Id == place)]));

    private void Save(Page next)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(next, Shapes.Default.Page);
        // 名单写坏了会认不出以前的来源，所以也要先写到旁边再换上去。
        new Folder(home, hasWindowsRules: false).Overwrite(data, Path.GetFileName(Book));
        page = next;
    }

    // 文件夹在哪里

    /// <summary>应用自己建的那个文件夹被改过名的，记下新名字。</summary>
    public Folder FolderOf(Entry entry)
    {
        if (entry.Place.Origin is Origin.Folder picked) return new Folder(picked.Path);
        if (entry.Name is not { } name)
        {
            var copy = Path.Combine(Copies, entry.Place.Id.ToString());
            Directory.CreateDirectory(copy);
            return new Folder(copy);
        }
        var now = Settle(name, entry.Place.Id);
        if (now != name) Change(entry with { Name = now });
        return new Folder(Path.Combine(files, now));
    }

    /// <summary>自己建的那个文件夹现在叫什么，没有就建一个。</summary>
    private string Settle(string name, PlaceId id)
    {
        if (MarkOf(Path.Combine(files, name)) == id) return name;
        if (Names(files).Find(other => MarkOf(Path.Combine(files, other)) == id) is { } moved) return moved;
        for (var step = 1; ; step++)
        {
            // 文件夹没有扩展名，“v1.2”往后是“v1.2 2”。
            var fresh = step == 1 ? name : $"{name} {step}";
            var folder = Path.Combine(files, fresh);
            if (Path.Exists(folder)) continue;
            Directory.CreateDirectory(folder);
            new Folder(folder).Overwrite(System.Text.Encoding.UTF8.GetBytes(id.ToString()), Mark);
            Disk.Hide(Path.Combine(folder, ".markio"));
            return fresh;
        }
    }
}
