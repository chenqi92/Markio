using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>一个文件是什么编码、怎么换行。</summary>
public sealed record Coding(TextEncoding Encoding = TextEncoding.Utf8, Newline Newline = Newline.Lf)
{
    /// <summary>状态栏和菜单上写的名字。</summary>
    public static string Name(TextEncoding encoding) => encoding switch
    {
        TextEncoding.Utf8 => "UTF-8",
        TextEncoding.Utf8Bom => "UTF-8 带 BOM",
        TextEncoding.Utf16Le => "UTF-16 LE",
        TextEncoding.Utf16Be => "UTF-16 BE",
        _ => "GB18030",
    };

    public static string Name(Newline newline) => newline switch { Newline.Lf => "LF", Newline.CrLf => "CRLF", _ => "混着" };

    /// <summary>全篇的换行都换成这一种。“混着”的原样不动。</summary>
    public string Unify(string text) => Newline switch
    {
        Newline.Lf => text.EvenLines(),
        Newline.CrLf => text.EvenLines().Replace("\n", "\r\n", StringComparison.Ordinal),
        _ => text,
    };

    /// <summary>存成字节。有字存不下就说清楚是哪一个，不换成问号，也不悄悄换编码。</summary>
    internal byte[] Data(string text)
    {
        text = Unify(text);
        try
        {
            return TextCodec.Encode(text, Encoding);
        }
        catch (CodecException error)
        {
            throw new Trouble(TroubleCode.Unencodable, $"{Misfit(text) ?? "有的字"}存不进 {Name(Encoding)}，改存成 UTF-8 就行", error);
        }
    }

    /// <summary>头一个存不下的字：<c>第 3 行的“☃”</c>。</summary>
    private string? Misfit(string text)
    {
        var (known, line) = (new HashSet<Rune>(), 1);
        for (var at = 0; at < text.Length;)
        {
            var next = Graphemes.Next(text, at);
            if (text[at] is '\n' or '\r') line++;
            foreach (var rune in text.AsSpan(at, next - at).EnumerateRunes())
            {
                if (!rune.IsAscii && known.Add(rune) && !Fits(rune.ToString())) return $"第 {line} 行的“{text[at..next]}”";
            }
            at = next;
        }
        return null;

        bool Fits(string letter)
        {
            try
            {
                TextCodec.Encode(letter, Encoding);
                return true;
            }
            catch (CodecException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 自己认是什么编码，或者照 <paramref name="encoding"/> 读。照它读不通的、再存回去就不是原样的，都不硬来。
    /// </summary>
    internal static (string Text, Coding Coding) Read(byte[] data, string path, TextEncoding? encoding = null)
    {
        var name = Paths.Name(path);
        DecodedText? found = null;
        try
        {
            found = TextCodec.Decode(data);
        }
        catch (CodecException error) when (encoding is null)
        {
            throw new Trouble(TroubleCode.Unreadable, $"“{name}”{(error.Failure == CodecFailure.Binary ? "不是文字文件" : "认不出是什么编码，硬打开会写坏")}", error);
        }
        catch (CodecException)
        {
        }
        if (found is not null && (encoding is null || encoding == found.Encoding)) return (found.Text, new Coding(found.Encoding, found.Newline));
        if (TextCodec.Decode(data, encoding!.Value) is not { } read) throw new Trouble(TroubleCode.Unreadable, $"“{name}”照 {Name(encoding.Value)} 读不通");
        return (read.Text, new Coding(read.Encoding, read.Newline));
    }

    /// <summary>以前指定过照 <paramref name="hint"/> 读的先照它，读不通了再自己认。</summary>
    internal static (string Text, Coding Coding) ReadHinted(byte[] data, string path, TextEncoding? hint)
    {
        if (hint is not null)
        {
            try
            {
                return Read(data, path, hint);
            }
            catch (Trouble)
            {
                // 别处改成了别的编码。
            }
        }
        return Read(data, path);
    }
}
