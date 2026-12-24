using System.Globalization;
using System.Text;

namespace Markio;

/// <summary>大文件换成的那张条子：真的内容在 LFS 里，仓库里只有它的编号和大小。</summary>
internal static class GitPointer
{
    private const string Head = "version https://git-lfs.github.com/spec/v1\n";

    /// <summary>条子上写的大小。不是条子就是空的。</summary>
    public static long? Size(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 1_024 || !data.StartsWith(Encoding.ASCII.GetBytes(Head))) return null;
        var lines = Encoding.UTF8.GetString(data[Head.Length..]).Split('\n');
        if (!lines.Any(line => line.StartsWith("oid sha256:", StringComparison.Ordinal))) return null;
        return lines.FirstOrDefault(line => line.StartsWith("size ", StringComparison.Ordinal)) is { } size
            && long.TryParse(size[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}

/// <summary><c>.gitattributes</c> 里只看一样：哪些文件要放进 LFS。直接推原文会绕过它。</summary>
internal sealed class GitMarks
{
    private readonly List<(Ignoring.Rule Rule, bool IsLfs)> rules = [];

    public GitMarks(string text)
    {
        foreach (var line in text.TrimStart('\ufeff').Split('\n'))
        {
            var words = Words(line.Trim());
            if (words.Count < 2 || words[0].StartsWith('#') || words[0].StartsWith('[')) continue;
            // 后写的说了算，`-filter`、`!filter` 是又不要了。
            if (words.FindLast(word => word.TrimStart('-', '!') is "filter" || word.StartsWith("filter=", StringComparison.Ordinal)) is not { } filter) continue;
            if (Ignoring.Rule.Of(words[0]) is { IsBack: false } rule) rules.Add((rule, filter == "filter=lfs"));
        }
    }

    /// <summary>名字里有空格的写在双引号里。</summary>
    private static List<string> Words(string line)
    {
        if (!line.StartsWith('"') || line.IndexOf('"', 1) is not (> 0 and var end)) return [.. line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries)];
        return [line[1..end], .. line[(end + 1)..].Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries)];
    }

    public bool IsLfs(string path)
    {
        if (rules.Count == 0) return false;
        var levels = Ignoring.Levels(path);
        return rules.FindLast(one => one.Rule.Holds(levels)).IsLfs;
    }
}
