using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>用完就删的文件夹。</summary>
internal sealed class Scratch : IDisposable
{
    public string Root { get; }

    public Scratch()
    {
        Root = Directory.CreateDirectory(Path.Combine(Home, $"markio-{Guid.NewGuid():N}")).FullName;
    }

    /// <summary>放在内存里快很多。要看真的磁盘有多慢，用 <c>MARKIO_SCRATCH</c> 指一个文件夹。</summary>
    public static string Home { get; } = Environment.GetEnvironmentVariable("MARKIO_SCRATCH") is { Length: > 0 } own ? own : Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath();

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public string File(string path) => Path.Combine(Root, path);

    public void Put(string text, string path) => Put(Encoding.UTF8.GetBytes(text), path);

    public void Put(byte[] data, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File(path))!);
        System.IO.File.WriteAllBytes(File(path), data);
    }

    public string? Text(string path) => System.IO.File.Exists(File(path)) ? System.IO.File.ReadAllText(File(path)) : null;

    /// <summary>看得见的文件，和它们的内容。</summary>
    public Dictionary<string, string> All() => All(Root);

    public static Dictionary<string, string> All(string root)
    {
        var all = Paths.Table<string>();
        if (!Directory.Exists(root)) return all;
        foreach (var item in new Folder(root).List().Items)
        {
            if (!all.TryAdd(item.Path, System.IO.File.ReadAllBytes(Path.Combine(root, item.Path)).Exactly())) all[item.Path] = "两个名字看起来一样";
        }
        return all;
    }
}

internal sealed class Secrets : ISecretStore
{
    public Dictionary<string, string> All { get; } = [];

    public string? Secret(string name)
    {
        lock (All) return All.GetValueOrDefault(name);
    }

    public void Set(string name, string? secret)
    {
        lock (All)
        {
            if (secret is null) All.Remove(name);
            else All[name] = secret;
        }
    }
}

/// <summary>测试里推着走的钟。</summary>
internal sealed class Clock
{
    private readonly Lock gate = new();

    // 比真的钟快一点，刚写的文件就算是写完有一会儿了。
    private DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 100);

    public DateTimeOffset Now()
    {
        lock (gate) return now;
    }

    public void Pass(double seconds)
    {
        lock (gate) now = now.AddSeconds(seconds);
    }
}

internal static class Handy
{
    /// <summary>几句话，每句都不一样。两头都算。</summary>
    public static string Lines(int from, int to) => string.Join('\n', Enumerable.Range(from, to - from + 1).Select(number => $"第〔{number}〕段\n"));

    public static byte[] Bytes(this string text) => Encoding.UTF8.GetBytes(text);

    public static string Text(this byte[] data) => Encoding.UTF8.GetString(data);

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>拿来比一样不一样的。不是文字的写成多大、什么散列：硬当成文字念，坏掉的和好的念出来一个样。</summary>
    public static string Exactly(this byte[] data)
    {
        try
        {
            return Strict.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return $"{data.Length} 个字节，{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data))}";
        }
    }

    /// <summary>两份文件一样不一样，不一样的列出来。</summary>
    public static void Same(IReadOnlyDictionary<string, string> want, IReadOnlyDictionary<string, string> got)
    {
        var odd = want.Keys.Union(got.Keys, Paths.It).Where(path => want.GetValueOrDefault(path) != got.GetValueOrDefault(path))
            .Select(path => $"{path}：要 {Brief(want.GetValueOrDefault(path))}，是 {Brief(got.GetValueOrDefault(path))}");
        Assert.True(!odd.Any(), string.Join('\n', odd));

        // 几十兆的不整个印出来。
        static string Brief(string? text) => text is null ? "没有" : text.Length <= 4_000 ? text : $"{text[..40]}……（{text.Length} 个字，{Digest.Version(text.Bytes())}）";
    }

    /// <summary>等到成立为止，等太久就算错。</summary>
    public static async Task Until(Func<Task<bool>> check, string what = "", int seconds = 10)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; await Task.Delay(20))
        {
            if (await check()) return;
        }
        Assert.Fail($"没等到：{what}");
    }
}
