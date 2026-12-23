using System.Globalization;
using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>
/// 冲突副本的名字：<c>原名（冲突 设备名 2026-12-22 1405）</c>。几个平台写的认的都是这一种，改了就互相不认得。
/// </summary>
public static class Clash
{
    private const string Head = "（冲突 ", Tail = "）";

    /// <summary>合不上时另一份的名字，不带文件夹和扩展名。</summary>
    public static string Name(string path, string device, DateTimeOffset date)
    {
        var label = Paths.Cut(Paths.Clean(device.Replace("（", "").Replace("）", "")), 48);
        if (label.Length == 0) label = "另一台设备";
        var mark = Head + label + date.ToLocalTime().ToString(" yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + Tail;
        // 副本自己又冲突时，不要一层套一层。
        return Paths.Cut(Paths.Stem(Original(path) ?? path), Paths.Longest - Encoding.UTF8.GetByteCount(mark)) + mark;
    }

    /// <summary>
    /// 冲突副本是从哪一篇分出来的，不是副本就是空的。只看名字，这样别的设备同步过去也认得。
    /// </summary>
    public static string? Original(string path)
    {
        var stem = Paths.Stem(path);
        var (head, tail) = (stem.LastIndexOf(Head, StringComparison.Ordinal), stem.LastIndexOf(Tail, StringComparison.Ordinal));
        if (head <= 0 || tail < head + Head.Length) return null;
        // 后面还可以有撞名时加的编号。
        for (var at = tail + Tail.Length; at < stem.Length; at++)
        {
            if (stem[at] != ' ' && !Letter.IsNumeric(stem[at])) return null;
        }
        var extension = Paths.Extension(path);
        return Paths.Join(Paths.Folder(path), stem[..head] + (extension.Length == 0 ? "" : "." + extension));
    }
}
