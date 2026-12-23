using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>一篇读出来以后，目录和索引要用的东西。账号块不在里面。</summary>
internal sealed class Reading
{
    public sealed record Mention(string Target, string? Label, Span Range);

    public sealed record Chore(string Text, int Mark);

    /// <summary>再大的只有名字，不进搜索。</summary>
    private const int MostBytes = 8 << 20;

    private const int OpeningLength = 160;

    public string Hash { get; }
    public string? Title { get; }
    public string Excerpt { get; } = "";
    public int Words { get; }
    public IReadOnlyList<string> Aliases { get; } = [];
    public List<Block> Blocks { get; } = [];
    public List<Mention> Links { get; } = [];
    public List<string> Tags { get; } = [];
    public List<Chore> Todos { get; } = [];

    /// <summary>不是文字的、太大的，只记下是哪一版。</summary>
    public Reading(byte[] data)
    {
        Hash = Digest.Version(data);
        if (data.Length > MostBytes || TryDecode(data) is not { Text: var text }) return;
        var about = Analysis.Analyze(text);
        Title = about.Title is { } title && !Text.Words.IsWhite(title) ? title : null;
        Words = Count(text);
        Aliases = about.Front?.Aliases() ?? [];
        foreach (var block in about.Blocks)
        {
            if (block.Kind != BlockKind.Credential && block.Text.Length > 0) Blocks.Add(block);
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
}
