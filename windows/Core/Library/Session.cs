using System.Text.Json;
using System.Text.Json.Serialization;
using Markio.Text;

namespace Markio;

/// <summary>哪一种看法：源码、左边源码右边排好的、排好的。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ViewMode>))]
public enum ViewMode
{
    [JsonStringEnumMemberName("source")] Source,
    [JsonStringEnumMemberName("both")] Both,
    [JsonStringEnumMemberName("page")] Page,
}

/// <summary>侧栏在看什么。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SideView>))]
public enum SideView
{
    [JsonStringEnumMemberName("files")] Files,
    [JsonStringEnumMemberName("search")] Search,
    [JsonStringEnumMemberName("tags")] Tags,
    [JsonStringEnumMemberName("todos")] Todos,
}

/// <summary>一个文件或者文件夹在哪里。<paramref name="Path"/> 空的就是整个来源。</summary>
public sealed record Where(PlaceId Place, string Path)
{
    public string Folder => Paths.Folder(Path);

    /// <summary>带扩展名。</summary>
    public string Name => Paths.Name(Path);

    /// <summary>外面一层。来源自己没有。</summary>
    public Where? Above => Path.Length == 0 ? null : new Where(Place, Folder);

    public Where Joined(string name) => new(Place, Paths.Join(Path, name));

    /// <summary>在不在这个文件夹里面，不管隔几层。自己不算。</summary>
    public bool IsInside(Where other) => Place == other.Place && Path != other.Path && (other.Path.Length == 0 || Path.StartsWith(other.Path + "/", StringComparison.Ordinal));
}

/// <summary>上次开着什么：标签、光标、侧栏。存成 <c>session.json</c>，读到不认识的就当没有。</summary>
/// <remarks>写成 <c>set</c> 而不是 <c>init</c>：生成的读法碰上 <c>init</c>，文件里没写的会读成空的，不是这里的默认值。</remarks>
public sealed record Session
{
    /// <param name="Place">直接打开的文件没有。</param>
    /// <param name="Path">在来源里的位置，直接打开的是整个路径。</param>
    public sealed record Tab(DocId Doc, PlaceId? Place, string Path)
    {
        public ViewMode View { get; set; } = ViewMode.Page;

        /// <summary>光标和选中的几段。</summary>
        public IReadOnlyList<Span> Select { get; set; } = [];

        /// <summary>最上面露出来的是第几个字。</summary>
        public int Top { get; set; }

        /// <summary>折叠着的几节，各从第几个字开始。</summary>
        public IReadOnlyList<int> Folded { get; set; } = [];

        /// <summary>固定在最前面。</summary>
        public bool IsPinned { get; set; }

        /// <summary>点一下打开的，再点另一篇就换掉它。</summary>
        public bool IsPassing { get; set; }

        /// <summary>关掉以前排在第几个。还开着的不用管。</summary>
        public int At { get; set; } = int.MaxValue;
    }

    public sealed record SideState
    {
        public SideView View { get; set; }
        public double Width { get; set; } = 260;
        public bool IsShown { get; set; } = true;

        /// <summary>展开着的文件夹。</summary>
        public IReadOnlyList<Where> Open { get; set; } = [];


        /// <summary>看的是哪一处，空的是全部来源。</summary>
        public PlaceId? Place { get; set; }
    }

    public IReadOnlyList<Tab> Tabs { get; set; } = [];

    /// <summary>正看着哪一个，空的是停在书架。</summary>
    public DocId? Current { get; set; }

    /// <summary>刚关掉的，后关的在后。</summary>
    public IReadOnlyList<Tab> Closed { get; set; } = [];
    public SideState Side { get; set; } = new();
}

/// <summary>等着写的标签和侧栏。随便多勤都行，一秒里只写一次。只在 <see cref="Lane"/> 上动。</summary>
internal sealed class Sessions(string home, Lane lane)
{
    private const string Name = "session.json";
    private byte[]? waiting;
    private Session? last;

    public Session? Last()
    {
        if (last is not null) return last;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(home, Name)), Shapes.Default.Session);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Remember(Session now)
    {
        var (data, isWaiting) = (JsonSerializer.SerializeToUtf8Bytes(now, Shapes.Default.Session), waiting is not null);
        (last, waiting) = (now, data);
        if (!isWaiting) WriteSoon();
    }

    private async void WriteSoon()
    {
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        try
        {
            await lane.Run(() =>
            {
                Write();
                return Task.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (Trouble)
        {
            // 已经关上了，关的时候写过。
        }
    }

    /// <summary>不等那一秒了，现在就写。写不下也不耽误用。</summary>
    public void Write()
    {
        if (waiting is not { } data) return;
        waiting = null;
        try
        {
            new Folder(home, hasWindowsRules: false).Overwrite(data, Name);
        }
        catch (Trouble)
        {
        }
    }
}
