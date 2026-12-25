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

    public sealed record Thrown(string Path, DateTimeOffset Date);

    /// <summary>最近扔的在前。</summary>
    public List<Thrown> Trashed()
    {
        return [.. Days(Full(TrashFolder)).OrderByDescending(day => day.Date).SelectMany(day =>
            new Folder(day.Full, hasWindowsRules).List().Items.Select(item => item.Path).Order(Paths.Sorting)
                .Select(path => new Thrown(path, day.Date)))];
    }

    /// <summary>扔掉的那篇里写的标题。</summary>
    public string? TitleOf(Thrown one)
    {
        if (!Paths.IsDoc(one.Path)) return null;
        try
        {
            return new Reading(File.ReadAllBytes(Trashed(one.Date.UtcDateTime, one.Path))).Title;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<(string Full, DateTimeOffset Date)> Days(string home)
    {
        var days = new List<(string, DateTimeOffset)>();
        if (!Directory.Exists(home)) return days;
        foreach (var folder in Directory.EnumerateDirectories(home))
        {
            if (DateTimeOffset.TryParseExact(Path.GetFileName(folder), Moment, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) days.Add((folder, date));
        }
        return days;
    }

    /// <summary>回收站里的全部真的删掉。</summary>
    public void EmptyTrash() => Change(TrashFolder, home =>
    {
        foreach (var (day, _) in Days(home))
        {
            // 只读的文件不去掉那个记号删不了。链接只删链接自己，不跟进去。
            var inside = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(day, "*", inside)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(day, recursive: true);
        }
        return true;
    });

    /// <summary>同一个位置扔过几次的，没说哪一次就还最近的。原来的位置有别的了就编号。返回放回了哪里。</summary>
    public string Restore(string path, DateTimeOffset? date = null)
    {
        var found = Trashed().Find(one => Paths.Same(one.Path, path) && (date is null || one.Date == date)) ?? throw new Trouble(TroubleCode.NotFound, $"回收站里没有“{path}”");
        var source = Trashed(found.Date.UtcDateTime, found.Path);
        foreach (var name in Paths.Numbered(path))
        {
            if (Reserved(name)) continue;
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
