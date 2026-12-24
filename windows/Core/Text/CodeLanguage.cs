using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>代码里的几个字是什么，界面照主题的五种颜色画。</summary>
public enum CodeInk : byte { Keyword, String, Name, Number, Comment }

/// <summary>带颜色的几个字。</summary>
public readonly record struct InkRun(Span Range, CodeInk Ink);

/// <param name="Spans">引号后面跟着的字能不能跨行。</param>
internal readonly record struct CodeQuote(string Sign, bool Spans = false);

/// <summary>特别的写法另外认。</summary>
internal enum CodeShape : byte { Plain, Markup, Diff, Data }

/// <summary>一门语言怎么认。只分颜色，不求甚解：认不出来的照平常的字画。</summary>
internal sealed partial record CodeLanguage
{
    public string[] Line { get; init; } = [];
    public (string Open, string Close)? Block { get; init; }
    public CodeQuote[] Quotes { get; init; } = [new("\""), new("'")];
    public HashSet<string> Keywords { get; init; } = [];
    public bool IsCaseBlind { get; init; }

    /// <summary>大写开头的当成类型。</summary>
    public bool HasTypes { get; init; } = true;

    /// <summary>名字里还能有哪些字：样式表的横线、Ruby 的问号。</summary>
    public string Extra { get; init; } = "";
    public CodeShape Shape { get; init; }

    /// <summary>从头到尾认一遍，位置从 <paramref name="text"/> 的开头数起。</summary>
    public List<InkRun> Read(string text) => Shape == CodeShape.Diff ? Changes(text) : new Reader(this, text).Read();

    private static bool IsWord(char unit) => char.IsAsciiLetter(unit) || unit is '_' or > '\x7f';

    private bool IsPart(char unit) => IsWord(unit) || Extra.Contains(unit);

    private sealed class Reader(CodeLanguage language, string text)
    {
        private readonly List<InkRun> output = [];
        private int at;

        private char this[int place] => place < text.Length ? text[place] : '\0';

        private bool Has(string sign, int place) => string.CompareOrdinal(text, place, sign, 0, sign.Length) == 0;

        private void Put(int end, CodeInk ink)
        {
            output.Add(new InkRun(new Span(at, end), ink));
            at = end;
        }

        private int LineEnd(int place) => text.AsSpan(place).IndexOfAny('\n', '\r') is >= 0 and var length ? place + length : text.Length;

        private int SkipBlanks(int place)
        {
            while (IsBlank(this[place])) place++;
            return place;
        }

        public List<InkRun> Read()
        {
            // 标记语言里在不在尖括号里面，括号后面第一个字是标签名。
            var (isInside, isTag, isMarkup) = (false, false, language.Shape == CodeShape.Markup);
            while (at < text.Length)
            {
                var unit = text[at];
                if (IsSpace(unit))
                {
                    at++;
                    continue;
                }
                if (language.Block is { } block && Has(block.Open, at))
                {
                    var end = text.IndexOf(block.Close, at + block.Open.Length, StringComparison.Ordinal);
                    Put(end < 0 ? text.Length : end + block.Close.Length, CodeInk.Comment);
                    continue;
                }
                if (IsNote())
                {
                    Put(LineEnd(at), CodeInk.Comment);
                    continue;
                }
                if ((!isMarkup || isInside) && Array.Find(language.Quotes, it => Has(it.Sign, at)) is { Sign: not null } quote)
                {
                    var end = Close(quote);
                    // 冒号前面的是键，不是值。
                    Put(end, language.Shape == CodeShape.Data && this[SkipBlanks(end)] == ':' ? CodeInk.Name : CodeInk.String);
                    continue;
                }
                if (isMarkup)
                {
                    if (unit == '<')
                    {
                        (isInside, isTag) = (true, true);
                        at += this[at + 1] == '/' ? 2 : 1;
                        continue;
                    }
                    if (unit == '>') isInside = false;
                    if (!isInside)
                    {
                        at++;
                        continue;
                    }
                }
                if (IsDigit(unit))
                {
                    var end = at;
                    while (IsDigit(this[end]) || IsWord(this[end]) || this[end] == '.' && IsDigit(this[end + 1])) end++;
                    Put(end, CodeInk.Number);
                }
                else if (language.IsPart(unit))
                {
                    var end = at + 1;
                    while (end < text.Length && (language.IsPart(text[end]) || IsDigit(text[end]))) end++;
                    if (InkOf(text[at..end], end, isTag) is { } ink) Put(end, ink);
                    else at = end;
                    isTag = false;
                }
                else at++;
            }
            return output;
        }

