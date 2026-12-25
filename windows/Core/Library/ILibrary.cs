using Markio.Text;

namespace Markio;

/// <summary>
/// 所有来源合成的一个库。文件是原件，目录和索引丢了可以重建。
/// </summary>
/// <remarks>
/// 哪个线程都能叫，没弄成就抛 <see cref="Trouble"/>。要写的开了头就会做完，等的人走了也不会写到一半。
/// </remarks>
public interface ILibrary : IAsyncDisposable
{
    /// <summary>发生了什么，界面据此重新取。在后台线程上叫，听的人别在里面等库的回答。</summary>
    event Action<LibraryEvent>? Happened;

    Task<IReadOnlyList<Place>> Places();
    Task<PlaceStatus> Status(PlaceId place);

    /// <summary>来源在这台电脑上的文件夹。</summary>
    Task<string> Location(PlaceId place);

    /// <summary>在应用自己的地方开一处来源。</summary>
    Task<Place> AddOwn(string name);

    /// <param name="name">不给就用文件夹的名字。</param>
    Task<Place> AddFolder(string path, string? name = null);

    /// <summary>
    /// 连得上才加进来，密码不对、地址不通都会抛 <see cref="Trouble"/>。系统不信对面的证书时报 <see cref="TroubleCode.Untrusted"/>，密码还没有发出去：
    /// 把 <see cref="Trouble.Certificate"/> 给人看，认了叫 <see cref="Trust"/>，再来一遍。
    /// </summary>
    /// <param name="habits">一连上就照它来。不给的，以前连过这一处的还照以前的，不然两边都同步。</param>
    Task<Place> AddRemote(string name, Origin origin, string secret, Habits? habits = null);

    /// <summary>就认这一张证书。</summary>
    /// <param name="place">已经连着的来源要写明是哪一处，换过的证书只能这样认。认完马上接着同步。</param>
    Task Trust(CertificateQuestion question, PlaceId? place = null);

    // 登录。换来的 Grant.Secret 当密码交给 AddRemote、Reconnect。

    /// <summary>用系统浏览器登录。在本机等它回来，五分钟没回来、点了不同意都会抛 <see cref="Trouble"/>。</summary>
    /// <param name="app">名单里没有编号的，要人填自己登记的。</param>
    /// <param name="open">把网页打开。</param>
    Task<Grant> SignIn(Service service, string? app, Func<Uri, Task> open, CancellationToken cancel = default);

    /// <summary>到网页上去填几位字的那种登录，先要这几位。</summary>
    Task<DeviceCode> AskCode(Service service, string? app, CancellationToken cancel = default);

    /// <summary>等人在网页上填好那几位。</summary>
    Task<Grant> SignIn(DeviceCode code, CancellationToken cancel = default);

    /// <summary>连接之前看看这个仓库：有哪些分支，这条分支上有哪些文件夹。地址先用 <see cref="GitAddress.Read"/> 认一遍。</summary>
    Task<GitRepo> Survey(Origin.Git origin, string secret, CancellationToken cancel = default);

    /// <summary>
    /// 连接之前挑文件夹：<paramref name="at"/> 里面这一层有哪些。从 <c>new Origin.OneDrive()</c>、<c>new Origin.Dropbox()</c>、填好了地址的 WebDAV、S3、Git 起，点进哪个就把它的
    /// <see cref="CloudFolder.Origin"/> 再给过来；挑好了拿这个去 <see cref="AddRemote"/>。
    /// </summary>
    /// <param name="secret">人填的密码，或者登录换来的 <see cref="Grant.Secret"/>。</param>
    Task<IReadOnlyList<CloudFolder>> Folders(Origin at, string secret, CancellationToken cancel = default);

    /// <summary>在 <paramref name="at"/> 里面新建一个文件夹。Git 里没有空文件夹，放进第一个文件时才真的有。</summary>
    Task<CloudFolder> MakeFolder(string name, Origin at, string secret, CancellationToken cancel = default);

    /// <summary>已经连着的来源换个文件夹，不用重新登录。挑好了去 <see cref="Reconnect"/>，密码空着。</summary>
    Task<IReadOnlyList<CloudFolder>> Folders(Origin at, PlaceId place, CancellationToken cancel = default);
    Task<CloudFolder> MakeFolder(string name, Origin at, PlaceId place, CancellationToken cancel = default);

