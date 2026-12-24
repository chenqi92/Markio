using System.Text;

namespace Markio;

/// <summary>对面会什么。</summary>
/// <param name="CanFilter">能不能只要目录，不要里面的文件。</param>
/// <param name="TellsUnborn">一个提交都没有的仓库，也说得出默认分支叫什么。</param>
internal sealed record GitTalents(GitFormat Format, bool CanFilter, bool TellsUnborn);

/// <summary>仓库里有哪些分支，各在哪个提交上。</summary>
/// <param name="Head">默认的那一条，<c>refs/heads/</c> 开头。对面没说是空的。</param>
/// <param name="IsUnborn">默认的那一条还没有提交。</param>
internal sealed record GitRefs(string? Head, bool IsUnborn, IReadOnlyDictionary<string, string> Branches)
{
    /// <summary>没说要哪一条的时候看哪一条。</summary>
    public string Default
    {
        get
        {
            if (Head?.StartsWith(GitWire.Branches, StringComparison.Ordinal) == true) return Head[GitWire.Branches.Length..];
            string[] all = [.. Branches.Keys.Select(name => name[GitWire.Branches.Length..]).Order(StringComparer.Ordinal)];
            return ((string[])["main", "master"]).FirstOrDefault(all.Contains) ?? all.FirstOrDefault() ?? "main";
        }
    }

    /// <summary>
    /// 这条分支在哪个提交上，一个提交都没有的仓库是空的。别的分支还在、只有它没了的要报错：绝不能当成文件都删了，HEAD 还指着它也不算数。
    /// </summary>
    public string? Tip(string branch) => Branches.TryGetValue(GitWire.Branches + branch, out var tip) ? tip : Branches.Count == 0 ? null : throw Missing(branch);

    public static Trouble Missing(string branch) => new(TroubleCode.NotFound, $"对面没有“{branch}”这条分支");
}

/// <summary>推过去以后对面怎么说。</summary>
/// <param name="IsTaken">收了没有，空的是没说完，成没成都有可能。</param>
/// <param name="Say">没收的原话。</param>
/// <param name="Aside">服务器顺带说的，常常比那一句明白。</param>
internal sealed record GitVerdict(bool? IsTaken, string Say = "", string Aside = "")
{
    /// <summary>别人先写了，和让不让写没有关系。</summary>
    public bool IsMoved { get; init; }

    /// <summary>说不清成没成的，是出了什么岔子。</summary>
    public Trouble? Why { get; init; }

    /// <summary>几个人同时写的时候才会说的话。多等几次，不急着当成不让写。</summary>
    public bool IsRace => Has(Say, "lock", "fetch first", "non-fast-forward", "stale", "already exists", "atomic", "failed to update ref");

    /// <summary>
    /// 明说了是不让写。盘满了、内部出错这些过一会儿自己会好，不能就此改成只收，等人来点。钩子自己连不上里面的服务，也会说成是它拒收的。
    /// </summary>
    public bool IsPolicy =>
        Has(Say, "declin", "protected", "violat", "permission", "permitted", "not allowed", "denied", "deny", "prohibit", "forbid", "refus", "checked out", "read-only", "read only")
        && !Has(Say, "unpack", "internal server error", "internal error")
        && !Has(Aside, "internal error", "internal server error", "internal api", "unreachable", "unavailable", "timed out", "timeout", "try again");

    private static bool Has(string text, params ReadOnlySpan<string> words)
    {
        foreach (var word in words) if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>给人看的一句。</summary>
    public string Words => string.Join("；", ((string[])[Say, Aside]).Where(one => one.Length > 0));
}

/// <summary>跟 git 服务器说话的几样：要什么怎么写，回的怎么读。只管字节，不碰网络。</summary>
internal static class GitWire
{
    public const string Branches = "refs/heads/";

    // 会什么

    /// <summary>头一次打招呼的回应。只会老协议的说清楚。</summary>
    public static GitTalents Greeting(byte[] body)
    {
        // 有的在前面多一段“# service=…”，跳过去。
        var lines = Lines(body).SkipWhile(line => line.StartsWith("# service=", StringComparison.Ordinal)).ToList();
        if (lines.FirstOrDefault() != "version 2") throw new Trouble(TroubleCode.BadServer, "这台 Git 服务器太旧，不会第 2 版协议");
        var format = lines.Find(line => line.StartsWith("object-format=", StringComparison.Ordinal))?[14..] ?? "sha1";
        var fetch = (lines.Find(line => line.StartsWith("fetch=", StringComparison.Ordinal)) ?? "").Split('=', ' ');
        var refs = lines.Find(line => line.StartsWith("ls-refs=", StringComparison.Ordinal)) ?? "";
        return new GitTalents(GitFormat.Named(format) ?? throw new Trouble(TroubleCode.BadServer, $"没见过的仓库格式“{Plain(format)}”"), fetch.Contains("filter"), refs.Contains("unborn", StringComparison.Ordinal));
    }

