using System.Text.Json.Serialization;
using Markio.Text;

namespace Markio;

/// <summary>一处来源：一个文件夹，也许还和别处同步着。</summary>
/// <param name="IsReadOnly">只看，不往原件写。</param>
public sealed record Place(PlaceId Id, string Name, Origin Origin, bool IsReadOnly = false)
{
    /// <summary>在这台设备上怎么同步。本机的文件夹用不上。</summary>
    public Habits Habits { get; init => field = value ?? new(); } = new();
}

/// <summary>来源在哪里。</summary>
[JsonDerivedType(typeof(Own), "own")]
[JsonDerivedType(typeof(Folder), "folder")]
[JsonDerivedType(typeof(WebDav), "webdav")]
[JsonDerivedType(typeof(S3), "s3")]
[JsonDerivedType(typeof(Git), "git")]
[JsonDerivedType(typeof(OneDrive), "onedrive")]
[JsonDerivedType(typeof(Dropbox), "dropbox")]
[JsonDerivedType(typeof(Baidu), "baidu")]
[JsonDerivedType(typeof(Alipan), "alipan")]
[JsonDerivedType(typeof(Peer), "peer")]
public abstract record Origin
{
    /// <summary>和别处同步着的，不只是这台电脑上的一个文件夹。</summary>
    public bool IsRemote => this is not (Own or Folder);

    /// <summary>天生只读的网盘来源（百度网盘、阿里云盘），不做上传或写回。</summary>
    public bool IsAlwaysReadOnly => this is Baidu or Alipan;

    /// <summary>应用自己建的文件夹，资源管理器里也看得见。</summary>
    public sealed record Own : Origin;

    /// <summary>用户挑的文件夹：本机的、OneDrive 的、U 盘和网络盘上的。</summary>
    public sealed record Folder(string Path) : Origin;

    public sealed record WebDav(string Address, string User) : Origin;

    public sealed record S3(string Endpoint, string Region, string Bucket, string Prefix, string KeyId) : Origin;

    /// <summary>Git 仓库里的一条分支。</summary>
    /// <param name="Address">网页地址、<c>git@</c> 开头的都认，连上以后换成真正用的那个。</param>
    /// <param name="Branch">空的是对面默认的那一条，连上以后写明是哪一条。</param>
    /// <param name="Path">仓库里的哪个文件夹，空的是整个。</param>
    /// <param name="User">有的地方光有令牌不够，还要账号名。</param>
    /// <param name="Author">提交时写的名字，和 <paramref name="Mail"/> 一样，空着就照账号名写一个。</param>
    public sealed record Git(string Address, string Branch = "", string Path = "", string User = "", string Author = "", string Mail = "") : Origin;

    /// <summary>OneDrive 里的一个文件夹。都空着的是整个盘，拿它去 <see cref="ILibrary.Folders(Origin, string, CancellationToken)"/> 往里挑。</summary>
    /// <param name="Id">文件夹的编号，改了名、挪了地方也还是它。不给人看。</param>
    /// <param name="Path">在盘里的位置，给人看的。</param>
    /// <param name="IsChina">世纪互联的那一种，登录用 <see cref="Services.China"/>。</param>
    public sealed record OneDrive(string Id = "", string Path = "", bool IsChina = false) : Origin;

    /// <summary>Dropbox 里的一个文件夹。</summary>
    /// <param name="Path">像 <c>/笔记</c>，空的是整个。</param>
    /// <param name="Account">是谁的，连上以后补上。</param>
    public sealed record Dropbox(string Path = "", string Account = "") : Origin;

    /// <summary>百度网盘里的一个文件夹（只读，不做上传或写回）。</summary>
    public sealed record Baidu(string Path = "", string Account = "") : Origin;

    /// <summary>阿里云盘里的一个文件夹（只读，不做上传或写回）。</summary>
    public sealed record Alipan(string Id = "", string Path = "", string Drive = "") : Origin;

    /// <summary>自己另一台设备上开着的正本（双向 TLS + 六位短码核对）。</summary>
    /// <param name="Address">主机加端口（或包含子夹路径的地址），如 <c>192.168.1.18:48721</c>。</param>
    /// <param name="Spki">配对时核对并钉死的正本端公钥 SPKI SHA-256（64 位小写十六进制）。</param>
    /// <param name="Device">对面设备的名字，给人看的。</param>
    public sealed record Peer(string Address, string Spki, string Device = "") : Origin;
}

/// <summary>一处来源这会儿怎么样。</summary>
public sealed record PlaceStatus
{
    public bool IsSyncing { get; init; }
    public bool IsIndexing { get; init; }
    public DateTimeOffset? LastSynced { get; init; }

