using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Markio.Design;

namespace Markio.Formulas;

/// <summary>按大端读数的一段。</summary>
internal sealed class Bytes(ReadOnlyMemory<byte> data)
{
    private int at;

    public byte U8() => data.Span[at++];

    public int U16() => BinaryPrimitives.ReadUInt16BigEndian(Take(2).Span);

    public int I16() => BinaryPrimitives.ReadInt16BigEndian(Take(2).Span);

    public int U32() => checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4).Span));

    public ReadOnlyMemory<byte> Take(int length)
    {
        at += length;
        return data[(at - length)..at];
    }

    /// <summary>一个字节放得下七位，最高位说后面还有没有。</summary>
    public int Long()
    {
        for (var (value, left) = (0, 5); left > 0; left--)
        {
            var one = U8();
            value = checked(value << 7 | one & 0x7F);
            if (one < 0x80) return value;
        }
        throw new InvalidDataException();
    }

    /// <summary>小的一个字节，大的两三个。</summary>
    public int Short() => U8() switch { 253 => U16(), 254 => 506 + U8(), 255 => 253 + U8(), var one => one };
}

/// <summary>解开一个 WOFF2 字体：各张表，和每个字的形状。</summary>
internal sealed class Woff
{
    private const int GlyphTable = 10, PlaceTable = 11;