    /// <summary>有内容的那几行。对面说不行的，就在这里报出来。</summary>
    private static IEnumerable<string> Lines(byte[] body)
    {
        List<Packets.Packet> all;
        try
        {
            all = Packets.Read(body);
        }
        catch (Trouble) when (!LooksRight(body))
        {
            throw new Trouble(TroubleCode.BadServer, "这个地址不是 Git 仓库");
        }
        foreach (var packet in all.Where(packet => packet.Mark is null))
        {
            Check(packet);
            yield return packet.Line;
        }
    }

    private static bool LooksRight(byte[] body) => body.Length >= 4 && body.AsSpan(0, 4).IndexOfAnyExcept("0123456789abcdef"u8) < 0;

    private static void Check(Packets.Packet packet)
    {
        if (packet.Data.Span.StartsWith("ERR "u8)) throw Said(packet.Line[4..]);
    }

    private const string Saying = "服务器说：";

    private static Trouble Said(string words) => new(TroubleCode.BadServer, Saying + Plain(words));

    /// <summary>是对面明说的，不是网络断了、回应坏了。</summary>
    public static bool IsSaid(Trouble trouble) => trouble.Message.StartsWith(Saying, StringComparison.Ordinal);

    /// <summary>服务器说的话是外面来的，去掉控制符，太长的截断。</summary>
    public static string Plain(string words)
    {
        var clean = string.Join(' ', words.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(word => string.Concat(word.Where(unit => !char.IsControl(unit)))));
        return clean.Length <= 300 ? clean : string.Concat(clean.AsSpan(0, 300), "…");
    }

    // 有哪些分支

    /// <param name="branch">空的是全部。</param>
    public static byte[] AskRefs(GitTalents talents, string? branch)
    {
        var ask = new MemoryStream();
        ask.Line("command=ls-refs");
        ask.Line($"object-format={talents.Format.Name}");
        ask.Put(Packets.Mark.Split);
        ask.Line("symrefs");
        if (talents.TellsUnborn) ask.Line("unborn");
        ask.Line("ref-prefix HEAD");
        ask.Line($"ref-prefix {Branches}{branch}");
        ask.Put(Packets.Mark.End);
        return ask.ToArray();
    }

    public static GitRefs ReadRefs(byte[] body, GitFormat format)
    {
        var (head, isUnborn, all) = ((string?)null, false, new Dictionary<string, string>());
        // 没有收尾的就是没说完。照着做的话，会以为分支没了。
        if (Packets.Read(body) is not [.., { Mark: Packets.Mark.End }]) throw new Trouble(TroubleCode.BadServer, "服务器的回应不完整");
        foreach (var line in Lines(body))
        {
            var parts = line.Split(' ');
            if (parts.Length < 2 || parts[0] != "unborn" && !format.IsId(parts[0])) throw new Trouble(TroubleCode.BadServer, "服务器给的分支看不懂");
            if (parts[1] == "HEAD")
            {
                head = parts.Skip(2).FirstOrDefault(part => part.StartsWith("symref-target:", StringComparison.Ordinal))?[14..];
                isUnborn = parts[0] == "unborn";
            }
            else if (parts[1].StartsWith(Branches, StringComparison.Ordinal)) all[parts[1]] = parts[0];
        }
        return new GitRefs(head, isUnborn, all);
    }

    // 取东西

    /// <param name="have">手上已经有的那个提交，对面只给变了的。</param>
    /// <param name="isWhole">要的是提交，不是单独几个文件。</param>
    /// <param name="onlyFolders">只要目录，不要里面的文件。</param>
    public static byte[] AskFetch(GitTalents talents, IEnumerable<string> want, string? have = null, bool isWhole = true, bool onlyFolders = false)
    {
        var ask = new MemoryStream();
        ask.Line("command=fetch");
        ask.Line($"object-format={talents.Format.Name}");
        ask.Put(Packets.Mark.Split);
        foreach (var id in want) ask.Line($"want {id}");
        if (have is not null)
        {
            ask.Line($"shallow {have}");
            ask.Line($"have {have}");
        }
        if (isWhole) ask.Line("deepen 1");
        if (onlyFolders) ask.Line("filter blob:none");
        // 不说 thin-pack：说了它会照着手上没有的东西拼。
        foreach (var word in (string[])["no-progress", "ofs-delta", "done"]) ask.Line(word);
        ask.Put(Packets.Mark.End);
        return ask.ToArray();
    }

