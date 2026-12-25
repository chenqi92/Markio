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

    /// <summary>选中的字洗过的那一份。这一份存着，关了再开也能重来。</summary>
    public string? Sent { get; init; }

    /// <summary>那一份当时就没给全，少了多少字。</summary>
    public int Left { get; init; }

    /// <summary>“开着的几篇”当时是哪几篇，发的时候才定。空的是没有记下来：上一版存的只有一个名字。</summary>
    public IReadOnlyList<Carry>? Among { get; init; }

    /// <summary>说的是哪一篇、哪几个字没有记下来，没法再备一遍。</summary>
    [JsonIgnore] public bool IsUntold => Kind switch { CarryKind.Tabs => Among is null, CarryKind.Chosen => Whole is null && Sent is null, CarryKind.Here or CarryKind.Doc => Doc is null, _ => false };

    /// <summary>要先去找的，不是整篇给它看。</summary>
    [JsonIgnore] public bool IsSought => Kind is CarryKind.Folder or CarryKind.Tag or CarryKind.All;
}

/// <summary>给它看过的一段，回答里写 <c>[Number]</c> 指的就是它。</summary>
public sealed record Cite(int Number, DocId Doc, PlaceId Place, string Path, string Name, string Section, int Start, int End)
{
    /// <summary>这一段开头最多记这么多个字。</summary>
    internal const int MostOpening = 60;

    /// <summary>这一段的开头，洗过的。那一篇后来改过，照它找现在在哪里。</summary>
    public string Opening { get; init; } = "";
}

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

    /// <summary>用的工具都做完了。没做完的那半轮带回去，对面不认。</summary>
    [JsonIgnore] public bool IsDone => Calls.Count > 0 && Calls.All(call => Results.Any(one => one.Id == call.Id));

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
        /// <summary>带着什么。空的是没有记下来，和什么都没带是两回事。</summary>
        public IReadOnlyList<Carry>? With { get; init; }

        /// <summary>带着的，一篇一篇摊开。</summary>
        [JsonIgnore] public IReadOnlyList<Carry> Carried => [.. (With ?? []).SelectMany(one => one.Among ?? [one])];

        /// <summary>带着什么没有记全。照原样能再发，要重新备的、要它自己翻的就不行。</summary>
        [JsonIgnore] public bool IsUntold => With?.Any(one => one.IsUntold) != false;

        /// <summary>要给它看的还没备好就停下了、出错了。重来的时候要从头备，不能只发一句话。</summary>
        public bool IsRaw { get; init; }

        /// <summary>前面给过、这次没再给一遍的是哪几篇。前面的带不上了，就要补给它。空的是头一版存的，没有这一样。</summary>
        public IReadOnlyList<string>? Seen { get; init; }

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

        /// <summary>前面有几问附着的正文装不下，只带了问答。这次又给了一遍的不算。</summary>
        public int Bared { get; init; }

        /// <summary>自己翻笔记翻到的账号、密钥，没给它看几处。</summary>
        public int Hidden { get; init; }

        /// <summary>提议的改动，和已经定下来的：改了，还是不要。</summary>
        public IReadOnlyList<Proposal> Changes { get; init; } = [];
        public IReadOnlyDictionary<Guid, bool> Settled { get; init; } = new Dictionary<Guid, bool>();

        /// <summary>正往笔记里写的几处，写之前先记下。读回来还在的，是上次写到一半，说不准写进去没有。</summary>
        public IReadOnlyList<Guid> Writing { get; init; } = [];

        [JsonIgnore] public string Text => Rounds.Aggregate("", (all, it) => it.Follows ? all + it.Text : it.Text.Trim().Length == 0 ? all : all.Trim().Length == 0 ? it.Text : $"{all.TrimEnd('\n')}\n\n{it.Text.TrimStart('\n')}");

        /// <summary>有说过的、翻过的，才谈得上接着说。</summary>
        [JsonIgnore] public bool CanGoOn => Text.Trim().Length > 0 || Rounds.Any(it => it.IsDone);
        [JsonIgnore] public string Thinking => string.Join("\n\n", Rounds.Select(it => it.Thinking.Trim()).Where(it => it.Length > 0));
        [JsonIgnore] public IEnumerable<string> Steps => Rounds.SelectMany(it => it.Steps);
        [JsonIgnore] public IEnumerable<Proposal> Waiting => Changes.Where(it => !Settled.ContainsKey(it.Id) && !Writing.Contains(it.Id));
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
