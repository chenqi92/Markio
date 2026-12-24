using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markio.Chat;

/// <summary>存着的对话，一次一个文件：<c>home/chats/编号.json</c>。不同步。哪个线程都能叫，都会等磁盘。</summary>
/// <remarks>没说过话的不存。写之前看一眼盘上的是不是上次写的，别处又写过的先合到一起：一句一个编号，谁的都不丢。</remarks>
public sealed class Chats(string folder)
{
    private static readonly JsonSerializerOptions Shape = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        AllowOutOfOrderMetadataProperties = true,
    };

    private readonly Lock gate = new();

    /// <summary>盘上的是哪一版，上次读到、写进去的时候记的。</summary>
    private readonly Dictionary<Guid, string> known = [];

    /// <summary>名单和找过的字，文件没变就不重读。</summary>
    private readonly Dictionary<Guid, (string Stamp, ChatFile File)> read = [];

    private string PathOf(Guid id) => Path.Combine(folder, $"{id}.json");

    private static string? Stamp(string file) => new FileInfo(file) is { Exists: true } info ? $"{info.Length} {info.LastWriteTimeUtc.Ticks}" : null;

    private ChatFile? Read(Guid id)
    {
        try
        {
            return Load(id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 这会儿打不开的不列。
            return null;
        }
    }

    /// <summary>没有的、坏了的是空的，坏了的也不删。打不开的抛。</summary>
    private ChatFile? Load(Guid id)
    {
        var file = PathOf(id);
        if (Stamp(file) is not { } stamp) return null;
        if (read.TryGetValue(id, out var ready) && ready.Stamp == stamp) return ready.File;
        try
        {
            if (JsonSerializer.Deserialize<ChatFile>(File.ReadAllBytes(file), Shape) is not { } one || one.Id != id) return null;
            read[id] = (stamp, one);
            return one;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>读不出来的挪到一边，不盖掉，也许还救得回几句。</summary>
    private void Aside(Guid id)
    {
        for (var turn = 1;; turn++)
        {
            var there = Path.Combine(folder, turn == 1 ? $"{id}.bad" : $"{id} {turn}.bad");
            if (File.Exists(there)) continue;
            File.Move(PathOf(id), there);
            return;
        }
    }

    private List<ChatFile> Files()
    {
        if (!Directory.Exists(folder)) return [];
        var ids = Directory.EnumerateFiles(folder, "*.json").Select(file => Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();
        foreach (var gone in read.Keys.Where(id => !ids.Contains(id)).ToList()) read.Remove(gone);
        return [.. ids.Select(Read).OfType<ChatFile>().OrderByDescending(one => one.Changed)];
    }

    /// <summary>名字、问的、答的里面有这几个字的，最近说过的在前。空的是全部。</summary>
    /// <param name="unsaved">还没存进去的，也得找得到。</param>
    public IReadOnlyList<ChatCard> All(string words = "", IReadOnlyList<ChatFile>? unsaved = null)
    {
        var wanted = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Has(ChatFile file, string word) => file.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || file.Turns.Any(turn => turn switch
        {
            Turn.Asked it => it.Text,
            Turn.Said it => it.Text,
            _ => "",
        } is var text && text.Contains(word, StringComparison.OrdinalIgnoreCase));
        lock (gate)
        {
            var all = Files().Where(file => unsaved?.Any(one => one.Id == file.Id) != true).Concat(unsaved ?? []).OrderByDescending(one => one.Changed);
            return [.. all.Where(file => wanted.All(word => Has(file, word))).Select(file => new ChatCard(file.Id, file.Name, file.Changed))];
        }
    }

    public ChatFile? Open(Guid id)
    {
        lock (gate)
        {
            var one = Read(id);
            if (one is not null) known[id] = Stamp(PathOf(id)) ?? "";
            return one;
        }
    }

    /// <summary>存。返回真正存进去的，别处又写过的已经合在里面。已经在别处删掉的不再写出来，返回空。没存进去的抛。</summary>
    public ChatFile? Save(ChatFile one)
    {
        if (one.Turns.Count == 0) return one;
        lock (gate)
        {
            var (file, now) = (PathOf(one.Id), Stamp(PathOf(one.Id)));
            if (known.TryGetValue(one.Id, out var last) && now is null) return null;
            // 别处写过的、头一次见就已经有了的，都不盖掉。
            if (now is not null && now != last)
            {
                if (Load(one.Id) is { } other) one = Merged(one, other);
                else Aside(one.Id);
            }
            Disk.Save(file, JsonSerializer.SerializeToUtf8Bytes(one, Shape), "这次对话");
            known[one.Id] = Stamp(file) ?? "";
            read[one.Id] = (known[one.Id], one);
            return one;
        }
    }

    /// <summary>两边各说了几句：照时间排在一起。同一句两边都有的，说得多的那一份算数。</summary>
    private static ChatFile Merged(ChatFile mine, ChatFile other)
    {
        var turns = other.Turns.ToDictionary(turn => turn.Id);
        foreach (var turn in mine.Turns) if (!turns.TryGetValue(turn.Id, out var there) || Weight(turn) >= Weight(there)) turns[turn.Id] = turn;
        var newer = mine.Changed >= other.Changed ? mine : other;
        return newer with { Id = mine.Id, Turns = [.. turns.Values.OrderBy(turn => turn.At)], IsNamed = mine.IsNamed || other.IsNamed, Name = mine.IsNamed == other.IsNamed ? newer.Name : mine.IsNamed ? mine.Name : other.Name };

        static int Weight(Turn turn) => turn is Turn.Said said ? said.Text.Length + said.Settled.Count : 0;
    }

    public void Delete(Guid id)
    {
        lock (gate)
        {
            // 记着它有过，正说着的那一边就不会又写出来。
            known[id] = "删了";
            read.Remove(id);
            // 从没存进去过的，文件夹都可能还没有。
            if (File.Exists(PathOf(id))) File.Delete(PathOf(id));
        }
    }
}
