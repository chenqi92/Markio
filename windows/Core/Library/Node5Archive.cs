using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Markio;

// MARK: - 导入与压缩包错误

public abstract class ImportTrouble(string message) : Exception(message)
{
    public sealed class MaliciousArchive(string message) : ImportTrouble(message);
    public sealed class UnsupportedFormat(string message) : ImportTrouble(message);
    public sealed class DiskFull(string message) : ImportTrouble(message);
    public sealed class Cancelled() : ImportTrouble("已停止导入");
    public sealed class Corrupted(string message) : ImportTrouble(message);
}

public sealed record ArchiveEntry(string Path, byte[] Data, DateTimeOffset? Modified = null);

public static class ArchiveLimits
{
    public const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;
    public const int MaxSingleEntryBytes = 256 * 1024 * 1024;
    public const int MaxEntryCount = 100_000;
    public const int MaxCompressionRatio = 200;
}

// MARK: - 安全路径与文件名清洗

public static class ImportNames
{
    private static readonly HashSet<string> WindowsReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string? SanitizeArchivePath(string raw)
    {
        if (raw.Length == 0) return null;
        if (raw.Any(ch => ch < 0x20 && ch != '\t'))
            throw new ImportTrouble.MaliciousArchive("压缩包路径含控制字符，已拒绝解包");

        var normalized = raw.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.StartsWith("//", StringComparison.Ordinal))
            throw new ImportTrouble.MaliciousArchive("压缩包内含绝对路径，已拒绝解包");

        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
            throw new ImportTrouble.MaliciousArchive("压缩包内含盘符路径，已拒绝解包");

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        if (segments.Contains("..", StringComparer.Ordinal))
            throw new ImportTrouble.MaliciousArchive("压缩包内含路径穿越（..），已拒绝解包");

        if (segments[0] == "__MACOSX") return null;
        var last = segments[^1];
        if (last == ".DS_Store" || last.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return null;
        var filtered = segments.Where(s => s != ".").ToArray();
        return filtered.Length == 0 ? null : string.Join('/', filtered);
    }

    public static string CleanSegment(string raw, string fallback = "未命名")
    {
        var nfc = raw.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(nfc.Length);
        foreach (var rune in nfc.EnumerateRunes())
        {
            var cp = rune.Value;
            if (cp < 0x20 || cp == 0x7F) continue;
            switch (cp)
            {
                case '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*': sb.Append(' '); break;
                case '[': sb.Append('［'); break;
                case ']': sb.Append('］'); break;
                case '#': sb.Append('＃'); break;
                case '^': sb.Append('＾'); break;
                default: sb.Append(rune.ToString()); break;
            }
        }
        var trimmed = sb.ToString().Trim().TrimEnd('.', ' ');
        if (trimmed.Length == 0) trimmed = fallback;
        var dotIdx = trimmed.IndexOf('.');
        var stem = dotIdx >= 0 ? trimmed[..dotIdx] : trimmed;
        if (WindowsReserved.Contains(stem)) trimmed = "_" + trimmed;

        if (Encoding.UTF8.GetByteCount(trimmed) > 180)
        {
            var acc = new StringBuilder();
            foreach (var rune in trimmed.EnumerateRunes())
            {
                var next = rune.ToString();
                if (Encoding.UTF8.GetByteCount(acc.ToString() + next) > 180) break;
                acc.Append(next);
            }
            trimmed = acc.ToString();
        }
        return trimmed.Length == 0 ? fallback : trimmed;
    }

    public static string CleanRelativeDocPath(IReadOnlyList<string> folders, string title)
    {
        var cleanTitle = CleanSegment(title) + ".md";
        if (folders.Count == 0) return cleanTitle;
        var cleanFolders = folders.Select(f => CleanSegment(f)).Where(f => f.Length > 0);
        var pfx = string.Join('/', cleanFolders);
        return pfx.Length == 0 ? cleanTitle : $"{pfx}/{cleanTitle}";
    }