    /// <summary>取来的那一包。没有包、断在半截、对面中途说不行的，都要报错。</summary>
    public static byte[] ReadFetch(byte[] body)
    {
        var (pack, isPack, isEnded) = (new MemoryStream(), false, false);
        foreach (var packet in Packets.Read(body))
        {
            if (packet.Mark is { } mark)
            {
                isEnded = isPack && mark == Packets.Mark.End;
                continue;
            }
            Check(packet);
            if (!isPack)
            {
                isPack = packet.Line == "packfile";
                continue;
            }
            if (packet.Data.Length == 0) continue;
            switch (packet.Data.Span[0])
            {
                case 1: pack.Write(packet.Data.Span[1..]); break;
                case 2: break;
                case 3: throw Said(Encoding.UTF8.GetString(packet.Data.Span[1..]));
                default: throw new Trouble(TroubleCode.BadServer, "服务器的回应看不懂");
            }
        }
        return isPack && isEnded ? pack.ToArray() : throw new Trouble(TroubleCode.BadServer, "服务器的回应不完整");
    }

    // 推过去

    /// <summary>推之前打招呼的回应：现在各条分支在哪里，它会什么。</summary>
    public static (IReadOnlyDictionary<string, string> Refs, IReadOnlySet<string> Talents) ReadPushing(byte[] body)
    {
        var (refs, talents) = (new Dictionary<string, string>(), new HashSet<string>());
        foreach (var line in Lines(body).SkipWhile(line => line.StartsWith("# service=", StringComparison.Ordinal)))
        {
            if (line.StartsWith("shallow ", StringComparison.Ordinal) || line == "version 1") continue;
            var parts = line.Split('\0', 2);
            if (parts.Length > 1) talents.UnionWith(parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (parts[0].Split(' ') is [var id, var name] && name != "capabilities^{}") refs[name] = id;
        }
        return (refs, talents);
    }

    /// <summary>把 <paramref name="branch"/> 从 <paramref name="old"/> 换到 <paramref name="now"/>。旧的写明了，对面已经不是它就不收，绝不强推。</summary>
    /// <param name="shallow">新提交接着的那一个，我们手上没有它的过去。</param>
    /// <param name="offered">只写对面说它会的，写了别的它就不理了。</param>
    public static byte[] AskPush(GitFormat format, string branch, string? old, string now, string? shallow, byte[] pack, IReadOnlySet<string> offered)
    {
        var ask = new MemoryStream();
        if (shallow is not null) ask.Line($"shallow {shallow}");
        List<string> words = [.. ((string[])["report-status", "side-band-64k"]).Where(offered.Contains)];
        if (offered.Contains($"object-format={format.Name}")) words.Add($"object-format={format.Name}");
        ask.Pack(Encoding.UTF8.GetBytes($"{old ?? format.Zero} {now} {branch}\0 {string.Join(' ', words)}"));
        ask.Put(Packets.Mark.End);
        ask.Write(pack);
        return ask.ToArray();
    }

    /// <summary>推完的回应。断在半截的照听到的算，什么都没听清就是不知道。</summary>
    public static GitVerdict ReadPushed(byte[] body, string branch)
    {
        var (report, aside) = (new MemoryStream(), new MemoryStream());
        var first = true;
        var hasBands = false;
        foreach (var packet in Packets.Scan(body).All)
        {
            if (packet.Mark is not null || packet.Data.Length == 0) continue;
            if (first) hasBands = packet.Data.Span[0] is 1 or 2 or 3;
            first = false;
            // 没分道的老服务器，里外是一样的包。
            if (!hasBands) report.Pack(packet.Data.Span);
            else (packet.Data.Span[0] == 1 ? report : aside).Write(packet.Data.Span[1..]);
        }
        var (unpacked, words) = ("", Aside(Encoding.UTF8.GetString(aside.ToArray())));
        foreach (var packet in Packets.Scan(report.ToArray()).All)
        {
            var line = packet.Line;
            if (line.StartsWith("unpack ", StringComparison.Ordinal)) unpacked = line[7..];
            if (line == $"ok {branch}") return new GitVerdict(true);
            if (line.StartsWith($"ng {branch}", StringComparison.Ordinal)) return new GitVerdict(false, Plain(line[(3 + branch.Length)..]), words);
        }
        // 包都没解开，就不会有哪条分支动过。
        return unpacked is "" or "ok" ? new GitVerdict(null) : new GitVerdict(false, Plain(unpacked), words);
    }

    /// <summary>服务器顺带说的，去掉进度条和一行行的装饰。</summary>
    private static string Aside(string text) => Plain(string.Join('\n', text.Split('\n').Select(line => line.Split('\r')[^1].Trim())
        .Select(line => line.StartsWith("error: ", StringComparison.Ordinal) ? line[7..] : line).Where(line => line.Any(char.IsLetterOrDigit))));
}
