using System.Globalization;

namespace Markio;

/// <summary>回收站：<c>.markio/回收站/20261222-140559/原来的位置</c>，几个平台放在同一个地方。</summary>
internal sealed partial class Folder
{
    private const string Home = ".markio", TrashFolder = Home + "/回收站", Moment = "yyyyMMdd-HHmmss";

    /// <param name="version">只有内容还是这一版才扔。</param>
    public void Trash(string path, string? version = null, DateTimeOffset? date = null) => Change(path, file =>
    {
        if (Contents(file, path) is not { } now) return false;
        if (version is not null && Digest.Version(now) != version) throw new Changed(now);
        if (!Disk.Place(file, TrashSlot(path, date), Called(path))) throw new Changed(now);
        return true;
    });

    /// <summary>原件还要留着的，存一份进去。</summary>
    public void Trash(byte[] data, string path) => Change(path, _ =>
    {
        Disk.Create(TrashSlot(path, null), data);
        return true;
    });

    /// <summary>同一秒里扔过同一个位置的，往后挪一秒。</summary>
    private string TrashSlot(string path, DateTimeOffset? date)
    {
        var at = (date ?? DateTimeOffset.UtcNow).UtcDateTime;
        while (true)
        {
            var slot = Trashed(at, path);
            if (Disk.Look(slot) is null)
            {
                Disk.MakeFolder(slot);
                Disk.Hide(Full(Home));
                return slot;
            }
            at = at.AddSeconds(1);
        }
    }

    private string Trashed(DateTime date, string path) => Full($"{TrashFolder}/{date.ToString(Moment, CultureInfo.InvariantCulture)}/{path}");

    /// <summary>最近扔的在前。</summary>
    public List<Binned> Trashed()
    {
        var home = Full(TrashFolder);
        if (!Directory.Exists(home)) return [];
        var days = new List<(string Name, DateTimeOffset Date)>();
        foreach (var name in Directory.EnumerateDirectories(home).Select(folder => Path.GetFileName(folder)))
        {
            if (DateTimeOffset.TryParseExact(name, Moment, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) days.Add((name, date));
        }
        return [.. days.OrderByDescending(day => day.Date).SelectMany(day =>
            new Folder(Path.Combine(home, day.Name), hasWindowsRules).List().Items.Select(item => item.Path).Order(Paths.Sorting)
                .Select(path => new Binned(path, day.Date)))];
    }

    /// <summary>同一个位置扔过几次的，先还最近的。原来的位置有别的了就编号。返回放回了哪里。</summary>
    public string Restore(string path)
    {
        var found = Trashed().Find(one => Paths.Same(one.Path, path)) ?? throw new Trouble(TroubleCode.NotFound, $"回收站里没有“{path}”");
        var source = Trashed(found.Date.UtcDateTime, found.Path);
        foreach (var name in Paths.Numbered(path))
        {
            var isBack = Change(name, file =>
            {
                if (Disk.Look(file) is not null) return false;
                Disk.MakeFolder(file);
                return Disk.Place(source, file, Called(name));
            });
            if (isBack) return name;
        }
        throw new Trouble(TroubleCode.Exists, $"“{path}”放不回去");
    }
}