    public static string CleanRelativePath(string raw, bool ensureMarkdownExt = false)
    {
        var parts = raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ensureMarkdownExt ? "未命名.md" : "未命名";
        var cleaned = new string[parts.Length];
        for (var idx = 0; idx < parts.Length; idx++)
        {
            var seg = parts[idx];
            if (idx == parts.Length - 1 && ensureMarkdownExt)
            {
                var lower = seg.ToLowerInvariant();
                var baseName = lower.EndsWith(".md", StringComparison.Ordinal) ? seg[..^3]
                    : lower.EndsWith(".markdown", StringComparison.Ordinal) ? seg[..^9]
                    : seg;
                cleaned[idx] = CleanSegment(baseName) + ".md";
            }
            else
            {
                cleaned[idx] = CleanSegment(seg);
            }
        }
        return string.Join('/', cleaned);
    }

    public static string AllocateUniquePath(string preferred, HashSet<string> usedCaseFolded)
    {
        var key = preferred.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        if (usedCaseFolded.Add(key)) return preferred;

        var slash = preferred.LastIndexOf('/');
        var dir = slash >= 0 ? preferred[..slash] : "";
        var file = slash >= 0 ? preferred[(slash + 1)..] : preferred;
        var dot = file.LastIndexOf('.');
        var stem = dot > 0 ? file[..dot] : file;
        var ext = dot > 0 ? file[dot..] : "";

        var n = 2;
        while (true)
        {
            var candidate = dir.Length == 0 ? $"{stem} {n}{ext}" : $"{dir}/{stem} {n}{ext}";
            var cKey = candidate.Normalize(NormalizationForm.FormC).ToLowerInvariant();
            if (usedCaseFolded.Add(cKey)) return candidate;
            n++;
        }
    }
}

// MARK: - 网页与旧文档编码探测（BOM → 严格 UTF-8 → meta/xml 声明 → GB18030 / Big5 启发式 → Windows-1252）

public static partial class WebCharset
{
    static WebCharset()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding? Gb18030 = TryGetEncoding("GB18030");
    private static readonly Encoding? Big5 = TryGetEncoding("big5");
    private static readonly Encoding Win1252 = TryGetEncoding("windows-1252") ?? Encoding.Latin1;

    private static Encoding? TryGetEncoding(string name)
    {
        try { return Encoding.GetEncoding(name); }
        catch { return null; }
    }

    [GeneratedRegex(@"charset\s*=\s*[""']?([A-Za-z0-9._-]+)|encoding\s*=\s*[""']([A-Za-z0-9._-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CharsetLabelRegex();

    public static (string Text, string EncodingName) Decode(byte[] data, string? httpContentType = null)
    {
        if (data.Length == 0) return ("", "utf-8");

        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return (Encoding.UTF8.GetString(data, 3, data.Length - 3), "utf-8");
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2), "utf-16be");
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return (Encoding.Unicode.GetString(data, 2, data.Length - 2), "utf-16le");

        try
        {
            return (StrictUtf8.GetString(data), "utf-8");
        }
        catch (DecoderFallbackException)
        {
        }

        if (ExtractCharsetLabel(httpContentType, data) is { } hint && DecodeWithLabel(data, hint) is { } hinted)
            return hinted;

        var gbCand = Gb18030?.GetString(data);
        var big5Cand = Big5?.GetString(data);
        if (gbCand is not null && big5Cand is not null)
        {
            var gbScore = ChinesePlausibilityScore(gbCand);
            var big5Score = ChinesePlausibilityScore(big5Cand);
            if (big5Score > gbScore && big5Score > 0) return (big5Cand, "big5");
            if (gbScore > 0) return (gbCand, "gb18030");
        }
        else if (gbCand is not null && ChinesePlausibilityScore(gbCand) > 0) return (gbCand, "gb18030");
        else if (big5Cand is not null && ChinesePlausibilityScore(big5Cand) > 0) return (big5Cand, "big5");

        return (Win1252.GetString(data), "windows-1252");
    }

    public static string DecodeZipFileName(byte[] nameBytes, bool utf8Flag)
    {
        if (utf8Flag)
        {
            try { return StrictUtf8.GetString(nameBytes); } catch { }
        }
        try { return StrictUtf8.GetString(nameBytes); } catch { }
        return Gb18030?.GetString(nameBytes) ?? Encoding.Latin1.GetString(nameBytes);
    }

