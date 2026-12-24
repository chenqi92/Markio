using System.IO.Compression;
using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>解压、拼包这一层。对照系统自带的，和真 git 造的样本（<see cref="SyncCaseTests"/>）。</summary>
public class PackTests
{
    private static byte[] Zipped(byte[] data, CompressionLevel level)
    {
        var output = new MemoryStream();
        using (var zip = new ZLibStream(output, level, leaveOpen: true)) zip.Write(data);
        return output.ToArray();
    }

    [Fact]
    public void 解开的和系统解的一样而且说得清吃了几个字节()
    {
        var random = new Random(7);
        for (var turn = 0; turn < 120; turn++)
        {
            var data = new byte[turn < 40 ? turn : random.Next(1, 90_000)];
            // 从全是一个字，到完全没有规律：三种压法都要走到。
            var kinds = random.Next(1, 257);
            for (var at = 0; at < data.Length; at++) data[at] = (byte)random.Next(kinds);
            if (turn % 5 == 0) for (var at = 300; at < data.Length; at++) data[at] = data[at - random.Next(1, 300)];
            foreach (var level in Enum.GetValues<CompressionLevel>())
            {
                var zipped = Zipped(data, level);
                if (zipped.Length == 0) continue;
                // 后面紧跟着别的东西，不能多吃。
                var output = new byte[data.Length];
                Assert.Equal(zipped.Length, new Inflater().Inflate([.. zipped, 0x78, 0x9c, 1, 2, 3], output));
                Assert.Equal(data, output);
            }
        }
    }

