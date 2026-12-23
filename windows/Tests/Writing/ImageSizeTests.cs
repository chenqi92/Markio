using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>只看文件头，不解开整张图。</summary>
public class ImageSizeTests
{
    [Fact]
    public void 认得这几种()
    {
        byte[] gif = [.. "GIF89a"u8, 44, 1, 200, 0, 0, 0, 0];
        Assert.Equal((300, 200), ImageSize.Of(gif));
        // 有损的 WebP。
        byte[] webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8, 0, 0, 0, 0, 0, 0, 0, 0x9D, 0x01, 0x2A, 0x2C, 0x01, 0xC8, 0x00];
        Assert.Equal((300, 200), ImageSize.Of(webp));
        // 带一段 APP0 的 JPEG。
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1, 2, 0xFF, 0xC0, 0, 11, 8, 0, 200, 1, 44, 1, 1, 0x11, 0, 0xFF, 0xD9];
        Assert.Equal((300, 200), ImageSize.Of(jpeg));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF, 0xD8 })]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 11 })]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38 })]
    public void 缺头少尾的不会出错(byte[] data) => Assert.Null(ImageSize.Of(data));

    [Fact]
    public void 乱七八糟的也不会出错()
    {
        var dice = new Random(3);
        byte[][] heads = [[0xFF, 0xD8, 0xFF], [.. "GIF89a"u8], [.. "RIFF0000WEBPVP8X"u8], [.. "RIFF0000WEBPVP8L"u8], [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A]];
        for (var turn = 0; turn < 4000; turn++)
        {
            var tail = new byte[dice.Next(60)];
            dice.NextBytes(tail);
            if (ImageSize.Of([.. heads[turn % heads.Length], .. tail]) is { } size) Assert.True(size is { Width: > 0, Height: > 0 });
        }
    }
}
