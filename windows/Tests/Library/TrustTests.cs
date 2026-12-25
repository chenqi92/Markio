using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>自签名证书：真的在本机上握手。没认之前一个字节的密码都不许出去；换了公钥的要到那一处来源里重新认。</summary>
public class TrustTests : LibraryBench
{
    private const string User = "小陈", Password = "密码";

    /// <summary>密码在请求里是这个样子。</summary>
    private static readonly string Hidden = Convert.ToBase64String($"{User}:{Password}".Bytes());

    private Cliff Nas(X509Certificate2 paper, out FakeDav dav)
    {
        dav = new FakeDav();
        dav.Put("春茶\n", "一.md");
        return Own(new Cliff(paper, dav));
    }

    private static Origin At(Cliff nas, string host = "127.0.0.1") => new Origin.WebDav($"https://{host}:{nas.Port}/dav/笔记", User);

    private FileLibrary Open(Scratch home, Secrets secrets)
    {
        var library = new FileLibrary(home.File("库"), home.File("文稿"), "书房", secrets, transport: null, Still);
        Own(new Shut(library));
        return library;
    }

    private sealed class Shut(FileLibrary library) : IDisposable
    {
        public void Dispose() => Task.Run(() => library.DisposeAsync().AsTask()).Wait();
    }

    private static string Print(X509Certificate2 one) => string.Join(':', one.GetCertHash(HashAlgorithmName.SHA256).Select(unit => $"{unit:X2}"));

    /// <summary>头一次见到：断开，一个请求都没发出去；给出主机、指纹、有效期。认了以后接着连，重新打开也还认得。</summary>
    [Fact]
    public async Task 头一次见到先断开问人()
    {
        using var key = Papers.Key();
        using var paper = Papers.Own(key);
        var nas = Nas(paper, out var dav);
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Open(home, secrets);
        var no = await Refuses(() => library.AddRemote("家里", At(nas), Password));
        Assert.Equal((TroubleCode.Untrusted, $"系统不信 127.0.0.1:{nas.Port} 的证书"), (no.Code, no.Message));
        var asked = no.Certificate!;
        Assert.Equal(("127.0.0.1", nas.Port, Print(paper), false), (asked.Host, asked.Port, asked.Now.Fingerprint, asked.IsChanged));
        Assert.Equal((paper.NotBefore.ToUniversalTime(), paper.NotAfter.ToUniversalTime()), (asked.Now.From.UtcDateTime, asked.Now.Until.UtcDateTime));
        Assert.Equal(["127.0.0.1", "是它自己签的"], asked.Now.Hosts.Concat(asked.Reasons));
        Assert.True(nas.Knocks > 0);
        Assert.Empty(nas.Heard);
        Assert.Empty(await library.Places());
        // 挑文件夹也是连接，也要先问。
        Assert.Equal(TroubleCode.Untrusted, (await Refuses(() => library.Folders(At(nas), Password))).Code);
        Assert.Empty(nas.Heard);

        await library.Trust(asked);
        Assert.Empty(await library.Folders(At(nas), Password));
        var place = (await library.AddRemote("家里", At(nas), Password)).Id;
        await library.Refresh(place);
        Assert.Equal("春茶\n", (await library.Read("一.md", place)).Text());
        Assert.Contains(nas.Heard, text => text.Contains(Hidden));
        await library.Stop();
        var again = Open(home, secrets);
        await again.Refresh(place);
        Assert.Null((await again.Status(place)).Trouble);
        // 断开了，没有别处连着它，就忘掉：下次又是头一次。
        await again.Remove(place);
        Assert.Equal(TroubleCode.Untrusted, (await Refuses(() => again.AddRemote("家里", At(nas), Password))).Code);
        Assert.Single(dav.All);
    }

    /// <summary>过期的、名字不是它的，也是人说了算，要说出为什么；说清楚了认过的，以后就不拦。</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task 过期的和名字不对的(bool isOld)
    {
        using var key = Papers.Key();
        using var paper = isOld ? Papers.Own(key, until: -1) : Papers.Own(key, "nas.example.com");
        var nas = Nas(paper, out _);
        var library = Open(Scratch(), new Secrets());
        var asked = (await Refuses(() => library.AddRemote("家里", At(nas), Password))).Certificate!;
        Assert.Contains(isOld ? "已经过期" : "不是写给这个主机名的", asked.Reasons);
        Assert.Equal(isOld ? "127.0.0.1" : "nas.example.com", asked.Now.Hosts[0]);
        Assert.Empty(nas.Heard);
        await library.Trust(asked);
        var place = (await library.AddRemote("家里", At(nas), Password)).Id;
        await library.Refresh(place);
        Assert.Single(await library.Docs());
    }

