using System.Text;
using Markio.Text;

namespace Markio.Chat;

/// <summary>找到的能不能当答案。中间那一档是可能有关，摆出来让人自己看。</summary>
public enum Match { Nothing, Maybe, Clear }

/// <summary>
/// 一句问话：拆成能比较的小块，从一段里引出最相关的一两句。和服务端、别的几端是同一套，见 <c>ai/cases/find.json</c>。
/// </summary>
/// <remarks>汉字取相邻两个字，西文取整个词，数字连同它的单位，“15 分钟”和“15 篇”不是一回事。</remarks>
internal static class Question
{
    /// <summary>只说明这是一句问话，不说明问的是什么。先长后短，去掉时才不会剩半截。</summary>
    private static readonly string[] Asking =
    [
        "能不能够", "可不可以", "请问一下", "什么时候", "是不是", "能不能", "会不会", "有没有", "要不要", "为什么", "怎么样", "怎么办", "请问", "你好", "您好", "怎么", "如何",
        "哪一个", "哪个", "哪些", "怎样", "可以", "可否", "能否", "是否", "为何", "什么", "哪里", "哪儿", "多久", "多少", "谢谢", "麻烦", "一下", "这个", "那个", "我想", "想要", "想问",
        "how do i", "how to", "can i", "is there", "does it", "please",
    ];

    /// <summary>到处都有的虚字，带着它的两字组没有意义。</summary>
    private const string Hollow = "的了是在和与就都也还又很把被让给到吗呢吧啊呀么之其而且或但则因所以于这那我你他她它们个会能要有没不";