    /// <summary>对面不让写、改成只收了的来源，再试一次能不能写。</summary>
    Task Retry(PlaceId place);

    /// <summary>换到这个地址的话，是不是还是原来那一处。<see cref="Likeness.IsDoubtful"/> 的先问一句再 <see cref="Reconnect"/>。只是看看，什么都不动。</summary>
    /// <param name="secret">空着就用原来的。</param>
    Task<Likeness> Compare(PlaceId place, Origin origin, string? secret);

    /// <summary>
    /// 改地址、换密码。先连上试一遍，成了才记下，不成就还是老样子。只是换了个地址、还是那一处的接着算；换到了另一处的，两边重新对一遍，谁也不删。
    /// 编号不变，以前的版本都还在。
    /// </summary>
    /// <param name="secret">空着就是没换，用原来的。</param>
    Task Reconnect(PlaceId place, Origin origin, string? secret);

    /// <summary>换到这个文件夹的话，原来的文档里有几篇在那里找得到。对得上的太少，先问一句再换。只是看看，什么都不动。</summary>
    Task<Overlap> Overlap(PlaceId place, string path);

    /// <summary>用户选的文件夹挪了地方，重新指给它。编号不变，以前的版本都还在。</summary>
    Task Relocate(PlaceId place, string path);
    Task Rename(PlaceId place, string name);
    Task SetReadOnly(PlaceId place, bool isReadOnly);

    // 一处来源自己的设置

    /// <summary>
    /// 改这台设备上怎么同步，现在的在 <see cref="Place.Habits"/>。正传着的先停稳再换。两边的文件都不动：不管了的只是不再同步，重新管回来时两边合到一起。
    /// </summary>
    Task SetHabits(PlaceId place, Habits habits);

    /// <summary>勾文件夹的那一页：两边一共有哪些文件夹，各自勾没勾、在不在。</summary>
    Task<FolderChoices> FolderChoices(PlaceId place);

    /// <summary>
    /// 把没取的附件取下来，不管是不是按流量算钱。取好了会说一声 <see cref="LibraryEvent.Arrived"/>。已经在这台设备上的不用取。
    /// </summary>
    /// <param name="cancel">不要了。别的地方也在等同一个的，那边接着取。</param>
    Task Fetch(string path, PlaceId place, IProgress<Fetched>? progress = null, CancellationToken cancel = default);

    /// <summary>几个一起取，进度是合在一起的。</summary>
    Task Fetch(IReadOnlyList<string> paths, PlaceId place, IProgress<Fetched>? progress = null, CancellationToken cancel = default);

    /// <summary>同步记录，新的在前。什么都没做的不在里面，留三十天、最多两千趟。</summary>
    /// <param name="before">往下翻：只要比这一趟更早的，写它的 <see cref="SyncPass.Id"/>。</param>
    Task<IReadOnlyList<SyncPass>> SyncLog(PlaceId place, int most = 100, long? before = null);

    /// <summary>那一趟里的一个个文件。</summary>
    Task<IReadOnlyList<SyncStep>> SyncLog(PlaceId place, SyncPass pass);

    /// <summary>整份记录写成文字，给人存成文件。没有正文、账号和令牌。</summary>
    Task<string> SyncLogText(PlaceId place);

    /// <summary>自己设备之间直连的正本开关、六位码配对与已配对设备管理。</summary>
    Task<PeerHostSnapshot> StartPeerHost(PlaceId place, int port = 0) => Task.FromException<PeerHostSnapshot>(new Trouble(TroubleCode.Other, "不支持正本直连服务"));
    Task<PeerHostSnapshot> StopPeerHost(PlaceId place) => Task.FromResult(new PeerHostSnapshot());
    Task<PeerHostSnapshot> PeerHostStatus(PlaceId place) => Task.FromResult(new PeerHostSnapshot());
    Task<PeerHostSnapshot> OpenPeerPairing(PlaceId place, int port = 0) => Task.FromException<PeerHostSnapshot>(new Trouble(TroubleCode.Other, "不支持正本直连服务"));
    Task<PeerHostSnapshot> ClosePeerPairing(PlaceId place) => Task.FromResult(new PeerHostSnapshot());
    Task<PeerHostSnapshot> ApprovePeerPairing(PlaceId place, string session, bool matched) => Task.FromException<PeerHostSnapshot>(new Trouble(TroubleCode.Other, "不支持正本直连服务"));
    Task<PeerHostSnapshot> RemovePairedPeer(string spki, PlaceId place) => Task.FromResult(new PeerHostSnapshot());
    Task<PeerPairingSession> BeginPeerPairing(string host, string? expectedSpki = null, string ticket = "", CancellationToken cancel = default) =>
        Task.FromException<PeerPairingSession>(new Trouble(TroubleCode.Other, "不支持设备配对"));
    Task<Origin.Peer?> ConfirmPeerPairing(PeerPairingSession pairing, bool matched, CancellationToken cancel = default) =>
        Task.FromException<Origin.Peer?>(new Trouble(TroubleCode.Other, "不支持设备配对"));

