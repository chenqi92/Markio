using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>
/// 来源里的相对路径：<c>/</c> 隔开，开头没有斜杠。两种拼法的重音字母按同一个算，当键用时配 <see cref="It"/>。
/// </summary>
internal static class Paths
{
    public static readonly IEqualityComparer<string> It = Fold.Comparer.It;

    /// <summary>文件名最长 255 个字节，编号和扩展名要占掉一些。</summary>
    public const int Longest = 240;

    public static Dictionary<string, T> Table<T>() => new(It);

    public static HashSet<string> Set(IEnumerable<string>? paths = null) => new(paths ?? [], It);

    public static bool Same(string? one, string? other) => Fold.Same(one, other);

    public static int Order(string one, string other) => Fold.Order(one, other);

    /// <summary>几个平台排出来一样的先后，不看这台电脑是哪国的。</summary>
    public static readonly IComparer<string> Sorting = Comparer<string>.Create(Order);

    /// <summary>重音合着写的那一种。</summary>
    public static string Composed(string path) => Fold.Compose(path);

    public static bool IsDoc(string path) => Extension(path).ToLowerInvariant() is "md" or "markdown" or "mkd" or "mdown";

    /// <summary>不归我们管的：点开头的是系统和同步用的，另外两个是资源管理器自己塞进来的。</summary>
    public static bool IsHidden(string name) =>
        name.StartsWith('.') || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase);

    public static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    public static string Folder(string path) => path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";

    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>不带点。</summary>
    public static string Extension(string path)
    {
        var name = Name(path);
        return name.LastIndexOf('.') is > 0 and var dot ? name[(dot + 1)..] : "";
    }

    public static string Stem(string path)
    {
        var name = Name(path);
        return name.LastIndexOf('.') is > 0 and var dot && dot < name.Length - 1 ? name[..dot] : name;
    }

    /// <summary><paramref name="path"/> 是不是就是 <paramref name="folder"/>，或者在它里面。</summary>
    public static bool IsInside(string path, string folder)
    {
        var (inner, outer) = (Composed(path), Composed(folder));
        return inner.StartsWith(outer, StringComparison.Ordinal) && (inner.Length == outer.Length || inner[outer.Length] == '/');
    }

    /// <summary>是不是正经的相对路径。点开头的归系统和同步用，不许碰。</summary>
    public static bool IsSound(string path) => path.Split('/').All(part =>
        part.Length > 0 && part[0] != '.' && Encoding.UTF8.GetByteCount(part) <= 255 && !part.Any(unit => unit is < ' ' or '\x7f'));

    public static string Check(string path) => IsSound(path) ? path : throw new Trouble(TroubleCode.InvalidName, $"“{path}”不能当文件名");

    /// <summary>用户起的名字变成哪里都放得下的文件名。后面还要接扩展名。</summary>
    public static string Clean(string name)
    {
        var plain = string.Concat(name.Select(unit => unit is < ' ' or '\x7f' || WindowsNames.Unusable.Contains(unit) ? ' ' : unit));
        plain = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimStart('.');
        return WindowsNames.Free(Cut(plain, Longest).Trim());
    }

    /// <summary>后面不再接扩展名的，文件夹和附件用。</summary>
    public static string CleanWhole(string name) => Clean(name).TrimEnd('.', ' ');

    /// <summary>从末尾一个字一个字地去掉，到放得下 <paramref name="most"/> 个字节为止。</summary>
    public static string Cut(string text, int most)
    {
        if (Encoding.UTF8.GetByteCount(text) <= most) return text;
        var (used, end) = (0, 0);
        while (true)
        {
            var next = Graphemes.Next(text, end);
            used += Encoding.UTF8.GetByteCount(text.AsSpan(end, next - end));
            if (used > most) return text[..end];
            end = next;
        }
    }

    public const string Unnamed = "未命名";

    /// <summary>新建以后一直没起名字的。</summary>
    public static bool IsUnnamed(string path) =>
        Stem(path) is var stem && stem.StartsWith(Unnamed, StringComparison.Ordinal) && stem[Unnamed.Length..] is var rest && (rest.Length == 0 || rest[0] == ' ' && rest[1..].All(char.IsAsciiDigit));

    /// <summary><c>茶.md</c>、<c>茶 2.md</c>、<c>茶 3.md</c>……</summary>
    public static IEnumerable<string> Numbered(string path)
    {
        yield return path;
        var (folder, stem, extension) = (Folder(path), Stem(path), Extension(path));
        var end = extension.Length == 0 ? "" : "." + extension;
        for (var step = 2; ; step++) yield return Join(folder, $"{stem} {step}{end}");
    }
}
