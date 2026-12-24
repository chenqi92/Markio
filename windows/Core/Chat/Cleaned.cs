using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markio.Text;

namespace Markio.Chat;

/// <summary>
/// 清洗过、能发出去的字。往外发的只收这一种，而它只能从 <see cref="Of(string)"/> 来：忘了清洗的编译不过。
/// </summary>
/// <remarks>不用 record：它会写一个能从外面改字的 <c>with</c>。</remarks>
public sealed partial class Cleaned
{
    public const string Account = "［这里有一段账号信息，没有发送］", Key = "［像是密钥，没有发送］";

    public static readonly Cleaned Empty = new("", []);

    public string Text { get; }

    /// <summary>换掉了几处。</summary>
    public int Count => Held.Count;

    /// <summary>换掉的原样，照先后。只在内存里，结果要换回原文时用。</summary>
    internal IReadOnlyList<string> Held { get; }

    private Cleaned(string text, IReadOnlyList<string> held) => (Text, Held) = (text, held);

    public static Cleaned Of(string text) => Of(text, new Span(0, text.Length));

    /// <summary>只要其中一段。是不是在账号块里照整篇来看：从块的中间选起，单看那一段是看不出来的。</summary>
    public static Cleaned Of(string text, Span part)
    {
        var cuts = new List<(Span Range, string With)>();
        // 没有围栏的不用整篇读一遍。
        if (text.Contains("```", StringComparison.Ordinal) || text.Contains("~~~", StringComparison.Ordinal))
        {
            foreach (var block in Analysis.Analyze(text).Blocks) if (block.Kind == BlockKind.Credential) cuts.Add((IsShut(text, block.Range) ? block.Range : block.Range with { End = text.Length }, Account));
        }
        var own = text.AsSpan(part.Start, part.Length);
        foreach (var rule in Rules)
        {
            foreach (var match in rule.EnumerateMatches(own)) cuts.Add((new Span(match.Index, match.Index + match.Length).Shifted(part.Start), Key));
        }
        if (cuts.Count == 0) return new Cleaned(part.Length == text.Length ? text : own.ToString(), []);
        var (output, held, at) = (new StringBuilder(part.Length), new List<string>(), part.Start);
        // 挨着、叠着的算一处；账号块盖过里面的。
        foreach (var (range, with) in cuts.OrderBy(cut => cut.Range.Start).ThenByDescending(cut => cut.Range.End))
        {
            var (start, end) = (Math.Max(range.Start, at), Math.Min(range.End, part.End));
            if (range.Start < at && held.Count > 0)
            {
                if (end <= at) continue;
                held[^1] += text[at..end];
                at = end;
                continue;
            }
            if (start >= end) continue;
            output.Append(text, at, start - at).Append(with);
            held.Add(text[start..end]);
            at = end;
        }
        output.Append(text, at, part.End - at);
        return new Cleaned(output.ToString(), held);
    }

    /// <summary>写了结尾。没写的一直藏到文末。</summary>
    private static bool IsShut(string text, Span block)
    {
        var words = text.AsSpan(block.Start, block.Length).TrimEnd();
        var last = words[(words.LastIndexOf('\n') + 1)..].TrimStart(" \t>");
        return last.Length < words.Length && (last.StartsWith("```") || last.StartsWith("~~~"));
    }

    /// <summary>一样一样接起来。</summary>
    public static Cleaned Join(string between, IEnumerable<Cleaned> all)
    {
        var list = all.ToList();
        // 中间隔着的也要清洗，外面传什么进来都一样。
        return new Cleaned(string.Join(Of(between).Text, list.Select(one => one.Text)), [.. list.SelectMany(one => one.Held)]);
    }

    public static Cleaned operator +(Cleaned one, Cleaned other) => new(one.Text + other.Text, [.. one.Held, .. other.Held]);

    /// <summary>只留前面 <paramref name="length"/> 个。</summary>
    internal Cleaned Head(int length)
    {
        if (length >= Text.Length) return this;
        if (length > 0 && char.IsHighSurrogate(Text[length - 1])) length--;
        var kept = Text[..length];
        return new Cleaned(kept, [.. Held.Take(kept.Split([Account, Key], StringSplitOptions.None).Length - 1)]);
    }