    /// <summary>没同步成的原因，一句能给人看的话。</summary>
    public string? Trouble { get; init; }

    /// <summary>没同步成是哪一种原因，照它带人去修。只是一两个文件的事，这里是空的。</summary>
    public TroubleCode? Kind { get; init; }

    /// <summary>对面不让写了（受保护的分支这类），它的原话。这时只收不发，人点了再试才接着发。</summary>
    public string? Refused { get; init; }

    /// <summary>对面让歇一会儿（<see cref="TroubleCode.Busy"/>），到这个时候自己再试。</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>还要歇几秒，一秒跳一次：跳的时候会说一声 <see cref="LibraryEvent.Status"/>，照着重画就行。不在歇着的是空的。</summary>
    public int? Left { get; init; }

    /// <summary>还要歇几秒，不在歇着的是空的。到点了、还没开始试的那一下是零。</summary>
    public int? Seconds(DateTimeOffset? now = null) => Until is { } end ? (int)Math.Clamp(Math.Ceiling((end - (now ?? DateTimeOffset.UtcNow)).TotalSeconds), 0, int.MaxValue) : null;

    /// <summary>没同步成的原因，照这一刻说：还要歇几秒是一直在变的。</summary>
    public string? Why(DateTimeOffset? now = null) => Seconds(now) switch { null => Trouble, 0 => "正要再试", { } left => $"过 {left} 秒再试" };

    /// <summary>这一趟要做的不少，做到第几件了。几件小事一眨眼就完，不说。</summary>
    public Progress? Progress { get; init; }

    /// <summary>对面少了一大批，等人确认是不是真删了：确认之前两边都不删。</summary>
    public Values<string> Held { get; init; }

    /// <summary>系统不信对面的证书，等人看一眼。认了用 <see cref="ILibrary.Trust"/>。</summary>
    public CertificateQuestion? Certificate { get; init; }

    /// <summary>说好了只发的时候，对面多出来、改过、删掉的，都没有跟，和各自的原因。</summary>
    public Values<Untouched> Unfollowed { get; init; }

    /// <summary>还有几个附件没取到这台设备上。</summary>
    public int Later { get; init; }

    /// <summary>对面有、这里不碰的：链接、别的仓库、名字看不懂的这些。原样留在对面，不算出错。</summary>
    public Values<Untouched> Untouched { get; init; }

    /// <summary>
    /// 要不要人来管。密码不对、文件夹没了，等多久都好不了；连不上的多半过一会儿自己就好，一整天都没好才说。
    /// </summary>
    public bool NeedsYou(DateTimeOffset? now = null) => Kind switch
    {
        TroubleCode.BadCredentials or TroubleCode.NotFound or TroubleCode.NoPermission or TroubleCode.Untrusted => true,
        TroubleCode.Offline or TroubleCode.Slow or TroubleCode.BadServer => LastSynced is not { } last || last < (now ?? DateTimeOffset.UtcNow).AddDays(-1),
        TroubleCode.Busy => LastSynced < (now ?? DateTimeOffset.UtcNow).AddDays(-1),
        _ => false,
    };
}

/// <summary>对面有、这里不碰的一个。</summary>
public sealed record Untouched(string Path, string Why);

/// <summary>一共 <paramref name="All"/> 件，做完了 <paramref name="Done"/> 件。</summary>
public sealed record Progress(int Done, int All);

/// <summary>取附件取到了多少字节。<paramref name="All"/> 是一共多少，对面没说的是空的。</summary>
public sealed record Fetched(long Done, long? All);

/// <summary>换到另一个文件夹的话，原来的 <paramref name="Known"/> 篇里有 <paramref name="Found"/> 篇在那里找得到。</summary>
public sealed record Overlap(int Found, int Known)
{
    /// <summary>多半指错了地方，先问一句。</summary>
    public bool IsDoubtful => Found * 2 < Known;
}

/// <summary>换了地址以后，那里是不是还是原来那一处。</summary>
/// <param name="IsSame">就是它：以前说好的都还算。</param>
/// <param name="Found">原来的 <paramref name="Known"/> 个文件里，那里找得到几个，<paramref name="Equal"/> 是连版本都一样的。</param>
public sealed record Likeness(bool IsSame, int Found, int Known, int Equal)
{
    /// <summary>多半指错了地方，先问一句。真换过去，两边会合到一起，谁也不删。</summary>
    public bool IsDoubtful => !IsSame && Found * 2 < Known;
}

/// <summary>文档颜色标记（写在属性 <c>color: red | orange | yellow | green | blue | gray</c> 里）。</summary>
public enum DocColor
{
    Red,
    Orange,
    Yellow,
    Green,
    Blue,
    Gray,
}

