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

    /// <summary>连得上才加进来，密码不对、地址不通都会抛 <see cref="Trouble"/>。</summary>
    Task<Place> AddRemote(string name, Origin origin, string secret);

    /// <summary>
    /// 改地址、换密码。先连上试一遍，成了才记下，不成就还是老样子。换到了另一处的，两边重新对一遍，谁也不删。编号不变，以前的版本都还在。
    /// </summary>
    /// <param name="secret">空着就是没换，用原来的。</param>
    Task Reconnect(PlaceId place, Origin origin, string? secret);

    /// <summary>换到这个文件夹的话，原来的文档里有几篇在那里找得到。对得上的太少，先问一句再换。只是看看，什么都不动。</summary>
    Task<Overlap> Overlap(PlaceId place, string path);

    /// <summary>用户选的文件夹挪了地方，重新指给它。编号不变，以前的版本都还在。</summary>
    Task Relocate(PlaceId place, string path);
    Task Rename(PlaceId place, string name);
    Task SetReadOnly(PlaceId place, bool isReadOnly);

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
    Task<OpenedDoc> Open(DocId id);

    /// <param name="version">打开或上次存完时的那一版，磁盘上已经不是它就不写。</param>
    Task<SaveResult> Save(DocId id, string text, string version);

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
    Task<IReadOnlyList<Found>> Backlinks(DocId id);
    Task<IReadOnlyList<TagCount>> Tags();
    Task<IReadOnlyList<DocCard>> Docs(string tag);
    Task<IReadOnlyList<Todo>> Todos();

    /// <summary>开始看着文件夹、定时同步。</summary>
    void Start();

    /// <summary>
    /// 写过还没传出去的，不等那两秒了，现在就传一趟，传完才回来。没传成不抛，原因在 <see cref="PlaceStatus"/> 里，下次接着传。
    /// </summary>
    /// <param name="most">最多等这么久。等不及了走开，传着的也不会断在一半。</param>
    Task Flush(TimeSpan? most = null);

    /// <summary>电脑睡醒了、网又通了、窗口回到前面：不管等到了哪里，马上看一遍、同步一趟。十秒内叫几次只算一次。</summary>
    void Wake();
    Task Stop();
}