    private static string? ExtractCharsetLabel(string? httpContentType, byte[] data)
    {
        var headAscii = Encoding.Latin1.GetString(data, 0, Math.Min(data.Length, 2048));
        foreach (var text in new[] { httpContentType, headAscii })
        {
            if (string.IsNullOrEmpty(text)) continue;
            var m = CharsetLabelRegex().Match(text);
            if (!m.Success) continue;
            var label = (m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : m.Groups[2].Value).ToLowerInvariant();
            if (label.Length > 0) return label;
        }
        return null;
    }

    private static (string Text, string EncodingName)? DecodeWithLabel(byte[] data, string label)
    {
        if (label is "utf-8" or "utf8" or "utf-16" or "utf-16le" or "utf-16be")
            return (Encoding.UTF8.GetString(data), "utf-8");
        if (label.Contains("gb", StringComparison.Ordinal) || label == "chinese")
            return Gb18030 is { } gb ? (gb.GetString(data), "gb18030") : null;
        if (label.Contains("big5", StringComparison.Ordinal))
            return Big5 is { } b5 ? (b5.GetString(data), "big5") : null;
        if (label.Contains("1252", StringComparison.Ordinal) || label.Contains("8859-1", StringComparison.Ordinal) || label.Contains("latin1", StringComparison.Ordinal))
            return (Win1252.GetString(data), "windows-1252");
        return TryGetEncoding(label) is { } enc ? (enc.GetString(data), label) : null;
    }

    private static int ChinesePlausibilityScore(string text)
    {
        var score = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            if (v == 0xFFFD) score -= 25;
            else if (v is >= 0x4E00 and <= 0x9FA5) score += v <= 0x9400 ? 4 : 1;
            else if (v is >= 0x3000 and <= 0x303F or >= 0xFF00 and <= 0xFF5E) score += 3;
            else if (v is >= 0x3040 and <= 0x30FF) score -= 6;
            else if (v is >= 0xE000 and <= 0xF8FF) score -= 15;
        }
        return score;
    }
}

// MARK: - 原生安全 ZIP 读写器（支持中央目录、ZIP64、流式膨胀防 200 倍炸弹、零 extra 字段写出）

public static class SafeZip
{
    public readonly record struct WriteItem(string Path, byte[] Data, bool Compress = true);