    /// <summary>断开。原来的文件都不动。</summary>
    Task Remove(PlaceId place);
    Task Refresh(PlaceId place);

    /// <summary>这台电脑上写过、还没传出去的有几个。要把文件都看一眼，断开之前、打开菜单时才问。</summary>
    Task<int> Unsent(PlaceId place);

    /// <summary>对面少了一大批，是不是真删了由人来答。</summary>
    Task AnswerHeld(PlaceId place, bool isGone);

    /// <summary>最近改的在前。</summary>
    Task<IReadOnlyList<DocCard>> Docs();
    Task<DocCard> Create(PlaceId place, string folder, string name, string text);

    /// <summary>一篇的名字、在哪里。不进书架的文字文件、直接打开的也问得到。</summary>
    Task<DocCard> Card(DocId id);

    /// <param name="isQuiet">不算“最近打开过”，换掉正开着的那一份时用。</param>
    Task<OpenedDoc> Open(DocId id, bool isQuiet = false);

    /// <summary>
    /// 打开来源里的任何一个文字文件，文档也行。以后读、存、改名、以前的版本都用它的编号，和文档一样。不是文字的、认不出编码的报
    /// <see cref="TroubleCode.Unreadable"/>，后一种可以给个 <paramref name="encoding"/> 再试。
    /// </summary>
    Task<OpenedDoc> Open(string path, PlaceId place, TextEncoding? encoding = null);

    /// <summary>用别的编码重新读，这次打开应用期间都照它读。读不通就抛，文件和原来的读法都不动。</summary>
    Task<OpenedDoc> Reopen(DocId id, TextEncoding encoding);

    /// <summary>一个文件的编号。同一个文件每次都一样，改了名也还是它。</summary>
    Task<DocId> IdOf(string path, PlaceId place);

    /// <param name="version">打开或上次存完时的那一版，磁盘上已经不是它就不写。</param>
    /// <param name="coding">照它写，换行也照它统一，有字存不进去就报 <see cref="TroubleCode.Unencodable"/>，不写。不给就原来是什么还是什么，写不进去的改用 UTF-8。</param>
    Task<SaveResult> Save(DocId id, string text, string version, Coding? coding = null);

    // 来源以外的文件

    /// <summary>
    /// 打开一个文件：资源管理器里双击的、“打开文件”里挑的。不看它旁边有什么，也不在旁边留下东西。已经在哪个来源里的，就是那里面的那一篇。
    /// </summary>
    Task<DocCard> OpenFile(string file, TextEncoding? encoding = null);

    /// <summary>这个文件是哪个来源里的哪一篇，都不是就是空的。</summary>
    Task<DocId?> Find(string file);

    /// <summary>把别处的一个抄进来，撞名就编号。原来那份不动。</summary>
    Task<DocCard> Bring(string file, PlaceId place, string folder);

    /// <summary>写成另一个文件，打开它。那里已经有东西的，<paramref name="isReplacing"/> 是真才换掉，不然报 <see cref="TroubleCode.Exists"/>。</summary>
    Task<DocCard> SaveAs(string text, Coding coding, string file, bool isReplacing = false);

    /// <summary>直接打开的几个，别的软件可能改过。回到窗口时叫一声，变过的会说 <see cref="LibraryEvent.Incoming"/>。</summary>
    Task LookAgain();

    // 文件树

