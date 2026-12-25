using System.Text.Json;
using System.Text.Json.Serialization;
using Markio.Text;

namespace Markio;

/// <summary>往哪边同步。</summary>
public enum Direction
{
    /// <summary>两边都同步。</summary>
    Both,

    /// <summary>只收：对面的拿过来，这里改的不往外传。</summary>
    Receive,

    /// <summary>只发：这里改的传过去。对面多出来的、改过的不拿，也不盖。</summary>
    Send,
}

/// <summary>附件什么时候取。文档总是取的。</summary>
public enum Attaching
{
    /// <summary>按流量算钱的时候，<see cref="Habits.Big"/> 以上的先不取。</summary>
    Thrifty,

    /// <summary>都取。</summary>
    All,

    /// <summary>点开再取。</summary>
    Asked,
}

/// <summary>多久看一次。</summary>
public enum Rhythm
{
    /// <summary>自己隔一会儿看一次。</summary>
    Steady,

    /// <summary>只在点了“现在同步”以后。</summary>
    Asked,
}

/// <summary>一处来源在这台设备上怎么同步。只管这台设备，不跟着同步。改了它，两边的文件都不动。</summary>
public sealed record Habits
{
    /// <summary>超过这么多字节的附件算大的。</summary>
    public const long Big = 5 << 20;

    public Direction Direction { get; init; }

    /// <summary>同步哪些文件夹。</summary>
    /// <remarks>从前存下来的里面没有这一样，读出来是空的，当成没设过。</remarks>
    public FolderTicks Folders { get; init => field = value ?? FolderTicks.All; } = FolderTicks.All;

    /// <summary>不同步哪些，一行一条，写法和 <c>.gitignore</c> 一样，从来源最外面算起。</summary>
    public string Ignored { get; init => field = value ?? ""; } = "";
    public Attaching Attachments { get; init; }
    public Rhythm Rhythm { get; init; }

    /// <summary>这个文件管不管。</summary>
    /// <param name="isBlind">名字不分大小写：Windows 的磁盘上、OneDrive 和 Dropbox 里都是这样。</param>
    public bool Holds(string path, bool isBlind = false) => new Realm(this, isBlind).Holds(path);
}

/// <summary>
/// 同步哪些文件夹：勾上、去掉都能在任何一层。没写到的跟着上面一层，最外面没写就是勾上的。不在文件夹里的文件跟着最外面。
/// </summary>
[JsonConverter(typeof(FolderTicksShape))]
public sealed record FolderTicks
{
    /// <param name="Folder">最外面是空的。</param>
    public sealed record Mark(string Folder, bool IsOn);

    /// <summary>三种勾。</summary>
    public enum Tick
    {
        Off,
        On,

        /// <summary>自己或者下面有几个和别的不一样。</summary>
        Some,
    }

    public static readonly FolderTicks All = new(default(Values<Mark>));

    private FolderTicks(Values<Mark> marks) => Marks = marks;

    /// <summary>写明了的几处，外面的在前，没有多余的。</summary>
    public Values<Mark> Marks { get; }

    public bool IsAll => Marks.Count == 0;

    /// <summary>照记下来的几处拼，多余的去掉。</summary>
    public static FolderTicks Of(IEnumerable<Mark> marks)
    {
        var kept = new List<Mark>();
        foreach (var mark in marks.OrderBy(mark => mark.Folder.Length == 0 ? 0 : mark.Folder.Count(unit => unit == '/') + 1).ThenBy(mark => mark.Folder, Paths.Sorting))
        {
            if (kept.Exists(one => Paths.Same(one.Folder, mark.Folder)) || Nearest(kept, mark.Folder) == mark.IsOn) continue;
            kept.Add(mark);
        }
        return kept.Count == 0 ? All : new FolderTicks(new Values<Mark>([.. kept]));
    }

    private static bool Nearest(IEnumerable<Mark> marks, string folder) =>
        marks.Where(mark => IsAbove(mark.Folder, folder)).MaxBy(mark => mark.Folder.Length)?.IsOn ?? true;

