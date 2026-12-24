using System.Buffers.Binary;

namespace Markio;

/// <summary>解开一段 zlib，说得清一共吃掉几个字节。</summary>
/// <remarks>
/// pack 里不写每个对象压完有多长，只能靠解的人说到哪里为止。.NET 10 自带的一次读一大块，读过了头也不说，接下去的那一个就找不到了。
/// </remarks>
internal sealed class Inflater
{
    private static readonly int[] Lengths = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] LengthBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] Distances =
        [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly int[] DistanceBits = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    private static readonly byte[] Order = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>一张查得出来的表：后面几位是什么，对应哪个字、用掉几位。</summary>
    private sealed class Table
    {
        private readonly ushort[] cells = new ushort[1 << 15];
        private int most;

        public void Build(ReadOnlySpan<byte> sizes)
        {
            Span<int> count = stackalloc int[16], next = stackalloc int[16];
            foreach (var size in sizes) count[size]++;
            count[0] = 0;
            most = 15;
            while (most > 1 && count[most] == 0) most--;
            for (int size = 1, code = 0; size < 16; size++)
            {
                next[size] = code = code + count[size - 1] << 1;
                if (code + count[size] > 1 << size) throw Bad();
            }
            cells.AsSpan(0, 1 << most).Clear();
            for (var sign = 0; sign < sizes.Length; sign++)
            {
                if (sizes[sign] is not (> 0 and var size)) continue;
                // 码是从高位写起的，流是从低位读起的，要倒过来。
                var (code, back) = (next[size]++, 0);
                for (var bit = 0; bit < size; bit++) back |= (code >> bit & 1) << size - 1 - bit;
                for (; back < 1 << most; back += 1 << size) cells[back] = (ushort)(sign << 4 | size);
            }
        }

        public int Read(ref Bits bits)
        {
            bits.Fill();
            var cell = cells[bits.Peek(most)];
            bits.Drop(cell & 15);
            return cell >> 4;
        }
    }

    /// <summary>从低位开始一位一位地读。</summary>
    private ref struct Bits(ReadOnlySpan<byte> data, int start)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private ulong kept;
        private int count, at = start;

        public void Fill()
        {
            for (; count <= 56 && at < data.Length; count += 8) kept |= (ulong)data[at++] << count;
        }

        public readonly int Peek(int size) => (int)(kept & (1UL << size) - 1);

        /// <summary>一位都没用掉，就是表里没有这个码；不够用，就是断在半截。</summary>
        public void Drop(int size)
        {
            if (size == 0 || size > count) throw Bad();
            (kept, count) = (kept >> size, count - size);
        }

        public int Take(int size)
        {
            if (size == 0) return 0;
            Fill();
            var value = Peek(size);
            Drop(size);
            return value;
        }

        /// <summary>丢掉这个字节剩下的几位，多拿的整个字节还回去，返回现在到了哪里。</summary>
        public int Settle()
        {
            at -= count >> 3;
            (kept, count) = (0, 0);
            return at;
        }

        public void Skip(int size) => at += size;
    }

    private static readonly byte[] Fixed = [.. Enumerable.Repeat((byte)8, 144), .. Enumerable.Repeat((byte)9, 112), .. Enumerable.Repeat((byte)7, 24), .. Enumerable.Repeat((byte)8, 8)];
    private static readonly byte[] FixedAway = [.. Enumerable.Repeat((byte)5, 30)];

    private readonly Table words = new(), aways = new();

    private static InvalidDataException Bad() => new("压缩的内容坏了");

    /// <summary>解满 <paramref name="output"/>，返回从 <paramref name="data"/> 里吃掉了几个字节。长度、校验对不上都算坏了。</summary>
    public int Inflate(ReadOnlySpan<byte> data, Span<byte> output)
    {
        if (data.Length < 6 || (data[0] & 15) != 8 || (data[0] << 8 | data[1]) % 31 != 0 || (data[1] & 32) != 0) throw Bad();
        var bits = new Bits(data, 2);
        var (filled, isLast) = (0, false);
        while (!isLast)
        {
            isLast = bits.Take(1) == 1;
            switch (bits.Take(2))
            {
                case 0: filled = Stored(ref bits, data, output, filled); break;
                case 1:
                    words.Build(Fixed);
                    aways.Build(FixedAway);
                    filled = Packed(ref bits, output, filled);
                    break;
                case 2:
                    Tables(ref bits);
                    filled = Packed(ref bits, output, filled);
                    break;
                default: throw Bad();
            }
        }
        var end = bits.Settle();
        if (filled != output.Length || end + 4 > data.Length || BinaryPrimitives.ReadUInt32BigEndian(data[end..]) != Sum(output)) throw Bad();
        return end + 4;
    }

    private static int Stored(ref Bits bits, ReadOnlySpan<byte> data, Span<byte> output, int filled)
    {
        var at = bits.Settle();
        if (at + 4 > data.Length) throw Bad();
        var size = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]) != (ushort)~size || at + 4 + size > data.Length || filled + size > output.Length) throw Bad();
        data.Slice(at + 4, size).CopyTo(output[filled..]);
        bits.Skip(4 + size);
        return filled + size;
    }

    /// <summary>这一段自己带着的两张表，表本身也是压过的。</summary>
    private void Tables(ref Bits bits)
    {
        var (all, near, few) = (bits.Take(5) + 257, bits.Take(5) + 1, bits.Take(4) + 4);
        Span<byte> sizes = stackalloc byte[320];
        sizes.Clear();
        for (var at = 0; at < few; at++) sizes[Order[at]] = (byte)bits.Take(3);
        words.Build(sizes[..19]);
        sizes.Clear();
        for (var at = 0; at < all + near;)
        {
            var sign = words.Read(ref bits);
            if (sign < 16)
            {
                sizes[at++] = (byte)sign;
                continue;
            }
            if (sign == 16 && at == 0) throw Bad();
            var (value, times) = sign switch { 16 => (sizes[at - 1], 3 + bits.Take(2)), 17 => ((byte)0, 3 + bits.Take(3)), _ => ((byte)0, 11 + bits.Take(7)) };
            if (at + times > all + near) throw Bad();
            sizes.Slice(at, times).Fill(value);
            at += times;
        }
        words.Build(sizes[..all]);
        aways.Build(sizes.Slice(all, near));
    }

    private int Packed(ref Bits bits, Span<byte> output, int filled)
    {
        while (true)
        {
            var sign = words.Read(ref bits);
            if (sign < 256)
            {
                if (filled == output.Length) throw Bad();
                output[filled++] = (byte)sign;
                continue;
            }
            if (sign == 256) return filled;
            if (sign > 285) throw Bad();
            var size = Lengths[sign - 257] + bits.Take(LengthBits[sign - 257]);
            var away = aways.Read(ref bits);
            if (away > 29) throw Bad();
            var from = filled - Distances[away] - bits.Take(DistanceBits[away]);
            if (from < 0 || filled + size > output.Length) throw Bad();
            // 可以抄到自己刚写的上面去，只能一个一个来。
            for (var end = filled + size; filled < end;) output[filled++] = output[from++];
        }
    }

    /// <summary>Adler-32。</summary>
    private static uint Sum(ReadOnlySpan<byte> data)
    {
        var (low, high) = (1u, 0u);
        while (data.Length > 0)
        {
            var some = data[..Math.Min(data.Length, 5_552)];
            foreach (var one in some)
            {
                low += one;
                high += low;
            }
            (low, high) = (low % 65_521, high % 65_521);
            data = data[some.Length..];
        }
        return high << 16 | low;
    }
}