    private static readonly uint[] CrcTable = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    internal static uint ComputeCrc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    public static bool IsZip(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B;

    public static List<ArchiveEntry> ReadEntries(byte[] archive) => Read(archive);

    public static List<ArchiveEntry> Read(
        byte[] archive,
        long maxTotalBytes = ArchiveLimits.MaxTotalBytes,
        int maxRatio = ArchiveLimits.MaxCompressionRatio)
    {
        if (archive.Length < 22) throw new ImportTrouble.Corrupted("压缩包不完整");
        var minSearch = Math.Max(0, archive.Length - 65_558);
        var eocdOffset = -1;
        for (var pos = archive.Length - 22; pos >= minSearch; pos--)
        {
            if (U32(archive, pos) == 0x0605_4B50u)
            {
                eocdOffset = pos;
                break;
            }
        }
        if (eocdOffset < 0) throw new ImportTrouble.Corrupted("找不到 ZIP 中央目录结尾");

        ulong cdSize = U32(archive, eocdOffset + 12);
        ulong cdOffset = U32(archive, eocdOffset + 16);
        ulong entryCount = U16(archive, eocdOffset + 10);

        if (eocdOffset >= 20 && U32(archive, eocdOffset - 20) == 0x0706_4B50u)
        {
            var z64Offset = (int)U64(archive, eocdOffset - 12);
            if (z64Offset >= 0 && z64Offset + 56 <= archive.Length && U32(archive, z64Offset) == 0x0606_4B50u)
            {
                entryCount = U64(archive, z64Offset + 32);
                cdSize = U64(archive, z64Offset + 40);
                cdOffset = U64(archive, z64Offset + 48);
            }
        }

        if (entryCount > ArchiveLimits.MaxEntryCount)
            throw new ImportTrouble.MaliciousArchive($"压缩包内文件数（{entryCount}）超过安全上限");

        if (cdOffset + cdSize > (ulong)archive.Length)
            throw new ImportTrouble.Corrupted("ZIP 中央目录越界");

        var entries = new List<ArchiveEntry>();
        long totalUncompressed = 0;
        var cursor = (int)cdOffset;
        var cdEnd = (int)(cdOffset + cdSize);

        while (cursor + 46 <= cdEnd)
        {
            if (U32(archive, cursor) != 0x0201_4B50u) throw new ImportTrouble.Corrupted("ZIP 中央目录记录头损坏");
            var flags = U16(archive, cursor + 8);
            var method = U16(archive, cursor + 10);
            var dosTime = U16(archive, cursor + 12);
            var dosDate = U16(archive, cursor + 14);
            ulong compSize = U32(archive, cursor + 20);
            ulong uncompSize = U32(archive, cursor + 24);
            int nameLen = U16(archive, cursor + 28);
            int extraLen = U16(archive, cursor + 30);
            int commentLen = U16(archive, cursor + 32);
            var extAttr = U32(archive, cursor + 38);
            ulong localOffset = U32(archive, cursor + 42);

            var nameStart = cursor + 46;
            var extraStart = nameStart + nameLen;
            var nextRecord = extraStart + extraLen + commentLen;
            if (nextRecord > cdEnd) throw new ImportTrouble.Corrupted("ZIP 中央目录条目越界");

            if (uncompSize == 0xFFFF_FFFFu || compSize == 0xFFFF_FFFFu || localOffset == 0xFFFF_FFFFu)
            {
                var ex = extraStart;
                while (ex + 4 <= extraStart + extraLen)
                {
                    var tag = U16(archive, ex);
                    var sz = U16(archive, ex + 2);
                    var fieldStart = ex + 4;
                    if (tag == 0x0001 && fieldStart + sz <= extraStart + extraLen)
                    {
                        var zCur = fieldStart;
                        if (uncompSize == 0xFFFF_FFFFu && zCur + 8 <= fieldStart + sz) { uncompSize = U64(archive, zCur); zCur += 8; }
                        if (compSize == 0xFFFF_FFFFu && zCur + 8 <= fieldStart + sz) { compSize = U64(archive, zCur); zCur += 8; }
                        if (localOffset == 0xFFFF_FFFFu && zCur + 8 <= fieldStart + sz) { localOffset = U64(archive, zCur); }
                    }
                    ex = fieldStart + sz;
                }
            }

            cursor = nextRecord;

            if ((flags & 0x0001) != 0) throw new ImportTrouble.UnsupportedFormat("暂不支持带密码加密的 ZIP 压缩包，请先解压后再导入。");

            var unixMode = (extAttr >> 16) & 0xF000u;
            if (unixMode == 0xA000u) continue;

            var nameBytes = archive.AsSpan(nameStart, nameLen).ToArray();
            var rawName = WebCharset.DecodeZipFileName(nameBytes, (flags & 0x0800) != 0);
            if (rawName.EndsWith('/')) continue;
            if (ImportNames.SanitizeArchivePath(rawName) is not { } cleanPath) continue;

            if (uncompSize > ArchiveLimits.MaxSingleEntryBytes)
                throw new ImportTrouble.MaliciousArchive($"文件“{cleanPath}”解压后超过单文件上限");
            if (compSize > 0 && uncompSize > 1_048_576 && uncompSize / compSize > (ulong)maxRatio)
                throw new ImportTrouble.MaliciousArchive($"文件“{cleanPath}”压缩比异常（超过 {maxRatio} 倍），已拦截压缩炸弹");

            var loc = (int)localOffset;
            if (loc < 0 || loc + 30 > archive.Length || U32(archive, loc) != 0x0403_4B50u)
                throw new ImportTrouble.Corrupted($"ZIP 本地文件头损坏：{cleanPath}");

            int locNameLen = U16(archive, loc + 26);
            int locExtraLen = U16(archive, loc + 28);
            var dataStart = loc + 30 + locNameLen + locExtraLen;
            var dataEnd = dataStart + (int)compSize;
            if (dataStart < 0 || dataEnd > archive.Length)
                throw new ImportTrouble.Corrupted($"ZIP 数据段越界：{cleanPath}");

            var remainingBudget = (int)Math.Min(ArchiveLimits.MaxSingleEntryBytes, maxTotalBytes - totalUncompressed);
            if (remainingBudget < 0) throw new ImportTrouble.MaliciousArchive("压缩包总解压体积超过 4 GB 安全上限");

            byte[] content;
            if (method == 0)
            {
                if ((int)compSize > remainingBudget) throw new ImportTrouble.MaliciousArchive("压缩包总解压体积超过安全上限");
                content = archive.AsSpan(dataStart, (int)compSize).ToArray();
            }
            else if (method == 8)
            {
                content = InflateRaw(archive, dataStart, (int)compSize, remainingBudget, maxRatio);
            }
            else
            {
                throw new ImportTrouble.UnsupportedFormat($"ZIP 使用了不支持的压缩算法（method={method}）");
            }

            totalUncompressed += content.Length;
            if (totalUncompressed > maxTotalBytes) throw new ImportTrouble.MaliciousArchive("压缩包总解压体积超过 4 GB 安全上限");

            entries.Add(new ArchiveEntry(cleanPath, content, DosDateTime(dosDate, dosTime)));
        }

        return entries;
    }

    public static byte[] Write(IReadOnlyList<WriteItem> items)
    {
        using var outMs = new MemoryStream();
        using var central = new MemoryStream();
        var recordsCount = 0;

        foreach (var item in items)
        {
            var nameBytes = Encoding.UTF8.GetBytes(item.Path);
            var rawBytes = item.Data;
            var crc = ComputeCrc32(rawBytes);
            var deflated = item.Compress && rawBytes.Length > 0 ? DeflateRaw(rawBytes) : null;
            var (compressed, method) = deflated is not null ? (deflated, (ushort)8) : (rawBytes, (ushort)0);

            var localOffset = (uint)outMs.Position;
            AppendU32(outMs, 0x0403_4B50u);
            AppendU16(outMs, 20);
            AppendU16(outMs, 0x0800);
            AppendU16(outMs, method);
            AppendU16(outMs, 0);
            AppendU16(outMs, 0x5998);
            AppendU32(outMs, crc);
            AppendU32(outMs, (uint)compressed.Length);
            AppendU32(outMs, (uint)rawBytes.Length);
            AppendU16(outMs, (ushort)nameBytes.Length);
            AppendU16(outMs, 0); // extra length = 0
            outMs.Write(nameBytes);
            outMs.Write(compressed);

            AppendU32(central, 0x0201_4B50u);
            AppendU16(central, 20);
            AppendU16(central, 20);
            AppendU16(central, 0x0800);
            AppendU16(central, method);
            AppendU16(central, 0);
            AppendU16(central, 0x5998);
            AppendU32(central, crc);
            AppendU32(central, (uint)compressed.Length);
            AppendU32(central, (uint)rawBytes.Length);
            AppendU16(central, (ushort)nameBytes.Length);
            AppendU16(central, 0);
            AppendU16(central, 0);
            AppendU16(central, 0);
            AppendU16(central, 0);
            AppendU32(central, 0);
            AppendU32(central, localOffset);
            central.Write(nameBytes);
            recordsCount++;
        }

        var cdOffset = (uint)outMs.Position;
        var cdBytes = central.ToArray();
        outMs.Write(cdBytes);
        AppendU32(outMs, 0x0605_4B50u);
        AppendU16(outMs, 0);
        AppendU16(outMs, 0);
        AppendU16(outMs, (ushort)(recordsCount & 0xFFFF));
        AppendU16(outMs, (ushort)(recordsCount & 0xFFFF));
        AppendU32(outMs, (uint)cdBytes.Length);
        AppendU32(outMs, cdOffset);
        AppendU16(outMs, 0);
        return outMs.ToArray();
    }

    internal static byte[] InflateRaw(byte[] bytes, int offset, int length, int maxOutput, int ratioLimit)
    {
        if (length == 0) return [];
        try
        {
            using var src = new MemoryStream(bytes, offset, length, writable: false);
            using var ds = new DeflateStream(src, CompressionMode.Decompress);
            using var dst = new MemoryStream();
            var buf = new byte[32_768];
            while (true)
            {
                var n = ds.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                if (dst.Length + n > maxOutput)
                {
                    if (length > 0 && dst.Length + n > 1_048_576 && (dst.Length + n) / Math.Max(1, length) > ratioLimit)
                        throw new ImportTrouble.MaliciousArchive($"压缩包膨胀比超过 {ratioLimit} 倍，已停止读取");
                    throw new ImportTrouble.MaliciousArchive("压缩包解压大小超过安全上限");
                }
                dst.Write(buf, 0, n);
                if (length > 0 && dst.Length > 1_048_576 && dst.Length / Math.Max(1, length) > ratioLimit)
                    throw new ImportTrouble.MaliciousArchive($"压缩包膨胀比超过 {ratioLimit} 倍，已停止读取");
            }
            return dst.ToArray();
        }
        catch (ImportTrouble)
        {
            throw;
        }
        catch (Exception)
        {
            throw new ImportTrouble.Corrupted("压缩数据损坏");
        }
    }

    internal static byte[] DeflateRaw(byte[] bytes)
    {
        using var dst = new MemoryStream();
        using (var ds = new DeflateStream(dst, CompressionLevel.Optimal, leaveOpen: true))
        {
            ds.Write(bytes, 0, bytes.Length);
        }
        return dst.ToArray();
    }

    private static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o, 2));
    private static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o, 4));
    private static ulong U64(byte[] b, int o) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o, 8));

    private static void AppendU16(Stream s, ushort v)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buf, v);
        s.Write(buf);
    }

    private static void AppendU32(Stream s, uint v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, v);
        s.Write(buf);
    }

    private static DateTimeOffset? DosDateTime(ushort date, ushort time)
    {
        if (date == 0) return null;
        try
        {
            var year = ((date >> 9) & 0x7F) + 1980;
            var month = Math.Clamp((date >> 5) & 0x0F, 1, 12);
            var day = Math.Clamp(date & 0x1F, 1, 31);
            var hour = Math.Clamp((time >> 11) & 0x1F, 0, 23);
            var min = Math.Clamp((time >> 5) & 0x3F, 0, 59);
            var sec = Math.Clamp((time & 0x1F) * 2, 0, 59);
            return new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero);
        }
        catch
        {
            return null;
        }
    }
}

