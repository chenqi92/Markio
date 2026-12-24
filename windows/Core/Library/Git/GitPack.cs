using System.Buffers.Binary;
using System.IO.Compression;

namespace Markio;

/// <summary>仓库里的一样东西。</summary>
/// <param name="Kind"><c>commit</c>、<c>tree</c>、<c>blob</c>、<c>tag</c>。</param>
internal sealed record GitItem(string Kind, byte[] Data);

/// <summary>git 一次传过来、传过去的一包东西。</summary>
internal static class GitPack
{
    /// <summary>说自己比这还大的不信，免得一下子占掉所有内存。</summary>
    private const long Largest = 512 << 20;

    private static Trouble TooLarge() => new(TroubleCode.TooLarge, "对面的文件太大，这台电脑放不下");

    private static readonly string?[] Kinds = [null, "commit", "tree", "blob", "tag"];

    private static Trouble Bad(string why, Exception? error = null) => new(TroubleCode.BadServer, $"服务器给的内容{why}", error);

    /// <summary>还没拼出来的：照 <paramref name="Offset"/> 或者 <paramref name="Id"/> 那一样改几处。</summary>
    private sealed record Patch(int At, int Offset, string? Id, byte[] Data);

    /// <summary>全读出来，照编号放。编号是照内容算的，对不上就找不到，所以找得到的一定是对的。</summary>
    /// <param name="elsewhere">改的是包里没有的，去哪里找。平常不需要：请求里说好了不要这样给。</param>
    /// <param name="most">解开以后加起来最多这么大。几 KB 的改动拼得出几个 GB。</param>
    public static Dictionary<string, GitItem> Read(ReadOnlySpan<byte> pack, GitFormat format, Func<string, GitItem?>? elsewhere = null, long most = 1L << 30)
    {
        if (pack.Length < 12 + format.Size || !pack.StartsWith("PACK"u8) || BinaryPrimitives.ReadUInt32BigEndian(pack[4..]) != 2) throw Bad("不是 git 的包");
        var body = pack[..^format.Size];
        var count = BinaryPrimitives.ReadUInt32BigEndian(pack[8..]);
        if (!format.Sum(body).AsSpan().SequenceEqual(pack[^format.Size..])) throw Bad("没有收全");
        var (all, places, patches, inflater, at) = (new Dictionary<string, GitItem>(), new Dictionary<int, GitItem>(), new List<Patch>(), new Inflater(), 12);
        try
        {
            for (var turn = 0u; turn < count; turn++) at = One(body, at);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw Bad("读不通", error);
        }
        if (at != body.Length) throw Bad("读不通");
        while (patches.Count > 0)
        {
            // 它照着改的那一样，自己可能也还没拼出来，多转几圈。
            if (patches.RemoveAll(IsMended) == 0) throw Bad("拼不齐");
        }
        return all;

        int One(ReadOnlySpan<byte> body, int start)
        {
            var next = start;
            var first = body[next++];
            var (kind, size, shift, more) = (first >> 4 & 7, (long)(first & 15), 4, first);
            for (; (more & 128) != 0; shift += 7)
            {
                more = body[next++];
                if (shift > 32) throw new InvalidDataException();
                size |= (long)(more & 127) << shift;
            }
            var (offset, id) = (0, (string?)null);
            if (kind == 6)
            {
                more = body[next++];
                long back = more & 127;
                while ((more & 128) != 0)
                {
                    more = body[next++];
                    back = back + 1 << 7 | (long)(more & 127);
                    if (back > start) throw new InvalidDataException();
                }
                offset = start - (int)back;
            }
            else if (kind == 7)
            {
                id = Convert.ToHexStringLower(body.Slice(next, format.Size));
                next += format.Size;
            }
            else if (kind is 0 or 5) throw new InvalidDataException();
            if (size > Largest) throw TooLarge();
            // 压得再狠也就一千倍，说得太大的多半是坏了。
            if (size > (body.Length - next) * 1_040L + 64) throw new InvalidDataException();
            Count(size);
            var data = new byte[size];
            next += inflater.Inflate(body[next..], data);
            if (kind < 5) Add(start, new GitItem(Kinds[kind]!, data));
            else patches.Add(new Patch(start, offset, id, data));
            return next;
        }

        void Count(long size)
        {
            if ((most -= size) < 0) throw TooLarge();
        }

        void Add(int start, GitItem item) => (places[start], all[format.Id(item.Kind, item.Data)]) = (item, item);

        bool IsMended(Patch patch)
        {
            var old = patch.Id is null ? places.GetValueOrDefault(patch.Offset) : all.GetValueOrDefault(patch.Id) ?? elsewhere?.Invoke(patch.Id);
            if (old is null) return false;
            try
            {
                Add(patch.At, new GitItem(old.Kind, Mend(old.Data, patch.Data, Count)));
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                throw Bad("拼不齐", error);
            }
            return true;
        }
    }

