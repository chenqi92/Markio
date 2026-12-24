using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Markio.Text;

namespace Markio.Chat;

/// <summary>带着什么去问。</summary>
public enum CarryKind
{
    /// <summary>这会儿正看着的那一篇，发的时候才定是哪篇。</summary>
    Here,

    /// <summary>选中的字；指定的一篇；开着的几篇。</summary>
    Chosen, Doc, Tabs,

    /// <summary>一个文件夹、一个标签、整个库：先找出有关的几段再问。</summary>
    Folder, Tag, All,
}

/// <summary>带着的一样，界面上是一个小标签。</summary>
/// <param name="Words">选中的那几个字。只在发出去之前用，不存。</param>
public sealed record Carry(CarryKind Kind, string Name, PlaceId? Place = null, string? Path = null, DocId? Doc = null)
{
    [JsonIgnore] public string? Words { get; init; }

    /// <summary>选中的在原文的哪里，那时候的整篇是什么样。选在账号块中间的，要照整篇才认得出来。</summary>
    [JsonIgnore] public Span Range { get; init; }
    [JsonIgnore] public string? Whole { get; init; }

    /// <summary>要先去找的，不是整篇给它看。</summary>
    [JsonIgnore] public bool IsSought => Kind is CarryKind.Folder or CarryKind.Tag or CarryKind.All;
}

/// <summary>给它看过的一段，回答里写 <c>[Number]</c> 指的就是它。</summary>
public sealed record Cite(int Number, DocId Doc, PlaceId Place, string Path, string Name, string Section, int Start, int End);

/// <summary>要用工具的回答是一轮一轮来的。</summary>
public sealed record Round(string Text, string Thinking)
{
    public sealed record Result(string Id, string Text, bool IsError);

    /// <summary>用了哪几个工具，各给回去什么，界面上怎么写。</summary>
    public IReadOnlyList<Call> Calls { get; init; } = [];
    public IReadOnlyList<Result> Results { get; init; } = [];
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>接着上一轮没说完的往下说，中间不另起一段。</summary>
    public bool Follows { get; init; }

    /// <summary>原样的一块块，和 <see cref="Keep"/> 一样，只还给说这话的那个模型。</summary>
    public JsonArray? Content { get; init; }
    public JsonObject? Keep { get; init; }
}

/// <summary>一句。</summary>
[JsonDerivedType(typeof(Asked), "asked"), JsonDerivedType(typeof(Said), "said")]
public abstract record Turn(Guid Id, DateTimeOffset At)
{
    public sealed record Asked(Guid Id, DateTimeOffset At, string Text) : Turn(Id, At)
    {
        public IReadOnlyList<Carry> With { get; init; } = [];

        /// <summary>一起给它看的，洗过的。</summary>
        public string Given { get; init; } = "";

        /// <summary>放不下、没给它看的字数。</summary>
        public int Left { get; init; }

        /// <summary>账号、密钥，没发出去几处。</summary>
        public int Hidden { get; init; }
        public IReadOnlyList<Cite> Cites { get; init; } = [];
    }

    /// <param name="From">谁说的。空的是没有问过模型，应用自己答的。</param>
    public sealed record Said(Guid Id, DateTimeOffset At, Speaker? From) : Turn(Id, At)
    {
        public IReadOnlyList<Round> Rounds { get; init; } = [];
        public EndKind End { get; init; }

        /// <summary>没成的原因。</summary>
        public string? Why { get; init; }

        /// <summary>想了多久，秒。</summary>
        public double Seconds { get; init; }
        public int In { get; init; }
        public int Out { get; init; }

        /// <summary>太长，前面有几句没带上。</summary>
        public int Dropped { get; init; }

        /// <summary>提议的改动，和已经定下来的：改了，还是不要。</summary>
        public IReadOnlyList<Proposal> Changes { get; init; } = [];
        public IReadOnlyDictionary<Guid, bool> Settled { get; init; } = new Dictionary<Guid, bool>();

        [JsonIgnore] public string Text => Rounds.Aggregate("", (all, it) => it.Follows ? all + it.Text : it.Text.Trim().Length == 0 ? all : all.Trim().Length == 0 ? it.Text : $"{all.TrimEnd('\n')}\n\n{it.Text.TrimStart('\n')}");
        [JsonIgnore] public string Thinking => string.Join("\n\n", Rounds.Select(it => it.Thinking.Trim()).Where(it => it.Length > 0));
        [JsonIgnore] public IEnumerable<string> Steps => Rounds.SelectMany(it => it.Steps);
        [JsonIgnore] public IEnumerable<Proposal> Waiting => Changes.Where(it => !Settled.ContainsKey(it.Id));
    }
}

/// <summary>存在本机的一次对话。</summary>
public sealed record ChatFile(Guid Id, string Name, DateTimeOffset Made, DateTimeOffset Changed)
{
    /// <summary>名字是人起的，不再照头一句换。</summary>
    public bool IsNamed { get; init; }

    /// <summary>让它自己翻笔记。</summary>
    public bool Reads { get; init; }
    public IReadOnlyList<Turn> Turns { get; init; } = [];
}

/// <summary>名单上的一次对话。</summary>
public sealed record ChatCard(Guid Id, string Name, DateTimeOffset Changed);