// MARK: - 原生安全 TAR / .tar.gz 读写器（支持 ustar、GNU LongLink、PAX path，用于语雀 .lakebook）

public static class SafeTar
{
    public static bool IsGzip(ReadOnlySpan<byte> data) =>
        data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B;

    public static List<ArchiveEntry> Read(
        byte[] rawArchive,
        long maxTotalBytes = ArchiveLimits.MaxTotalBytes,
        int maxRatio = ArchiveLimits.MaxCompressionRatio)
    {
        byte[] tarBytes;
        if (IsGzip(rawArchive))
        {
            var cap = Math.Min(maxTotalBytes, Math.Max(1_048_576L, (long)rawArchive.Length * maxRatio));
            try
            {
                using var src = new MemoryStream(rawArchive, writable: false);
                using var gz = new GZipStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                var buf = new byte[32_768];
                while (true)
                {
                    var n = gz.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    if (dst.Length + n > cap) throw new ImportTrouble.MaliciousArchive("GZIP 解压体积或压缩比超过安全上限");
                    dst.Write(buf, 0, n);
                }
                tarBytes = dst.ToArray();
            }
            catch (ImportTrouble) { throw; }
            catch { throw new ImportTrouble.Corrupted("GZIP 压缩流损坏"); }
        }
        else
        {
            tarBytes = rawArchive;
        }

        var results = new List<ArchiveEntry>();
        var cursor = 0;
        long totalBytes = 0;
        string? nextLongName = null;
        string? nextPaxPath = null;

        while (cursor + 512 <= tarBytes.Length)
        {
            var allZero = true;
            for (var k = 0; k < 512; k++)
            {
                if (tarBytes[cursor + k] != 0) { allZero = false; break; }
            }
            if (allZero) break;

            var nameRaw = ReadNullTerminated(tarBytes, cursor, 100);
            var sizeOctal = ReadNullTerminated(tarBytes, cursor + 124, 12).Trim();
            var mtimeOctal = ReadNullTerminated(tarBytes, cursor + 136, 12).Trim();
            var typeFlag = tarBytes[cursor + 156];
            var prefixRaw = ReadNullTerminated(tarBytes, cursor + 345, 155);

            var size = ParseOctal(sizeOctal);
            var dataStart = cursor + 512;
            var padded = ((size + 511) / 512) * 512;
            if (size < 0 || size > ArchiveLimits.MaxSingleEntryBytes || dataStart + size > tarBytes.Length)
                throw new ImportTrouble.Corrupted("TAR 条目长度损坏或越界");

            cursor = dataStart + padded;

            if (typeFlag == (byte)'L')
            {
                nextLongName = ReadNullTerminated(tarBytes, dataStart, size);
                continue;
            }
            if (typeFlag is (byte)'x' or (byte)'g')
            {
                var pax = Encoding.UTF8.GetString(tarBytes, dataStart, size);
                foreach (var line in pax.Split('\n'))
                {
                    var sp = line.IndexOf(' ');
                    if (sp < 0) continue;
                    var kv = line[(sp + 1)..];
                    if (kv.StartsWith("path=", StringComparison.Ordinal) && typeFlag == (byte)'x')
                        nextPaxPath = kv["path=".Length..];
                }
                continue;
            }

            string combinedName;
            if (nextPaxPath is not null) { combinedName = nextPaxPath; nextPaxPath = null; nextLongName = null; }
            else if (nextLongName is not null) { combinedName = nextLongName; nextLongName = null; }
            else if (prefixRaw.Length > 0) combinedName = $"{prefixRaw}/{nameRaw}";
            else combinedName = nameRaw;

            if (typeFlag is not (0 or (byte)'0')) continue;
            if (ImportNames.SanitizeArchivePath(combinedName) is not { } cleanPath) continue;

            totalBytes += size;
            if (totalBytes > maxTotalBytes || results.Count >= ArchiveLimits.MaxEntryCount)
                throw new ImportTrouble.MaliciousArchive("TAR 包内容超过安全上限");

            var mod = TryParseOctalLong(mtimeOctal) is { } sec ? DateTimeOffset.FromUnixTimeSeconds(sec) : (DateTimeOffset?)null;
            results.Add(new ArchiveEntry(cleanPath, tarBytes.AsSpan(dataStart, size).ToArray(), mod));
        }

        return results;
    }

