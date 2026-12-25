using System.Text;

namespace Markio;

/// <summary>不同步哪些：写法和 <c>.gitignore</c> 一样，照真的 git 的答案。</summary>
/// <remarks>git 是一个字节一个字节比的，一个汉字算三个，这里也一样，免得两边说的不同。</remarks>
internal sealed class Ignoring
{
    public static readonly Ignoring Nothing = new("");

    /// <summary>一行规矩。</summary>
    /// <param name="Parts">一层一段，<c>**</c> 是随便几层。</param>
    /// <param name="IsOnly">只管文件夹。</param>
    /// <param name="IsBack">前面不要的，这一条挑回来。</param>
    internal sealed record Rule(byte[][] Parts, bool IsOnly, bool IsBack)
    {
        /// <summary>没写成的、只有说明的是空的。</summary>
        public static Rule? Of(string line)
        {
            line = line.TrimEnd('\r');
            if (line.StartsWith('#')) return null;
            // 行尾的空格不算，前面加了反斜杠的才算。
            while (line.EndsWith(' ') && !IsEscaped(line, line.Length - 1)) line = line[..^1];
            var isBack = line.StartsWith('!');
            if (isBack) line = line[1..];
            var isOnly = line.EndsWith('/');
            if (isOnly) line = line[..^1];
            // 中间、开头有斜杠的，从最上面一层算起。
            var isPinned = line.Contains('/');
            var parts = line.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            return new Rule([.. (isPinned ? parts : ["**", .. parts]).Select(part => Encoding.UTF8.GetBytes(part))], isOnly, isBack);
        }

        private static bool IsEscaped(string line, int at)
        {
            var count = 0;
            while (at - count > 0 && line[at - count - 1] == '\\') count++;
            return count % 2 == 1;
        }

        /// <param name="path">一层一段。</param>
        public bool Holds(ReadOnlySpan<byte[]> path) => Holds(Parts, path);

        private static bool Holds(ReadOnlySpan<byte[]> rule, ReadOnlySpan<byte[]> path)
        {
            if (rule.IsEmpty) return path.IsEmpty;
            if (!rule[0].AsSpan().SequenceEqual("**"u8)) return !path.IsEmpty && Matches(rule[0], path[0]) && Holds(rule[1..], path[1..]);
            // 写在最后的是里面的全部，文件夹自己不算。
            if (rule.Length == 1) return !path.IsEmpty;
            for (var at = 0; at <= path.Length; at++) if (Holds(rule[1..], path[at..])) return true;
            return false;
        }

        /// <summary>一层里的名字：<c>*</c>、<c>?</c>、<c>[…]</c>，反斜杠后面的照字面。</summary>
        private static bool Matches(ReadOnlySpan<byte> rule, ReadOnlySpan<byte> name)
        {
            while (true)
            {
                if (rule.IsEmpty) return name.IsEmpty;
                if (rule[0] == '*')
                {
                    while (!rule.IsEmpty && rule[0] == '*') rule = rule[1..];
                    if (rule.IsEmpty) return true;
                    for (; !name.IsEmpty; name = name[1..]) if (Matches(rule, name)) return true;
                    return Matches(rule, name);
                }
                if (name.IsEmpty) return false;
                var used = 1;
                switch (rule[0])
                {
                    case (byte)'?': break;
                    case (byte)'[':
                        used = Choice(rule, name[0], out var isIn);
                        if (used == 0 || !isIn) return false;
                        break;
                    case (byte)'\\' when rule.Length > 1:
                        if (rule[1] != name[0]) return false;
                        used = 2;
                        break;
                    default:
                        if (rule[0] != name[0]) return false;
                        break;
                }
                rule = rule[used..];
                name = name[1..];
            }
        }

        /// <summary>方括号里挑一个，返回这一段有多长。没有收尾的是 0，什么都对不上。</summary>
        private static int Choice(ReadOnlySpan<byte> rule, byte unit, out bool isIn)
        {
            isIn = false;
            var at = 1;
            var isNot = at < rule.Length && rule[at] is (byte)'!' or (byte)'^';
            if (isNot) at++;
            for (var start = at; at < rule.Length; )
            {
                if (rule[at] == ']' && at > start)
                {
                    isIn ^= isNot;
                    return at + 1;
                }
                if (rule[at] == '[' && at + 1 < rule.Length && rule[at + 1] == ':' && rule[(at + 2)..].IndexOf(":]"u8) is >= 0 and var end)
                {
                    isIn |= IsKind(Encoding.ASCII.GetString(rule.Slice(at + 2, end)), unit);
                    at += end + 4;
                    continue;
                }
                if (rule[at] == '\\' && at + 1 < rule.Length) at++;
                var from = rule[at++];
                var to = from;
                if (at + 1 < rule.Length && rule[at] == '-' && rule[at + 1] != ']')
                {
                    at++;
                    if (rule[at] == '\\' && at + 1 < rule.Length) at++;
                    to = rule[at++];
                }
                isIn |= unit >= from && unit <= to;
            }
            return 0;
        }

        private static bool IsKind(string kind, byte unit) => unit < 128 && (char)unit is var sign && kind switch
        {
            "alnum" => char.IsAsciiLetterOrDigit(sign), "alpha" => char.IsAsciiLetter(sign), "digit" => char.IsAsciiDigit(sign), "xdigit" => char.IsAsciiHexDigit(sign),
            "lower" => char.IsAsciiLetterLower(sign), "upper" => char.IsAsciiLetterUpper(sign), "space" => sign is ' ' or >= '\t' and <= '\r', "blank" => sign is ' ' or '\t',
            "punct" => char.IsPunctuation(sign) || char.IsSymbol(sign), "cntrl" => char.IsControl(sign), "print" => sign is >= ' ' and < '\x7f', "graph" => sign is > ' ' and < '\x7f',
            _ => false,
        };
    }

    private readonly List<Rule> rules;

    public Ignoring(string text) => rules = [.. text.TrimStart('\ufeff').Split('\n').Select(Rule.Of).OfType<Rule>()];

    public bool IsEmpty => rules.Count == 0;

    /// <summary>只指这一个文件夹的一行。名字里有特别意思的字前面加反斜杠。</summary>
    public static string Only(string folder) => $"/{string.Concat(folder.Select(unit => unit is '*' or '?' or '[' or ']' or '\\' ? $"\\{unit}" : $"{unit}"))}/";

    public static byte[][] Levels(string path) => [.. path.Split('/').Select(part => Encoding.UTF8.GetBytes(part))];

    /// <summary>这个文件是不是不要的。后写的说了算；上面的文件夹不要了，里面的挑不回来。</summary>
    public bool Holds(string path) => Holds(path, isItFolder: false);

    /// <summary>这个文件夹是不是整个都不要。</summary>
    public bool HoldsFolder(string path) => Holds(path, isItFolder: true);

    /// <summary>只看最后这一级是不是写明不要的，上面几层的另外问。</summary>
    public bool Hits(string path, bool isFolder)
    {
        var levels = Levels(path);
        return rules.FindLast(rule => (isFolder || !rule.IsOnly) && rule.Holds(levels)) is { IsBack: false };
    }

    private bool Holds(string path, bool isItFolder)
    {
        if (IsEmpty) return false;
        var levels = Levels(path);
        for (var depth = 1; depth <= levels.Length; depth++)
        {
            var isFolder = isItFolder || depth < levels.Length;
            if (rules.FindLast(rule => (isFolder || !rule.IsOnly) && rule.Holds(levels.AsSpan(0, depth))) is { IsBack: false }) return true;
        }
        return false;
    }
}
