using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>账号块只给自己看，要给出去的那一份里没有。</summary>
public static class AccountBlocks
{
    /// <summary>去掉账号块，和去掉了几块。没有的原样还回来。</summary>
    public static (string Text, int Count) Strip(string text)
    {
        var cuts = Cuts(Analysis.Analyze(text), text);
        return cuts.Count == 0 ? (text, 0) : (Edits.Apply(cuts, text), cuts.Count);
    }

    internal static List<TextEdit> Cuts(Analysis found, string text) =>
        [.. found.Blocks.Where(block => block.Kind == BlockKind.Credential).Select(block => new TextEdit(WithBlanks(block.Range, text), ""))];

    /// <summary>去掉一块，连同后面空着的几行，不留一大片空白。</summary>
    private static Span WithBlanks(Span range, string text)
    {
        var (end, at) = (range.End, range.End);
        for (; at < text.Length && (IsSpace(text[at]) || text[at] is '\n' or '\r'); at++) if (text[at] is '\n' or '\r') end = at + 1;
        return range with { End = at == text.Length ? at : end };
    }
}
