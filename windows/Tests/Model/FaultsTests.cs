using Markio.Tests.Library;
using Xunit;

namespace Markio.Tests.Model;

public class FaultsTests
{
    private static Exception Broken(string why)
    {
        try
        {
            throw new InvalidOperationException(why);
        }
        catch (InvalidOperationException error)
        {
            return error;
        }
    }

    [Fact]
    public void 一条错占一行()
    {
        using var scratch = new Scratch();
        var file = scratch.File("深/faults.log");
        var faults = new Faults(file);
        faults.Note(Broken("头一行\n第二行"));
        faults.Note(Broken("另一条"));
        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);
        Assert.Contains("InvalidOperationException", lines[0]);
        Assert.Contains("头一行", lines[0]);
        // 从哪里来的也要有，不然看了也没用。
        Assert.Contains(nameof(Broken), lines[0]);
        Assert.StartsWith($"{DateTime.UtcNow.Year}-", lines[0]);
    }

    /// <summary>画一帧错一次的，一秒能错几十次。</summary>
    [Fact]
    public void 同一条连着来只记一次()
    {
        using var scratch = new Scratch();
        var file = scratch.File("faults.log");
        var faults = new Faults(file);
        for (var round = 0; round < 50; round++) faults.Note(Broken("一样的"));
        Assert.Single(File.ReadAllLines(file));
        faults.Note(Broken("不一样的"));
        faults.Note(Broken("一样的"));
        Assert.Equal(3, File.ReadAllLines(file).Length);
    }

    [Fact]
    public void 记得太多了就从头来()
    {
        using var scratch = new Scratch();
        var file = scratch.File("faults.log");
        File.WriteAllText(file, new string('旧', 400_000));
        new Faults(file).Note(Broken("新的"));
        Assert.True(new FileInfo(file).Length < 10_000);
        Assert.True(File.Exists(file + ".old"));
    }

    [Fact]
    public void 记不下来也不再添乱()
    {
        using var scratch = new Scratch();
        Directory.CreateDirectory(scratch.File("faults.log"));
        new Faults(scratch.File("faults.log")).Note(Broken("写不进去"));
    }
}