    /// <summary>
    /// 换了证书：公钥没变是续期，照常，记下新的一张；公钥也变了就停下来，新旧并排，密码不发，本地改的字都还在。只能在这一处来源里认。
    /// </summary>
    [Fact]
    public async Task 续期放行换了公钥拦下来()
    {
        using var key = Papers.Key();
        using var other = Papers.Key();
        using var first = Papers.Own(key);
        using var renewed = Papers.Own(key, from: -1, until: 700);
        using var changed = Papers.Own(other);
        var nas = Nas(first, out var dav);
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Open(home, secrets);
        await library.Trust((await Refuses(() => library.AddRemote("家里", At(nas), Password))).Certificate!);
        var place = (await library.AddRemote("家里", At(nas), Password)).Id;
        await library.Refresh(place);

        nas.Paper = renewed;
        await library.Refresh(place);
        Assert.Null((await library.Status(place)).Trouble);

        nas.Paper = changed;
        var before = nas.Heard.Count;
        await library.Create(place, "", "二", "停着的时候写的\n");
        var no = await Refuses(() => library.Refresh(place));
        Assert.Equal((TroubleCode.Untrusted, $"127.0.0.1:{nas.Port} 换了证书，先停下来了"), (no.Code, no.Message));
        var status = await library.Status(place);
        var asked = status.Certificate!;
        // 旧的那一张是续期以后的。
        Assert.Equal((Print(renewed), Print(changed), true), (asked.Known!.Fingerprint, asked.Now.Fingerprint, asked.IsChanged));
        Assert.True(status.NeedsYou());
        Assert.Equal(before, nas.Heard.Count);
        // 连别处的时候不能顺手点过去。
        Assert.Equal(TroubleCode.Other, (await Refuses(() => library.Trust(asked))).Code);
        // 看的时候又换了一张，手上这一张不算数。
        await Assert.ThrowsAsync<Trouble>(() => library.Trust(asked with { Now = asked.Known }, place));
        await Refuses(() => library.Refresh(place));
        Assert.Equal(before, nas.Heard.Count);

        await library.Trust(asked, place);
        Assert.Null((await library.Status(place)).Certificate);
        await library.Refresh(place);
        Assert.Equal("停着的时候写的\n", dav.All["二.md"]);
        // 换回原来那张，又是换了。
        nas.Paper = renewed;
        Assert.True((await Refuses(() => library.Refresh(place))).Certificate is { IsChanged: true });
        await library.Stop();
        Assert.Equal(Print(changed), (await Refuses(() => Open(home, secrets).Refresh(place))).Certificate!.Known!.Fingerprint);
    }