    /// <summary>
    /// 一处来源的全部文件。刚打开应用时先给上次记得的（<see cref="FileTree.IsPartial"/>），看完磁盘会说一声 <see cref="LibraryEvent.Docs"/>，再来要一份就全了。
    /// </summary>
    Task<FileTree> Tree(PlaceId place);

    /// <summary>在磁盘上的整个路径。</summary>
    Task<string> FileOf(DocId id);

    /// <summary>建一个文件夹，哪一层都行，上面几层没有的一起建。返回真正用的位置。</summary>
    Task<string> MakeFolder(string path, PlaceId place);

    /// <summary>整个文件夹改名或挪地方，链接跟着改。返回真正用的位置。</summary>
    Task<string> MoveFolder(string path, string goal, PlaceId place);

    /// <summary>连里面的附件一起进回收站，都能还原。</summary>
    Task TrashFolder(string path, PlaceId place);

    /// <summary>任何一个文件改名、挪地方，不只文档，引用它的链接一起改。</summary>
    Task<Moved> Move(string path, string goal, PlaceId place);

    /// <summary>任何一个文件进回收站。</summary>
    Task Trash(string path, PlaceId place);

    /// <summary>再来一份，放在旁边，名字往后编号。返回放在了哪里。</summary>
    Task<string> Duplicate(string path, PlaceId place);

    // 全库查找和替换

    /// <summary>
    /// 照字面一个个文件找，照树里从上到下给出来。取一个找一点，停下不取就停在那里；取消了马上停。看的是磁盘上的，正在打的字先存好再来找。
    /// </summary>
    /// <param name="scope">空的是全部来源。</param>
    /// <param name="only">只看哪些文件。</param>
    /// <exception cref="Trouble">正则写错了，头一次取的时候报。</exception>
    IAsyncEnumerable<FileHits> Grep(Query query, Scope? scope = null, Glob? only = null, CancellationToken cancel = default);

    /// <summary>
    /// 找到的都换掉。去掉了几处、几个文件的，就把剩下的给过来。每个文件重新读、重新找，对不上的整个跳过；旧的一版都留在“以前的版本”里。
    /// </summary>
    Task<ReplaceReport> Replace(IReadOnlyList<FileHits> files, Query query, string words, CancellationToken cancel = default);

    /// <summary>
    /// 人点过头的几处改动，一次写进去。写之前每个文件重新读，对不上的那一处跳过、说出来；旧的一版都留着，能用 <see cref="Undo"/> 一次改回去。
    /// </summary>
    Task<ReplaceReport> Apply(IReadOnlyList<Proposal> all, CancellationToken cancel = default);

    /// <summary>刚才那一次全部改回去。后来又改过的跳过，说出来。给出来的也能再撤销，就是重做。</summary>
    Task<ReplaceReport> Undo(ReplaceReport report, CancellationToken cancel = default);

    /// <summary>全库改一个标签，<c>#项目</c> 改了，<c>#项目/甲</c> 跟着改。</summary>
    Task<ReplaceReport> RenameTag(string old, string now, CancellationToken cancel = default);

    // 标题换说法、带走几篇

    /// <summary>第几个标题（从 0 数起）改叫 <paramref name="name"/>，指着它的链接都在哪里。只是看看，什么都不写。</summary>
    Task<Retitling> Retitling(DocId id, int heading, string name);

    /// <summary>
    /// 标题已经在正文里改好、存好了，<paramref name="was"/> 是改之前的那些标题。认不出改的是哪一个，或者没有要跟着改的，就是空的。
    /// </summary>
    Task<Retitling> Retitling(DocId id, IReadOnlyList<Heading> was);

    /// <summary>
    /// 照看过的改，<paramref name="leaving"/> 是去掉的几处的 <see cref="Markio.Retitling.Line.Id"/>。看过以后又变了的跳过，说出来；
    /// 标题在的那一篇没改成，就一处都不动。能用 <see cref="Undo"/> 一次改回去。
    /// </summary>
    Task<ReplaceReport> Retitle(Retitling plan, IReadOnlySet<string>? leaving = null, CancellationToken cancel = default);

    /// <summary>带走几篇的话都有哪些要抄，什么都不写。</summary>
    /// <param name="withLinked">它们链接到的文档也带一层。</param>
    Task<Outgoing> Outgoing(IReadOnlyList<DocId> docs, bool withLinked = false, CancellationToken cancel = default);