    public static byte[] WriteTarGz(IReadOnlyList<(string Path, byte[] Data)> entries)
    {
        using var tar = new MemoryStream();
        foreach (var (path, data) in entries)
        {
            var block = new byte[512];
            var nameBytes = Encoding.UTF8.GetBytes(path);
            Array.Copy(nameBytes, 0, block, 0, Math.Min(99, nameBytes.Length));
            WriteOctal(block, 100, 8, 420);
            WriteOctal(block, 124, 12, data.Length);
            WriteOctal(block, 136, 12, 1_766_534_400);
            block[156] = (byte)'0';
            var magic = Encoding.ASCII.GetBytes("ustar\000");
            Array.Copy(magic, 0, block, 257, magic.Length);
            for (var i = 148; i < 156; i++) block[i] = 0x20;
            var sum = 0;
            foreach (var b in block) sum += b;
            WriteOctal(block, 148, 7, sum);
            tar.Write(block);
            tar.Write(data);
            var rem = data.Length % 512;
            if (rem != 0) tar.Write(new byte[512 - rem]);
        }
        tar.Write(new byte[1024]);

        using var gzOut = new MemoryStream();
        using (var gz = new GZipStream(gzOut, CompressionLevel.Optimal, leaveOpen: true))
        {
            var tarArr = tar.ToArray();
            gz.Write(tarArr, 0, tarArr.Length);
        }
        return gzOut.ToArray();
    }

