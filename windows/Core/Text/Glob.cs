namespace Markio.Text;

/// <summary>只看哪些文件：<c>*.md, 日记/**, !归档/**</c>。</summary>
/// <remarks>
/// 用逗号隔开，<c>!</c> 开头的是不要。<c>*</c> 和 <c>?</c> 不跨文件夹，<c>**</c> 是随便几层。不带斜杠的管每一层，带了就从最外层算起；
/// 对上一个文件夹就是它里面的全部。不分大小写。
/// </remarks>
public sealed class Glob
{
    /// <summary>全都要。</summary>
    public static readonly Glob All = new("");

    private const string Any = "**";

    /// <param name="Parts">每一层一段。</param>
    /// <param name="IsFolder">写着 <c>归档/</c> 的只能是文件夹。</param>
    private readonly record struct Rule(string[] Parts, bool IsFolder);

    private readonly List<Rule> wanted = [], unwanted = [];

    public Glob(string words)
    {
        foreach (var part in words.Split(',', '，', '\n'))
        {
            var word = part.Trim();
            var isUnwanted = word is ['!' or '！', ..];
            var path = isUnwanted ? word[1..].Trim() : word;
            var parts = Levels(path);
            if (parts.Length == 0) continue;
            // 只有末尾一个斜杠的也算不带。
            if (parts.Length == 1 && path[0] != '/') parts = [Any, .. parts];
            (isUnwanted ? unwanted : wanted).Add(new Rule(parts, path[^1] == '/'));
        }
    }

    /// <summary>什么都没写就是全部。</summary>
    public bool IsEmpty => wanted.Count == 0 && unwanted.Count == 0;

    /// <param name="path">从来源的最外层算起的路径，用斜杠隔开。</param>
    public bool Holds(string path)
    {
        if (IsEmpty) return true;
        var parts = Levels(path);
        return (wanted.Count == 0 || wanted.Exists(IsHeld)) && !unwanted.Exists(IsHeld);

        bool IsHeld(Rule rule) => Matches(rule.Parts, parts, rule.IsFolder);
    }

    private static string[] Levels(string path) => LetterCase.Lower(path).Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary><paramref name="rule"/> 对完了，<paramref name="path"/> 还剩几层，对上的就是一个文件夹。</summary>
    private static bool Matches(ReadOnlySpan<string> rule, ReadOnlySpan<string> path, bool isFolder)
    {
        if (rule.IsEmpty) return !isFolder || !path.IsEmpty;
        if (rule[0] == Any)
        {
            // 末尾的 `**` 是里面的东西，文件夹自己不算。
            if (rule.Length == 1) return !path.IsEmpty;
            for (var at = 0; at < path.Length; at++)
            {
                if (Matches(rule[1..], path[at..], isFolder)) return true;
            }
            return false;
        }
        return !path.IsEmpty && Matches(rule[0], path[0]) && Matches(rule[1..], path[1..], isFolder);
    }

    private static bool Matches(string part, string name)
    {
        // 最近一个星号后面是哪里，和它吞到了哪里。对不上就让它多吞一个字。
        var (at, to, star, eaten) = (0, 0, -1, 0);
        while (to < name.Length)
        {
            if (at < part.Length && part[at] == '*') (star, eaten) = (++at, to);
            else if (at < part.Length && (part[at] == '?' || part[at] == name[to]))
            {
                // 问号是一个字，占两个位置的也是。
                to += part[at] == '?' && char.IsHighSurrogate(name[to]) && to + 1 < name.Length ? 2 : 1;
                at++;
            }
            else if (star >= 0) (at, to) = (star, ++eaten);
            else return false;
        }
        return part.AsSpan(at).Trim('*').IsEmpty;
    }
}
