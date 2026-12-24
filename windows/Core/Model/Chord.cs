namespace Markio;

/// <summary>和别的键一起按着的。</summary>
[Flags]
public enum Held { None = 0, Ctrl = 1, Shift = 2, Alt = 4 }

/// <summary>一个快捷键。</summary>
/// <param name="Code">系统的虚拟键码。</param>
public readonly record struct Chord(int Code, Held With)
{
    /// <summary>不是字母、数字的键，菜单上怎么写。</summary>
    private static readonly Dictionary<string, int> named = new()
    {
        ["Tab"] = 0x09, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE, ["/"] = 0xBF, ["`"] = 0xC0, ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
    };

    private static readonly Dictionary<string, string> shown = new() { ["Left"] = "←", ["Up"] = "↑", ["Right"] = "→", ["Down"] = "↓" };

    /// <summary>照 <c>Ctrl+Shift+N</c> 这样写的读出来。</summary>
    public static Chord Parse(string text)
    {
        var parts = text.Split('+');
        var held = parts[..^1].Aggregate(Held.None, (all, one) => all | Enum.Parse<Held>(one));
        var key = parts[^1];
        var code = named.TryGetValue(key, out var known) ? known
            : key is ['F', .. var number] && number.Length > 0 ? 0x6F + int.Parse(number, System.Globalization.CultureInfo.InvariantCulture)
            : key.Length == 1 && char.IsAsciiLetterUpper(key[0]) || key.Length == 1 && char.IsAsciiDigit(key[0]) ? key[0]
            : throw new FormatException(text);
        return new Chord(code, held);
    }

    /// <summary>给人看的写法。</summary>
    public string Label
    {
        get
        {
            var code = Code;
            var key = code is >= 0x70 and < 0x88 ? $"F{code - 0x6F}" : named.FirstOrDefault(one => one.Value == code).Key ?? ((char)code).ToString();
            var held = With;
            return string.Concat(((Held[])[Held.Ctrl, Held.Alt, Held.Shift]).Where(one => held.HasFlag(one)).Select(one => $"{one}+")) + shown.GetValueOrDefault(key, key);
        }
    }
}
