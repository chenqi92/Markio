using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>本机没有那个假服务的，写明跳过。</summary>
internal sealed class GitFactAttribute : FactAttribute
{
    public GitFactAttribute()
    {
        if (FakeHost.Program is null) Skip = FakeHost.Missing;
    }
}

internal sealed class GitTheoryAttribute : TheoryAttribute
{
    public GitTheoryAttribute()
    {
        if (FakeHost.Program is null) Skip = FakeHost.Missing;
    }
}

/// <summary>几端共用的假服务（<c>sync/fake</c>），里面是真的 <c>git http-backend</c>。只听 127.0.0.1，这次测试自己开、自己关。</summary>
internal static class FakeHost
{
    public const string Missing = "没有给 MARKIO_FAKE（sync/fake 编出来的程序）";

    public static string? Program { get; } = Environment.GetEnvironmentVariable("MARKIO_FAKE") is { Length: > 0 } file && File.Exists(file) && !OperatingSystem.IsWindows() ? file : null;

    private static readonly Lazy<(string At, string Root)> host = new(() =>
    {
        var root = Directory.CreateDirectory(Path.Combine(Scratch.Home, $"markio-fake-{Guid.NewGuid():N}")).FullName;
        // 跑测试的一没，输入就断了，它跟着停，自己的东西也收走。
        var about = new ProcessStartInfo("/bin/sh", ["-c", "\"$0\" -at 127.0.0.1:0 -root \"$1\" </dev/null & p=$!; cat >/dev/null; kill $p; wait $p; rm -rf \"$1\"", Program!, root])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var process = Process.Start(about)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var first = JsonNode.Parse(process.StandardOutput.ReadLine() ?? throw new InvalidOperationException("假服务没有起来"))!;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => process.StandardInput.Close();
        return (first["at"]!.GetValue<string>(), root);
    });

    public static HttpClient Client { get; } = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static string At => host.Value.At;

    public static string Root => host.Value.Root;
}

/// <summary>一个新的仓库，对面是真的 git。里面有什么，直接去它的文件夹里用 git 看。</summary>
internal sealed class FakeGit : IFakeServer, IDisposable
{
    private readonly Web web = new(TimeSpan.FromSeconds(60));
    private readonly List<HttpAsk> seen = [];
    private readonly string repo, home;
    private (string Head, IReadOnlyDictionary<string, string> All)? last;

    public FakeGit(string format = "sha1")
    {
        var made = JsonNode.Parse(FakeHost.Client.PostAsync($"{FakeHost.At}/new?kind=git&format={format}", null).GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult())!;
        home = made["at"]!.GetValue<string>();
        repo = Path.Combine(FakeHost.Root, made["name"]!.GetValue<string>(), "notes.git");
    }

    public const string Token = "T1";

    public string Address => $"{home}/notes.git";
    public string Repo => repo;
    public Origin.Git Origin => new(Address, "main", User: "chen");

    /// <summary>换一个文件夹、换一条分支。</summary>
    public Func<Origin.Git, Origin.Git> As { get; init; } = origin => origin;
    public Func<HttpAsk, Fault?>? Plan { private get; set; }

    public void Dispose() => web.Dispose();

    public IReadOnlyList<HttpAsk> Requests
    {
        get
        {
            lock (seen) return [.. seen];
        }
    }

    public void ForgetRequests()
    {
        lock (seen) seen.Clear();
    }

    public IRemote Over(ITransport transport) => As(Origin).Remote(Token, transport)!;

    /// <summary>问分支、问目录的。单独要几个文件的不算。</summary>
    public bool IsList(HttpAsk ask) => ask.Url.AbsolutePath.EndsWith("/git-upload-pack", StringComparison.Ordinal) &&
        ask.Body!.Text() is var body && (body.Contains("command=ls-refs") || body.Contains("deepen 1"));

    public static bool IsPush(HttpAsk ask) => ask.Method == "POST" && ask.Url.AbsolutePath.EndsWith("/git-receive-pack", StringComparison.Ordinal);

    public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
    {
        lock (seen) seen.Add(ask);
        switch (Plan?.Invoke(ask))
        {
            case null: return await web.Send(ask, cancel);
            case Fault.Lost: throw Fault.Broken();
            case Fault.Silent: throw Fault.Late();
            case Fault.ReplyLost:
                await web.Send(ask, cancel);
                throw Fault.Broken();
            case Fault.Login: return Fault.Page();
            case Fault.Cut:
                await web.Send(ask with { Body = ask.Body?[..(ask.Body.Length / 2)] }, cancel);
                throw Fault.Broken();
            case Fault.HalfList:
                var whole = await web.Send(ask, cancel);
                return whole with { Body = whole.Body[..(whole.Body.Length / 2)] };
            case Fault.EmptyList: return new HttpReply(200, HttpAsk.Table(), "0000".Bytes());
            case Fault.Status(var code): return new HttpReply(code);
            case var fault: throw new InvalidOperationException($"{fault}");
        }
    }