    /// <summary>
    /// 抄到 <paramref name="folder"/> 里面一个新的文件夹，返回它在哪里。名字有人用了就往后编号；取消了、出了错，一个文件都不留下。
    /// </summary>
    /// <param name="leaving">去掉不带的附件。</param>
    Task<string> HandOff(Outgoing plan, string folder, string name, IReadOnlySet<string>? leaving = null, IProgress<(int Done, int All)>? progress = null,
        CancellationToken cancel = default);

    // 收藏、最近打开、上次开着什么

    /// <summary>收藏的，先收藏的在前。不在了的不列，回来了还在。</summary>
    Task<IReadOnlyList<Star>> Stars();
    Task SetStar(bool isOn, string path, PlaceId place);

    /// <summary>最近打开的在前，最多五十个。</summary>
    Task<IReadOnlyList<Recent>> Recents();

    /// <param name="id">空的是全部忘掉。</param>
    Task ForgetRecent(DocId? id = null);

    /// <summary>上次开着什么。改过名的换成现在的位置，不在了的去掉。头一次用、读不出来是空的。</summary>
    Task<Session?> LastSession();

    /// <summary>记下现在开着什么。随便多勤都行，一秒里只写一次。</summary>
    Task Remember(Session now);

    /// <summary>没存进去的，最近写的在前。每一份都要让人看得见。</summary>
    Task<IReadOnlyList<Rescue>> Rescues();

    /// <summary>没存进去：先留一份在应用自己这里。连这里也写不下就抛 <see cref="Trouble"/>。</summary>
    Task Keep(Rescue one);

    /// <summary>那一篇的底稿不要了：字已经存进去，或者改回了原样。</summary>
    Task Discard(DocId id);

    /// <summary>原来那一篇已经打不开了：照原来的名字在 <paramref name="place"/> 另写一篇，写成了才清掉底稿。</summary>
    Task<DocCard> Rebuild(Rescue one, PlaceId place);

    /// <summary>和正写着的合不到一起，别处的那份放在旁边，名字里写明是冲突的。</summary>
    Task<DocCard> SetAside(DocId id, string text);

    /// <summary>改名、挪地方，连着的链接一起改。返回改了几篇。</summary>
    Task<int> Move(DocId id, string path);

    /// <summary>进这个来源的回收站，能还原。</summary>
    Task Trash(DocId id);

    /// <summary>离开了这一篇，字都存好了。攒着推的来源（Git）不再等停笔，有要传的马上去传，不等它传完。</summary>
    Task Depart(DocId id);

    /// <summary>写完离开时收拾一下还叫“未命名”的：一个字都没写过就不留，写了的拿开头那句当名字。</summary>
    Task Tidy(DocId id);

    /// <summary>各处的回收站里有什么，最近扔的在前。设成只看不改的来源放不回去，不列。</summary>
    Task<IReadOnlyList<Binned>> Binned();
    Task Restore(Binned one);

    /// <summary>真的删掉，找不回来了。</summary>
    Task EmptyBin();
    Task<IReadOnlyList<OldVersion>> History(DocId id);

    /// <summary>两份合不上的，留下一份的文字作原件，另一份进回收站。</summary>
    Task Settle(DocId copy, bool keepCopy);

    /// <summary>放进一个附件，返回它在来源里的位置。名字撞了自动加编号。</summary>
    Task<string> Attach(byte[] data, string name, string folder, PlaceId place);
    Task Write(byte[] data, string path, PlaceId place);
    Task<byte[]> Read(string path, PlaceId place);

    /// <summary>正文里写的目标对应哪个文件。</summary>
    Task<string?> Locate(string target, DocId from);

    /// <summary>正文里写的链接指向哪几篇，近的在前。</summary>
    Task<IReadOnlyList<DocCard>> Follow(string target, DocId from);
    Task<IReadOnlyList<Found>> Search(string query, int limit = 50);

    /// <summary>找能回答 <paramref name="question"/> 的几段，像的在前。不用模型，照字面打分。</summary>
    /// <param name="scope">空的是全部来源。</param>
    /// <param name="near">意思相近的那几段和像几成，照 <see cref="PartMark.Hash"/> 记。给了就和字面的合着排。</param>
    Task<Sought> Ask(string question, int most = 12, Scope? scope = null, IReadOnlyDictionary<long, double>? near = null);