    [Fact]
    public void 坏了的都要报错不能给出错的内容()
    {
        var random = new Random(3);
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 400).Select(at => $"第 {at} 行，水温八十五度。\n")));
        var zipped = Zipped(data, CompressionLevel.Optimal);
        Assert.Throws<InvalidDataException>(() => new Inflater().Inflate(zipped, new byte[data.Length - 1]));
        Assert.Throws<InvalidDataException>(() => new Inflater().Inflate(zipped, new byte[data.Length + 1]));
        for (var turn = 0; turn < 2_000; turn++)
        {
            var broken = turn % 2 == 0 ? zipped[..random.Next(zipped.Length)] : (byte[])zipped.Clone();
            if (turn % 2 == 1) broken[random.Next(broken.Length)] ^= (byte)(1 << random.Next(8));
            var output = new byte[data.Length];
            try
            {
                new Inflater().Inflate(broken, output);
                // 开头那两个字节里有几位只是说压得多用力，改了也不影响内容。
                Assert.Equal(data, output);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    [Theory, InlineData("sha1"), InlineData("sha256")]
    public void 装起来再读回来一样(string name)
    {
        var (format, random) = (GitFormat.Named(name)!, new Random(5));
        List<GitItem> all = [new("blob", []), new("commit", Encoding.UTF8.GetBytes("tree x\n"))];
        foreach (var size in (int[])[1, 15, 16, 17, 2_047, 2_048, 70_000, 3_000_000])
        {
            var data = new byte[size];
            random.NextBytes(data);
            all.Add(new GitItem("blob", data));
        }
        var back = GitPack.Read(GitPack.Write(all, format), format);
        Assert.Equal(all.Count, back.Count);
        foreach (var item in all) Assert.Equal(item.Data, back[format.Id(item.Kind, item.Data)].Data);
        Assert.Empty(GitPack.Read(GitPack.Write([], format), format));
    }

    /// <summary>手写一包：先放一样原文，后面几样都说是照着它改的。</summary>
    private static byte[] Patched(byte[] first, params byte[][] patches)
    {
        var (format, output) = (GitFormat.Sha1, new MemoryStream());
        output.Write([.. "PACK"u8, 0, 0, 0, 2, 0, 0, 0, (byte)(patches.Length + 1)]);
        Put(3, first, []);
        foreach (var patch in patches) Put(7, patch, Convert.FromHexString(format.Id("blob", first)));
        output.Write(format.Sum(output.ToArray()));
        return output.ToArray();

        void Put(int kind, byte[] data, byte[] about)
        {
            var (head, left) = (kind << 4 | data.Length & 15, data.Length >> 4);
            for (; left > 0; left >>= 7)
            {
                output.WriteByte((byte)(head | 128));
                head = left & 127;
            }
            output.WriteByte((byte)head);
            output.Write(about);
            output.Write(Zipped(data, CompressionLevel.Optimal));
        }
    }

    [Theory]
    [InlineData(new byte[] { 4, 4, 0x90, 4 }, "茶a", true)]
    [InlineData(new byte[] { 4, 2, 5, 1, 2, 3, 4, 5 }, "插进去的比说好的长", false)]
    [InlineData(new byte[] { 4, 3, 0x90, 4 }, "抄过来的比说好的长", false)]
    [InlineData(new byte[] { 4, 5, 0x91, 2, 3 }, "抄到外面去了", false)]
    [InlineData(new byte[] { 4, 1, 0 }, "没有这种写法", false)]
    [InlineData(new byte[] { 9, 4, 0x90, 4 }, "照着改的不是这一份", false)]
    [InlineData(new byte[] { 4, 9, 0x90, 4 }, "拼出来的比说好的短", false)]
    [InlineData(new byte[] { 4, 9, 9, 1 }, "写到一半没了", false)]
    public void 照着改的写得不对也说得清楚(byte[] patch, string what, bool isGood)
    {
        var pack = Patched("茶a"u8.ToArray(), patch);
        if (isGood) Assert.Single(GitPack.Read(pack, GitFormat.Sha1));
        else
        {
            var trouble = Assert.Throws<Trouble>(() => GitPack.Read(pack, GitFormat.Sha1));
            Assert.True(trouble.Code == TroubleCode.BadServer, what);
        }
    }

    /// <summary>一样一样都不大，加起来也能把内存占满：解开的、拼出来的都算进总数。</summary>
    [Fact]
    public void 加起来太大的不往下解()
    {
        var format = GitFormat.Sha1;
        var pack = GitPack.Write([.. Enumerable.Range(0, 5).Select(at => new GitItem("blob", [.. new byte[1 << 20], (byte)at]))], format);
        Assert.Equal(5, GitPack.Read(pack, format).Count);
        Assert.Equal(TroubleCode.TooLarge, Assert.Throws<Trouble>(() => GitPack.Read(pack, format, most: 3 << 20)).Code);
        // 十几个字节的改动，每一处都拼出一兆来。
        byte[] Patch(byte mark) => [0x80, 0x80, 0x40, 0x81, 0x80, 0x40, 0xb0, 0xff, 0xff, .. Enumerable.Repeat((byte[])[0xb0, 0xff, 0xff], 15).SelectMany(it => it), 0x90, 16, 1, mark];
        pack = Patched(new byte[1 << 20], [.. Enumerable.Range(0, 5).Select(at => Patch((byte)at))]);
        Assert.True(pack.Length < 4_000);
        Assert.Equal(6, GitPack.Read(pack, format).Count);
        Assert.Equal(TroubleCode.TooLarge, Assert.Throws<Trouble>(() => GitPack.Read(pack, format, most: 3 << 20)).Code);
    }

    [Fact]
    public void 树照git的先后排()
    {
        GitEntry One(string name, string mode = GitEntry.Plain) => new(mode, Encoding.UTF8.GetBytes(name), GitFormat.Sha1.Zero);
        // 文件夹当它末尾有一道斜杠：茶-1.md 在前，茶/ 在后，茶.md 在中间。
        var data = GitTree.Write([One("茶", GitEntry.Folder), One("茶.md"), One("茶-1.md"), One("a0"), One("a", GitEntry.Folder), One("a.b")]);
        Assert.Equal(["a.b", "a", "a0", "茶-1.md", "茶.md", "茶"], GitTree.Read(data, GitFormat.Sha1).Select(it => it.Text));
        Assert.Throws<Trouble>(() => GitTree.Read(data[..^1], GitFormat.Sha1));
    }

    [Fact]
    public void 改几处不动别的()
    {
        var format = GitFormat.Sha1;
        // 名字不是 UTF-8 的，也要一个字节不差地带回去。
        var strange = new GitEntry(GitEntry.Plain, [0xff, 0xfe, (byte)'a'], format.Id("blob", [1]));
        GitEntry One(string name, string mode, byte id) => new(mode, Encoding.UTF8.GetBytes(name), format.Id("blob", [id]));
        var inside = GitTree.Write([One("跑.sh", "100755", 2), One("一.md", GitEntry.Plain, 3)]);
        var top = GitTree.Write([strange, One("别名.md", GitEntry.Link, 4), One("子仓库", GitEntry.Module, 5), new(GitEntry.Folder, Encoding.UTF8.GetBytes("茶"), format.Id("tree", inside))]);
        var sight = new GitSight(format, format.Zero, format.Id("tree", top), new Dictionary<string, byte[]> { [format.Id("tree", inside)] = inside, [format.Id("tree", top)] = top });
        var made = new Dictionary<string, byte[]>();
        // 一篇不剩的文件夹不留。
        var root = sight.With(new Dictionary<string, GitSight.Change> { ["茶/跑.sh"] = new(null), ["茶/一.md"] = new(null), ["新/深/二.md"] = new(format.Id("blob", [9])) }, made);
        var now = GitTree.Read(made[root], format);
        Assert.Equal(["别名.md", "子仓库", "新", null], now.Select(it => it.Text).Order(StringComparer.Ordinal).OrderBy(it => it is null));
        Assert.Contains(now, it => it.Text is null && it.Name.AsSpan().SequenceEqual(strange.Name) && it.Id == strange.Id);
        Assert.Equal(GitEntry.Module, now.Single(it => it.Text == "子仓库").Mode);
        // 链接、子模块、文件夹的位置上放不了文件，文件的位置上放不了文件夹。
        foreach (var path in (string[])["别名.md", "子仓库", "茶", "别名.md/一.md", "茶/一.md/二.md"])
        {
            Assert.False(Assert.Throws<Refused>(() => sight.With(new Dictionary<string, GitSight.Change> { [path] = new(format.Id("blob", [9])) }, [])).IsChanged);
        }
        // 什么都不剩就是一棵空的树。
        var bare = new GitSight(format, null, null, new Dictionary<string, byte[]>());
        Assert.Equal("4b825dc642cb6eb9a060e54bf8d69288fbee4904", bare.With(new Dictionary<string, GitSight.Change>(), made));
    }

    [Theory]
    [InlineData("*.psd filter=lfs diff=lfs merge=lfs -text", "图/大.psd", true)]
    [InlineData("*.psd filter=lfs", "图/大.png", false)]
    [InlineData("*.png filter=lfs\n图标/*.png !filter", "图标/a.png", false)]
    [InlineData("*.png filter=lfs\n图标/*.png -filter", "别的/a.png", true)]
    [InlineData("\"大 图/**\" filter=lfs", "大 图/一.png", true)]
    [InlineData("# *.psd filter=lfs", "a.psd", false)]
    [InlineData("*.psd text", "a.psd", false)]
    public void 哪些要放进大文件(string text, string path, bool isLfs) => Assert.Equal(isLfs, new GitMarks(text).IsLfs(path));
}
