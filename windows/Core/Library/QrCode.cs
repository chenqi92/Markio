using System.Text;

namespace Markio;

/// <summary>纯原生二维码编码器（ISO/IEC 18004 Byte 模式，纠错等级 M，版本 1 至 10，最多 213 UTF-8 字节）。</summary>
public sealed class QrCode
{
    public int Version { get; }
    public int Size { get; }
    public IReadOnlyList<bool[]> Modules { get; }

    private QrCode(int version, int size, IReadOnlyList<bool[]> modules)
    {
        Version = version;
        Size = size;
        Modules = modules;
    }

    public bool this[int x, int y] => y >= 0 && y < Size && x >= 0 && x < Size && Modules[y][x];

    public IReadOnlyList<string> Lines
    {
        get
        {
            var list = new List<string>(Size);
            foreach (var row in Modules)
            {
                var sb = new StringBuilder(row.Length);
                foreach (var cell in row) sb.Append(cell ? '#' : '.');
                list.Add(sb.ToString());
            }
            return list;
        }
    }

    private readonly record struct Spec(int EcPerBlock, int B1, int D1, int B2, int D2)
    {
        public int TotalData => B1 * D1 + B2 * D2;
    }

    private static readonly Spec[] Specs =
    [
        new(10, 1, 16, 0, 0),
        new(16, 1, 28, 0, 0),
        new(26, 1, 44, 0, 0),
        new(18, 2, 32, 0, 0),
        new(24, 2, 43, 0, 0),
        new(16, 4, 27, 0, 0),
        new(18, 4, 31, 0, 0),
        new(22, 2, 38, 2, 39),
        new(22, 3, 36, 2, 37),
        new(26, 4, 43, 1, 44),
    ];

    private static readonly int[][] Aligns =
    [
        [],
        [6, 18],
        [6, 22],
        [6, 26],
        [6, 30],
        [6, 34],
        [6, 22, 38],
        [6, 24, 42],
        [6, 26, 46],
        [6, 28, 50],
    ];

    public static QrCode Encode(string text)
    {
        var raw = Encoding.UTF8.GetBytes(text);
        var idx = -1;
        for (var i = 0; i < Specs.Length; i++)
        {
            var v = i + 1;
            var cc = v <= 9 ? 8 : 16;
            if (4 + cc + raw.Length * 8 <= Specs[i].TotalData * 8)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) throw new Trouble(TroubleCode.TooLarge, "二维码装不下这么长的地址");

        var ver = idx + 1;
        var spec = Specs[idx];
        var ccBits = ver <= 9 ? 8 : 16;
        var bits = new int[spec.TotalData * 8];
        var bitLen = 0;
        void Put(int val, int count)
        {
            for (var shift = count - 1; shift >= 0; shift--)
            {
                bits[bitLen++] = (val >> shift) & 1;
            }
        }
        Put(0b0100, 4);
        Put(raw.Length, ccBits);
        foreach (var b in raw) Put(b, 8);
        Put(0, Math.Min(4, spec.TotalData * 8 - bitLen));
        while (bitLen % 8 != 0) bits[bitLen++] = 0;

        var data = new int[spec.TotalData];
        var dataLen = 0;
        for (var start = 0; start < bitLen; start += 8)
        {
            var byteVal = 0;
            for (var j = 0; j < 8; j++) byteVal |= bits[start + j] << (7 - j);
            data[dataLen++] = byteVal;
        }
        ReadOnlySpan<int> pads = [0xEC, 0x11];
        var baseLen = dataLen;
        while (dataLen < spec.TotalData)
        {
            data[dataLen] = pads[(dataLen - baseLen) % 2];
            dataLen++;
        }

        var gen = RsGenerator(spec.EcPerBlock);
        var blocksD = new List<int[]>();
        var blocksE = new List<int[]>();
        var pos = 0;
        foreach (var (cnt, dlen) in ((int, int)[])[(spec.B1, spec.D1), (spec.B2, spec.D2)])
        {
            if (cnt <= 0) continue;
            for (var k = 0; k < cnt; k++)
            {
                var blk = data[pos..(pos + dlen)];
                pos += dlen;
                blocksD.Add(blk);
                blocksE.Add(RsRemainder(blk, gen));
            }
        }

        var codewords = new List<int>(spec.TotalData + blocksD.Count * spec.EcPerBlock);
        var maxD = Math.Max(spec.D1, spec.D2);
        for (var i = 0; i < maxD; i++)
        {
            foreach (var blk in blocksD) if (i < blk.Length) codewords.Add(blk[i]);
        }
        for (var i = 0; i < spec.EcPerBlock; i++)
        {
            foreach (var blk in blocksE) codewords.Add(blk[i]);
        }

        var size = ver * 4 + 17;
        var mod = new bool[size][];
        var isFunc = new bool[size][];
        for (var y = 0; y < size; y++)
        {
            mod[y] = new bool[size];
            isFunc[y] = new bool[size];
        }

        void SetF(int x, int y, bool dark)
        {
            mod[y][x] = dark;
            isFunc[y][x] = true;
        }

        void Finder(int cx, int cy)
        {
            for (var dy = -4; dy <= 4; dy++)
            {
                for (var dx = -4; dx <= 4; dx++)
                {
                    var x = cx + dx;
                    var y = cy + dy;
                    if (x >= 0 && x < size && y >= 0 && y < size)
                    {
                        var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        SetF(x, y, dist != 2 && dist != 4);
                    }
                }
            }
        }

        Finder(3, 3);
        Finder(size - 4, 3);
        Finder(3, size - 4);
        for (var i = 0; i < size; i++)
        {
            if (!isFunc[6][i]) SetF(i, 6, i % 2 == 0);
            if (!isFunc[i][6]) SetF(6, i, i % 2 == 0);
        }

        var coords = Aligns[idx];
        foreach (var cy in coords)
        {
            foreach (var cx in coords)
            {
                if ((cx == 6 && cy == 6) || (cx == 6 && cy == size - 7) || (cx == size - 7 && cy == 6)) continue;
                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        SetF(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                    }
                }
            }
        }

