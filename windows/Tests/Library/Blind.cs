namespace Markio.Tests.Library;

/// <summary>装成 Windows 的磁盘：名字不分大小写，但保留大小写。</summary>
internal static class Blind
{
    public static bool IsSame(string one, string other) => Paths.Composed(one).Equals(Paths.Composed(other), StringComparison.OrdinalIgnoreCase);

    public static Folder Over(string root) => new(root, hasWindowsRules: true) { Locate = file => Find(root, file) };

    /// <summary>一级一级往下找，有大小写不同的就用它。</summary>
    private static string Find(string root, string file)
    {
        var (at, parts) = (root, Path.GetRelativePath(root, file).Split('/'));
        foreach (var part in parts)
        {
            var next = Path.Combine(at, part);
            if (!Path.Exists(next) && Directory.Exists(at)) next = Directory.EnumerateFileSystemEntries(at).FirstOrDefault(entry => part.Equals(Path.GetFileName(entry), StringComparison.OrdinalIgnoreCase)) ?? next;
            at = next;
        }
        return at;
    }
}
