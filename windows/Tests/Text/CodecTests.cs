using System.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class CodecTests
{
    private static void Refuses(CodecFailure failure, params byte[] bytes) =>
        Assert.Equal(failure, Assert.Throws<CodecException>(() => TextCodec.Decode(bytes)).Failure);

    private static DecodedText RoundTrip(params byte[] bytes)
    {
        var read = TextCodec.Decode(bytes);
        // 写回去要逐字节相同。
        Assert.Equal(bytes, TextCodec.Encode(read.Text, read.Encoding));
        return read;
    }

    [Fact]
    public void 二进制文件认得出来()
    {
        foreach (var head in (string[])["%PDF-1.7\nhello", "PK\u0003\u0004\u0014\0", "text with \0 inside", "GIF89a\u0001\0\u0001\0", "RIFF$\b\0\0WAVEfmt "])
        {
            Refuses(CodecFailure.Binary, Encoding.UTF8.GetBytes(head));
        }
        // 只是提到这些字，不是那种文件。
        foreach (var note in (string[])["GIF89a 是一种图片格式", "RIFF 文件的结构", "BZh 是 bzip2 的开头", "Rar! 开头的是压缩包"])
        {
            Assert.Equal(note, RoundTrip(Encoding.UTF8.GetBytes(note)).Text);
        }
        Assert.True(TextCodec.IsBinary([0x7F, 0x45, 0x4C, 0x46, 0]));
        Assert.False(TextCodec.IsBinary("茶"u8));
        Assert.False(TextCodec.IsBinary([0xFF, 0xFE, 0x41, 0]));
    }

    [Fact]
    public void 坏掉的编码不硬读()
    {
        // 截断的 UTF-8、奇数长度的 UTF-16、落单的代理项、UTF-32。
        Refuses(CodecFailure.UnknownEncoding, 0xEF, 0xBB, 0xBF, 0xE8, 0x8C);
        Refuses(CodecFailure.UnknownEncoding, Encoding.UTF8.GetBytes("茶经之源")[..10]);
        Refuses(CodecFailure.UnknownEncoding, 0xFF, 0xFE, 0x41);
        Refuses(CodecFailure.UnknownEncoding, 0xFF, 0xFE, 0x00, 0xD8);
        Refuses(CodecFailure.UnknownEncoding, 0xFE, 0xFF, 0xDC, 0x00, 0xD8, 0x00);
        Refuses(CodecFailure.UnknownEncoding, 0xFF, 0xFE, 0, 0, 0x41, 0, 0, 0);
    }

    [Fact]
    public void 别的旧编码不当成中文()
    {
        // 西欧两种、Big5 两种、Shift_JIS、EUC-JP、KOI8-R。
        Refuses(CodecFailure.UnknownEncoding, 0xE9, 0x74, 0xE9, 0x20, 0xE0, 0x20, 0x6C, 0x61);
        Refuses(CodecFailure.UnknownEncoding, 0x63, 0x6F, 0x72, 0x61, 0xE7, 0xE3, 0x6F, 0x20, 0x65);
        Refuses(CodecFailure.UnknownEncoding, 0xA4, 0xA4, 0xB0, 0xEA, 0xA4, 0x48, 0xAA, 0xBA, 0xAF, 0xF9);
        Refuses(CodecFailure.UnknownEncoding, 0xA7, 0xDA, 0xAD, 0xCC, 0xA6, 0x62, 0xB3, 0x6F, 0xB8, 0xCC);
        Refuses(CodecFailure.UnknownEncoding, 0x82, 0xA8, 0x92, 0x83, 0x82, 0xCC, 0x8D, 0xEC, 0x82, 0xE8, 0x95, 0xFB);
        Refuses(CodecFailure.UnknownEncoding, 0xA4, 0xAA, 0xC3, 0xE3, 0xA4, 0xCE, 0xBA, 0xEE, 0xA4, 0xEA, 0xCA, 0xFD);
        Refuses(CodecFailure.UnknownEncoding, 0xD0, 0xD2, 0xC9, 0xD7, 0xC5, 0xD4, 0x2C, 0x20, 0xCD, 0xC9, 0xD2);
    }

    [Fact]
    public void 能解开但写不回原样的字节只读()
    {
        // 单字节 0x80 在旧 GBK 里是欧元，写回去会变成别的字节。后一个末尾只有半个字。
        Refuses(CodecFailure.UnknownEncoding, 0xB2, 0xE8, 0x80);
        Refuses(CodecFailure.UnknownEncoding, 0xB2, 0xE8, 0xBE);
        Refuses(CodecFailure.UnknownEncoding, 0xB2, 0xE8, 0x84, 0x31, 0x82, 0x36);
    }

    [Fact]
    public void 改过以后写进去再读出来还是它()
    {
        const string text = "今天喝茶，明天写字。新加的字：𠮷🍵\r\n";
        foreach (var encoding in Enum.GetValues<TextEncoding>())
        {
            Assert.Equal(new DecodedText(text, encoding, Newline.CrLf), TextCodec.Decode(TextCodec.Encode(text, encoding)));
        }
        // 带 BOM 的 GB18030。
        Assert.Equal(TextEncoding.Gb18030, RoundTrip(0x84, 0x31, 0x95, 0x33, 0xB2, 0xE8).Encoding);
    }

    /// <summary>.NET 自带的字表是旧的，这几个字别的端读出来是正式的码位。</summary>
    [Fact]
    public void 旧字表里没有的字和别的端读得一样()
    {
        byte[] tea = [0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xB2, 0xE8, 0xCB, 0xAE];
        foreach (var (bytes, letter) in (((byte, byte), char)[])[((0xA6, 0xD9), '\uFE10'), ((0xA6, 0xF3), '\uFE19'), ((0xA8, 0xBC), '\u1E3F'), ((0xFE, 0x59), '\u9FB4'), ((0xFE, 0xA0), '\u9FBB')])
        {
            Assert.Equal(letter, RoundTrip([.. tea, bytes.Item1, bytes.Item2]).Text[^1]);
        }
    }

    /// <summary>几个私用区的字和别的字共用一个位置，写进去就变了。只要求不悄悄变。</summary>
    [Fact]
    public void 写不进去的字要报错()
    {
        var refused = new List<int>();
        for (var code = 0x80; code <= 0x10FFFF; code += code < 0x10000 ? 1 : 97)
        {
            if (code is >= 0xD800 and < 0xE000) continue;
            // 前面垫几个常见字，才认得出是中文。
            var text = "茶水山川日月金木土火茶水山川日月金木土火" + char.ConvertFromUtf32(code);
            try
            {
                Assert.Equal(text, TextCodec.Decode(TextCodec.Encode(text, TextEncoding.Gb18030)).Text);
            }
            catch (CodecException error) when (error.Failure == CodecFailure.Unencodable)
            {
                refused.Add(code);
            }
        }
        Assert.Contains(0xE5E5, refused);
        Assert.True(refused.Count < 30 && refused.TrueForAll(it => it is >= 0xE000 and < 0xF900), string.Join(' ', refused.Select(it => it.ToString("X4"))));
    }

    [Theory]
    [InlineData("", Newline.Lf), InlineData("a", Newline.Lf), InlineData("a\n", Newline.Lf), InlineData("a\r\nb\r\n", Newline.CrLf), InlineData("a\rb", Newline.Mixed)]
    [InlineData("a\r\nb\n", Newline.Mixed), InlineData("\r\r\n", Newline.Mixed)]
    public void 换行(string text, Newline want) => Assert.Equal(want, TextCodec.Decode(Encoding.UTF8.GetBytes(text)).Newline);

    /// <summary>落单的半个字没有合法的写法，不能因为它整篇存不下去。</summary>
    [Fact]
    public void 落单的半个字存成替代符()
    {
        foreach (var encoding in Enum.GetValues<TextEncoding>())
        {
            Assert.Equal("茶\uFFFD水茶水茶水", TextCodec.Decode(TextCodec.Encode("茶\uD83D水茶水茶水", encoding)).Text);
        }
    }
}