    /// <summary>带着虚字、却有实在意思的词。没有它们，“会议”“功能”一个都找不到。</summary>
    internal static readonly HashSet<string> Solid =
    [
        .. """
        会议 开会 例会 周会 晨会 早会 晚会 年会 大会 聚会 会员 会计 会话 会诊 社会 协会 机会 约会 体会 领会
        能力 功能 性能 智能 技能 节能 能源 能量 职能 产能 要求 要点 要素 重要 主要 摘要 纪要 提要 有限 有效
        所有 拥有 有关 有氧 持有 个人 个性 个税 都市 成都 首都 在线 存在 所在 和平 总和 饱和 到期 到达 报到
        签到 到账 还款 归还 还原 还贷 供给 给水 补给 不同 不足 不锈 不良 是非 因素 原因 基因 被子 被告 棉被
        让步 转让 就业 成就 就诊 目的 的士 了解 没收 沉没 规则 原则 把手 把关 所得 场所 厕所
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
    ];

    /// <summary>英文里的虚词。</summary>
    private static readonly HashSet<string> Little =
    [
        "a", "an", "the", "to", "of", "in", "on", "is", "are", "be", "it", "i", "my", "do", "and", "or", "for", "with", "can", "how", "what", "why", "when", "where", "this", "that",
    ];

    /// <summary>像不像一句问话。搜索框里打的多半是词，像的才去找能回答的段落。</summary>
    public static bool Is(string words)
    {
        var text = words.Trim();
        if (text.Length < 4 || text.Contains('\n')) return false;
        if (text[^1] is '?' or '？' or '吗' or '呢') return true;
        var plain = Folded(text);
        return Asking.Take(Array.IndexOf(Asking, "多少") + 1).Any(it => it is not ("你好" or "您好" or "可以") && plain.Contains(it, StringComparison.Ordinal))
            || plain.Contains('谁') || plain.Contains('几', StringComparison.Ordinal) && plain.Length > 5
            || new[] { "how ", "what ", "why ", "when ", "where ", "who ", "which ", "can i ", "does ", "is there " }.Any(it => plain.StartsWith(it, StringComparison.Ordinal));
    }

    public static Match Judge(IEnumerable<double> covers) => covers.DefaultIfEmpty(0).Max() switch { >= 0.45 => Match.Clear, >= 0.2 => Match.Maybe, _ => Match.Nothing };

    /// <summary>有哪些小块，排好序、不重复。</summary>
    public static List<string> Terms(string text)
    {
        var sorted = Bits(text).ToList();
        sorted.Sort(string.CompareOrdinal);
        return sorted;
    }

    /// <summary>同 <see cref="Terms"/>，不排序。建索引时用不着顺序。</summary>
    public static HashSet<string> Bits(string text)
    {
        var plain = Folded(text);
        foreach (var word in Asking) plain = plain.Replace(word, " ", StringComparison.Ordinal);
        return [.. Split([.. plain.EnumerateRunes()]).Select(term => term.Word)];
    }

    /// <summary>一个小块，和它在第几个字到第几个字。</summary>
    private readonly record struct Term(string Word, int From, int To);

    private enum Kind { Other, Han, Letter, Digit }

    private static Kind KindOf(Rune rune) => rune.Value switch
    {
        >= '0' and <= '9' => Kind.Digit,
        >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF or >= 0x3040 and <= 0x30FF or >= 0xAC00 and <= 0xD7AF => Kind.Han,
        _ => Rune.IsLetter(rune) || Rune.IsNumber(rune) ? Kind.Letter : Kind.Other,
    };

    /// <summary>全角变半角，大写变小写。一个字还是一个字，位置对得回原文。</summary>
    private static Rune Fold(Rune rune) => Rune.ToLowerInvariant(rune.Value switch
    {
        >= 0xFF01 and <= 0xFF5E => new Rune(rune.Value - 0xFEE0),
        0x3000 => new Rune(' '),
        _ => rune,
    });

    /// <summary>建索引时每一篇都要过，一万篇就是几千万个字，不为每个字开一个字符串。</summary>
    private static string Folded(string text)
    {
        var output = new StringBuilder(text.Length);
        Span<char> two = stackalloc char[2];
        foreach (var rune in text.EnumerateRunes()) output.Append(two[..Fold(rune).EncodeToUtf16(two)]);
        return output.ToString();
    }

    private static string Text(ReadOnlySpan<Rune> runes)
    {
        Span<char> text = runes.Length <= 64 ? stackalloc char[128] : new char[runes.Length * 2];
        var length = 0;
        foreach (var rune in runes) length += rune.EncodeToUtf16(text[length..]);
        return new string(text[..length]);
    }

    private static bool IsHollow(Rune rune) => rune.IsBmp && Hollow.Contains((char)rune.Value);

    private static List<Term> Split(Rune[] all)
    {
        var output = new List<Term>();
        for (var at = 0; at < all.Length;)
        {
            var (kind, end) = (KindOf(all[at]), at + 1);
            while (end < all.Length && (KindOf(all[end]) == kind || Joins(all, end, kind))) end++;
            switch (kind)
            {
                case Kind.Han:
                    for (var one = at; one + 1 < end; one++)
                    {
                        var pair = Text(all.AsSpan(one, 2));
                        if (Solid.Contains(pair) || !IsHollow(all[one]) && !IsHollow(all[one + 1])) output.Add(new Term(pair, one, one + 2));
                    }
                    if (end - at == 1 && !IsHollow(all[at])) output.Add(new Term(all[at].ToString(), at, end));
                    break;
                case Kind.Letter:
                    if (Text(all.AsSpan(at, end - at)) is var word && !Little.Contains(word)) output.Add(new Term(Stem(word), at, end));
                    break;
                case Kind.Digit:
                    output.Add(new Term(Text(all.AsSpan(at, end - at)) + Unit(all.AsSpan(end)), at, end));
                    break;
            }
            at = end;
        }
        return output;
    }

    /// <summary>小数点、版本号里的点，连字符连着的词，算在一起。</summary>
    private static bool Joins(Rune[] all, int at, Kind kind)
    {
        var next = at + 1 < all.Length ? KindOf(all[at + 1]) : Kind.Other;
        return kind switch
        {
            Kind.Digit => all[at].Value is '.' or ',' && next == Kind.Digit,
            Kind.Letter => KindOf(all[at]) == Kind.Digit || all[at].Value == '-' && next == Kind.Letter,
            _ => false,
        };
    }

    /// <summary>数字后面的单位：一两个汉字，或者一个西文词，或者百分号、度。</summary>
    private static string Unit(ReadOnlySpan<Rune> rest)
    {
        if (rest.Length > 0 && rest[0].Value == ' ') rest = rest[1..];
        if (rest.Length == 0) return "";
        switch (KindOf(rest[0]))
        {
            case Kind.Han:
                return rest.Length > 1 && Text(rest[..2]) is "分钟" or "小时" or "个月" ? Text(rest[..2]) : rest[0].ToString();
            case Kind.Letter:
                var end = 1;
                while (end < rest.Length && KindOf(rest[end]) == Kind.Letter) end++;
                return Text(rest[..end]);
            default:
                return rest[0].Value is '%' or '℃' or '°' ? rest[0].ToString() : "";
        }
    }

    /// <summary>英文的单复数、过去式当一个词。只去掉常见的结尾，两边用同一种去法就行，不必是真的词。</summary>
    private static string Stem(string word)
    {
        if (word.Length < 4 || word.AsSpan().ContainsAnyExceptInRange('a', 'z')) return word;
        if (!word.EndsWith("ss", StringComparison.Ordinal) && word.EndsWith('s')) word = word[..^1];
        foreach (var tail in (string[])["ing", "ed"])
        {
            if (!word.EndsWith(tail, StringComparison.Ordinal) || word.Length - tail.Length <= 3) continue;
            word = word[..^tail.Length];
            break;
        }
        return word.Length > 4 && word.EndsWith('e') ? word[..^1] : word;
    }

    // 引出来

    /// <summary>从一段里截出最相关的一两句，标出问到的字。</summary>
    /// <param name="most">最多多少字。</param>
    public static (string Text, List<Span> Marks) Quote(string text, IReadOnlyCollection<string> asked, int most)
    {
        Rune[] all = [.. text.EnumerateRunes()];
        var hits = new bool[all.Length];
        foreach (var term in Split([.. all.Select(Fold)])) if (asked.Contains(term.Word)) hits.AsSpan(term.From, term.To - term.From).Fill(true);
        var (from, to) = Window(all, hits, most);
        var (output, marks) = (new StringBuilder(from > 0 ? "…" : ""), new List<Span>());
        for (var at = from; at < to; at++)
        {
            var start = output.Length;
            output.Append(all[at]);
            if (!hits[at]) continue;
            if (marks.Count > 0 && marks[^1].End == start) marks[^1] = marks[^1] with { End = output.Length };
            else marks.Add(new Span(start, output.Length));
        }
        if (to < all.Length) output.Append('…');
        return (output.ToString(), marks);
    }

    /// <summary>选问到的字最多的一截，头尾落在句子边上。</summary>
    private static (int From, int To) Window(Rune[] all, bool[] hits, int most)
    {
        if (all.Length <= most) return (0, all.Length);
        var starts = new List<int> { 0 };
        for (var at = 0; at + 1 < all.Length; at++) if (EndsSentence(all, at)) starts.Add(at + 1);
        // 数起来不用每次从头：前面一共有几个。
        var sums = new int[all.Length + 1];
        for (var at = 0; at < all.Length; at++) sums[at + 1] = sums[at] + (hits[at] ? 1 : 0);
        int Count(int from, int to) => sums[to] - sums[from];
        // 一样多时取靠后的，问到的字离开头近。
        var (best, highest) = (0, 0);
        foreach (var from in starts) if (Count(from, Math.Min(all.Length, from + most)) is > 0 and var total && total >= highest) (best, highest) = (from, total);
        var end = Math.Min(all.Length, best + most);
        // 截在一句的结尾，一句都放不下才从中间断。
        foreach (var start in starts)
        {
            if (start <= best + most / 3 || start > end || end >= all.Length || Count(best, start) != Count(best, end)) continue;
            end = start;
            break;
        }
        while (best < end && Rune.IsWhiteSpace(all[best])) best++;
        return (best, end);
    }

    private static bool EndsSentence(Rune[] all, int at) =>
        all[at].Value is '。' or '！' or '？' or '；' or '!' or '?' or ';' or '\n' || all[at].Value == '.' && at + 1 < all.Length && Rune.IsWhiteSpace(all[at + 1]);
}
