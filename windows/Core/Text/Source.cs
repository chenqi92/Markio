using System.Buffers;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>源码视图里打字的规矩：括号引号成对、回车接缩进、一格有多宽。</summary>
internal sealed class Source
{
    /// <summary>左右各是什么，隔一个是一对。</summary>
    private const string Brackets = "()[]{}（）「」『』【】《》〈〉“”‘’";
    private const string Quotes = "\"'`";

    /// <summary>Markdown 里选中后也能包起来的记号。</summary>
    private const string Marks = "*_~=$";

    /// <summary>后面是这些的，照样补上另一半。</summary>
    private static readonly SearchValues<char> Stops = SearchValues.Create(")]}）」』】》〉”’\"'`,;.:!?，。；：！？、");

    /// <summary>配不配得上只看这一行，再长也只看前后这么多字。</summary>
    private const int Near = 2000;

    /// <summary>看一格有多宽，从上面第几行看起。</summary>
    private const int Rows = 50;

    private readonly string? language;

    /// <param name="language">文件的扩展名或者语言的名字。</param>
    public Source(string? language) => this.language = language?.ToLowerInvariant();

    public bool IsMarkdown => language is "markdown" or "md";

    /// <summary>加注释前后写什么。没有单行写法的包起来，<c>Close</c> 不是空的；不认识的语言没有。</summary>
    public (string Open, string Close)? Comment
    {
        get
        {
            if (IsMarkdown) return ("<!--", "-->");
            if (language is null || CodeLanguage.Named(language) is not { } rules) return null;
            // 和 scss 是同一套颜色，可是只认包起来的写法。
            return language != "css" && rules.Line is [var sign, ..] ? (sign, "") : rules.Block;
        }
    }

    // 成对

    private static char? CloseOf(char open) => Brackets.IndexOf(open) is >= 0 and var at && at % 2 == 0 ? Brackets[at + 1] : null;

    private static char? OpenOf(char close) => Brackets.IndexOf(close) is >= 0 and var at && at % 2 == 1 ? Brackets[at - 1] : null;

    /// <summary>打了几个字。只有单个的括号和引号特别，别的照原样。</summary>
    public Carets.Swap Type(string words, Carets.Caret caret, Units text)
    {
        var (range, at) = (caret.Range, caret.Range.Start);
        var plain = new Carets.Swap(range, words);
        if (words.Length != 1) return plain;
        var sign = words[0];
        var isQuote = Quotes.Contains(sign);
        if (!range.IsEmpty)
        {
            if ((CloseOf(sign) ?? (isQuote || IsMarkdown && Marks.Contains(sign) ? sign : null)) is not { } end) return plain;
            // 包起来以后还选着，光标在原来那一头。
            return new Carets.Swap(range, $"{sign}{text.Text(range)}{end}", caret.Anchor - at + 1, caret.Head - at + 1);
        }
        var (next, over) = (text[at], new Carets.Swap(Span.At(at), "", 1, 1));
        if (isQuote)
        {
            // 正在引号里面，再打一个就是出去。
            if (next == sign && IsInside(sign, at, text)) return over;
            var isAlone = at > 0 && !IsNewline(text[at - 1]) && (text[at - 1] == sign || text[at - 1] == '\\' || Letter.IsWordy(text.CodeBefore(at)));
            return isAlone || !HasRoom(at, text) ? plain : new Carets.Swap(range, $"{sign}{sign}", 1, 1);
        }
        if (CloseOf(sign) is { } close)
        {
            var (opens, closes) = Loose(sign, close, at, text);
            return closes > opens || !HasRoom(at, text) ? plain : new Carets.Swap(range, $"{sign}{close}", 1, 1);
        }
        if (next == sign && OpenOf(sign) is { } open)
        {
            var (opens, closes) = Loose(open, sign, at, text);
            return closes >= opens ? over : plain;
        }
        return plain;
    }

    /// <summary>光标正在空的一对中间。</summary>
    public static bool IsPair(int at, Units text)
    {
        if (at <= 0 || at >= text.Count) return false;
        var (open, close) = (text[at - 1], text[at]);
        return Quotes.Contains(open) ? open == close && IsInside(open, at, text) : CloseOf(open) == close;
    }

    /// <summary>这一行里 <paramref name="at"/> 附近的一段。</summary>
    private static Span Around(int at, Units text)
    {
        var from = Math.Max(0, at - Near);
        return new Span(from + text.Slice(from, at).LastIndexOfAny('\n', '\r') + 1, Math.Min(text.LineEnd(at), at + Near));
    }

    /// <summary>前面有单数个，就是在里面。</summary>
    private static bool IsInside(char quote, int at, Units text) => text.Slice(Around(at, text).Start, at).Count(quote) % 2 == 1;

    /// <summary>光标前面有几个没收尾的，后面有几个多出来的收尾。</summary>
    private static (int Opens, int Closes) Loose(char open, char close, int at, Units text)
    {
        var (opens, depth, closes, around) = (0, 0, 0, Around(at, text));
        foreach (var unit in text.Slice(around.Start, at))
        {
            if (unit == open) opens++;
            else if (unit == close && opens > 0) opens--;
        }
        foreach (var unit in text.Slice(at, around.End))
        {
            if (unit == open) depth++;
            else if (unit == close && depth > 0) depth--;
            else if (unit == close) closes++;
        }
        return (opens, closes);
    }

    /// <summary>后面紧跟着字的，多半是想从这里括起来，不补。</summary>
    private static bool HasRoom(int at, Units text) => at == text.Count || IsSpace(text[at]) || Stops.Contains(text[at]);

    // 回车

    public Carets.Swap Enter(Span range, Units text, string newline)
    {
        var (at, start) = (range.Start, text.LineStart(range.Start));
        var indent = text.Text(start, text.SkipBlanks(start, at));
        var plain = new Carets.Swap(range, newline + indent);
        // Markdown 里多缩进几格就成了代码。
        if (IsMarkdown) return plain;
        var last = at;
        while (last > start && IsBlank(text[last - 1])) last--;
        if (last == start || text[last - 1] is not ('(' or '[' or '{') || CloseOf(text[last - 1]) is not { } close) return plain;
        var deeper = newline + indent + Unit(at, text);
        return text[range.End] == close ? new Carets.Swap(range, deeper + newline + indent, deeper.Length, deeper.Length) : new Carets.Swap(range, deeper);
    }

    /// <summary>一格缩进怎么写：看附近的行，用制表符的就是制表符，不然看上下两行最少差几格。</summary>
    public static string Unit(int near, Units text)
    {
        var line = text.LineStart(near);
        for (var row = 0; row < Rows && line > 0; row++) line = text.LineStart(text.Before(line));
        // 一篇的第一行和顶着头写的比，从中间看起的没有上一行。
        var (last, least, next) = (line == 0 ? 0 : (int?)null, int.MaxValue, (int?)line);
        for (var row = 0; row < Rows * 2 && next is { } start; row++)
        {
            var end = text.LineEnd(start);
            var inner = text.SkipBlanks(start, end);
            if (text.Find('\t', start, inner) >= 0) return "\t";
            if (inner < end)
            {
                // 差一格的多半是为了对齐。
                if (last is { } before && Math.Abs(inner - start - before) > 1) least = Math.Min(least, Math.Abs(inner - start - before));
                last = inner - start;
            }
            next = text.LineAfter(end);
        }
        return new string(' ', least <= 8 ? least : Units.Tab);
    }
}