    /// <summary>模型给回来的字里，没发出去的那几处换回原样。对不上号就是空的：不能拿一句“没有发送”去换掉真的密钥。</summary>
    public string? Restore(string text)
    {
        if (Held.Count == 0) return text;
        var (output, at, next) = (new StringBuilder(), 0, 0);
        foreach (var match in Mark().EnumerateMatches(text))
        {
            if (next == Held.Count) return null;
            output.Append(text, at, match.Index - at).Append(Held[next++]);
            at = match.Index + match.Length;
        }
        return next == Held.Count ? output.Append(text, at, text.Length - at).ToString() : null;
    }

    /// <summary>工具的参数带给另一家之前，里面每一串字都洗一遍。</summary>
    internal static JsonNode? Of(JsonNode? node) => node switch
    {
        JsonObject table => new JsonObject(table.Select(it => KeyValuePair.Create(it.Key, Of(it.Value)))),
        JsonArray list => new JsonArray([.. list.Select(Of)]),
        JsonValue value when value.TryGetValue(out string? text) => Of(text).Text,
        _ => node?.DeepClone(),
    };

    public override string ToString() => Text;

    // 什么算密钥。宁可多藏一处，也别漏一处；可是网址、编号、提交号天天要写，不能动。

    private static readonly Regex[] Rules = [Private(), Known(), Named(), Spoken(), InAddress(), Random()];

    [GeneratedRegex("［(?:这里有一段账号信息|像是密钥)，没有发送］")]
    private static partial Regex Mark();

    /// <summary>私钥整段，没写结尾的到末尾。</summary>
    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----|\z)")]
    private static partial Regex Private();

    /// <summary>看开头就认得的几种。</summary>
    [GeneratedRegex("""
        (?<![A-Za-z0-9_])(?:
          sk-[A-Za-z0-9_-]{16,} | (?:sk|rk|pk)_(?:live|test)_[A-Za-z0-9]{16,} | gh[opusr]_[A-Za-z0-9]{20,} | github_pat_[A-Za-z0-9_]{20,} | glpat-[A-Za-z0-9_-]{16,}
          | (?:AKIA|ASIA)[A-Z0-9]{16} | xox[a-z]-[A-Za-z0-9-]{10,} | AIza[A-Za-z0-9_-]{30,} | ya29\.[A-Za-z0-9_-]{20,} | gsk_[A-Za-z0-9]{20,} | xai-[A-Za-z0-9]{20,} | nvapi-[A-Za-z0-9_-]{20,}
          | hf_[A-Za-z0-9]{20,} | npm_[A-Za-z0-9]{30,} | tskey-[A-Za-z0-9-]{16,} | LTAI[A-Za-z0-9]{12,} | AKID[A-Za-z0-9]{16,} | SG\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}
          | eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}
        )
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Known();

    /// <summary>“密码：”后面写着的。引号里的只算引号里的，没有引号的到这一行末尾；后面是中文的是在说话，不是密码。</summary>
    [GeneratedRegex("""
        (?<=(?:(?<![A-Za-z])(?:password|passwd|passphrase|passcode|pwd|api[ _-]?key|secret[ _-]?key|client[ _-]?secret|access[ _-]?key|access[ _-]?token|auth[ _-]?token|private[ _-]?key)|密码|口令|密钥|秘钥|令牌|授权码)
        ["'`*]{0,3}[ \t]*[:：=＝][ \t]*)
        (?: "[^"\r\n]+" | '[^'\r\n]+' | “[^”\r\n]+” | `[^`\r\n]+` | [\x21-\x7e](?:[^\r\n]*[^\s])? )
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    /// <summary>“密码是 abc12345”：带数字的一串才算，不然“密码是 Markdown 写的”也没了。</summary>
    [GeneratedRegex(@"(?<=(?:密码|口令|密钥|令牌|授权码)(?:是|为)[ \t]*)(?=[\x21-\x7e]*\d)[\x21-\x7e]{4,}")]
    private static partial Regex Spoken();

    /// <summary>网址里带的密码。</summary>
    [GeneratedRegex(@"(?<=://[^\s/:@]*:)[^\s/@［］]+(?=@)")]
    private static partial Regex InAddress();

    /// <summary>大写、小写、数字混着的一长串。网址、路径里的不算，全是十六进制的是提交号、编号。</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_/+=.:%?&#-])(?=[A-Za-z0-9_+/=-]*[A-Z])(?=[A-Za-z0-9_+/=-]*[a-z])(?=(?:[A-Za-z_+/=-]*\d){4})(?![0-9a-fA-F-]+(?![A-Za-z0-9_+/=-]))[A-Za-z0-9_+=-]{32,}(?![A-Za-z0-9_/.])")]
    private static partial Regex Random();
}