        for (var i = 0; i < 9; i++)
        {
            if (i == 6) continue;
            SetF(8, i, false);
            SetF(i, 8, false);
        }
        for (var i = 0; i < 8; i++)
        {
            SetF(size - 1 - i, 8, false);
            SetF(8, size - 1 - i, false);
        }
        SetF(8, size - 8, true);

        if (ver >= 7)
        {
            var rem = ver;
            for (var k = 0; k < 12; k++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            var vbits = (ver << 12) | rem;
            for (var i = 0; i < 18; i++)
            {
                var bit = ((vbits >> i) & 1) != 0;
                var a = size - 11 + (i % 3);
                var b = i / 3;
                SetF(a, b, bit);
                SetF(b, a, bit);
            }
        }

        var stream = new bool[codewords.Count * 8];
        var sIdx = 0;
        foreach (var cw in codewords)
        {
            for (var shift = 7; shift >= 0; shift--)
            {
                stream[sIdx++] = ((cw >> shift) & 1) != 0;
            }
        }

        var bitIdx = 0;
        var col = size - 1;
        var upward = true;
        while (col >= 1)
        {
            if (col == 6) col--;
            for (var step = 0; step < size; step++)
            {
                var y = upward ? size - 1 - step : step;
                for (var dx = 0; dx >= -1; dx--)
                {
                    var xx = col + dx;
                    if (!isFunc[y][xx])
                    {
                        mod[y][xx] = bitIdx < stream.Length && stream[bitIdx];
                        bitIdx++;
                    }
                }
            }
            upward = !upward;
            col -= 2;
        }

        var bestGrid = mod;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var g = new bool[size][];
            for (var y = 0; y < size; y++)
            {
                g[y] = (bool[])mod[y].Clone();
                for (var xx = 0; xx < size; xx++)
                {
                    if (!isFunc[y][xx] && MaskBit(mask, xx, y)) g[y][xx] = !g[y][xx];
                }
            }
            DrawFormat(g, size, mask);
            var p = Penalty(g, size);
            if (p < bestPenalty)
            {
                bestPenalty = p;
                bestGrid = g;
            }
        }