    private static readonly string[] tags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx",
        "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
    ];

    /// <summary>转过写法的那一张不在里面，见 <see cref="Glyphs"/>。</summary>
    public Dictionary<string, byte[]> Tables { get; } = [];

    /// <summary>每个字的形状，按字体单位，往上是正的。</summary>
    public Outline[] Glyphs { get; }

    /// <summary>每个字的边框：左、下、右、上。</summary>
    public (int Left, int Bottom, int Right, int Top)[] Boxes { get; }

    private readonly record struct Point(int X, int Y, bool IsOn);

    public Woff(byte[] file)
    {
        var head = new Bytes(file);
        if (Encoding.ASCII.GetString(head.Take(4).Span) != "wOF2") throw new InvalidDataException("不是 WOFF2");
        head.Take(8);
        var count = head.U16();
        head.Take(6);
        var packed = head.U32();
        head.Take(24);
        var list = new List<(string Tag, int Length, bool IsTurned)>();
        for (var at = 0; at < count; at++)
        {
            var (flags, tag) = (head.U8(), "");
            var (index, turn) = (flags & 0x3F, flags >> 6);
            tag = index == 0x3F ? Encoding.ASCII.GetString(head.Take(4).Span) : index < tags.Length ? tags[index] : $"#{index}";
            var length = head.Long();
            // 字形那两张默认就是转过写法的，别的默认没转。
            var isTurned = index is GlyphTable or PlaceTable ? turn != 3 : turn != 0;
            list.Add((tag, isTurned ? head.Long() : length, isTurned));
        }
        using var stream = new BrotliStream(new MemoryStream(head.Take(packed).ToArray()), CompressionMode.Decompress);
        foreach (var (tag, length, isTurned) in list)
        {
            var data = new byte[length];
            stream.ReadExactly(data);
            if (isTurned && tag is not ("glyf" or "loca")) throw new InvalidDataException($"{tag} 的写法不认得");
            Tables[tag] = data;
        }
        if (!list.Contains(("glyf", Tables["glyf"].Length, true))) throw new InvalidDataException("字形要是转过写法的");
        (Glyphs, Boxes) = Read(Tables["glyf"]);
    }

    private static (Outline[], (int, int, int, int)[]) Read(byte[] table)
    {
        var head = new Bytes(table);
        head.Take(4);
        var count = head.U16();
        head.Take(2);
        var sizes = new int[7];
        for (var at = 0; at < sizes.Length; at++) sizes[at] = head.U32();
        var (contours, points, flags) = (new Bytes(head.Take(sizes[0])), new Bytes(head.Take(sizes[1])), new Bytes(head.Take(sizes[2])));
        var (places, parts) = (new Bytes(head.Take(sizes[3])), new Bytes(head.Take(sizes[4])));
        var shapes = new List<Point[]>[count];
        var pieces = new List<(int Glyph, int X, int Y)>?[count];
        for (var glyph = 0; glyph < count; glyph++)
        {
            shapes[glyph] = [];
            var lines = contours.I16();
            if (lines == 0) continue;
            if (lines < 0)
            {
                pieces[glyph] = Parts(parts, out var hasNotes);
                if (hasNotes) places.Short();
                continue;
            }
            for (var line = 0; line < lines; line++) shapes[glyph].Add(new Point[points.Short()]);
            var (x, y) = (0, 0);
            foreach (var line in shapes[glyph])
            {
                for (var at = 0; at < line.Length; at++)
                {
                    var flag = flags.U8();
                    var (dx, dy) = Move(flag & 0x7F, places);
                    line[at] = new Point(x += dx, y += dy, flag < 0x80);
                }
            }
            places.Short();
        }
        // 由别的字拼成的，等都读出来了再拼。
        for (var glyph = 0; glyph < count; glyph++)
        {
            foreach (var (from, dx, dy) in pieces[glyph] ?? [])
            {
                if (from < count) shapes[glyph].AddRange(shapes[from].Select(line => Array.ConvertAll(line, it => it with { X = it.X + dx, Y = it.Y + dy })));
            }
        }
        return (Array.ConvertAll(shapes, Drawn), Array.ConvertAll(shapes, Around));
    }

    private static List<(int, int, int)> Parts(Bytes from, out bool hasNotes)
    {
        const int isWide = 1, isOffset = 2, hasScale = 8, hasMore = 0x20, hasTwoScales = 0x40, hasFourScales = 0x80, notes = 0x100;
        var parts = new List<(int, int, int)>();
        hasNotes = false;
        while (true)
        {
            var (flags, glyph) = (from.U16(), from.U16());
            var (x, y) = (flags & isWide) != 0 ? (from.I16(), from.I16()) : ((sbyte)from.U8(), (sbyte)from.U8());
            // 缩放过的部件这个字体里没有，跳过那几个数就好。
            from.Take((flags & hasScale) != 0 ? 2 : (flags & hasTwoScales) != 0 ? 4 : (flags & hasFourScales) != 0 ? 8 : 0);
            parts.Add((flags & isOffset) != 0 ? (glyph, x, y) : (glyph, 0, 0));
            hasNotes |= (flags & notes) != 0;
            if ((flags & hasMore) == 0) return parts;
        }
    }

    /// <summary>横竖各挪多少。常见的小步子一个字节就够。</summary>
    private static (int X, int Y) Move(int flag, Bytes from)
    {
        static int Signed(int flag, int value) => (flag & 1) != 0 ? value : -value;
        int one = from.U8();
        if (flag < 10) return (0, Signed(flag, ((flag & 14) << 7) + one));
        if (flag < 20) return (Signed(flag, ((flag - 10 & 14) << 7) + one), 0);
        if (flag < 84)
        {
            var own = flag - 20;
            return (Signed(flag, 1 + (own & 0x30) + (one >> 4)), Signed(flag >> 1, 1 + ((own & 0x0C) << 2) + (one & 0x0F)));
        }
        int two = from.U8();
        if (flag < 120)
        {
            var own = flag - 84;
            return (Signed(flag, 1 + (own / 12 << 8) + one), Signed(flag >> 1, 1 + (own % 12 >> 2 << 8) + two));
        }
        int three = from.U8();
        if (flag < 124) return (Signed(flag, (one << 4) + (two >> 4)), Signed(flag >> 1, ((two & 0x0F) << 8) + three));
        return (Signed(flag, (one << 8) + two), Signed(flag >> 1, (three << 8) + from.U8()));
    }

    /// <summary>连着两个不在线上的点，中间省掉了一个在线上的。</summary>
    private static Outline Drawn(List<Point[]> lines)
    {
        var steps = new List<Outline.Step>();
        foreach (var line in lines.Where(it => it.Length > 1))
        {
            static Outline.Dot Middle(Point a, Point b) => new((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
            static Outline.Dot Dot(Point it) => new(it.X, it.Y);
            var from = Array.FindIndex(line, it => it.IsOn);
            var start = from >= 0 ? Dot(line[from]) : Middle(line[^1], line[0]);
            steps.Add(new Outline.Step(Outline.Kind.Move, start));
            for (var step = 1; step <= line.Length; step++)
            {
                var own = line[(from + step + line.Length) % line.Length];
                var next = line[(from + step + 1 + line.Length) % line.Length];
                if (own.IsOn) steps.Add(new Outline.Step(Outline.Kind.Line, Dot(own)));
                else if (step == line.Length) steps.Add(new Outline.Step(Outline.Kind.Quad, Dot(own), start));
                else if (next.IsOn) steps.Add(new Outline.Step(Outline.Kind.Quad, Dot(own), Dot(line[(from + ++step + line.Length) % line.Length])));
                else steps.Add(new Outline.Step(Outline.Kind.Quad, Dot(own), Middle(own, next)));
            }
            steps.Add(new Outline.Step(Outline.Kind.Close, start));
        }
        return new Outline(steps);
    }

    private static (int, int, int, int) Around(List<Point[]> lines)
    {
        var all = lines.SelectMany(it => it).ToList();
        return all.Count == 0 ? default : (all.Min(it => it.X), all.Min(it => it.Y), all.Max(it => it.X), all.Max(it => it.Y));
    }
}