    /// <summary>索引里现在一共有哪几段。</summary>
    Task<IReadOnlyList<PartMark>> Parts();

    /// <summary>照给的先后，已经不在了的不给。</summary>
    Task<IReadOnlyList<PartText>> Parts(IReadOnlyList<long> keys);
    Task<IReadOnlyList<Found>> Backlinks(DocId id);
    Task<IReadOnlyList<TagCount>> Tags();
    Task<IReadOnlyList<DocCard>> Docs(string tag);
    Task<IReadOnlyList<Todo>> Todos();

    /// <summary>盘点一处来源里的全部附件（连同正打开编辑的草稿 <paramref name="openDrafts"/> 一起算）。</summary>
    Task<IReadOnlyList<AttachmentUsage>> Attachments(PlaceId place, IReadOnlyDictionary<DocId, string>? openDrafts = null) =>
        Task.FromResult<IReadOnlyList<AttachmentUsage>>([]);

    /// <summary>跨来源挪动一篇文档：先在目标来源写好正文与引用的本地附件、核对落盘内容一致，再把原来源里的放进回收站。</summary>
    Task<DocCard> MoveAcrossPlaces(DocId id, PlaceId targetPlace, string targetFolder = "") =>
        Task.FromException<DocCard>(new Trouble(TroubleCode.Other, "不支持跨来源挪动"));

    /// <summary>按月份统计整个资料库每月写了多少字和多少篇。</summary>
    Task<IReadOnlyList<MonthlyWriting>> MonthlyWritingStats() =>
        Task.FromResult<IReadOnlyList<MonthlyWriting>>([]);

    /// <summary>资料库内部元数据目录（无本地目录的测试替身返回空）。</summary>
    string? HomeDirectory => null;

    /// <summary>把预览好的导入方案真正写进指定来源，并记录增量重导账本。</summary>
    Task<ImportOutcome> ExecuteImport(ImportPlan plan, PlaceId place, ImportLedger ledger, Func<bool>? isCancelled = null) =>
        Task.FromException<ImportOutcome>(new Trouble(TroubleCode.Other, "不支持导入"));

    /// <summary>底部“撤销”：把刚导入的一批文档、导入记录与附件整批放进回收站。</summary>
    Task UndoImportBatch(IReadOnlyList<string> createdPaths, PlaceId place) => Task.CompletedTask;

    /// <summary>检查当前来源连接的服务端是否已配置微信公众号草稿箱。</summary>
    Task<bool> CheckServerWeChatEnabled(PlaceId place, CancellationToken cancel = default) =>
        Task.FromResult(false);

    /// <summary>通过已配置的服务端代存微信公众号草稿，返回 media_id。</summary>
    Task<string> SaveToServerWeChatDraft(
        PlaceId place,
        WeChatRenderedArticle article,
        string author = "",
        string digest = "",
        string sourceUrl = "",
        string coverDataUrl = "",
        string? existingMediaId = null,
        CancellationToken cancel = default) =>
        Task.FromException<string>(new Trouble(TroubleCode.BadServer, "当前来源不支持服务端公众号草稿箱"));

    /// <summary>抓取公开网页或订阅源字节流（自动拦截私网与本机回环地址）。</summary>
    Task<(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)> FetchPublicWebData(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken cancel = default) =>
        Task.FromException<(int, IReadOnlyDictionary<string, string>, byte[])>(new Trouble(TroubleCode.Offline, "网络不可用"));

    /// <summary>探测本机 PicGo / PicList 服务是否在线。</summary>
    Task<bool> ProbePicGo(ImageBedPicGoConfig config, CancellationToken cancel = default) =>
        Task.FromResult(false);

    /// <summary>上传单张图片到 PicGo / PicList 并返回公开图床 URL。</summary>
    Task<string> UploadToPicGo(byte[] imageData, ImageBedPicGoConfig config, CancellationToken cancel = default) =>
        Task.FromException<string>(new Trouble(TroubleCode.BadServer, "PicGo 未连接"));