        return new QrCode(ver, size, bestGrid);
    }

    private static int GfMul(int aIn, int bIn)
    {
        var a = aIn & 0xff;
        var b = bIn & 0xff;
        var p = 0;
        for (var k = 0; k < 8; k++)
        {
            if ((b & 1) != 0) p ^= a;
            var hi = a & 0x80;
            a = (a << 1) & 0xff;
            if (hi != 0) a ^= 0x1D;
            b >>= 1;
        }
        return p;
    }

    private static int[] RsGenerator(int degree)
    {
        var g = new[] { 1 };
        var root = 1;
        for (var d = 0; d < degree; d++)
        {
            var ng = new int[g.Length + 1];
            for (var i = 0; i < g.Length; i++)
            {
                ng[i] ^= g[i];
                ng[i + 1] ^= GfMul(g[i], root);
            }
            g = ng;
            root = GfMul(root, 2);
        }
        return g[1..];
    }

    private static int[] RsRemainder(int[] data, int[] gen)
    {
        var rem = new int[gen.Length];
        foreach (var b in data)
        {
            var factor = b ^ rem[0];
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (var i = 0; i < gen.Length; i++) rem[i] ^= GfMul(gen[i], factor);
        }
        return rem;
    }

    private static void DrawFormat(bool[][] grid, int size, int mask)
    {
        var rem = mask;
        for (var k = 0; k < 10; k++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((mask << 10) | rem) ^ 0x5412;
        for (var i = 0; i < 6; i++) grid[i][8] = ((bits >> i) & 1) != 0;
        grid[7][8] = ((bits >> 6) & 1) != 0;
        grid[8][8] = ((bits >> 7) & 1) != 0;
        grid[8][7] = ((bits >> 8) & 1) != 0;
        for (var i = 9; i < 15; i++) grid[8][14 - i] = ((bits >> i) & 1) != 0;
        for (var i = 0; i < 8; i++) grid[8][size - 1 - i] = ((bits >> i) & 1) != 0;
        for (var i = 8; i < 15; i++) grid[size - 15 + i][8] = ((bits >> i) & 1) != 0;
        grid[size - 8][8] = true;
    }

    private static bool MaskBit(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (y / 2 + x / 3) % 2 == 0,
        5 => (x * y) % 2 + (x * y) % 3 == 0,
        6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
        _ => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
    };

    private static int Penalty(bool[][] g, int size)
    {
        var p = 0;
        for (var y = 0; y < size; y++)
        {
            var run = 1;
            for (var x = 1; x < size; x++)
            {
                if (g[y][x] == g[y][x - 1])
                {
                    run++;
                    if (run == 5) p += 3;
                    else if (run > 5) p += 1;
                }
                else run = 1;
            }
        }
        for (var x = 0; x < size; x++)
        {
            var run = 1;
            for (var y = 1; y < size; y++)
            {
                if (g[y][x] == g[y - 1][x])
                {
                    run++;
                    if (run == 5) p += 3;
                    else if (run > 5) p += 1;
                }
                else run = 1;
            }
        }
        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = g[y][x];
                if (c == g[y][x + 1] && c == g[y + 1][x] && c == g[y + 1][x + 1]) p += 3;
            }
        }
        ReadOnlySpan<bool> pat1 = [true, false, true, true, true, false, true, false, false, false, false];
        ReadOnlySpan<bool> pat2 = [false, false, false, false, true, false, true, true, true, false, true];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x <= size - 11; x++)
            {
                var m1 = true;
                var m2 = true;
                for (var k = 0; k < 11; k++)
                {
                    var v = g[y][x + k];
                    if (v != pat1[k]) m1 = false;
                    if (v != pat2[k]) m2 = false;
                }
                if (m1 || m2) p += 40;
            }
        }
        for (var x = 0; x < size; x++)
        {
            for (var y = 0; y <= size - 11; y++)
            {
                var m1 = true;
                var m2 = true;
                for (var k = 0; k < 11; k++)
                {
                    var v = g[y + k][x];
                    if (v != pat1[k]) m1 = false;
                    if (v != pat2[k]) m2 = false;
                }
                if (m1 || m2) p += 40;
            }
        }
        var darks = 0;
        foreach (var row in g) foreach (var v in row) if (v) darks++;
        var total = size * size;
        p += (Math.Abs(darks * 20 - total * 10) / total) * 10;
        return p;
    }
}
