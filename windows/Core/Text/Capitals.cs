using System.Globalization;
using System.Text;

namespace Markio.Text;

/// <summary>大写和词头大写。系统的只会一个换一个，<c>ß</c> 变成 <c>SS</c> 这样的记在这里。</summary>
internal static class Capitals
{
    /// <summary>变成大写以后不止一个字的，和系统不肯动的。冒号前面是编号，连着的只写头一个。</summary>
    private const string Uppers = """
        df:53.53 131:49 149:2bc.4e 1f0:4a.30c 390:399.308.301 3b0:3a5.308.301 587:535.552 1e96:48.331 54.308 57.30a 59.30a 41.2be 1f50:3a5.313
        1f52:3a5.313.300 1f54:3a5.313.301 1f56:3a5.313.342 1f80:1f08.399 1f09.399 1f0a.399 1f0b.399 1f0c.399 1f0d.399 1f0e.399 1f0f.399 1f08.399 1f09.399
        1f0a.399 1f0b.399 1f0c.399 1f0d.399 1f0e.399 1f0f.399 1f28.399 1f29.399 1f2a.399 1f2b.399 1f2c.399 1f2d.399 1f2e.399 1f2f.399 1f28.399 1f29.399
        1f2a.399 1f2b.399 1f2c.399 1f2d.399 1f2e.399 1f2f.399 1f68.399 1f69.399 1f6a.399 1f6b.399 1f6c.399 1f6d.399 1f6e.399 1f6f.399 1f68.399 1f69.399
        1f6a.399 1f6b.399 1f6c.399 1f6d.399 1f6e.399 1f6f.399 1fb2:1fba.399 391.399 386.399 1fb6:391.342 391.342.399 1fbc:391.399 1fc2:1fca.399 397.399
        389.399 1fc6:397.342 397.342.399 1fcc:397.399 1fd2:399.308.300 399.308.301 1fd6:399.342 399.308.342 1fe2:3a5.308.300 3a5.308.301 3a1.313 1fe6:3a5.342
        3a5.308.342 1ff2:1ffa.399 3a9.399 38f.399 1ff6:3a9.342 3a9.342.399 1ffc:3a9.399 fb00:46.46 46.49 46.4c 46.46.49 46.46.4c 53.54 53.54 fb13:544.546
        544.535 544.53b 54e.546 544.53d
        """;

    /// <summary>词头和大写不一样的。</summary>
    private const string Titles = """
        df:53.73 1c4:1c5 1c5 1c5 1c8 1c8 1c8 1cb 1cb 1cb 1f1:1f2 1f2 1f2 587:535.582 1f80:1f88 1f89 1f8a 1f8b 1f8c 1f8d 1f8e 1f8f 1f88 1f89 1f8a 1f8b 1f8c
        1f8d 1f8e 1f8f 1f98 1f99 1f9a 1f9b 1f9c 1f9d 1f9e 1f9f 1f98 1f99 1f9a 1f9b 1f9c 1f9d 1f9e 1f9f 1fa8 1fa9 1faa 1fab 1fac 1fad 1fae 1faf 1fa8 1fa9 1faa
        1fab 1fac 1fad 1fae 1faf 1fb2:1fba.345 1fbc 386.345 1fb7:391.342.345 1fbc:1fbc 1fc2:1fca.345 1fcc 389.345 1fc7:397.342.345 1fcc:1fcc 1ff2:1ffa.345
        1ffc 38f.345 1ff7:3a9.342.345 1ffc:1ffc fb00:46.66 46.69 46.6c 46.66.69 46.66.6c 53.74 53.74 fb13:544.576 544.565 544.56b 54e.576 544.56d
        """;

    private static readonly Dictionary<int, string> Upped = Read(Uppers), Titled = Read(Titles);

    public static string Upper(string text)
    {
        var output = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes()) Append(rune, output);
        return output.ToString();
    }

    /// <summary>一个字放在词头。</summary>
    public static string Title(string letter)
    {
        var code = Graphemes.Code(letter, 0);
        // 格鲁吉亚文的词头不用大写。
        if (code is >= 0x10D0 and <= 0x10FF) return letter;
        return Titled.GetValueOrDefault(code) ?? Upper(letter);
    }

    private static void Append(Rune rune, StringBuilder output)
    {
        if (rune.Value < 0x80) output.Append(char.ToUpperInvariant((char)rune.Value));
        // 汉字、假名、韩文没有大小写。
        else if (rune.Value is >= 0x3000 and <= 0x9FFF or >= 0xAC00 and <= 0xD7A3) output.Append((char)rune.Value);
        else if (Upped.TryGetValue(rune.Value, out var whole)) output.Append(whole);
        else output.Append(Rune.ToUpperInvariant(rune).ToString());
    }

    private static Dictionary<int, string> Read(string table)
    {
        var (all, next) = (new Dictionary<int, string>(), 0);
        foreach (var word in UnicodeData.Words(table))
        {
            var colon = word.IndexOf(':');
            if (colon >= 0) next = CodeSet.Hex(word.AsSpan(0, colon));
            all.Add(next++, string.Concat(word[(colon + 1)..].Split('.').Select(part => char.ConvertFromUtf32(int.Parse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)))));
        }
        return all;
    }
}