public static class DocColorExtensions
{
    public static string ToTag(this DocColor color) => color switch
    {
        DocColor.Red => "red",
        DocColor.Orange => "orange",
        DocColor.Yellow => "yellow",
        DocColor.Green => "green",
        DocColor.Blue => "blue",
        _ => "gray",
    };

    public static DocColor? ParseTag(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "red" => DocColor.Red,
        "orange" => DocColor.Orange,
        "yellow" => DocColor.Yellow,
        "green" => DocColor.Green,
        "blue" => DocColor.Blue,
        "gray" => DocColor.Gray,
        _ => null,
    };
}

/// <summary>列表和书架上的一篇。</summary>
/// <param name="Path">在来源里的位置，用 <c>/</c> 隔开。</param>
/// <param name="Name">标题，没有就是文件名。</param>
/// <param name="Excerpt">去掉标记的开头。</param>
/// <param name="Words">去掉空白的字数。</param>
/// <param name="Original">自己是合不上时留下的另一份，这是原来那一篇。</param>
public sealed record DocCard(
    DocId Id, PlaceId Place, string Path, string Name, string Excerpt, DateTimeOffset Modified, DateTimeOffset? Opened = null, int Words = 0,
    DocId? Original = null, int? Order = null, bool IsPinned = false, DocColor? Color = null,
    IReadOnlyDictionary<string, FrontValue>? Props = null)
{
    private static readonly IReadOnlyDictionary<string, FrontValue> EmptyProps = new Dictionary<string, FrontValue>();

    /// <summary>全部 YAML 属性（供按属性查和属性表使用）。</summary>
    public IReadOnlyDictionary<string, FrontValue> AllProps => Props ?? EmptyProps;

    /// <summary>文件名，不带扩展名。</summary>
    public string Stem => Paths.Stem(Path);

    /// <summary>所在的文件夹，最外面是空的。</summary>
    public string Folder => Paths.Folder(Path);

    public string File => Paths.Name(Path);

    /// <summary>是 Markdown。别的文字文件只有源码可看。</summary>
    public bool IsDoc => Paths.IsDoc(Path);

    /// <summary>直接打开的一个文件，不在哪个来源里。</summary>
    public bool IsLoose => Place == Id;
}

/// <summary>挪好了。<paramref name="Path"/> 是真正用的位置，<paramref name="Links"/> 是改了几篇里的链接。</summary>
public sealed record Moved(string Path, int Links);

/// <summary>搜到、引用到的一处。</summary>
/// <param name="Snippet">命中的那一段，<paramref name="Marks"/> 是要标出来的地方。</param>
/// <param name="Range">这一段在原文的哪里。只有题目对得上时没有。</param>
/// <param name="WordRange">命中词在原文里的精确位置，跳过去时优先落在它上面。</param>
public sealed record Found(DocCard Card, string Snippet, Values<Span> Marks, Span? Range, Span? WordRange = null)
{
    /// <summary>跳过去时用的位置：有精确命中词就用词的位置，没有就回退到整段。</summary>
    public Span? JumpRange => WordRange ?? Range;

    /// <summary>这一段全部的字，和照整篇洗过的那一份。</summary>
    internal (string Text, string? Sent)? Whole { get; init; }

    /// <summary>当成能回答问题的一段。摘录是截短了给人看的，前面的“密码：”也许已经截掉了，不能拿去发。</summary>
    internal Passage? Passage => Range is { } range && Whole is var (text, sent) ? new Passage(Card, "", text, range, 0, 0, Snippet, Marks) { Sent = sent } : null;
}

/// <summary>能回答一个问题的一段。</summary>
/// <param name="Section">在哪一节里，没有就是空的。</param>
/// <param name="Range">在原文的哪里，跳过去用。</param>
/// <param name="Cover">问题里要紧的词，这一段里有几成。</param>
/// <param name="Quote">最相关的一两句，<paramref name="Marks"/> 是问到的字。</param>
public sealed record Passage(DocCard Card, string Section, string Text, Span Range, double Score, double Cover, string Quote, Values<Span> Marks)
{
    /// <summary>特别长的一段，发出去的时候最多给这么多。</summary>
    private const int Most = 4_000;

    /// <summary>照整篇洗过的，和 <see cref="Text"/> 不一样的才有。</summary>
    public string? Sent { get; init; }

