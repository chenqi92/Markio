using System.Text;
using Markio.Chat;
using Markio.Text;

namespace Markio;

/// <summary>一篇读出来以后，目录和索引要用的东西。账号块不在里面。</summary>
internal sealed class Reading
{
    public sealed record Mention(string Target, string? Label, Span Range);

    public sealed record Chore(string Text, int Mark);

    /// <summary>再大的只有名字，不进搜索。</summary>
    public const int MostBytes = 8 << 20;

    private const int OpeningLength = 160;

    /// <summary>一小节里挨着的几块凑到差不多这么长，当一段拿来回答问题。</summary>
    private const int PartLength = 260;

    /// <summary>能拿来回答问题的一段：从第几块到第几块，在哪一节里。</summary>
    public sealed record Part(int First, int Last, string Section, string Text, Span Range)
    {
        /// <summary>照整篇洗过的，和 <see cref="Text"/> 不一样的才有。要发出去的只用它：私钥中间的一段，单看认不出来。</summary>
        public string? Sent { get; init; }
    }

    public string Hash { get; }
    public string? Title { get; }
    public string Excerpt { get; } = "";
    public int Words { get; }
    public IReadOnlyList<string> Aliases { get; } = [];
    public int? Order { get; }
    public bool IsPinned { get; }
    public DocColor? Color { get; }
    public IReadOnlyDictionary<string, FrontValue> Props { get; } = new Dictionary<string, FrontValue>();
    public List<Block> Blocks { get; } = [];

    /// <summary>有密钥的那几块洗过以后的样子，照 <see cref="Blocks"/> 里的第几块记。</summary>
    public Dictionary<int, string> Sent { get; } = [];
    /// <summary>正文未剥离行内记号时，<c>Block.Text</c> 在 <c>raw[Block.Range]</c> 里的起始偏移。</summary>
    public Dictionary<int, int> Leads { get; } = [];
    public List<Mention> Links { get; } = [];
    public List<string> Tags { get; } = [];
    public List<Chore> Todos { get; } = [];
    public List<Part> Parts { get; } = [];

    /// <summary>不是文字的、太大的，只记下是哪一版。</summary>
    public Reading(byte[] data)
    {
        Hash = Digest.Version(data);
        if (data.Length > MostBytes || TryDecode(data) is not { Text: var text }) return;
        var about = Analysis.Analyze(text);
        Title = about.Title is { } title && !Text.Words.IsWhite(title) ? title : null;
        Words = Count(text);
        Aliases = about.Front?.Aliases() ?? [];
        if (about.Front is { } front)
        {
            var dict = new Dictionary<string, FrontValue>(StringComparer.Ordinal);
            foreach (var field in front.Fields)
            {
                dict.TryAdd(field.Key, field.Value);
            }
            Props = dict;
            Order = ExtractInt(dict.GetValueOrDefault("order"));
            IsPinned = ExtractBool(dict.GetValueOrDefault("pinned"));
            Color = dict.GetValueOrDefault("color") switch
            {
                FrontValue.Text(var c) => DocColorExtensions.ParseTag(c),
                FrontValue.Raw(var c) => DocColorExtensions.ParseTag(c),
                _ => null,
            };
        }
        foreach (var block in about.Blocks)
        {
            if (block.Kind != BlockKind.Credential && block.Text.Length > 0)
            {
                var idx = Blocks.Count;
                Blocks.Add(block);
                if (VerbatimLead(text, block) is { } lead) Leads[idx] = lead;
            }
        }
        foreach (var link in about.Links)
        {
            if (!link.IsExternal && link.Target.Length > 0) Links.Add(new Mention(link.Target, link.Label, link.Range));
        }
        foreach (var tag in about.Tags) Tags.Add(tag.Name);
        foreach (var task in about.Tasks)
        {
            if (!task.IsDone) Todos.Add(new Chore(task.Text, task.Mark.Start));
        }
        Excerpt = Opening();
        var holes = Holes.In(text, about.Blocks);
        if (holes.Count > 0) foreach (var (at, block) in Blocks.Index()) if (Washed(text, block.Range, holes) is { } sent) Sent[at] = sent;
        Cut(about.Headings, range => Washed(text, range, holes));
    }

    /// <summary>原文里的这一段洗过以后去掉标记的字。没有要藏的就是空的。</summary>
    private static string? Washed(string text, Span range, IReadOnlyList<Hole> holes) =>
        Holes.Near(holes, range) < 0 ? null : string.Join('\n', Analysis.Analyze(Cleaned.Of(text, range, holes).Text).Blocks.Where(block => block.Kind != BlockKind.Credential && block.Text.Length > 0).Select(block => block.Text));

    private static int? VerbatimLead(string raw, Block block)
    {
        if (block.Id is not null) return null;
        var (start, end) = (block.Range.Start, block.Range.End);
        if (start < 0 || end > raw.Length || end < start) return null;
        var lead = (end - start) - block.Text.Length;
        if (lead < 0) return null;
        for (var i = start; i < start + lead; i++)
        {
            if (!IsBlockPrefixChar(raw[i])) return null;
        }
        return raw.AsSpan(start + lead, block.Text.Length).SequenceEqual(block.Text.AsSpan()) ? lead : null;
    }

    private static bool IsBlockPrefixChar(char ch) => ch switch
    {
        ' ' or '\t' or '#' or '-' or '*' or '+' or '>' or '.' or ')' or '[' or ']' or 'x' or 'X' => true,
        >= '0' and <= '9' => true,
        _ => false,
    };

