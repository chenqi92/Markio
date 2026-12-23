using Xunit;

namespace Markio.Tests.Library;

/// <summary>名字：哪里都放得下的、Windows 放不下的、只差大小写的。</summary>
public class NameTests : Bench
{
    [Theory]
    [InlineData("")]
    [InlineData("/茶.md")]
    [InlineData("a//b.md")]
    [InlineData("../茶.md")]
    [InlineData("a/../b.md")]
    [InlineData(".markio/x")]
    [InlineData("a/.藏.md")]
    [InlineData("a\0b.md")]
    [InlineData("茶.md/")]
    public void 不正经的路径都不认(string path) => Assert.Throws<Trouble>(() => Paths.Check(path));

    [Fact]
    public void 名字里不能用的字换掉()
    {
        Assert.Equal("a b c d e", Paths.Clean(" ..a/b:c*?\n<d>  e "));
        Assert.True(Paths.Clean(new string('长', 300)).Bytes().Length <= Paths.Longest);
        Assert.Equal(("v1.0", "md", ""), (Paths.Stem("读书/v1.0.md"), Paths.Extension("v1.0.md"), Paths.Extension("读书.d/茶")));
        // 设备的名字，和结尾的点。
        Assert.Equal(("CON_", "nul_.txt", "控制台"), (Paths.Clean("CON"), Paths.Clean("nul.txt"), Paths.Clean("控制台")));
        Assert.Equal("v1", Paths.CleanWhole("v1. . "));
    }

    [Fact]
    public void 副本名字认得出设备又不会越来越长()
    {
        var date = new DateTimeOffset(new DateTime(2026, 12, 22, 14, 5, 0, DateTimeKind.Local));
        var name = Clash.Name("读书/茶.md", "小陈的 Mac: Pro/14（新）", date);
        Assert.Equal("茶（冲突 小陈的 Mac Pro 14新 2026-12-22 1405）", name);
        var path = $"读书/{name}.md";
        Assert.Equal(("读书/茶.md", "读书/茶.md"), (Clash.Original(path), Clash.Original($"读书/{name} 2.md")));
        Assert.Null(Clash.Original("读书/茶.md"));
        Assert.Null(Clash.Original("（冲突 x）.md"));
        Assert.Equal("茶（冲突 另一台设备 2026-12-22 1405）", Clash.Name(path, "///", date));
        // 名字本来就很长的，也放得下。
        var longest = Clash.Name(new string('长', 80) + ".md", new string('机', 40), date);
        Assert.True(longest.Bytes().Length <= Paths.Longest);
        Assert.NotNull(Clash.Original(longest + ".md"));
        // 没有扩展名的附件。
        Assert.Equal("图", Clash.Original(Clash.Name("图", "书房", date)));
    }

    [Theory]
    [InlineData("a/茶.md", true)]
    [InlineData("a/.markio/x", true)]
    [InlineData("a/买 2 盒?.md", false)]
    [InlineData("a:b.md", false)]
    [InlineData("a\\b.md", false)]
    [InlineData("a./茶.md", false)]
    [InlineData("茶.md ", false)]
    [InlineData("aux.md", false)]
    [InlineData("读书/Com1.tar.gz", false)]
    [InlineData("读书/COM¹", false)]
    [InlineData("com10.md", true)]
    [InlineData("auxiliary.md", true)]
    public void 放不下的名字在动手之前拦住(string path, bool isFine)
    {
        var disk = Scratch();
        var folder = new Folder(disk.Root, hasWindowsRules: true);
        if (isFine)
        {
            folder.Write("x".Bytes(), path, null);
            return;
        }
        foreach (var work in (Action[])[() => folder.Write("x".Bytes(), path, null), () => folder.Read(path), () => folder.Find(path), () => folder.Trash(path), () => folder.Move(path, "b.md")])
        {
            Assert.Equal(TroubleCode.InvalidName, Assert.Throws<Trouble>(work).Code);
        }
        Assert.Empty(Directory.GetFileSystemEntries(disk.Root));
    }
}
