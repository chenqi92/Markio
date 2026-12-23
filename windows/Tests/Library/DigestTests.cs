using Xunit;

namespace Markio.Tests.Library;

public class DigestTests
{
    [Fact]
    public void 和标准一致()
    {
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", Digest.Version([]));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Digest.Hex("abc"));
        Assert.Equal("31eba51c313a5c08226adf18d4a359cfdfd8d2e816b13f4af952f7ea6584dcfb", Digest.Hex(new string('a', 119)));
        Assert.Equal("f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8",
            Convert.ToHexStringLower(Digest.Sign("key".Bytes(), "The quick brown fox jumps over the lazy dog")));
    }

    [Fact]
    public void 日期的几种写法都读得出()
    {
        var date = DateTimeOffset.FromUnixTimeSeconds(784_111_777);
        foreach (var text in (string[])["Sun, 06 Nov 1994 08:49:37 GMT", "Sunday, 06-Nov-94 08:49:37 GMT", "Sun, 6 Nov 1994 08:49:37 GMT"]) Assert.Equal(date, HttpDate.Read(text));
        Assert.Equal("Sun, 06 Nov 1994 08:49:37 GMT", HttpDate.Write(date));
        foreach (var text in (string?[])[null, "", "很久以前", "Sun, 32 Nov 1994 08:49:37 GMT", "Sun, 06 Foo 1994 08:49:37 GMT"]) Assert.Null(HttpDate.Read(text));
    }
}