    /// <summary>照改动从 <paramref name="old"/> 拼出新的：从旧的里抄一段，或者把新写的放进去。</summary>
    /// <param name="count">动手之前先报拼出来有多大。</param>
    private static byte[] Mend(ReadOnlySpan<byte> old, ReadOnlySpan<byte> patch, Action<long> count)
    {
        var at = 0;
        if (Size(patch) != old.Length || Size(patch) is var size && size > Largest) throw new InvalidDataException();
        count(size);
        var (output, filled) = (new byte[size], 0);
        while (at < patch.Length)
        {
            var head = patch[at++];
            if (head == 0) throw new InvalidDataException();
            if ((head & 128) == 0)
            {
                if (head > output.Length - filled) throw new InvalidDataException();
                patch.Slice(at, head).CopyTo(output.AsSpan(filled));
                (at, filled) = (at + head, filled + head);
                continue;
            }
            long from = 0;
            var length = 0;
            for (var part = 0; part < 4; part++) if ((head >> part & 1) != 0) from |= (long)patch[at++] << 8 * part;
            for (var part = 0; part < 3; part++) if ((head >> 4 + part & 1) != 0) length |= patch[at++] << 8 * part;
            if (length == 0) length = 0x1_0000;
            if (from + length > old.Length || length > output.Length - filled) throw new InvalidDataException();
            old.Slice((int)from, length).CopyTo(output.AsSpan(filled));
            filled += length;
        }
        return filled == output.Length ? output : throw new InvalidDataException();

        long Size(ReadOnlySpan<byte> data)
        {
            var (value, shift, more) = (0L, 0, (byte)128);
            for (; (more & 128) != 0; shift += 7)
            {
                more = data[at++];
                if (shift > 42) throw new InvalidDataException();
                value |= (long)(more & 127) << shift;
            }
            return value;
        }
    }

    /// <summary>一样一样压好装起来，不做“照哪一样改几处”。</summary>
    public static byte[] Write(IReadOnlyCollection<GitItem> items, GitFormat format)
    {
        var output = new MemoryStream();
        output.Write("PACK"u8);
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(word, 2);
        output.Write(word);
        BinaryPrimitives.WriteUInt32BigEndian(word, (uint)items.Count);
        output.Write(word);
        foreach (var (kind, data) in items)
        {
            var (first, left) = (Array.IndexOf(Kinds, kind) << 4 | data.Length & 15, data.Length >> 4);
            for (; left > 0; left >>= 7)
            {
                output.WriteByte((byte)(first | 128));
                first = left & 127;
            }
            output.WriteByte((byte)first);
            if (data.Length == 0)
            {
                // 什么都没写过，系统的那个连头尾也不给。
                output.Write([0x78, 0x9c, 3, 0, 0, 0, 0, 1]);
                continue;
            }
            using var zip = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true);
            zip.Write(data);
        }
        output.Write(format.Sum(output.GetBuffer().AsSpan(0, (int)output.Length)));
        return output.ToArray();
    }
}
