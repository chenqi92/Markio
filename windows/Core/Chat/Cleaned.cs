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

    /// <summary>换掉的一处。</summary>
    /// <param name="At">占位的字在 <see cref="Text"/> 里从哪里起。</param>
    /// <param name="Words">原样。只在内存里，结果要换回原文时用；空的是手上没有。</param>
    private readonly record struct Hold(int At, string Mark, string? Words, bool IsAccount);

    private readonly IReadOnlyList<Hold> held;

    public string Text { get; }

    /// <summary>换掉了几处。</summary>
    public int Count => held.Count;

    /// <summary>除了占位的字什么都没有，不值得发。</summary>
    public bool IsBare => Mark().Replace(Text, "").AsSpan().IsWhiteSpace();

    private Cleaned(string text, IReadOnlyList<Hold> held) => (Text, this.held) = (text, held);

    public static Cleaned Of(string text) => Of(text, new Span(0, text.Length));

    /// <summary>只要其中一段。什么不能发照整篇来看：从块的中间、“密码：”的后面选起，单看那一段是看不出来的。</summary>
    public static Cleaned Of(string text, Span part) => Of(text, part, Holes.In(text));

    /// <param name="holes">整篇认过一遍的，取好几段的时候不用一遍一遍认。</param>
    internal static Cleaned Of(string text, Span part, IReadOnlyList<Hole> holes)
    {
        var (output, held, at) = (new StringBuilder(), new List<Hold>(), part.Start);
        for (var next = Holes.Near(holes, part); next >= 0 && next < holes.Count && holes[next].Range.Start < part.End; next++)
        {
            var (range, isAccount) = holes[next];
            var (start, end, mark) = (Math.Max(range.Start, part.Start), Math.Min(range.End, part.End), isAccount ? Account : Key);
            output.Append(text, at, start - at);
            held.Add(new Hold(output.Length, mark, text[start..end], isAccount));
            output.Append(mark);
            at = end;
        }
        if (held.Count == 0) return new Cleaned(part.Length == text.Length ? text : text[part.Start..part.End], []);
        return new Cleaned(output.Append(text, at, part.End - at).ToString(), held);
    }

    /// <summary>索引里的一段。和原文不一样的另外存着照整篇洗过的那一份，只发它；原样没有存，只说得出几处。</summary>
    internal static Cleaned Stored(string text, string? sent)
    {
        if (sent is null) return Of(text);
        var clean = Of(sent).Text;
        return new Cleaned(clean, [.. Mark().Matches(clean).Select(match => new Hold(match.Index, match.Value, null, IsAccount(match.Value)))]);
    }

    /// <summary>一样一样接起来。</summary>
    public static Cleaned Join(string between, IEnumerable<Cleaned> all)
    {
        // 中间隔着的也要清洗，外面传什么进来都一样。
        var (output, held, wall) = (new StringBuilder(), new List<Hold>(), Of(between).Text);
        foreach (var (at, one) in all.Index())
        {
            if (at > 0) output.Append(wall);
            held.AddRange(one.Shifted(output.Length));
            output.Append(one.Text);
        }
        return new Cleaned(output.ToString(), held);
    }

    public static Cleaned operator +(Cleaned one, Cleaned other) => new(one.Text + other.Text, [.. one.held, .. other.Shifted(one.Text.Length)]);

    private IEnumerable<Hold> Shifted(int by) => held.Select(one => one with { At = one.At + by });

    /// <summary>只留前面 <paramref name="length"/> 个。占位的字不从中间切开。</summary>
    internal Cleaned Head(int length)
    {
        if (length >= Text.Length) return this;
        List<Hold> kept = [.. held.TakeWhile(one => one.At + one.Mark.Length <= length)];
        if (kept.Count < held.Count) length = Math.Min(length, held[kept.Count].At);
        if (length > 0 && char.IsHighSurrogate(Text[length - 1])) length--;
        return new Cleaned(Text[..length], kept);
    }

    /// <summary>从 <paramref name="from"/> 起只留后面的。</summary>
    internal Cleaned Tail(int from)
    {
        if (from <= 0) return this;
        List<Hold> kept = [.. held.SkipWhile(one => one.At < from)];
        if (kept.Count < held.Count && held[^(kept.Count + 1)] is var cut) from = Math.Max(from, cut.At + cut.Mark.Length);
        if (from < Text.Length && char.IsLowSurrogate(Text[from])) from++;
        return new Cleaned(Text[from..], [.. kept.Select(one => one with { At = one.At - from })]);
    }

    // 换回原样

    /// <summary>换掉不止一处的编上号，模型调换了先后也认得出谁是谁。要放回笔记里的才用。</summary>
    internal Cleaned Numbered()
    {
        if (held.Count < 2) return this;
        var (output, marked, at) = (new StringBuilder(), new List<Hold>(), 0);
        foreach (var (index, one) in held.Index())
        {
            var mark = one.Mark.Insert(one.Mark.IndexOf('，'), $" {index + 1}");
            output.Append(Text, at, one.At - at);
            marked.Add(one with { At = output.Length, Mark = mark });
            output.Append(mark);
            at = one.At + one.Mark.Length;
        }
        return new Cleaned(output.Append(Text, at, Text.Length - at).ToString(), marked);
    }

    /// <summary>
    /// 模型给回来的字里，没发出去的那几处照编号换回原样。编号重了、种类不对、多出来的，都是空的：不能拿一句“没有发送”去换掉真的密钥。
    /// </summary>
    /// <param name="isWhole">一处都不能少，要拿去换掉原文的。</param>
    /// <param name="spare">最前面几处是人在要求里写的，不在原文里，少了不要紧。</param>
    public string? Restore(string text, bool isWhole = true, int spare = 0)
    {
        // 原文里本来就写着这几个字的，不是我们换上去的。
        if (held.Count == 0) return Mark().IsMatch(text) && !Mark().IsMatch(Text) ? null : text;
        var (output, seen, at) = (new StringBuilder(), new HashSet<int>(), 0);
        foreach (var match in Mark().Matches(text).AsEnumerable())
        {
            // 只有一处的不写编号，写了 1 也认。
            var number = int.TryParse(match.Groups[1].ValueSpan, out var own) ? own : held.Count == 1 ? 1 : 0;
            if (number < 1 || number > held.Count || held[number - 1] is not { Words: { } words } one || one.IsAccount != IsAccount(match.Value) || !seen.Add(number)) return null;
            output.Append(text, at, match.Index - at).Append(words);
            at = match.Index + match.Length;
        }
        return isWhole && seen.Count(number => number > spare) < held.Count - spare ? null : output.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>里面有占位的字。写进笔记就把原来的弄没了。</summary>
    internal static bool HasMarks(string text) => Mark().IsMatch(text);

    private static bool IsAccount(string mark) => mark.StartsWith(Account.AsSpan(0, 3), StringComparison.Ordinal);

    [GeneratedRegex("［(?:这里有一段账号信息|像是密钥)[ \u3000]*([0-9]{0,6})，没有发送］")]
    private static partial Regex Mark();

    /// <summary>工具的参数带给另一家之前，里面每一串字都洗一遍。</summary>
    internal static JsonNode? Of(JsonNode? node) => node switch
    {
        JsonObject table => new JsonObject(table.Select(it => KeyValuePair.Create(it.Key, Of(it.Value)))),
        JsonArray list => new JsonArray([.. list.Select(Of)]),
        JsonValue value when value.TryGetValue(out string? text) => Of(text).Text,
        _ => node?.DeepClone(),
    };

    public override string ToString() => Text;
}