    /// <summary>直传单张图片到用户自配的 S3 兼容图床并校验公网直链。</summary>
    Task<(string PublicUrl, ImageBedVerifyDiagnostic Diagnostic)> UploadToS3ImageBed(
        byte[] imageData,
        ImageBedS3Config config,
        CancellationToken cancel = default) =>
        Task.FromException<(string, ImageBedVerifyDiagnostic)>(new Trouble(TroubleCode.BadServer, "S3 图床未配置"));

    // `/api/v1/*` 自建服务端公开与访客问答接口（普通 WebDAV 返回 null / 抛 ServerApiError）
    Task<ServerSiteInfo?> ServerProbeSite(PlaceId place, CancellationToken cancel = default) =>
        Task.FromResult<ServerSiteInfo?>(null);
    Task<IReadOnlyList<ServerBookSummary>> ServerListBooks(PlaceId place, CancellationToken cancel = default) =>
        Task.FromException<IReadOnlyList<ServerBookSummary>>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerBookDetail> ServerGetBook(PlaceId place, string localFolder, CancellationToken cancel = default) =>
        Task.FromException<ServerBookDetail>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerBookDetail> ServerPutBook(
        PlaceId place,
        string localFolder,
        IReadOnlyList<string>? docs = null,
        bool? auto = null,
        bool? few = null,
        string? ifMatch = null,
        CancellationToken cancel = default) =>
        Task.FromException<ServerBookDetail>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task ServerDeleteBook(PlaceId place, string localFolder, string? ifMatch = null, CancellationToken cancel = default) =>
        Task.FromException(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerNoteDetail> ServerGetNote(PlaceId place, string localPath, CancellationToken cancel = default) =>
        Task.FromException<ServerNoteDetail>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerNoteDetail> ServerPutNote(PlaceId place, string localPath, bool? few = null, string? ifMatch = null, CancellationToken cancel = default) =>
        Task.FromException<ServerNoteDetail>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerNoteDetail> ServerDeleteNote(PlaceId place, string localPath, string? ifMatch = null, CancellationToken cancel = default) =>
        Task.FromException<ServerNoteDetail>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerQuestionsPage> ServerListQuestions(PlaceId place, string? state = null, CancellationToken cancel = default) =>
        Task.FromException<ServerQuestionsPage>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerQuestionThread> ServerGetQuestion(PlaceId place, string id, CancellationToken cancel = default) =>
        Task.FromException<ServerQuestionThread>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<IReadOnlyList<ServerQuestionRef>> ServerGetQuestionRefs(PlaceId place, string id, CancellationToken cancel = default) =>
        Task.FromException<IReadOnlyList<ServerQuestionRef>>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerQuestionThread> ServerReplyQuestion(PlaceId place, string id, string text, string? ifMatch = null, CancellationToken cancel = default) =>
        Task.FromException<ServerQuestionThread>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<ServerQuestionThread> ServerSetQuestionState(PlaceId place, string id, string state, string? ifMatch = null, CancellationToken cancel = default) =>
        Task.FromException<ServerQuestionThread>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task<IReadOnlyList<ServerGapItem>> ServerListGaps(PlaceId place, CancellationToken cancel = default) =>
        Task.FromException<IReadOnlyList<ServerGapItem>>(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));
    Task ServerDeleteGap(PlaceId place, string question, CancellationToken cancel = default) =>
        Task.FromException(new ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端"));

    /// <summary>开始看着文件夹、定时同步。</summary>
    void Start();

    /// <summary>
    /// 写过还没传出去的，不等那两秒了，现在就传一趟，传完才回来。没传成不抛，原因在 <see cref="PlaceStatus"/> 里，下次接着传。
    /// </summary>
    /// <param name="most">最多等这么久。等不及了走开，传着的也不会断在一半。</param>
    Task Flush(TimeSpan? most = null);

    /// <summary>电脑睡醒了、网又通了、窗口回到前面：不管等到了哪里，马上看一遍、同步一趟。十秒内叫几次只算一次。窗口看不看得见，另外用 <see cref="Front"/> 说。</summary>
    void Wake();

    /// <summary>有没有窗口看得见。有就挂着等对面说变了，一变马上取；都看不见了就不挂，隔一会儿看一次。没说过的当成看得见。</summary>
    void Front(bool isFront);
    Task Stop();
}
