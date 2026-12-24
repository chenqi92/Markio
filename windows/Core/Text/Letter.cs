using System.Globalization;

namespace Markio.Text;

/// <summary>一个码位是什么字。只查 .NET 自带的表，和系统装没装 ICU、是什么区域都没有关系。</summary>
internal static class Letter
{
    /// <summary>落单的半个字算作它。</summary>
    public const int Broken = 0xFFFD;

    private static readonly CodeSet Alphabets = new(UnicodeData.Alphabets);

    public static int Width(int code) => code >= 0x10000 ? 2 : 1;

    public static UnicodeCategory Category(int code)
    {
        var category = CharUnicodeInfo.GetUnicodeCategory(code);
        return category == UnicodeCategory.OtherNotAssigned ? Newer.Category(code) : category;
    }

    public static bool IsWhite(int code) => code < 0x10000 && char.IsWhiteSpace((char)code);

    /// <summary>汉字、假名、注音。写的时候词和词之间不加空格。</summary>
    public static bool IsHanOrKana(int code) => code is >= 0x3005 and <= 0x3007 or >= 0x3021 and <= 0x3029 or >= 0x3040 and <= 0x30FF
        or >= 0x3100 and <= 0x312F or >= 0x31A0 and <= 0x31BF or >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x4DBF
        or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFF66 and <= 0xFF9F or >= 0x20000 and <= 0x3FFFD;

    public static bool IsHangul(int code) => code is >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or >= 0xAC00 and <= 0xD7AF;

    /// <summary>中文标点，含全角符号和排版用的引号、破折号、省略号。</summary>
    public static bool IsCjkPunctuation(int code) => code is >= 0x3000 and <= 0x3004 or >= 0x3008 and <= 0x3020 or >= 0x302A and <= 0x303F
        or >= 0xFF01 and <= 0xFF0F or >= 0xFF1A and <= 0xFF20 or >= 0xFF3B and <= 0xFF40 or >= 0xFF5B and <= 0xFF65
        or >= 0xFFE0 and <= 0xFFE6 or >= 0xFE30 and <= 0xFE4F or 0x2014 or >= 0x2018 and <= 0x201F or 0x2026;

    /// <summary>两行接起来时中间不该有空格的字。韩文按词分写，不算。</summary>
    public static bool JoinsWithoutSpace(int code) => IsHanOrKana(code) || IsCjkPunctuation(code);

    /// <summary>全角的字母和数字。</summary>
    public static bool IsFullwidthAlphanumeric(int code) => code is >= 0xFF10 and <= 0xFF19 or >= 0xFF21 and <= 0xFF3A or >= 0xFF41 and <= 0xFF5A;

    public static bool IsAlphabet(int code)
    {
        if (code < 128) return char.IsAsciiLetter((char)code);
        return code is >= 0x4E00 and <= 0x9FFF || Category(code) is <= UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber || Alphabets.Contains(code);
    }

    public static bool IsNumeric(int code) => code < 128
        ? char.IsAsciiDigit((char)code)
        : Category(code) is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    public static bool IsAlphabetOrNumber(int code) => IsAlphabet(code) || IsNumeric(code);

    /// <summary>写在别的字上面的附标。</summary>
    public static bool IsMark(int code) => code >= 0x300
        && Category(code) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    /// <summary>西文的字：字母、数字、下划线，和写在它们上面的附标。连着的算一个词。</summary>
    public static bool IsWordy(int code) => code < 128
        ? code == '_' || char.IsAsciiLetterOrDigit((char)code)
        : (IsAlphabetOrNumber(code) || IsMark(code)) && !IsHanOrKana(code);

    /// <summary>占两列的字：Unicode 的东亚宽度是 W 和 F 的，和国旗的两半。</summary>
    public static bool IsDouble(int code) => code >= 0x1100 && Doubles.Contains(code);

