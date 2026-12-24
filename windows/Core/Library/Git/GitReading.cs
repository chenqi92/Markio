using System.Collections.Concurrent;

namespace Markio;

/// <summary>取文件：要取的先说好，几个、几百个合在一次请求里。</summary>
internal sealed partial class GitRemote
{
    /// <summary>合在一起要的几个。头一个来取的去要，别的等它。</summary>
    private sealed class Batch(IReadOnlyList<string> ids, Helping helping)
    {
        public IReadOnlyList<string> Ids => ids;
        public Helping Helping => helping;
        public Task? Work { get; set; }
    }

    /// <summary>
    /// 一次要几个合适。目录里没写大小，先照平常的估，以后照真取来的算。断过的就少要一点：一批里断一个就全白取了，慢的网上永远取不完。
    /// </summary>
    /// <param name="each">一个大概多大。</param>
    /// <param name="most">一次大概要多少字节。</param>
    private sealed class Helping(long each, long most)
    {
        /// <summary>一次最多要几个，最多要多少字节。</summary>
        private const int MostFiles = 200;
        private const long MostBytes = 16 << 20;

        private bool isShaky;

        public int Count => (int)Math.Clamp(most / each, 1, MostFiles);

        public void Went(int count, long size)
        {
            each = Math.Max(1, size / count);
            most = Math.Min(MostBytes, isShaky ? most + most / 8 : most * 2);
        }

        public void Broke(int count) => (isShaky, most) = (true, Math.Max(1, count / 2) * each);
    }

    /// <summary>文字和别的分开要：字先到，图慢慢来，图断了也不连累字。</summary>
    private readonly Helping docs = new(16 << 10, 16 << 20), others = new(1 << 20, 4 << 20);

    /// <summary>接下来要取的，一样的内容只算一次，和它们排在第几个。</summary>
    private List<(string Id, Helping Helping)> wanted = [];
    private Dictionary<string, int> places = [];

    private Dictionary<string, Batch> batches = [];

    /// <summary>同样的内容可能有几个文件都要，都拿走了才扔。</summary>
    private Dictionary<string, int> uses = [];

    /// <summary>已经取来、还没人拿走的。</summary>
    private readonly ConcurrentDictionary<string, byte[]> spare = [];

    /// <summary>单独要也要不到的。</summary>
    private readonly ConcurrentDictionary<string, Trouble> failed = [];

    public void Expect(IEnumerable<RemoteFile> files)
    {
        lock (gate)
        {
            (wanted, places, batches, uses) = ([], [], [], []);
            foreach (var file in files)
            {
                if (file.Version.Tag is not { } id) continue;
                uses[id] = uses.GetValueOrDefault(id) + 1;
                if (places.TryAdd(id, wanted.Count)) wanted.Add((id, Paths.IsDoc(file.Path) ? docs : others));
            }
        }
    }

    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var id = listed?.Tag ?? sight.Find(Full(path))?.Id ?? throw Refused.Changed();
        var data = await Blob(id, cancel);
        if (GitPointer.Size(data) is null) return (data, new RemoteVersion(id, Size: data.Length, IsSettled: true));
        lock (gate)
        {
            pointers.Add(id);
            hasPointers = true;
        }
        // 再列一遍，它就归到“说不清的”里去了。
        throw Refused.Changed();
    }

    private async Task<byte[]> Blob(string id, CancellationToken cancel)
    {
        while (true)
        {
            Task work;
            lock (gate)
            {
                if (Taken(id) is { } ready) return ready;
                if (failed.TryGetValue(id, out var trouble)) throw trouble;
                if (!batches.TryGetValue(id, out var batch)) batch = Gather(id);
                work = batch.Work ??= Bring(batch, cancel);
            }
            await work.WaitAsync(cancel);
        }
    }

    /// <summary>连着排在它后面、同一类的，凑够一份一起要。用到才凑，前面取得顺不顺就用得上了。</summary>
    private Batch Gather(string id)
    {
        List<string> ids = [id];
        var helping = others;
        if (places.TryGetValue(id, out var at))
        {
            helping = wanted[at].Helping;
            for (at++; at < wanted.Count && ids.Count < helping.Count && wanted[at] is var (next, kind) && kind == helping; at++)
            {
                if (!batches.ContainsKey(next) && !spare.ContainsKey(next)) ids.Add(next);
            }
        }
        return Together(ids, helping);
    }

    private Batch Together(IReadOnlyList<string> ids, Helping helping)
    {
        var batch = new Batch(ids, helping);
        foreach (var id in ids) batches[id] = batch;
        return batch;
    }

    /// <summary>拿走一份。最后一个要它的拿走以后就不留了。</summary>
    private byte[]? Taken(string id)
    {
        if (!spare.TryGetValue(id, out var data)) return null;
        if ((uses[id] = uses.GetValueOrDefault(id, 1) - 1) > 0) return data;
        spare.TryRemove(id, out _);
        // 拿走以后又有人要的，重新去取。
        batches.Remove(id);
        return data;
    }

    private async Task Bring(Batch batch, CancellationToken cancel)
    {
        await Task.Yield();
        var (ids, size) = (batch.Ids, 0L);
        try
        {
            var body = await Post(Pull, GitWire.AskFetch(home!.Talents, ids, isWhole: false), cancel);
            var found = GitPack.Read(GitWire.ReadFetch(body), home.Talents.Format);
            foreach (var id in ids)
            {
                if (found.TryGetValue(id, out var item) && item.Kind == "blob")
                {
                    spare[id] = item.Data;
                    size += item.Data.Length;
                }
                else failed[id] = new Trouble(TroubleCode.BadServer, "服务器没有给要的文件");
            }
            lock (gate) batch.Helping.Went(ids.Count, size);
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.TooLarge || GitWire.IsSaid(trouble))
        {
            if (ids.Count == 1)
            {
                failed[ids[0]] = trouble;
                return;
            }
            // 太大了，或者里面有一个对面没有：拆开来要，不让一个连累一批。用到哪一半才取哪一半，不一起堆在内存里。
            lock (gate)
            {
                if (trouble.Code == TroubleCode.TooLarge) batch.Helping.Broke(ids.Count);
                Together([.. ids.Take(ids.Count / 2)], batch.Helping);
                Together([.. ids.Skip(ids.Count / 2)], batch.Helping);
            }
        }
        catch (Trouble trouble) when (trouble.IsAway || trouble.Code == TroubleCode.BadServer)
        {
            lock (gate) batch.Helping.Broke(ids.Count);
            throw;
        }
    }
}
