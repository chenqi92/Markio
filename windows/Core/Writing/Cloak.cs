using System.Text;
using Markio.Text;

namespace Markio.Writing;

public sealed partial class Editor
{
    /// <summary>这一行在账号块里，不念给屏幕阅读器。</summary>
    public bool IsSecret(int line) => !Draft.IsPlain && line < Draft.Lines.Count && Draft.Looks(Draft.Lines.Range(line)) is [{ Kind: PaintKind.Credential }, ..];
}

/// <summary>账号块收着的时候屏幕上看不到，念给屏幕阅读器的也不能有。</summary>
public static class Cloak
{
    /// <summary>念成什么。长短和原来没有关系。</summary>
    public const string Mask = "••••••••";

    /// <summary>收着的账号块在哪几段，从前往后。换行不算在里面。</summary>
    public static IReadOnlyList<Span> In(Sheet sheet)
    {
        var all = new List<Span>();
        foreach (var row in sheet.Rows)
        {
            if (row.Look is not { Block: Block.Credential, IsFolded: true }) continue;
            // 连着的几行念一次就好。
            if (all.Count > 0 && all[^1].End == row.Start) all[^1] = all[^1] with { End = row.End };
            else all.Add(new Span(row.Start, row.End));
        }
        return all;
    }

    /// <summary><paramref name="words"/> 是从第 <paramref name="at"/> 个字起的一段，把落在账号块里的换掉。</summary>
    public static string Cover(string words, int at, IReadOnlyList<Span> secrets)
    {
        var (whole, from) = (new StringBuilder(), 0);
        foreach (var secret in secrets)
        {
            var (start, end) = (Math.Clamp(secret.Start - at, 0, words.Length), Math.Clamp(secret.End - at, 0, words.Length));
            if (start >= end) continue;
            whole.Append(words, from, start - from).Append(Mask);
            // 末尾的换行留着，后面的字还是另一行。
            from = words[end - 1] is '\r' or '\n' ? end - 1 : end;
        }
        return from == 0 ? words : whole.Append(words, from, words.Length - from).ToString();
    }
}