    /// <summary>让真的服务出一次岔子，写法见 <c>sync/fake/README.md</c>。</summary>
    public async Task Break(object fault) => (await FakeHost.Client.PostAsJsonAsync($"{home}/fault", fault)).EnsureSuccessStatusCode();

    // 用真的 git 看、改

    /// <summary>在仓库里跑一句 git，拿它的输出。</summary>
    public byte[] Raw(byte[]? input, params string[] words) => Run(repo, input, words);

    public string Git(params string[] words) => Raw(null, words).Text().Trim();

    /// <param name="index">索引写在哪里。</param>
    private static byte[] Run(string at, byte[]? input, IEnumerable<string> words, string? index = null)
    {
        var about = new ProcessStartInfo("git", ["-C", at, "-c", "core.quotePath=false", .. words]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (name, value) in ((string, string)[])[("AUTHOR_NAME", "别人"), ("AUTHOR_EMAIL", "other@example.com"), ("COMMITTER_NAME", "别人"), ("COMMITTER_EMAIL", "other@example.com"),
            ("CONFIG_NOSYSTEM", "1"), ("CONFIG_GLOBAL", "/dev/null")])
        {
            about.Environment[$"GIT_{name}"] = value;
        }
        if (index is not null) about.Environment["GIT_INDEX_FILE"] = index;
        using var process = Process.Start(about)!;
        var error = process.StandardError.ReadToEndAsync();
        var writing = Task.Run(() =>
        {
            if (input is not null) process.StandardInput.BaseStream.Write(input);
            process.StandardInput.Close();
        });
        var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        writing.Wait();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.ToArray() : throw new InvalidOperationException($"git {string.Join(' ', words)}：{error.Result}");
    }

    public string? Head(string branch = "main") => Git("for-each-ref", "--format=%(objectname)", $"refs/heads/{branch}") is { Length: > 0 } id ? id : null;

    /// <summary>这条分支上一共几个提交。</summary>
    public int Count(string branch = "main") => Head(branch) is null ? 0 : int.Parse(Git("rev-list", "--count", branch));

    /// <summary>每一项的模式、种类、编号。</summary>
    public Dictionary<string, (string Mode, string Kind, string Id)> Tree(string branch = "main") => Head(branch) is null ? [] : Raw(null, "ls-tree", "-r", "-z", branch).Text()
        .Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t', 2)).ToDictionary(parts => parts[1], parts => parts[0].Split(' ') is [var mode, var kind, var id] ? (mode, kind, id) : default);

    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            var branch = As(Origin).Branch;
            if (Head(branch) is not { } head) return Paths.Table<string>();
            if (last is { } ready && ready.Head == head) return ready.All;
            var (all, folder) = (Paths.Table<string>(), As(Origin).Path);
            var files = Tree(branch).Where(one => one.Value.Mode.StartsWith("100") && (folder.Length == 0 || one.Key.StartsWith(folder + "/"))).ToList();
            var output = Raw(string.Concat(files.Select(one => one.Value.Id + "\n")).Bytes(), "cat-file", "--batch");
            var at = 0;
            foreach (var (path, _) in files)
            {
                var end = Array.IndexOf(output, (byte)'\n', at);
                var size = int.Parse(Encoding.ASCII.GetString(output, at, end - at).Split(' ')[2]);
                var name = folder.Length == 0 ? path : path[(folder.Length + 1)..];
                if (!Skipped.HidesPath(name) && !all.TryAdd(name, Encoding.UTF8.GetString(output, end + 1, size))) all[name] = "两个名字看起来一样";
                at = end + 1 + size + 1;
            }
            last = (head, all);
            return all;
        }
    }

    /// <summary>别人在别处推了一个提交：放上几个、拿掉几个。空的是拿掉。模式不写就是平常的文件。</summary>
    public string Commit(params (string Path, string? Text, string Mode)[] files) => Commit("main", files);

    public string Commit(string branch, params (string Path, string? Text, string Mode)[] files)
    {
        var parent = Head(branch);
        var index = Path.Combine(repo, $"index-{Guid.NewGuid():N}");
        try
        {
            string Go(byte[]? input, params string[] words) => Run(repo, input, words, index).Text().Trim();
            if (parent is not null) Go(null, "read-tree", parent);
            foreach (var (path, text, mode) in files)
            {
                if (text is null) Go($"0 {new string('0', parent!.Length)}\t{path}\n".Bytes(), "update-index", "--index-info");
                else
                {
                    var id = mode == "160000" ? text : Go(text.Bytes(), "hash-object", "-w", "--stdin");
                    Go(null, "update-index", "--add", "--cacheinfo", $"{mode},{id},{path}");
                }
            }
            var tree = Go(null, "write-tree");
            var commit = Go("别人改的".Bytes(), parent is null ? ["commit-tree", tree] : ["commit-tree", tree, "-p", parent]);
            Git("update-ref", $"refs/heads/{branch}", commit);
            return commit;
        }
        finally
        {
            File.Delete(index);
        }
    }

    /// <summary>仓库是不是完好的，真的 git 说了算。</summary>
    public void Check() => Git("fsck", "--strict", "--no-dangling");
}