    private static bool IsAbove(string outer, string folder) => outer.Length == 0 || Paths.IsInside(folder, outer);

    /// <summary>这个文件夹自己要不要。</summary>
    public bool Holds(string folder) => Nearest(Marks, folder);

    /// <summary>勾上或者去掉这一夹，里面以前单独勾过的都不算了。</summary>
    public FolderTicks With(string folder, bool isOn) => Of([.. Marks.Where(mark => !IsAbove(folder, mark.Folder)), new Mark(folder, isOn)]);

    public Tick State(string folder)
    {
        var isOn = Holds(folder);
        foreach (var mark in Marks) if (IsAbove(folder, mark.Folder) && mark.IsOn != isOn) return Tick.Some;
        return isOn ? Tick.On : Tick.Off;
    }

    /// <summary>
    /// 文件夹改了名、挪了地方：勾过、去掉过的还是它。去掉的那几处不会跟着到对面去改名，原来的名字也接着不要，不然对面那一夹就取过来了。
    /// </summary>
    /// <param name="isBlind">名字不分大小写。</param>
    internal FolderTicks Moved(string old, string now, bool isBlind = false)
    {
        var from = Spelled(old);
        return Marks.Any(IsIt) ? Of(Marks.SelectMany(Shift)) : this;

        IEnumerable<Mark> Shift(Mark mark)
        {
            if (!IsIt(mark) || !mark.IsOn) yield return mark;
            if (IsIt(mark)) yield return mark with { Folder = now + Paths.Composed(mark.Folder)[from.Length..] };
        }

        string Spelled(string path) => isBlind ? Paths.Composed(path).ToUpperInvariant() : Paths.Composed(path);

        bool IsIt(Mark mark) => mark.Folder.Length > 0 && Spelled(mark.Folder) is var folder && folder.StartsWith(from, StringComparison.Ordinal) && (folder.Length == from.Length || folder[from.Length] == '/');
    }

    public override string ToString() => string.Join('\n', Marks.Select(mark => $"{(mark.IsOn ? '+' : '-')}{mark.Folder}"));
}

/// <summary>存成 <c>["-", "+茶"]</c> 这样。</summary>
internal sealed class FolderTicksShape : JsonConverter<FolderTicks>
{
    public override FolderTicks Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var marks = new List<FolderTicks.Mark>();
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.GetString() is { Length: > 0 } text) marks.Add(new FolderTicks.Mark(text[1..], text[0] == '+'));
        }
        return FolderTicks.Of(marks);
    }

    public override void Write(Utf8JsonWriter writer, FolderTicks value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var mark in value.Marks) writer.WriteStringValue($"{(mark.IsOn ? '+' : '-')}{mark.Folder}");
        writer.WriteEndArray();
    }
}

/// <summary>勾文件夹的那一页上的一行。</summary>
/// <param name="Files">直接在里面的有几个。说不上来的是空的。</param>
public sealed record FolderChoice(string Path, FolderTicks.Tick Tick, FolderChoice.Spot Where, int? Files)
{
    /// <summary>这个文件夹现在在哪里。</summary>
    public enum Spot
    {
        Both,

        /// <summary>只在这台设备上。</summary>
        Here,

        /// <summary>只在对面，还没有取过来，或者说好了不同步。</summary>
        There,

        /// <summary>对面有没有、里面有什么，这会儿说不上来：还没有列过，或者上次没让看。</summary>
        Unknown,
    }
}