    private static readonly CodeSet Doubles = new("""
        1100-115f 231a-231b 2329-232a 23e9-23ec 23f0 23f3 25fd-25fe 2614-2615 2630-2637 2648-2653 267f 268a-268f 2693 26a1 26aa-26ab 26bd-26be 26c4-26c5 26ce
        26d4 26ea 26f2-26f3 26f5 26fa 26fd 2705 270a-270b 2728 274c 274e 2753-2755 2757 2795-2797 27b0 27bf 2b1b-2b1c 2b50 2b55 2e80-303e 3041-3247 3250-a4c6
        a960-a97c ac00-d7a3 f900-faff fe10-fe19 fe30-fe6b ff01-ff60 ffe0-ffe6 16fe0-18df2 1aff0-1b2fb 1d300-1d376 1f004 1f0cf 1f18e 1f191-1f19a 1f1e6-1f265
        1f300-1f64f 1f680-1f6fc 1f7e0-1f7f0 1f90c-1f9ff 1fa70-1faf8 20000-3fffd
        """);

    /// <summary>看不见、不占地方的。</summary>
    public static bool IsHidden(int code) => IsMark(code) || code >= 0x200B && Category(code) == UnicodeCategory.Format;

    /// <summary>标点和符号，判断强调从哪里开始用。</summary>
    public static bool IsSign(int code)
    {
        if (code < 128) return Ascii.IsPunctuation((char)code);
        if (code is >= 0x4E00 and <= 0x9FFF) return false;
        return Category(code) is >= UnicodeCategory.ConnectorPunctuation and <= UnicodeCategory.OtherSymbol;
    }

    /// <summary>中日韩的字和标点，挨着它们时强调的规则放宽。</summary>
    public static bool IsWide(int code) => code >= 0x1100 && code is <= 0x11FF or 0x20A9 or 0x2329 or 0x232A or >= 0x2630 and <= 0x2637
        or >= 0x268A and <= 0x268F or >= 0x2E80 and <= 0x303E or >= 0x3041 and <= 0xA4C6 or >= 0xA960 and <= 0xA97C or >= 0xAC00 and <= 0xD7FB
        or >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE19 or >= 0xFE30 and <= 0xFE6B or >= 0xFF01 and <= 0xFFEE
        or >= 0x16FE0 and <= 0x18DF2 or >= 0x1AFF0 and <= 0x1B2FB or >= 0x1D300 and <= 0x1D376 or >= 0x1F200 and <= 0x1F265
        or >= 0x20000 and <= 0x3FFFD;

    /// <summary>真碰上没见过的字才去读那张表。</summary>
    private static class Newer
    {
        private static readonly List<(CodeSet Codes, UnicodeCategory Category)> All = Read();

        public static UnicodeCategory Category(int code)
        {
            foreach (var (codes, category) in All)
            {
                if (codes.Contains(code)) return category;
            }
            return UnicodeCategory.OtherNotAssigned;
        }

        private static List<(CodeSet, UnicodeCategory)> Read()
        {
            var words = string.Join(' ', UnicodeData.Words(UnicodeData.Newer));
            var all = new List<(CodeSet, UnicodeCategory)>();
            for (var colon = words.IndexOf(':'); colon >= 0;)
            {
                var next = words.IndexOf(':', colon + 1);
                var codes = next < 0 ? words[(colon + 1)..] : words[(colon + 1)..(next - 2)];
                all.Add((new CodeSet(codes), Named(words[(colon - 2)..colon])));
                colon = next;
            }
            return all;
        }

        private static UnicodeCategory Named(string name) => name switch
        {
            "Lu" => UnicodeCategory.UppercaseLetter,
            "Ll" => UnicodeCategory.LowercaseLetter,
            "Lm" => UnicodeCategory.ModifierLetter,
            "Lo" => UnicodeCategory.OtherLetter,
            "Mn" => UnicodeCategory.NonSpacingMark,
            "Mc" => UnicodeCategory.SpacingCombiningMark,
            "Nd" => UnicodeCategory.DecimalDigitNumber,
            "Nl" => UnicodeCategory.LetterNumber,
            "Po" => UnicodeCategory.OtherPunctuation,
            "Sm" => UnicodeCategory.MathSymbol,
            "Sc" => UnicodeCategory.CurrencySymbol,
            "So" => UnicodeCategory.OtherSymbol,
            _ => throw new FormatException(name),
        };
    }
}
