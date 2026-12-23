using System.Buffers.Binary;

namespace Markio.Writing;

/// <summary>只读文件头，看一张图多宽多高，不用整张解开。横竖按照片里记的方向转好。</summary>
public static class ImageSize
{
    /// <summary>不认得、断在半路、大小不像话的，返回空的。</summary>
    public static (int Width, int Height)? Of(ReadOnlySpan<byte> data) => Read(data) is { Item1: > 0, Item2: > 0 } size ? size : null;

    private static (int, int)? Read(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return (Big(data[16..]), Big(data[20..]));
            if (data.StartsWith("GIF8"u8)) return (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
            if (data.StartsWith("BM"u8)) return (BinaryPrimitives.ReadInt32LittleEndian(data[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data[22..])));
            if (data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8)) return WebP(data);
            return data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? Jpeg(data) : null;
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static int Big(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data);

    private static (int, int)? WebP(ReadOnlySpan<byte> data)
    {
        static int Three(ReadOnlySpan<byte> at) => at[0] | at[1] << 8 | at[2] << 16;
        if (data[12..].StartsWith("VP8X"u8)) return (Three(data[24..]) + 1, Three(data[27..]) + 1);
        if (data[12..].StartsWith("VP8L"u8))
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return ((int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1);
        }
        return data[12..].StartsWith("VP8 "u8)
            ? (BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF)
            : null;
    }

    private static (int, int)? Jpeg(ReadOnlySpan<byte> data)
    {
        var (at, isTurned) = (2, false);
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF) return null;
            var mark = data[at + 1];
            if (mark == 0xFF)
            {
                at++;
                continue;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            var body = data.Slice(at + 4, length - 2);
            // 这几个里写着大小；同一段号码里夹着的另外三个不是。
            if (mark is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                var (height, width) = (BinaryPrimitives.ReadUInt16BigEndian(body[1..]), BinaryPrimitives.ReadUInt16BigEndian(body[3..]));
                return isTurned ? (height, width) : (width, height);
            }
            if (mark == 0xE1 && body.StartsWith("Exif\0\0"u8)) isTurned = Orientation(body[6..]) >= 5;
            at += 2 + length;
        }
        return null;
    }

    /// <summary>手机竖着拍的照片，横竖记在文件里，不在像素里。</summary>
    private static int Orientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return 1;
        var isLittle = tiff[0] == 'I';
        ushort Two(ReadOnlySpan<byte> at) => isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at);
        var start = isLittle ? BinaryPrimitives.ReadInt32LittleEndian(tiff[4..]) : Big(tiff[4..]);
        if (start < 8 || start + 2 > tiff.Length) return 1;
        var count = Two(tiff[start..]);
        for (var at = start + 2; count > 0 && at + 12 <= tiff.Length; at += 12, count--)
        {
            if (Two(tiff[at..]) == 0x0112) return Two(tiff[(at + 8)..]);
        }
        return 1;
    }
}