        /// <summary><c>#</c> 开头的注释前面要空着，不然网址、颜色里的也算进去了。</summary>
        private bool IsNote() => Array.Find(language.Line, it => Has(it, at)) is { } sign
            && (at == 0 || (sign.Length > 1 ? text[at - 1] != ':' : IsSpace(text[at - 1])));

        private CodeInk? InkOf(string word, int end, bool isTag)
        {
            if (language.Shape == CodeShape.Markup) return isTag ? CodeInk.Keyword : CodeInk.Name;
            if (language.Keywords.Contains(language.IsCaseBlind ? word.ToLowerInvariant() : word)) return CodeInk.Keyword;
            if (word[0] == '@' || word[0] is '#' or '$' && word.Length > 1) return CodeInk.Name;
            var next = SkipBlanks(end);
            if (language.Shape == CodeShape.Data) return this[next] is ':' or '=' ? CodeInk.Name : null;
            if (this[end] == '(') return CodeInk.Name;
            return language.HasTypes && char.IsAsciiLetterUpper(word[0]) && word.Length > 1 ? CodeInk.Name : null;
        }

        /// <summary>引号到哪里收。没收的到行尾为止，能跨行的到最后。</summary>
        private int Close(CodeQuote quote)
        {
            for (var place = at + quote.Sign.Length; place < text.Length; place++)
            {
                if (text[place] == '\\') place++;
                else if (!quote.Spans && IsNewline(text[place])) return place;
                else if (Has(quote.Sign, place)) return place + quote.Sign.Length;
            }
            return text.Length;
        }
    }

    /// <summary>改动对照：加的一行、减的一行、说明在哪里的一行。</summary>
    private static List<InkRun> Changes(string text)
    {
        var (output, units) = (new List<InkRun>(), new Units(text));
        for (var at = (int?)0; at is { } start; at = units.LineAfter(units.LineEnd(start)))
        {
            CodeInk? ink = units[start] switch { '+' => CodeInk.String, '-' => CodeInk.Keyword, '@' => CodeInk.Name, _ => null };
            if (ink is { } own) output.Add(new InkRun(new Span(start, units.LineEnd(start)), own));
        }
        return output;
    }
}

/// <summary>源码那一面怎么上色。只算看得见的几屏，不管整篇。</summary>
public static class SourceInk
{
    /// <summary>往前多看这么一段，跨行的注释、字符串才接得上。</summary>
    private const int Before = 20_000;

    /// <summary>照文件名认语言，认不出来就是空的，不上色。</summary>
    public static string? Language(string file)
    {
        var name = file[(file.LastIndexOf('/') + 1)..].ToLowerInvariant();
        var guess = name[(name.LastIndexOf('.') + 1)..];
        return CodeLanguage.Named(guess) is null ? null : guess;
    }

    /// <summary>从头认一遍，位置从 <paramref name="text"/> 的开头数起。</summary>
    public static IReadOnlyList<InkRun> Runs(string text, string language) => CodeLanguage.Named(language)?.Read(text) ?? [];

    /// <summary>一篇里 <paramref name="range"/> 这几行哪几个字是什么颜色，没说的照平常的来。</summary>
    public static IReadOnlyList<InkRun> Runs(Draft draft, Span range, string language)
    {
        var text = draft.Document.Text;
        range = new Span(Math.Clamp(range.Start, 0, text.Count), Math.Clamp(range.End, 0, text.Count));
        var start = text.LineStart(Math.Max(0, range.Start - Before));
        return [.. Runs(text.Text(start, range.End), language).Where(it => it.Range.End + start > range.Start).Select(it => it with { Range = it.Range.Shifted(start) })];
    }
}