    /// <summary>能发出去的那一份。特别长的只给头一处问到的前后。</summary>
    internal Chat.Cleaned Given
    {
        get
        {
            var all = Chat.Cleaned.Stored(Text, Sent);
            if (Chat.Budget.Size(all) <= Most) return all;
            var at = Marks.Count > 0 ? all.Text.IndexOf(Quote[Marks[0].Start..Marks[0].End], StringComparison.Ordinal) : 0;
            return Chat.Budget.Fit(all.Tail(at - 200), Most).Kept;
        }
    }
}

/// <param name="Match">找到的能不能当答案。</param>
public sealed record Sought(Chat.Match Match, IReadOnlyList<Passage> Found);

/// <summary>提议的一处改动，人点了才写。</summary>
/// <param name="Old">原来的文字，要和原文一字不差、只有一处。加在末尾、新建的没有。</param>
/// <param name="New">换成的、加上的，新建的是全文。</param>
public sealed record Proposal(Guid Id, ProposalKind Kind, PlaceId Place, string Path, string Old, string New)
{
    /// <summary>照它改过的样子，换不了的是空的。</summary>
    public string? Applied(string text)
    {
        if (Kind == ProposalKind.Append) return Joined(text, New);
        var at = Old.Length == 0 ? -1 : text.IndexOf(Old, StringComparison.Ordinal);
        return at < 0 || text.IndexOf(Old, at + 1, StringComparison.Ordinal) >= 0 ? null : string.Concat(text.AsSpan(0, at), New, text.AsSpan(at + Old.Length));
    }

    /// <summary>加在末尾，和前面隔一个空行。</summary>
    internal static string Joined(string text, string more)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var words = more.EvenLines().Trim('\n').Replace("\n", newline);
        return text.TrimEnd().Length == 0 ? words + newline : $"{text.TrimEnd()}{newline}{newline}{words}{newline}";
    }
}

public enum ProposalKind { Edit, Append, Create }

public sealed record TagCount(string Name, int Count);

/// <param name="Mark">方括号里那个字的位置。</param>
public sealed record Todo(DocCard Card, string Text, int Mark);

public sealed record OldVersion(long Id, DateTimeOffset Date, string Text);

/// <summary>打开的一篇：文字，和它对应磁盘上的哪一版。</summary>
public sealed record OpenedDoc(DocCard Card, string Text, string Version)
{
    /// <summary>
    /// 上次没存进去的字。接着它写：正写着的是它的 <see cref="Rescue.Text"/>，从它的 <see cref="Rescue.Base"/> 算起，磁盘上的当成别处来的。
    /// </summary>
    public Rescue? Rescue { get; init; }

    /// <summary>磁盘上是什么编码、怎么换行。</summary>
    public Coding Coding { get; init; } = new();
}

/// <summary>扔进回收站的一个文件，<paramref name="Path"/> 是它原来的位置，<paramref name="Title"/> 是文档里写的标题。</summary>
public sealed record Binned(PlaceId Place, string Path, DateTimeOffset Date, string? Title = null)
{
    public bool IsDoc => Paths.IsDoc(Path);

    /// <summary>文档叫标题，没写就叫文件名，不带扩展名。图片这些带着。</summary>
    public string Name => Title ?? (IsDoc ? Paths.Stem(Path) : Paths.Name(Path));

    public string Folder => Paths.Folder(Path);
}

public abstract record SaveResult
{
    public sealed record Written(string Version) : SaveResult;

    /// <summary>磁盘上已经是别处来的新内容。合好再存，绝不盖掉。</summary>
    public sealed record ChangedOnDisk(string Text, string Version) : SaveResult;
}

public abstract record LibraryEvent
{
    /// <summary>列表变了。</summary>
    public sealed record Docs(PlaceId Place) : LibraryEvent;

    public sealed record Status(PlaceId Place) : LibraryEvent;

    /// <summary>没取的附件取来了，用到它的地方可以重新画。</summary>
    public sealed record Arrived(PlaceId Place, string Path) : LibraryEvent;

    /// <summary>这一篇在别处被改过，正开着的要并进来。</summary>
    public sealed record Incoming(DocId Doc) : LibraryEvent;
}

/// <summary>索引里的一段。</summary>
/// <param name="Hash">照内容算的，内容一样就一样。</param>
public sealed record PartMark(long Key, long Hash);

/// <param name="Sent">照整篇洗过的，和 <paramref name="Text"/> 一样的是空的。发出去只用它。</param>
public sealed record PartText(long Key, long Hash, string Title, string Section, string Text, string? Sent = null);

/// <summary>放密码的地方。Windows 上是凭据管理器。可能从任何线程上来问。</summary>
public interface ISecretStore
{
    string? Secret(string name);

    /// <summary>空的就是删掉。</summary>
    void Set(string name, string? secret);
}