/// <param name="Folders">上面的在前，照名字排。</param>
/// <param name="IsKnown">对面有哪些文件夹已经看过一遍了。假的时候只有这台设备上的，不能当成对面没有别的。</param>
public sealed record FolderChoices(IReadOnlyList<FolderChoice> Folders, bool IsKnown)
{
    internal static FolderChoices Of(FolderTicks choice, FileTree tree, Dictionary<string, int?>? there)
    {
        var all = Paths.Table<(bool IsHere, int Files)>();
        var rest = new Stack<string>([""]);
        while (rest.TryPop(out var folder))
        {
            var count = 0;
            foreach (var node in tree.Children(folder, showsExtras: true))
            {
                if (node.Kind == FileKind.Folder) rest.Push(node.Path);
                else count++;
            }
            if (folder.Length > 0) all[folder] = (true, count);
        }
        // 单独勾过的，这会儿两边都看不到也要列出来，不然去不掉。
        foreach (var path in (there?.Keys ?? Enumerable.Empty<string>()).Concat(choice.Marks.Select(mark => mark.Folder))) if (path.Length > 0) all.TryAdd(path, (false, 0));
        return new FolderChoices([.. all.OrderBy(one => one.Key, Paths.Sorting).Select(one =>
        {
            var (path, (isHere, files)) = one;
            int? count = null;
            var isThere = there?.TryGetValue(path, out count) == true;
            var where = there is null || isThere && count is null ? FolderChoice.Spot.Unknown : isThere ? isHere ? FolderChoice.Spot.Both : FolderChoice.Spot.There
                : isHere ? FolderChoice.Spot.Here : FolderChoice.Spot.Unknown;
            return new FolderChoice(path, choice.State(path), where, count ?? (isHere ? files : null));
        })], there is not null);
    }
}

/// <summary>哪些归这台设备管：在勾上的文件夹里，也没有写明不要。</summary>
internal sealed class Realm
{
    private readonly bool isBlind;
    private readonly Dictionary<string, bool> marks = Paths.Table<bool>();
    private readonly Dictionary<string, bool> known = Paths.Table<bool>();
    private readonly Ignoring rules;

    /// <param name="isBlind">有一边不分大小写，写的是哪一种都算。和 git 的 <c>core.ignorecase</c> 一样，规矩也不分：不然本地不要的那一夹，对面写法不同就取过来，又放不下。</param>
    public Realm(Habits habits, bool isBlind = false)
    {
        this.isBlind = isBlind;
        rules = habits.Ignored.Trim().Length == 0 ? Ignoring.Nothing : new Ignoring(isBlind ? habits.Ignored.ToLowerInvariant() : habits.Ignored);
        foreach (var mark in habits.Folders.Marks) marks[Spelled(mark.Folder)] = mark.IsOn;
    }

    /// <summary>全都管。</summary>
    public bool IsWhole => marks.Count == 0 && rules.IsEmpty;

    private string Spelled(string path) => isBlind ? path.ToUpperInvariant() : path;

    public bool Holds(string path)
    {
        if (IsWhole) return true;
        var folder = Paths.Folder(path);
        lock (known) if (!Chosen(Spelled(folder)) || IsOut(folder)) return false;
        return rules.IsEmpty || !rules.Hits(Ruled(path), isFolder: false);
    }

    /// <summary>几万个文件多半在几百个文件夹里，一夹只对一遍规矩。</summary>
    private readonly Dictionary<string, bool> outs = Paths.Table<bool>();

    private bool IsOut(string folder)
    {
        if (rules.IsEmpty || folder.Length == 0) return false;
        if (outs.TryGetValue(folder, out var ready)) return ready;
        return outs[folder] = IsOut(Paths.Folder(folder)) || rules.Hits(Ruled(folder), isFolder: true);
    }

    private string Ruled(string path) => isBlind ? Paths.Composed(path).ToLowerInvariant() : Paths.Composed(path);

    private bool Chosen(string folder)
    {
        if (known.TryGetValue(folder, out var ready)) return ready;
        return known[folder] = marks.TryGetValue(folder, out var own) ? own : folder.Length == 0 || Chosen(Paths.Folder(folder));
    }

    /// <summary>这个位置所在的、因为它自己才不管的那个文件夹：去掉了勾的，或者规矩里写明的。管着的、单独一个文件不要的，是空的。</summary>
    public string? Root(string path)
    {
        var folders = new List<string>();
        for (var at = Paths.Folder(path); at.Length > 0; at = Paths.Folder(at)) folders.Insert(0, at);
        lock (known) foreach (var folder in folders) if (IsOut(folder)) return folder;
        return folders.FindLast(folder => marks.ContainsKey(Spelled(folder))) is { } own && !marks[Spelled(own)] ? own : null;
    }
}