    private static int ParseOctal(string s) => (int)(TryParseOctalLong(s) ?? 0L);

    private static long? TryParseOctalLong(string s)
    {
        if (s.Length == 0) return null;
        long acc = 0;
        foreach (var ch in s)
        {
            if (ch is < '0' or > '7') return null;
            acc = (acc << 3) + (ch - '0');
        }
        return acc;
    }

    private static void WriteOctal(byte[] block, int offset, int length, int value)
    {
        var s = Convert.ToString(value, 8).PadLeft(Math.Max(0, length - 1), '0');
        var bytes = Encoding.ASCII.GetBytes(s);
        Array.Copy(bytes, 0, block, offset, Math.Min(length - 1, bytes.Length));
        block[offset + length - 1] = 0;
    }

    private static string ReadNullTerminated(byte[] bytes, int offset, int maxLen)
    {
        var end = offset;
        var limit = Math.Min(bytes.Length, offset + maxLen);
        while (end < limit && bytes[end] != 0) end++;
        return WebCharset.DecodeZipFileName(bytes.AsSpan(offset, end - offset).ToArray(), utf8Flag: true);
    }
}

// MARK: - MD5、Evernote ENC0 解密、JPEG GPS EXIF 剥离与魔数图片识别

public static class ImportCrypto
{
    public static string Md5Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(MD5.HashData(data));