    /// <summary>认了这一台的这一个端口，不等于认了别的：同一张证书换个端口、转到另一台主机都要另外问，密码也不带过去。</summary>
    [Fact]
    public async Task 认了一处不等于认了别处()
    {
        using var key = Papers.Key();
        using var paper = Papers.Own(key);
        var (nas, other) = (Nas(paper, out _), Nas(paper, out var there));
        var library = Open(Scratch(), new Secrets());
        await library.Trust((await Refuses(() => library.AddRemote("家里", At(nas), Password))).Certificate!);
        var place = (await library.AddRemote("家里", At(nas), Password)).Id;
        Assert.Equal(other.Port, (await Refuses(() => library.AddRemote("别处", At(other), Password))).Certificate!.Port);
        Assert.Empty(other.Heard);
        // 取文件的时候转到了另一台。
        nas.Trick = ask => ask.Method == "GET" ? new HttpReply(302, HttpAsk.Table(("location", $"https://localhost:{other.Port}{ask.Url.AbsolutePath}")), []) : null;
        var no = await Refuses(() => library.Refresh(place));
        Assert.Equal((TroubleCode.Untrusted, "localhost", other.Port), (no.Code, no.Certificate!.Host, no.Certificate.Port));
        Assert.Empty(other.Heard);
        Assert.Empty(await library.Docs());
        await library.Trust(no.Certificate, place);
        there.Password = Password;
        other.Trick = ask => new HttpReply(200, HttpAsk.Table(("etag", "\"v1\"")), "春茶\n".Bytes());
        await library.Refresh(place);
        Assert.Equal("春茶\n", (await library.Read("一.md", place)).Text());
        Assert.NotEmpty(other.Heard);
        Assert.DoesNotContain(other.Heard, text => text.Contains(Hidden) || text.Contains("Authorization", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>系统信的不走这条，一句都不问。可是系统信过的一台忽然不信了，也算换了证书。</summary>
    [Fact]
    public async Task 系统信的不问忽然不信了算换过()
    {
        var (root, leaf) = Papers.Signed();
        using var _ = root;
        using var __ = leaf;
        using var key = Papers.Key();
        using var own = Papers.Own(key);
        var nas = Nas(leaf, out var dav);
        var chain = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        chain.CustomTrustStore.Add(root);
        var home = Scratch();
        var vouched = new Vouched(home.Root);
        using var web = new Web(TimeSpan.FromSeconds(5), vouched: vouched) { Chain = chain };
        var remote = new WebDav(new Uri($"https://127.0.0.1:{nas.Port}/dav/笔记"), User, Password, web);
        Assert.Single((await remote.List(default)).Files);
        // 没有认过的记号：要是系统以后不信了，得问。
        nas.Paper = own;
        var no = await Refuses(() => remote.List(default));
        Assert.True(no.Certificate is { IsChanged: true } asked && asked.Known!.Fingerprint == Print(leaf) && asked.Now.Fingerprint == Print(own));
        nas.Paper = leaf;
        Assert.Single((await remote.List(default)).Files);
        Assert.Single(dav.All);
        // 这一家签的，写给别的主机，系统照样不信。
        var (other, wrong) = Papers.Signed("nas.example.com");
        chain.CustomTrustStore.Add(other);
        var odd = Nas(wrong, out var __dav);
        Assert.Equal(["不是写给这个主机名的"], (await Refuses(() => new WebDav(new Uri($"https://127.0.0.1:{odd.Port}/dav/笔记"), User, Password, web).List(default))).Certificate!.Reasons);
    }

    /// <summary>几家固定的绝不给认：没有可以点过去的那一张，也不说是哪一张。</summary>
    [Fact]
    public async Task 几家固定的不给认()
    {
        Assert.False(Vouched.MayAsk(new Origin.OneDrive()) || Vouched.MayAsk(new Origin.Dropbox()) || Vouched.MayAsk(new Origin.Own()));
        foreach (var address in (string[])["https://github.com/a/b", "git@github.com:a/b.git", "https://gitlab.com/a/b", "https://gitee.com/a/b", "https://bitbucket.org/a/b", "https://codeberg.org/a/b", "https://dev.azure.com/a/_git/b", "看不懂"])
        {
            Assert.False(Vouched.MayAsk(new Origin.Git(address)), address);
        }
        Assert.True(Vouched.MayAsk(new Origin.Git("https://git.example.com/a/b")) && Vouched.MayAsk(new Origin.WebDav("https://nas", "")) && Vouched.MayAsk(new Origin.S3("https://s3", "", "b", "", "")));
        using var key = Papers.Key();
        using var paper = Papers.Own(key);
        var nas = Nas(paper, out _);
        // 登录用的那根线、几家网盘自己的那根线，都是这样造的。
        using var wires = new Wires(null, new Vouched(Scratch().Root));
        foreach (var wire in (ITransport[])[wires.Plain, wires.Make(new Origin.OneDrive()), wires.Make(new Origin.Git("https://github.com/a/b"))])
        {
            var no = await Refuses(() => wire.Send(new HttpAsk("GET", new Uri($"https://127.0.0.1:{nas.Port}/"), HttpAsk.Table(("Authorization", "Bearer 秘密")), null), default));
            Assert.Equal((TroubleCode.BadServer, null), (no.Code, no.Certificate));
        }
        Assert.Empty(nas.Heard);
        Assert.NotSame(wires.For(Guid.NewGuid(), new Origin.WebDav("https://nas", "")), wires.For(Guid.NewGuid(), new Origin.WebDav("https://nas", "")));
    }

    /// <summary>自己架的 Git 也一样：打招呼之前就断开。</summary>
    [Fact]
    public async Task 自己架的Git也先问()
    {
        using var key = Papers.Key();
        using var paper = Papers.Own(key);
        var nas = Nas(paper, out _);
        var library = Open(Scratch(), new Secrets());
        var no = await Refuses(() => library.Survey(new Origin.Git($"https://127.0.0.1:{nas.Port}/a/b.git", User: User), Password));
        Assert.Equal(TroubleCode.Untrusted, no.Code);
        Assert.Empty(nas.Heard);
        await library.Trust(no.Certificate!);
        Assert.NotEqual(TroubleCode.Untrusted, (await Refuses(() => library.Survey(new Origin.Git($"https://127.0.0.1:{nas.Port}/a/b.git", User: User), Password))).Code);
        Assert.NotEmpty(nas.Heard);
    }
}
