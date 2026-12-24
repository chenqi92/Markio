using System.Text.RegularExpressions;
using Markio.Text;

namespace Markio.Chat;

/// <summary>不能发出去的一处。</summary>
/// <param name="IsAccount">账号块里的。别的是像密钥的。</param>
internal readonly record struct Hole(Span Range, bool IsAccount = false);

/// <summary>整篇里哪几处不能发：账号块、像密钥的字、表格里密码那一列。什么算密钥照 <c>ai/secrets.json</c>，几端同一张表。</summary>
internal static partial class Holes
{
    private static readonly Lazy<(SecretRule Rule, Regex Shape)[]> rules = new(() => [.. Shared.Secrets.Rules.Select(one => (one, new Regex(one.Pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled)))]);

    /// <summary>从前往后，叠着的并成一处。永远拿整篇来认：单看其中一段，看不出它在私钥中间，也看不见前面的“密码：”。</summary>
    /// <param name="blocks">已经读过一遍的，不用再读。</param>
    public static IReadOnlyList<Hole> In(string text, IReadOnlyList<Block>? blocks = null)
    {
        List<Hole> all = [.. Accounts(text, blocks), .. Columns(text)];
        foreach (var (rule, shape) in rules.Value)
        {
            for (var match = shape.Match(text); match.Success; match = match.NextMatch())
            {
                var it = match.Groups[rule.Hide];
                if (it.Success && !(it.Index + it.Length < text.Length && rule.Stop.Contains(text[it.Index + it.Length])) && IsEnough(it.ValueSpan, rule.Needs)) all.Add(new Hole(new Span(it.Index, it.Index + it.Length)));
            }
        }
        if (all.Count < 2) return all;
        var output = new List<Hole>();
        foreach (var one in all.OrderBy(one => one.Range.Start).ThenByDescending(one => one.Range.End))
        {
            if (output.Count > 0 && output[^1] is var last && one.Range.Start < last.Range.End) output[^1] = new Hole(last.Range with { End = Math.Max(last.Range.End, one.Range.End) }, last.IsAccount || one.IsAccount);
            else output.Add(one);
        }
        return output;
    }

    /// <summary>碰得到这一段的头一处是第几个，没有就是 -1。</summary>
    public static int Near(IReadOnlyList<Hole> all, Span part)
    {
        var (low, high) = (0, all.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (all[middle].Range.End <= part.Start) low = middle + 1;
            else high = middle;
        }
        return low < all.Count && all[low].Range.Start < part.End ? low : -1;
    }

    private static bool IsEnough(ReadOnlySpan<char> words, SecretNeeds? needs)
    {
        if (needs is null) return true;
        var (digit, upper, lower) = (0, 0, 0);
        foreach (var one in words)
        {
            if (char.IsAsciiDigit(one)) digit++;
            else if (char.IsAsciiLetterUpper(one)) upper++;
            else if (char.IsAsciiLetterLower(one)) lower++;
        }
        return digit >= needs.Digit && upper >= needs.Upper && lower >= needs.Lower;
    }

    // 账号块

    private static IEnumerable<Hole> Accounts(string text, IReadOnlyList<Block>? blocks)
    {
        // 没有围栏的不用整篇读一遍。
        if (blocks is null && !text.Contains("```", StringComparison.Ordinal) && !text.Contains("~~~", StringComparison.Ordinal)) return [];
        return (blocks ?? Analysis.Analyze(text).Blocks).Where(block => block.Kind == BlockKind.Credential).Select(block => new Hole(IsShut(text, block.Range) ? block.Range : block.Range with { End = text.Length }, IsAccount: true));
    }

    /// <summary>写了结尾。没写的一直藏到文末。</summary>
    private static bool IsShut(string text, Span block)
    {
        var words = text.AsSpan(block.Start, block.Length).TrimEnd();
        var last = words[(words.LastIndexOf('\n') + 1)..].TrimStart(" \t>");
        return last.Length < words.Length && (last.StartsWith("```") || last.StartsWith("~~~"));
    }

    // 表格

    /// <summary>列名里写着“密码”的那几列。名字和值不在一行，照一行一行认的看不出来。</summary>
    private static List<Hole> Columns(string text)
    {
        var output = new List<Hole>();
        if (!text.Contains('|')) return output;
        var (head, secret, isInside) = ((List<Span>?)null, new List<int>(), false);
        for (var (start, end) = (0, 0); start < text.Length; start = end + 1)
        {
            end = text.IndexOf('\n', start) is >= 0 and var stop ? stop : text.Length;
            var line = text.AsSpan(start, end - start).TrimEnd('\r');
            // 没有竖线的不是表格。
            if (!line.Contains('|')) (head, isInside) = (null, false);
            else if (isInside)
            {
                if (secret.Count == 0) continue;
                var row = Cells(line, start);
                foreach (var at in secret) if (at < row.Count && Seen(text.AsSpan(row[at].Start, row[at].Length)) >= 4) output.Add(new Hole(row[at]));
            }
            else if (head is not null && Divider().IsMatch(line))
            {
                isInside = true;
                secret = [.. head.Index().Where(one => Shared.Secrets.Columns.Any(name => text.AsSpan(one.Item.Start, one.Item.Length).Contains(name, StringComparison.OrdinalIgnoreCase))).Select(one => one.Index)];
            }
            else head = Cells(line, start);
        }
        return output;
    }

    /// <summary>一行照竖线切开，头尾的空白不算。</summary>
    private static List<Span> Cells(ReadOnlySpan<char> line, int from)
    {
        var (output, start) = (new List<Span>(), 0);
        for (var at = 0; at <= line.Length; at++)
        {
            if (at < line.Length && (line[at] != '|' || at > 0 && line[at - 1] == '\\')) continue;
            var (left, right) = (start, at);
            while (left < right && line[left] is ' ' or '\t') left++;
            while (right > left && line[right - 1] is ' ' or '\t') right--;
            output.Add(new Span(from + left, from + right));
            start = at + 1;
        }
        // 最前面那根竖线左边只有空白和引用的记号，不算一格。
        if (line[(output[0].Start - from)..(output[0].End - from)].Trim("> \t").IsEmpty) output.RemoveAt(0);
        return output;
    }

    /// <summary>有几个西文字符。</summary>
    private static int Seen(ReadOnlySpan<char> words)
    {
        var count = 0;
        foreach (var one in words) if (one is >= '!' and <= '~') count++;
        return count;
    }

    [GeneratedRegex(@"^[ \t>]*\|?[ \t]*:?-+:?[ \t]*(?:\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$")]
    private static partial Regex Divider();
}