    public static string? DecryptEvernoteENC0(string base64Payload, string passphrase)
    {
        try
        {
            var raw = Convert.FromBase64String(base64Payload.Trim());
            if (raw.Length <= 4 + 16 + 16 + 16 + 32) return null;
            if (Encoding.ASCII.GetString(raw, 0, 4) != "ENC0") return null;

            var salt = raw.AsSpan(4, 16).ToArray();
            var salthmac = raw.AsSpan(20, 16).ToArray();
            var iv = raw.AsSpan(36, 16).ToArray();
            var cipherBody = raw.AsSpan(52, raw.Length - 52 - 32).ToArray();
            var expectedHmac = raw.AsSpan(raw.Length - 32, 32);

            var hmacKey = Rfc2898DeriveBytes.Pbkdf2(passphrase, salthmac, 50_000, HashAlgorithmName.SHA256, 16);
            var actualHmac = HMACSHA256.HashData(hmacKey, raw.AsSpan(0, raw.Length - 32));
            if (!CryptographicOperations.FixedTimeEquals(actualHmac, expectedHmac)) return null;

            var aesKey = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 50_000, HashAlgorithmName.SHA256, 16);
            using var aes = Aes.Create();
            aes.Key = aesKey;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var decryptor = aes.CreateDecryptor();
            var plainBytes = decryptor.TransformFinalBlock(cipherBody, 0, cipherBody.Length);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return null;
        }
    }

    public static byte[] StripJpegGpsExif(byte[] data)
    {
        if (data.Length <= 4 || data[0] != 0xFF || data[1] != 0xD8) return data;
        using var outMs = new MemoryStream(data.Length);
        outMs.WriteByte(0xFF);
        outMs.WriteByte(0xD8);
        var i = 2;
        while (i + 1 < data.Length)
        {
            if (data[i] != 0xFF)
            {
                outMs.Write(data, i, data.Length - i);
                break;
            }
            var marker = data[i + 1];
            if (marker is 0xDA or 0xD9)
            {
                outMs.Write(data, i, data.Length - i);
                break;
            }
            if (marker == 0x00 || marker is >= 0xD0 and <= 0xD7)
            {
                outMs.WriteByte(0xFF);
                outMs.WriteByte(marker);
                i += 2;
                continue;
            }
            if (i + 3 >= data.Length)
            {
                outMs.Write(data, i, data.Length - i);
                break;
            }
            var segLen = (data[i + 2] << 8) | data[i + 3];
            if (segLen < 2 || i + 2 + segLen > data.Length)
            {
                outMs.Write(data, i, data.Length - i);
                break;
            }
            if (marker != 0xE1) outMs.Write(data, i, 2 + segLen);
            i += 2 + segLen;
        }
        return outMs.ToArray();
    }

    public static (string Ext, string Mime)? SniffImageType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G')
            return ("png", "image/png");
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return ("jpg", "image/jpeg");
        if (data.Length >= 6 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'8')
            return ("gif", "image/gif");
        if (data.Length >= 12 && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F' &&
            data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
            return ("webp", "image/webp");
        if (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M')
            return ("bmp", "image/bmp");

        var head = Encoding.UTF8.GetString(data[..Math.Min(data.Length, 256)]).Trim();
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
            (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
        {
            return ("svg", "image/svg+xml");
        }
        return null;
    }
}