    /// <summary>原文里的这一段发出去是什么字。没有要藏的就是空的。</summary>
    public static string? Washed(string text, Span range) => Washed(text, range, Holes.In(text));

    /// <summary>切成能拿来回答的段落。标题自己不算一段，写在它底下那几段的“哪一节”里。</summary>
    /// <param name="wash">原文里的一段洗过以后的样子。</param>
    private void Cut(IReadOnlyList<Heading> headings, Func<Span, string?> wash)
    {
        var (first, last, size, section) = (-1, -1, 0, (int?)null);
        for (var at = 0; at < Blocks.Count; at++)
        {
            var block = Blocks[at];
            if (IsLone(block)) continue;
            if (first >= 0 && (block.Section != section || size + block.Text.Length > PartLength)) Flush();
            if (first < 0) (first, section, size) = (at, block.Section, 0);
            (last, size) = (at, size + block.Text.Length);
        }
        if (first >= 0) Flush();

        void Flush()
        {
            var name = section is { } own && own < headings.Count ? headings[own].Text.Trim() : "";
            var inside = Blocks[first..(last + 1)].Where(block => !IsLone(block)).ToList();
            var range = new Span(inside[0].Range.Start, inside.Max(block => block.Range.End));
            Parts.Add(new Part(first, last, name == Title ? "" : name, string.Join('\n', inside.Select(block => block.Text)), range) { Sent = wash(range) });
            first = -1;
        }
    }

    /// <summary>标题、图表不和别的凑成一段。只问一个字的，单独一块也拿来回答。</summary>
    private static bool IsLone(Block block) => block.Kind is BlockKind.Heading or BlockKind.Diagram;

    /// <summary>能拿来回答的一块一块，字是洗过的。段落就是这样一块块凑起来的。</summary>
    public static IReadOnlyList<(Span Range, int? Section, string Text, bool IsLone)> Pieces(string text)
    {
        var blocks = Analysis.Analyze(text).Blocks;
        var holes = Holes.In(text, blocks);
        return [.. blocks.Where(block => block.Kind != BlockKind.Credential && block.Text.Length > 0).Select(block => (block.Range, block.Section, Washed(text, block.Range, holes) is { Length: > 0 } sent ? sent : block.Text, IsLone(block)))];
    }

    /// <summary>去掉空白的字数。</summary>
    private static int Count(string text)
    {
        var count = 0;
        for (var at = 0; at < text.Length; at = Graphemes.Next(text, at))
        {
            if (!char.IsWhiteSpace(text[at])) count++;
        }
        return count;
    }

    /// <summary>不是文字、认不出编码的就是空的。</summary>
    public static DecodedText? TryDecode(byte[] data)
    {
        try
        {
            return TextCodec.Decode(data);
        }
        catch (CodecException)
        {
            return null;
        }
    }

    /// <summary>没起名字时拿什么当名字：标题，没有就是第一行的头一句。</summary>
    public static string? Opener(string text)
    {
        const string Stops = "。！？!?；;";
        var about = Analysis.Analyze(text);
        if (!string.IsNullOrWhiteSpace(about.Title)) return about.Title;
        if (about.Blocks.FirstOrDefault(it => IsShown(it.Kind) && !string.IsNullOrWhiteSpace(it.Text)) is not { } block) return null;
        // 块里的换行已经并掉了，回到原文只取第一行。
        var line = text[block.Range.Start..block.Range.End].Split('\n', '\r').First(it => !string.IsNullOrWhiteSpace(it));
        var words = Analysis.Analyze(line).Blocks.FirstOrDefault()?.Text is { Length: > 0 } plain ? plain : block.Text;
        return string.Concat(Graphemes.Split(string.Concat(words.SkipWhile(it => char.IsWhiteSpace(it) || Stops.Contains(it)).TakeWhile(it => !Stops.Contains(it)))).Take(30));
    }

    private static bool IsShown(BlockKind kind) => kind is BlockKind.Paragraph or BlockKind.ListItem or BlockKind.Quote or BlockKind.Callout;

    /// <summary>正文的开头。标题在列表上已经有了，代码和表格当摘要看不懂。</summary>
    private string Opening()
    {
        var (output, count) = (new StringBuilder(), 0);
        foreach (var block in Blocks)
        {
            if (!IsShown(block.Kind)) continue;
            var text = string.Join(' ', Text.Words.SplitWhite(block.Text));
            if (text.Length == 0) continue;
            if (output.Length > 0) text = " " + text;
            foreach (var letter in Graphemes.Split(text))
            {
                output.Append(letter);
                if (++count >= OpeningLength) return output.ToString();
            }
        }
        return output.ToString();
    }

    private static int? ExtractInt(FrontValue? value) => value switch
    {
        FrontValue.Number(var n) => (int)Math.Round(n),
        FrontValue.Text(var s) when int.TryParse(s.Trim(), out var parsed) => parsed,
        FrontValue.Raw(var s) when int.TryParse(s.Trim(), out var parsed) => parsed,
        _ => null,
    };

    private static bool ExtractBool(FrontValue? value) => value switch
    {
        FrontValue.Bool(var b) => b,
        FrontValue.Text(var s) => s.Trim().ToLowerInvariant() is "true" or "是" or "yes" or "1",
        FrontValue.Raw(var s) => s.Trim().ToLowerInvariant() is "true" or "是" or "yes" or "1",
        _ => false,
    };
}
