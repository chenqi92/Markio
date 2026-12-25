using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markio.Text;
using MiniDom = Markio.Text.HtmlPaste.MiniDom;

namespace Markio;

public enum ImportSourceKind
{
    Auto,
    Folder,
    Bear,
    Obsidian,
    Docx,
    Lakebook,
    Notion,
    Enex,
    Siyuan,
    Flomo,
    Weread,
    Logseq,
    Roam,
}

public static class ImportSourceKindExtensions
{
    public static string Wire(this ImportSourceKind kind) => kind switch
    {
        ImportSourceKind.Auto => "auto",
        ImportSourceKind.Folder => "folder",
        ImportSourceKind.Bear => "bear",
        ImportSourceKind.Obsidian => "obsidian",
        ImportSourceKind.Docx => "docx",
        ImportSourceKind.Lakebook => "lakebook",
        ImportSourceKind.Notion => "notion",
        ImportSourceKind.Enex => "enex",
        ImportSourceKind.Siyuan => "siyuan",
        ImportSourceKind.Flomo => "flomo",
        ImportSourceKind.Weread => "weread",
        ImportSourceKind.Logseq => "logseq",
        ImportSourceKind.Roam => "roam",
        _ => "folder",
    };

    public static ImportSourceKind? FromWire(string wire) => wire switch
    {
        "auto" => ImportSourceKind.Auto,
        "folder" => ImportSourceKind.Folder,
        "bear" => ImportSourceKind.Bear,
        "obsidian" => ImportSourceKind.Obsidian,
        "docx" => ImportSourceKind.Docx,
        "lakebook" => ImportSourceKind.Lakebook,
        "notion" => ImportSourceKind.Notion,
        "enex" => ImportSourceKind.Enex,
        "siyuan" => ImportSourceKind.Siyuan,
        "flomo" => ImportSourceKind.Flomo,
        "weread" => ImportSourceKind.Weread,
        "logseq" => ImportSourceKind.Logseq,
        "roam" => ImportSourceKind.Roam,
        _ => null,
    };
}

public sealed record ImportWarning(string DocTitle, string Detail);

public sealed class ImportAttachmentDraft(string relativePath, byte[] data)
{
    public string RelativePath { get; } = relativePath;
    public byte[] Data { get; } = data;
    public string ContentHash { get; } = Digest.Version(data);
}

public sealed record ImportDocDraft(
    string SourceId,
    string SourceHash,
    string RelativePath,
    string Title,
    string Markdown,
    DateTimeOffset? Modified = null);

public sealed record ImportPlan(
    ImportSourceKind Kind,
    string TargetFolder = "",
    IReadOnlyList<ImportDocDraft>? Docs = null,
    IReadOnlyList<ImportAttachmentDraft>? Attachments = null,
    IReadOnlyList<ImportWarning>? Warnings = null,
    string? DetectedOpml = null,
    string? RejectedReason = null)
{
    public IReadOnlyList<ImportDocDraft> DocList => Docs ?? [];
    public IReadOnlyList<ImportAttachmentDraft> AttachmentList => Attachments ?? [];
    public IReadOnlyList<ImportWarning> WarningList => Warnings ?? [];
}

public sealed record ImportLedgerEntry(string Key, string Path, string SourceHash, string WrittenHash);

public sealed class ImportLedger
{
    private readonly string? filePath;
    private readonly Lock gate = new();
    private readonly Dictionary<string, ImportLedgerEntry> entries = new(StringComparer.Ordinal);

    public ImportLedger(string? filePath = null)
    {
        this.filePath = filePath;
        if (filePath is not null && File.Exists(filePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(filePath, Encoding.UTF8)) is JsonObject root)
                {
                    foreach (var (k, v) in root)
                    {
                        if (v is not JsonObject obj) continue;
                        var p = obj["path"]?.GetValue<string>();
                        var sh = obj["sourceHash"]?.GetValue<string>();
                        var wh = obj["writtenHash"]?.GetValue<string>();
                        if (p is not null && sh is not null && wh is not null)
                            entries[k] = new ImportLedgerEntry(k, p, sh, wh);
                    }
                }
            }
            catch
            {
            }
        }
    }

    public static string MakeKey(ImportSourceKind kind, string sourceId) => $"{kind.Wire()}|{sourceId}";

    public ImportLedgerEntry? Lookup(ImportSourceKind kind, string sourceId)
    {
        lock (gate) return entries.GetValueOrDefault(MakeKey(kind, sourceId));
    }

    public List<ImportLedgerEntry> AllEntries(ImportSourceKind kind)
    {
        var prefix = $"{kind.Wire()}|";
        lock (gate) return [.. entries.Values.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal))];
    }

    public void Record(ImportSourceKind kind, string sourceId, string path, string sourceHash, string writtenHash)
    {
        var k = MakeKey(kind, sourceId);
        lock (gate) entries[k] = new ImportLedgerEntry(k, path, sourceHash, writtenHash);
    }

    public void Save()
    {
        if (filePath is null) return;
        JsonObject root;
        lock (gate)
        {
            root = new JsonObject();
            foreach (var (k, e) in entries)
            {
                root[k] = new JsonObject
                {
                    ["key"] = e.Key,
                    ["path"] = e.Path,
                    ["sourceHash"] = e.SourceHash,
                    ["writtenHash"] = e.WrittenHash,
                };
            }
        }
        try
        {
            if (Path.GetDirectoryName(filePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, root.ToJsonString(), Encoding.UTF8);
        }
        catch
        {
        }
    }
}

public sealed class ImportOutcome
{
    public int WrittenCount { get; set; }
    public int UpdatedCount { get; set; }
    public int SkippedUnchangedCount { get; set; }
    public int ConflictBesideCount { get; set; }
    public int AttachmentsWrittenCount { get; set; }
    public string? ReportPath { get; set; }
    public List<string> BatchCreatedPaths { get; } = [];
    public bool WasCancelled { get; set; }
    public string? StoppedError { get; set; }
}

public interface IImportSink
{
    byte[]? ReadExisting(string path);
    void Write(byte[] data, string path, bool isUpdate);
    void DeleteHalfWritten(string path);
}

public sealed class MemoryImportSink(IReadOnlyDictionary<string, byte[]>? initial = null, int? failAfterWrites = null) : IImportSink
{
    public Dictionary<string, byte[]> Files { get; } = initial is null
        ? new Dictionary<string, byte[]>(StringComparer.Ordinal)
        : new Dictionary<string, byte[]>(initial, StringComparer.Ordinal);

    public Dictionary<string, List<byte[]>> HistorySnapshots { get; } = new(StringComparer.Ordinal);
    public int? FailAfterWrites { get; set; } = failAfterWrites;
    private int writesSoFar;

    public byte[]? ReadExisting(string path) => Files.GetValueOrDefault(path);

    public void Write(byte[] data, string path, bool isUpdate)
    {
        if (FailAfterWrites is { } limit && writesSoFar >= limit)
            throw new ImportTrouble.DiskFull("磁盘空间不足");
        writesSoFar++;
        if (isUpdate && Files.TryGetValue(path, out var prev))
        {
            if (!HistorySnapshots.TryGetValue(path, out var list)) HistorySnapshots[path] = list = [];
            list.Add(prev);
        }
        Files[path] = data;
    }

    public void DeleteHalfWritten(string path) => Files.Remove(path);
}

public static partial class NoteImporter
{
    public sealed record Input(
        ImportSourceKind Kind = ImportSourceKind.Auto,
        string TargetFolder = "",
        string FileName = "",
        byte[]? RawData = null,
        IReadOnlyList<ArchiveEntry>? Entries = null,
        string? EnexPassphrase = null,
        bool IncludeBearTrashed = false);

    [GeneratedRegex(@"\]\((https?%3A%2F%2F[^)\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FeishuEncodedLinkRegex();

    [GeneratedRegex(@"(?<!\S)#([^\s#][^#\n]*?\s+[^#\n]*?)#")]
    private static partial Regex BearMultiWordTagRegex();

    [GeneratedRegex(@"(?<!~)~([^~\n]+)~(?!~)")]
    private static partial Regex BearUnderlineRegex();

    [GeneratedRegex(@"\[\[([^\]|#]+)#(?:[^\]|#]+#)+([^\]|]+)(\|[^\]]+)?]]")]
    private static partial Regex ObsidianHeadingChainRegex();

    [GeneratedRegex(@"\^\[([^\]]+)]")]
    private static partial Regex ObsidianInlineFootnoteRegex();

    [GeneratedRegex(@"<card\b([^>]*?)(?:></card>|/>)", RegexOptions.IgnoreCase)]
    private static partial Regex YuqueCardRegex();

    [GeneratedRegex(@"\[([^\]]+)]\(https?://(?:www\.)?yuque\.com/[^)\s]+/([A-Za-z0-9._-]+)\)")]
    private static partial Regex YuqueInternalLinkRegex();

    [GeneratedRegex(@"^(.*?)\s*([0-9a-fA-F]{32})(?:_all)?(?:\.([A-Za-z0-9]+))?$")]
    private static partial Regex NotionUuidRegex();

    [GeneratedRegex(@"^Export-[0-9a-fA-F-]{32,36}/")]
    private static partial Regex NotionRootPrefixRegex();

    [GeneratedRegex(@"(!?)\[([^\]]*)]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"<note\b[^>]*>([\s\S]*?)</note>", RegexOptions.IgnoreCase)]
    private static partial Regex EnexNoteRegex();

    [GeneratedRegex(@"<\?xml[^>]*\?>|<!DOCTYPE[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex XmlDeclAndDoctypeRegex();

    [GeneratedRegex(@"<en-todo\b([^>]*)/?>", RegexOptions.IgnoreCase)]
    private static partial Regex EnTodoRegex();

    [GeneratedRegex(@"<li\b([^>]*style\s*=\s*[""'][^""']*--en-checked\s*:\s*(true|false)[^""']*[""'][^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex EnCheckedLiRegex();

    [GeneratedRegex(@"<en-media\b([^>]*)(?:></en-media>|/>)", RegexOptions.IgnoreCase)]
    private static partial Regex EnMediaRegex();

    [GeneratedRegex(@"<en-crypt\b([^>]*)>([\s\S]*?)</en-crypt>", RegexOptions.IgnoreCase)]
    private static partial Regex EnCryptRegex();

    [GeneratedRegex(@"<(\d{4}-\d{2}-\d{2})")]
    private static partial Regex LogseqDateRegex();

    [GeneratedRegex(@"^(\s*-\s+)(TODO|DOING|NOW|LATER|WAITING|DONE|CANCELED|CANCELLED)\s+(?:\[#[A-C]]\s+)?")]
    private static partial Regex LogseqTodoRegex();

    [GeneratedRegex(@"\(\(([0-9a-fA-F-]{8,})\)\)")]
    private static partial Regex LogseqBlockRefRegex();

    [GeneratedRegex(@"\(\(([A-Za-z0-9_-]{6,})\)\)")]
    private static partial Regex RoamBlockRefRegex();

    [GeneratedRegex(@"\^\^([^^\n]+)\^\^")]
    private static partial Regex RoamHighlightRegex();

    [GeneratedRegex(@"__([^_\n]+)__")]
    private static partial Regex RoamItalicRegex();

    public static ImportPlan Preview(Input input)
    {
        var lowerName = input.FileName.ToLowerInvariant();
        var data = input.RawData;
        if (data is not null)
        {
            if (data.Length >= 4 && data[0] == 0xD0 && data[1] == 0xCF && data[2] == 0x11 && data[3] == 0xE0)
                return new ImportPlan(ImportSourceKind.Docx, input.TargetFolder, RejectedReason: "这是旧版 .doc / .wps 或加密文档，请先在原软件里另存为 .docx 再导入。");
            if (lowerName.EndsWith(".one", StringComparison.Ordinal) || lowerName.EndsWith(".onepkg", StringComparison.Ordinal))
                return new ImportPlan(ImportSourceKind.Folder, input.TargetFolder, RejectedReason: "暂不直接读取 OneNote .one 文件，请在 OneNote 里导出为 .docx 后再导入。");
            if (lowerName.EndsWith(".notes", StringComparison.Ordinal))
                return new ImportPlan(ImportSourceKind.Enex, input.TargetFolder, RejectedReason: "印象笔记 .notes 备份含专有加密正文，请在印象笔记里改选导出为 .enex 格式再导入。");
        }

        List<ArchiveEntry> unpacked;
        if (input.Entries is not null)
        {
            unpacked = [];
            foreach (var e in input.Entries)
                if (ImportNames.SanitizeArchivePath(e.Path) is { } clean)
                    unpacked.Add(new ArchiveEntry(clean, e.Data, e.Modified));
        }
        else if (data is not null && SafeZip.IsZip(data))
        {
            unpacked = SafeZip.Read(data);
        }
        else if (data is not null && (SafeTar.IsGzip(data) || lowerName.EndsWith(".lakebook", StringComparison.Ordinal) ||
                 lowerName.EndsWith(".tar", StringComparison.Ordinal) || lowerName.EndsWith(".tgz", StringComparison.Ordinal) ||
                 lowerName.EndsWith(".tar.gz", StringComparison.Ordinal)))
        {
            unpacked = SafeTar.Read(data);
        }
        else
        {
            unpacked = [];
        }

        if (unpacked.Any(e => e.Path.EndsWith("db.sqlite", StringComparison.OrdinalIgnoreCase)) &&
            !unpacked.Any(e => e.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
        {
            return new ImportPlan(ImportSourceKind.Logseq, input.TargetFolder, RejectedReason: "这是 Logseq 数据库版目录（db.sqlite），请先在 Logseq 中导出为标准 Markdown 文件夹后再导入。");
        }

        var resolved = ResolveKind(input.Kind, lowerName, data, unpacked);
        return resolved switch
        {
            ImportSourceKind.Bear => ParseBearAndTextBundle(unpacked, input.TargetFolder, input.IncludeBearTrashed),
            ImportSourceKind.Obsidian => ParseObsidian(unpacked, input.TargetFolder),
            ImportSourceKind.Docx => ParseDocx(unpacked, input.FileName, input.TargetFolder),
            ImportSourceKind.Lakebook => ParseLakebook(unpacked, input.TargetFolder),
            ImportSourceKind.Notion => ParseNotion(unpacked, input.TargetFolder),
            ImportSourceKind.Enex => ParseEnexOrReject(data, unpacked, input.EnexPassphrase, input.TargetFolder),
            ImportSourceKind.Siyuan => ParseSiYuan(unpacked, input.TargetFolder),
            ImportSourceKind.Flomo => ParseFlomo(unpacked, input.TargetFolder),
            ImportSourceKind.Weread => ParseWeRead(
                data is not null ? WebCharset.Decode(data).Text : unpacked.FirstOrDefault() is { } f0 ? WebCharset.Decode(f0.Data).Text : "",
                input.TargetFolder),
            ImportSourceKind.Logseq => ParseLogseq(unpacked, input.TargetFolder),
            ImportSourceKind.Roam => ParseRoam(
                unpacked.FirstOrDefault(e => e.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))?.Data ?? data ?? [],
                input.TargetFolder),
            _ => ParseFolderOrSingle(data, unpacked, input.FileName, input.TargetFolder),
        };
    }

    private static ImportPlan ParseEnexOrReject(byte[]? data, List<ArchiveEntry> unpacked, string? passphrase, string targetFolder)
    {
        var xml = data is not null
            ? WebCharset.Decode(data).Text
            : unpacked.FirstOrDefault(e => e.Path.EndsWith(".enex", StringComparison.OrdinalIgnoreCase)) is { } en ? WebCharset.Decode(en.Data).Text : "";
        if (xml.Contains("<yinxiang-export", StringComparison.Ordinal) || xml.Contains("encoding=\"base64:aes\"", StringComparison.Ordinal))
            return new ImportPlan(ImportSourceKind.Enex, targetFolder, RejectedReason: "印象笔记 .notes 含加密内容，请改选导出 .enex。");
        return ParseEnex(xml, passphrase, targetFolder);
    }

    private static ImportPlan ParseFolderOrSingle(byte[]? data, List<ArchiveEntry> unpacked, string fileName, string targetFolder)
    {
        if (unpacked.Count == 0 && data is not null)
        {
            var single = fileName.Length == 0 ? "导入笔记.md" : fileName;
            if (single.EndsWith(".opml", StringComparison.OrdinalIgnoreCase))
            {
                var opml = WebCharset.Decode(data).Text;
                if (opml.Contains("xmlurl", StringComparison.OrdinalIgnoreCase))
                    return new ImportPlan(ImportSourceKind.Folder, targetFolder, DetectedOpml: opml);
            }
            return ParseGenericEntries([new ArchiveEntry(single, data)], targetFolder);
        }
        return ParseGenericEntries(unpacked, targetFolder);
    }

    public static ImportOutcome Execute(
        ImportPlan plan,
        IImportSink sink,
        ImportLedger ledger,
        Func<bool>? isCancelled = null)
    {
        var checkCancel = isCancelled ?? (() => false);
        var outcome = new ImportOutcome();
        if (plan.RejectedReason is not null)
        {
            outcome.StoppedError = plan.RejectedReason;
            return outcome;
        }
        var baseFolder = plan.TargetFolder.Trim('/');
        string FullPath(string rel)
        {
            var clean = rel.Trim('/');
            return baseFolder.Length == 0 ? clean : $"{baseFolder}/{clean}";
        }

        var runtimeWarnings = new List<ImportWarning>(plan.WarningList);
        var seenKeys = plan.DocList.Select(d => ImportLedger.MakeKey(plan.Kind, d.SourceId)).ToHashSet(StringComparer.Ordinal);
        var disappeared = ledger.AllEntries(plan.Kind).Count(e => !seenKeys.Contains(e.Key));
        if (disappeared > 0) runtimeWarnings.Add(new ImportWarning("来源变更", $"原来源里少了 {disappeared} 篇，本地已保留未删"));

        foreach (var att in plan.AttachmentList)
        {
            if (checkCancel()) { outcome.WasCancelled = true; return outcome; }
            var dest = FullPath(att.RelativePath);
            if (sink.ReadExisting(dest) is { } existing && Digest.Version(existing) == att.ContentHash) continue;
            try
            {
                sink.Write(att.Data, dest, isUpdate: false);
                outcome.AttachmentsWrittenCount++;
                outcome.BatchCreatedPaths.Add(dest);
            }
            catch (Exception ex)
            {
                sink.DeleteHalfWritten(dest);
                outcome.StoppedError = $"{ex.Message}：停在附件 {dest}，前面写好的已保留";
                return outcome;
            }
        }

        var allocatedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in plan.DocList)
        {
            if (checkCancel()) { outcome.WasCancelled = true; break; }
            var prev = ledger.Lookup(plan.Kind, doc.SourceId);
            var desiredPath = FullPath(doc.RelativePath);

            if (prev is not null)
            {
                if (prev.SourceHash == doc.SourceHash && sink.ReadExisting(prev.Path) is not null)
                {
                    outcome.SkippedUnchangedCount++;
                    allocatedPaths.Add(prev.Path);
                    continue;
                }
                if (sink.ReadExisting(prev.Path) is { } curBytes)
                {
                    var curLocalHash = Digest.Version(curBytes);
                    var outBytes = Encoding.UTF8.GetBytes(doc.Markdown);
                    if (curLocalHash == prev.WrittenHash)
                    {
                        try
                        {
                            sink.Write(outBytes, prev.Path, isUpdate: true);
                            if (checkCancel())
                            {
                                try { sink.Write(curBytes, prev.Path, isUpdate: false); } catch { }
                                outcome.WasCancelled = true;
                                break;
                            }
                            ledger.Record(plan.Kind, doc.SourceId, prev.Path, doc.SourceHash, Digest.Version(outBytes));
                            outcome.UpdatedCount++;
                            allocatedPaths.Add(prev.Path);
                            continue;
                        }
                        catch (Exception ex)
                        {
                            outcome.StoppedError = $"写入 {prev.Path} 时出错（{ex.Message}），前面写好的已保留";
                            break;
                        }
                    }
                    else
                    {
                        var dir = FolderOf(prev.Path);
                        var stem = StemOf(prev.Path);
                        var besideWanted = dir.Length == 0 ? $"{stem}（重新导入）.md" : $"{dir}/{stem}（重新导入）.md";
                        var beside = UniqueNonCollidingPath(besideWanted, sink, allocatedPaths);
                        try
                        {
                            sink.Write(outBytes, beside, isUpdate: false);
                            if (checkCancel())
                            {
                                sink.DeleteHalfWritten(beside);
                                outcome.WasCancelled = true;
                                break;
                            }
                            ledger.Record(plan.Kind, doc.SourceId, beside, doc.SourceHash, Digest.Version(outBytes));
                            outcome.ConflictBesideCount++;
                            outcome.BatchCreatedPaths.Add(beside);
                            runtimeWarnings.Add(new ImportWarning(doc.Title, $"来源与本地都改过，已另存为 {beside}"));
                            continue;
                        }
                        catch (Exception ex)
                        {
                            sink.DeleteHalfWritten(beside);
                            outcome.StoppedError = $"写入 {beside} 时出错（{ex.Message}），前面写好的已保留";
                            break;
                        }
                    }
                }
            }

            var finalPath = UniqueNonCollidingPath(desiredPath, sink, allocatedPaths);
            var docBytes = Encoding.UTF8.GetBytes(doc.Markdown);
            try
            {
                sink.Write(docBytes, finalPath, isUpdate: false);
                if (checkCancel())
                {
                    sink.DeleteHalfWritten(finalPath);
                    outcome.WasCancelled = true;
                    break;
                }
                ledger.Record(plan.Kind, doc.SourceId, finalPath, doc.SourceHash, Digest.Version(docBytes));
                outcome.WrittenCount++;
                outcome.BatchCreatedPaths.Add(finalPath);
            }
            catch (Exception ex)
            {
                sink.DeleteHalfWritten(finalPath);
                outcome.StoppedError = $"磁盘满或写入失败（{ex.Message}），停在 {finalPath}，前面写好的已保留";
                break;
            }
        }

        if (runtimeWarnings.Count > 0 || outcome.ConflictBesideCount > 0)
        {
            var reportDest = UniqueNonCollidingPath(FullPath("导入记录.md"), sink, allocatedPaths);
            var reportMd = BuildReport(plan.Kind, outcome, runtimeWarnings);
            try
            {
                sink.Write(Encoding.UTF8.GetBytes(reportMd), reportDest, isUpdate: false);
                outcome.ReportPath = reportDest;
                outcome.BatchCreatedPaths.Add(reportDest);
            }
            catch
            {
            }
        }
        ledger.Save();
        return outcome;
    }

    private static string UniqueNonCollidingPath(string desired, IImportSink sink, HashSet<string> allocated)
    {
        var dir = FolderOf(desired);
        var name = NameOf(desired);
        var dot = name.LastIndexOf('.');
        var stem = dot >= 0 ? name[..dot] : name;
        var ext = dot >= 0 ? name[dot..] : "";
        var candidate = desired;
        var n = 2;
        while (allocated.Contains(candidate) || sink.ReadExisting(candidate) is not null)
        {
            var numbered = $"{stem} {n}{ext}";
            candidate = dir.Length == 0 ? numbered : $"{dir}/{numbered}";
            n++;
        }
        allocated.Add(candidate);
        return candidate;
    }

    private static string BuildReport(ImportSourceKind kind, ImportOutcome outcome, List<ImportWarning> warnings)
    {
        var sb = new StringBuilder("# 导入记录\n\n");
        sb.Append($"- 来源类型：{kind.Wire()}\n");
        sb.Append($"- 新增文档：{outcome.WrittenCount} 篇，更新：{outcome.UpdatedCount} 篇，未变跳过：{outcome.SkippedUnchangedCount} 篇，双边改动另存：{outcome.ConflictBesideCount} 篇，附件：{outcome.AttachmentsWrittenCount} 个\n\n");
        sb.Append("## 未能原样带入或需留意的项目\n\n");
        var order = new List<string>();
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var w in warnings)
        {
            if (!grouped.TryGetValue(w.DocTitle, out var list))
            {
                grouped[w.DocTitle] = list = [];
                order.Add(w.DocTitle);
            }
            if (!list.Contains(w.Detail, StringComparer.Ordinal)) list.Add(w.Detail);
        }
        foreach (var title in order)
        {
            sb.Append($"- [[{ImportNames.CleanSegment(title)}|{title}]]：{string.Join('；', grouped[title])}\n");
        }
        return sb.ToString();
    }

    private static string FolderOf(string path) => path.LastIndexOf('/') is >= 0 and var s ? path[..s] : "";
    private static string NameOf(string path) => path.LastIndexOf('/') is >= 0 and var s ? path[(s + 1)..] : path;
    private static string StemOf(string path) => NameOf(path) is var n && n.LastIndexOf('.') is >= 0 and var d ? n[..d] : NameOf(path);
    private static string ExtOf(string path) => NameOf(path) is var n && n.LastIndexOf('.') is >= 0 and var d ? n[(d + 1)..] : "";

    private static ImportSourceKind ResolveKind(ImportSourceKind requested, string fileName, byte[]? rawData, List<ArchiveEntry> entries)
    {
        if (requested != ImportSourceKind.Auto) return requested;
        if (fileName.EndsWith(".docx", StringComparison.Ordinal) || entries.Any(e => e.Path == "word/document.xml")) return ImportSourceKind.Docx;
        if (fileName.EndsWith(".bear2bk", StringComparison.Ordinal) || fileName.EndsWith(".bearnote", StringComparison.Ordinal) ||
            fileName.EndsWith(".textpack", StringComparison.Ordinal) ||
            entries.Any(e => e.Path.Contains(".textbundle/info.json", StringComparison.OrdinalIgnoreCase) || e.Path.Equals("info.json", StringComparison.OrdinalIgnoreCase)))
            return ImportSourceKind.Bear;
        if (fileName.EndsWith(".lakebook", StringComparison.Ordinal) || entries.Any(e => e.Path.EndsWith("$meta.json", StringComparison.Ordinal))) return ImportSourceKind.Lakebook;
        if (fileName.EndsWith(".enex", StringComparison.Ordinal) || fileName.EndsWith(".notes", StringComparison.Ordinal)) return ImportSourceKind.Enex;
        if (fileName.EndsWith(".sy.zip", StringComparison.Ordinal) || entries.Any(e => e.Path.EndsWith(".sy", StringComparison.OrdinalIgnoreCase))) return ImportSourceKind.Siyuan;
        if (entries.Any(e => e.Path.StartsWith("logseq/", StringComparison.Ordinal) || e.Path.Contains("___", StringComparison.Ordinal))) return ImportSourceKind.Logseq;
        if (entries.Any(e => e.Path.StartsWith(".obsidian/", StringComparison.Ordinal) || e.Path.EndsWith(".canvas", StringComparison.OrdinalIgnoreCase))) return ImportSourceKind.Obsidian;
        if (entries.Any(e => e.Path.StartsWith("Export-", StringComparison.Ordinal) || NotionUuidSplit(NameOf(e.Path)) is not null)) return ImportSourceKind.Notion;
        if (entries.Any(e => e.Path.Contains("flomo", StringComparison.OrdinalIgnoreCase) && e.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))) return ImportSourceKind.Flomo;

        var sampleBytes = entries.FirstOrDefault()?.Data ?? rawData;
        if (sampleBytes is not null && (fileName.EndsWith(".json", StringComparison.Ordinal) || (entries.Count == 1 && entries[0].Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))))
        {
            var head = Encoding.UTF8.GetString(sampleBytes, 0, Math.Min(sampleBytes.Length, 512));
            if (head.Contains("\"children\"", StringComparison.Ordinal) && (head.Contains("\"uid\"", StringComparison.Ordinal) || head.Contains("\"create-time\"", StringComparison.Ordinal)))
                return ImportSourceKind.Roam;
        }
        if (rawData is not null)
        {
            var head = WebCharset.Decode(rawData.AsSpan(0, Math.Min(rawData.Length, 1024)).ToArray()).Text;
            if (head.Contains("<en-export", StringComparison.Ordinal)) return ImportSourceKind.Enex;
            if (head.Contains("◆ ", StringComparison.Ordinal) && head.Contains(">>", StringComparison.Ordinal)) return ImportSourceKind.Weread;
        }
        return ImportSourceKind.Folder;
    }

    private static ImportPlan ParseGenericEntries(List<ArchiveEntry> entries, string targetFolder)
    {
        var docs = new List<ImportDocDraft>();
        var attachments = new List<ImportAttachmentDraft>();
        var warnings = new List<ImportWarning>();
        var attachmentMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var hashToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        HashSet<string> docExts = ["md", "markdown", "txt", "html", "htm", "mm", "opml"];
        HashSet<string> attFolderNames = ["attachments", "assets", "media", "files"];

        foreach (var entry in entries)
        {
            var ext = ExtOf(entry.Path).ToLowerInvariant();
            if (!docExts.Contains(ext))
            {
                var hash = Digest.Version(entry.Data);
                var parts = FolderOf(entry.Path).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (parts.Count > 0 && attFolderNames.Contains(parts[^1].ToLowerInvariant())) parts.RemoveAt(parts.Count - 1);
                var parentDir = string.Join('/', parts);
                if (!hashToAtt.TryGetValue(hash, out var attRel))
                {
                    var cleanName = ImportNames.CleanSegment(StemOf(entry.Path)) + (ext.Length == 0 ? "" : $".{ext}");
                    attRel = parentDir.Length == 0 ? $"附件/{cleanName}" : $"{parentDir}/附件/{cleanName}";
                    attachments.Add(new ImportAttachmentDraft(attRel, entry.Data));
                    hashToAtt[hash] = attRel;
                }
                attachmentMap[entry.Path] = attRel;
            }
        }

        foreach (var entry in entries)
        {
            var ext = ExtOf(entry.Path).ToLowerInvariant();
            if (ext is not ("md" or "markdown" or "txt" or "html" or "htm" or "mm")) continue;
            var rawText = WebCharset.Decode(entry.Data).Text;
            var folderParts = FolderOf(entry.Path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var title = StemOf(entry.Path);
            var relPath = ImportNames.CleanRelativeDocPath(folderParts, title);

            string md;
            if (ext is "html" or "htm")
            {
                var conv = HtmlPaste.Convert(rawText);
                if (conv.MergedCells > 0) warnings.Add(new ImportWarning(title, $"表格含 {conv.MergedCells} 处合并单元格，值已放左上格"));
                md = conv.Markdown;
            }
            else if (ext == "mm")
            {
                md = ConvertFreeMindXml(rawText, title);
            }
            else
            {
                md = FeishuEncodedLinkRegex().Replace(rawText, m => "](" + SafeUrlDecode(m.Groups[1].Value));
            }

            var docFolder = FolderOf(entry.Path);
            foreach (var (orig, newPath) in attachmentMap)
            {
                var relFromDoc = docFolder.Length > 0 && orig.StartsWith(docFolder + "/", StringComparison.Ordinal) ? orig[(docFolder.Length + 1)..] : orig;
                var newRel = docFolder.Length > 0 && newPath.StartsWith(docFolder + "/", StringComparison.Ordinal) ? newPath[(docFolder.Length + 1)..] : newPath;
                md = md.Replace($"]({relFromDoc})", $"]({newRel})", StringComparison.Ordinal);
            }
            docs.Add(new ImportDocDraft(entry.Path, Digest.Version(entry.Data), relPath, title, md, entry.Modified));
        }

        return new ImportPlan(ImportSourceKind.Folder, targetFolder, docs, attachments, warnings);
    }

    private static string ConvertFreeMindXml(string xml, string fallbackTitle)
    {
        var lines = new List<string>();
        var depth = 0;
        var i = 0;
        while (i < xml.Length)
        {
            var lt = xml.IndexOf('<', i);
            if (lt < 0) break;
            var gt = xml.IndexOf('>', lt + 1);
            if (gt < 0) break;
            var tagBody = xml[(lt + 1)..gt].Trim();
            i = gt + 1;
            if (tagBody.StartsWith("/node", StringComparison.OrdinalIgnoreCase))
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }
            if (tagBody.StartsWith("node", StringComparison.OrdinalIgnoreCase))
            {
                var selfClose = tagBody.EndsWith('/');
                var text = DecodeXmlEntities(ExtractXmlAttr(tagBody, "TEXT") ?? "").Trim();
                if (text.Length > 0)
                {
                    if (depth == 0) { lines.Add($"# {text}"); lines.Add(""); }
                    else if (depth == 1) { lines.Add($"## {text}"); lines.Add(""); }
                    else lines.Add(new string(' ', (depth - 2) * 2) + $"- {text}");
                }
                if (!selfClose) depth++;
            }
        }
        return lines.Count == 0 ? $"# {fallbackTitle}\n" : string.Join('\n', lines).Trim() + "\n";
    }

    private static ImportPlan ParseBearAndTextBundle(List<ArchiveEntry> entries, string targetFolder, bool includeTrashed)
    {
        var bundles = new Dictionary<string, Dictionary<string, ArchiveEntry>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var idx = entry.Path.IndexOf(".textbundle/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var prefix = entry.Path[..idx];
                var inner = entry.Path[(idx + ".textbundle/".Length)..];
                if (!bundles.TryGetValue(prefix, out var map)) bundles[prefix] = map = new(StringComparer.Ordinal);
                map[inner] = entry;
            }
            else if (!entry.Path.EndsWith("tags.json", StringComparison.Ordinal))
            {
                if (!bundles.TryGetValue("笔记", out var map)) bundles["笔记"] = map = new(StringComparer.Ordinal);
                map[entry.Path] = entry;
            }
        }

        var docs = new List<ImportDocDraft>();
        var attachments = new List<ImportAttachmentDraft>();
        var warnings = new List<ImportWarning>();
        var hashToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        var trashedSkipped = 0;

        foreach (var bundleKey in bundles.Keys.Order(StringComparer.Ordinal))
        {
            var files = bundles[bundleKey];
            var bundleTitle = NameOf(bundleKey);
            JsonObject? bearMeta = null;
            if (files.TryGetValue("info.json", out var infoEntry))
            {
                try
                {
                    bearMeta = (JsonNode.Parse(Encoding.UTF8.GetString(infoEntry.Data)) as JsonObject)?["net.shinyfrog.bear"] as JsonObject;
                }
                catch { }
            }

            bool Flag(string k)
            {
                var n = bearMeta?[k];
                if (n is JsonValue v)
                {
                    if (v.TryGetValue<bool>(out var b)) return b;
                    if (v.TryGetValue<int>(out var i)) return i != 0;
                }
                return false;
            }

            var uniqueId = bearMeta?["uniqueIdentifier"]?.GetValue<string>() ?? bundleKey;
            var isPinned = Flag("pinned");
            var isArchived = Flag("archived");
            var isTrashed = Flag("trashed");
            var isEncrypted = Flag("encrypted");
            var created = bearMeta?["creationDate"]?.GetValue<string>();
            var updated = bearMeta?["modificationDate"]?.GetValue<string>();
            var bearTags = (bearMeta?["tags"] as JsonArray)?.Select(t => t?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? [];

            if (isTrashed && !includeTrashed) { trashedSkipped++; continue; }
            var textEntry = files.FirstOrDefault(kv => kv.Key.StartsWith("text.", StringComparison.OrdinalIgnoreCase) && !kv.Key.Contains('/')).Value;
            var rawBytes = textEntry?.Data ?? [];
            if (isEncrypted && rawBytes.Length == 0)
            {
                warnings.Add(new ImportWarning(bundleTitle, "在 Bear 中已加密（备份里正文为 0 字节），请先在 Bear 解锁后再备份导入"));
                continue;
            }

            var md = WebCharset.Decode(rawBytes).Text;
            string[] subFolders = isArchived ? ["归档"] : [];
            var attFolderPrefix = isArchived ? "归档/附件" : "附件";

            foreach (var (innerPath, attEntry) in files)
            {
                if (!innerPath.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
                var ext = ExtOf(innerPath);
                var fileName = ImportNames.CleanSegment(StemOf(innerPath)) + (ext.Length == 0 ? "" : $".{ext}");
                var hash = Digest.Version(attEntry.Data);
                if (!hashToAtt.TryGetValue(hash, out var savedRel))
                {
                    savedRel = $"{attFolderPrefix}/{fileName}";
                    attachments.Add(new ImportAttachmentDraft(savedRel, attEntry.Data));
                    hashToAtt[hash] = savedRel;
                }
                var localRef = isArchived ? $"附件/{NameOf(savedRel)}" : savedRel;
                var widthRx = new Regex(@"!\[([^\]]*)]\(" + Regex.Escape(innerPath) + @"\)\s*<!--\s*\{\s*""width""\s*:\s*(\d+)[^}]*}\s*-->");
                md = widthRx.Replace(md, m => $"![{m.Groups[1].Value}|{m.Groups[2].Value}]({localRef})");
                md = md.Replace($"]({innerPath})", $"]({localRef})", StringComparison.Ordinal);
            }

            md = BearMultiWordTagRegex().Replace(md, m => "#" + string.Join('-', m.Groups[1].Value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            md = BearUnderlineRegex().Replace(md, "<u>$1</u>");

            var fixedLines = new List<string>();
            var srcLines = md.Split('\n');
            for (var idx = 0; idx < srcLines.Length; idx++)
            {
                if (srcLines[idx].TrimStart().StartsWith('|') && idx > 0)
                {
                    var prev = srcLines[idx - 1].Trim();
                    if (prev.Length > 0 && !prev.StartsWith('|')) fixedLines.Add("");
                }
                fixedLines.Add(srcLines[idx]);
            }
            md = AttachFrontMatter(string.Join('\n', fixedLines), isPinned, created, updated, bearTags);
            docs.Add(new ImportDocDraft(uniqueId, Digest.Version(rawBytes), ImportNames.CleanRelativeDocPath(subFolders, bundleTitle), bundleTitle, md));
        }

        if (trashedSkipped > 0) warnings.Add(new ImportWarning("Bear 回收站", $"已默认跳过回收站里的 {trashedSkipped} 篇笔记"));
        return new ImportPlan(ImportSourceKind.Bear, targetFolder, docs, attachments, warnings);
    }

    private static ImportPlan ParseObsidian(List<ArchiveEntry> entries, string targetFolder)
    {
        var docs = new List<ImportDocDraft>();
        var attachments = new List<ImportAttachmentDraft>();
        var warnings = new List<ImportWarning>();

        foreach (var entry in entries)
        {
            if (entry.Path.StartsWith(".obsidian/", StringComparison.Ordinal)) continue;
            var ext = ExtOf(entry.Path).ToLowerInvariant();
            var folderParts = FolderOf(entry.Path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var stem = StemOf(entry.Path);
            if (ext == "canvas")
            {
                var md = ConvertJsonCanvas(WebCharset.Decode(entry.Data).Text, stem);
                warnings.Add(new ImportWarning(entry.Path, "JSON Canvas 画布坐标无法保留，已转为分组小节与连线表"));
                docs.Add(new ImportDocDraft(entry.Path, Digest.Version(entry.Data), ImportNames.CleanRelativeDocPath(folderParts, stem), stem, md));
            }
            else if (ext is "md" or "markdown")
            {
                var md = WebCharset.Decode(entry.Data).Text;
                if (md.Contains("```dataview", StringComparison.OrdinalIgnoreCase))
                    warnings.Add(new ImportWarning(stem, "包含 dataview 动态查询代码块（已保留原代码）"));
                md = ObsidianHeadingChainRegex().Replace(md, "[[$1#$2$3]]");
                var fnMatches = ObsidianInlineFootnoteRegex().Matches(md);
                if (fnMatches.Count > 0)
                {
                    var defs = new List<string>();
                    for (var idx = fnMatches.Count - 1; idx >= 0; idx--)
                    {
                        var m = fnMatches[idx];
                        var num = idx + 1;
                        defs.Insert(0, $"[^{num}]: {m.Groups[1].Value}");
                        md = string.Concat(md.AsSpan(0, m.Index), $"[^{num}]", md.AsSpan(m.Index + m.Length));
                    }
                    md = md.Trim() + "\n\n" + string.Join('\n', defs) + "\n";
                }
                docs.Add(new ImportDocDraft(entry.Path, Digest.Version(entry.Data), ImportNames.CleanRelativeDocPath(folderParts, stem), stem, md));
            }
            else
            {
                attachments.Add(new ImportAttachmentDraft(entry.Path, entry.Data));
            }
        }
        return new ImportPlan(ImportSourceKind.Obsidian, targetFolder, docs, attachments, warnings);
    }

    private static string ConvertJsonCanvas(string jsonText, string title)
    {
        JsonObject? root = null;
        try { root = JsonNode.Parse(jsonText) as JsonObject; } catch { }
        if (root is null) return $"# {title}\n";

        var nodesArr = root["nodes"] as JsonArray ?? [];
        var edgesArr = root["edges"] as JsonArray ?? [];
        var parsed = nodesArr.OfType<JsonObject>().Select(d => (
            Id: d["id"]?.GetValue<string>() ?? "",
            Type: d["type"]?.GetValue<string>() ?? "text",
            Label: d["label"]?.GetValue<string>() ?? "",
            Text: d["text"]?.GetValue<string>() ?? "",
            File: d["file"]?.GetValue<string>() ?? "",
            Url: d["url"]?.GetValue<string>() ?? "",
            X: d["x"]?.GetValue<double>() ?? 0.0,
            Y: d["y"]?.GetValue<double>() ?? 0.0,
            W: d["width"]?.GetValue<double>() ?? 0.0,
            H: d["height"]?.GetValue<double>() ?? 0.0)).ToList();

        var groups = parsed.Where(n => n.Type == "group").OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
        var items = parsed.Where(n => n.Type != "group").OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
        var idToDisplay = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in parsed)
        {
            var disp = n.Label.Length > 0 ? n.Label
                : n.File.Length > 0 ? n.File
                : n.Text.Length > 0 ? n.Text[..Math.Min(24, n.Text.Length)].Replace('\n', ' ')
                : n.Url;
            idToDisplay[n.Id] = disp.Length == 0 ? n.Id : disp;
        }

        static string RenderItem((string Id, string Type, string Label, string Text, string File, string Url, double X, double Y, double W, double H) n) =>
            n.Type switch { "file" => $"![[{n.File}]]", "link" => $"<{n.Url}>", _ => n.Text };

        var outLines = new List<string> { $"# {title}", "" };
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in groups)
        {
            outLines.Add($"## {(g.Label.Length == 0 ? "分组" : g.Label)}");
            outLines.Add("");
            foreach (var item in items)
            {
                if (!placed.Contains(item.Id) && item.X >= g.X && item.X <= g.X + g.W && item.Y >= g.Y && item.Y <= g.Y + g.H)
                {
                    placed.Add(item.Id);
                    outLines.Add(RenderItem(item));
                    outLines.Add("");
                }
            }
        }
        foreach (var item in items)
        {
            if (!placed.Contains(item.Id)) { outLines.Add(RenderItem(item)); outLines.Add(""); }
        }
        if (edgesArr.Count > 0)
        {
            outLines.Add("| 从 | 到 | 说明 |");
            outLines.Add("| --- | --- | --- |");
            foreach (var e in edgesArr.OfType<JsonObject>())
            {
                var fn = idToDisplay.GetValueOrDefault(e["fromNode"]?.GetValue<string>() ?? "", "").Replace("|", "\\|", StringComparison.Ordinal);
                var tn = idToDisplay.GetValueOrDefault(e["toNode"]?.GetValue<string>() ?? "", "").Replace("|", "\\|", StringComparison.Ordinal);
                var lb = (e["label"]?.GetValue<string>() ?? "").Replace("|", "\\|", StringComparison.Ordinal);
                outLines.Add($"| {fn} | {tn} | {lb} |");
            }
            outLines.Add("");
        }
        return string.Join('\n', outLines);
    }

    private sealed class DocxNumbering
    {
        public sealed class LevelFmt
        {
            public int Start = 1;
            public string NumFmt = "decimal";
            public string LvlText = "%1.";
        }
        public Dictionary<string, Dictionary<int, LevelFmt>> AbstractLevels { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> NumToAbstract { get; } = new(StringComparer.Ordinal);
    }

    private static ImportPlan ParseDocx(List<ArchiveEntry> entries, string fileName, string targetFolder)
    {
        var map = entries.ToDictionary(e => e.Path, e => e.Data, StringComparer.Ordinal);
        var mainDocPath = "word/document.xml";
        if (map.TryGetValue("_rels/.rels", out var relsData))
        {
            var rels = ParseRelsXml(WebCharset.Decode(relsData).Text);
            if (rels.Values.FirstOrDefault(v => v.Type.Contains("officedocument", StringComparison.OrdinalIgnoreCase)) is { Target.Length: > 0 } hit)
                mainDocPath = hit.Target.Trim('/');
        }
        if (!map.TryGetValue(mainDocPath, out var docXmlData))
            throw new ImportTrouble.Corrupted("不是有效的 .docx 文档");

        var wordDir = FolderOf(mainDocPath);
        var docRelsPath = wordDir.Length == 0 ? $"_rels/{NameOf(mainDocPath)}.rels" : $"{wordDir}/_rels/{NameOf(mainDocPath)}.rels";
        var docRels = map.TryGetValue(docRelsPath, out var drBytes) ? ParseRelsXml(WebCharset.Decode(drBytes).Text) : [];

        string? ResolvePart(string relType, string fallback)
        {
            var hit = docRels.Values.FirstOrDefault(v => v.Type.Contains(relType, StringComparison.OrdinalIgnoreCase)).Target;
            if (!string.IsNullOrEmpty(hit)) return hit.StartsWith('/') ? hit[1..] : wordDir.Length == 0 ? hit : $"{wordDir}/{hit}";
            return map.ContainsKey(fallback) ? fallback : null;
        }

        var styles = ResolvePart("styles", "word/styles.xml") is { } sp && map.TryGetValue(sp, out var sBytes)
            ? ParseDocxStyles(WebCharset.Decode(sBytes).Text) : [];
        var numbering = ResolvePart("numbering", "word/numbering.xml") is { } np && map.TryGetValue(np, out var nBytes)
            ? ParseDocxNumbering(WebCharset.Decode(nBytes).Text) : new DocxNumbering();
        var footnotes = ResolvePart("footnotes", "word/footnotes.xml") is { } fp && map.TryGetValue(fp, out var fBytes)
            ? ParseDocxFootnotes(WebCharset.Decode(fBytes).Text) : [];

        var attachments = new List<ImportAttachmentDraft>();
        var rIdToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        var hashToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (rId, pair) in docRels)
        {
            if (!pair.Type.Contains("/image", StringComparison.OrdinalIgnoreCase)) continue;
            var mediaPath = pair.Target.StartsWith('/') ? pair.Target[1..] : wordDir.Length == 0 ? pair.Target : $"{wordDir}/{pair.Target}";
            if (!map.TryGetValue(mediaPath, out var imgData)) continue;
            var h = Digest.Version(imgData);
            if (!hashToAtt.TryGetValue(h, out var saved))
            {
                var ext = ExtOf(mediaPath);
                if (ext.Length == 0) ext = "png";
                saved = $"附件/{ImportNames.CleanSegment(StemOf(mediaPath))}.{ext}";
                attachments.Add(new ImportAttachmentDraft(saved, imgData));
                hashToAtt[h] = saved;
            }
            rIdToAtt[rId] = saved;
        }

        var docTitle = StemOf(fileName.Length == 0 ? "导入文档.docx" : fileName);
        var warnings = new List<ImportWarning>();
        var md = RenderDocxBody(WebCharset.Decode(docXmlData).Text, styles, numbering, footnotes, rIdToAtt, docRels, docTitle, warnings);
        var draft = new ImportDocDraft(fileName.Length == 0 ? mainDocPath : fileName, Digest.Version(docXmlData), ImportNames.CleanRelativeDocPath([], docTitle), docTitle, md);
        return new ImportPlan(ImportSourceKind.Docx, targetFolder, [draft], attachments, warnings);
    }

    private static Dictionary<string, (string Type, string Target)> ParseRelsXml(string xml)
    {
        var outMap = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        void Walk(List<MiniDom.Node> nodes)
        {
            foreach (var n in nodes)
            {
                if (n is not MiniDom.Node.Elem(var el)) continue;
                if (el.Tag.EndsWith("relationship", StringComparison.OrdinalIgnoreCase))
                {
                    if (el.Attrs.TryGetValue("id", out var id) && el.Attrs.TryGetValue("target", out var target))
                        outMap[id] = (el.Attrs.GetValueOrDefault("type", ""), target);
                }
                Walk(el.Children);
            }
        }
        Walk(MiniDom.Parse(xml).Children);
        return outMap;
    }

    private static Dictionary<string, int> ParseDocxStyles(string xml)
    {
        var rawLevels = new Dictionary<string, int>(StringComparer.Ordinal);
        var basedOn = new Dictionary<string, string>(StringComparer.Ordinal);

        static int? LvFromName(string name)
        {
            var low = name.Trim().ToLowerInvariant();
            foreach (var p in new[] { "heading ", "heading", "标题 ", "标题" })
            {
                if (low.StartsWith(p, StringComparison.Ordinal) &&
                    int.TryParse(low[p.Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var lv) &&
                    lv is >= 1 and <= 6)
                    return lv;
            }
            return null;
        }

        void Walk(List<MiniDom.Node> nodes)
        {
            foreach (var n in nodes)
            {
                if (n is not MiniDom.Node.Elem(var el)) continue;
                if (el.Tag is "w:style" or "style")
                {
                    var sid = el.Attrs.GetValueOrDefault("w:styleid") ?? el.Attrs.GetValueOrDefault("styleid") ?? "";
                    if (sid.Length > 0)
                    {
                        foreach (var c in el.Children)
                        {
                            if (c is not MiniDom.Node.Elem(var sub)) continue;
                            var v = sub.Attrs.GetValueOrDefault("w:val") ?? sub.Attrs.GetValueOrDefault("val") ?? "";
                            if (sub.Tag.EndsWith("name", StringComparison.OrdinalIgnoreCase) && LvFromName(v) is { } lv) rawLevels[sid] = lv;
                            else if (sub.Tag.EndsWith("basedon", StringComparison.OrdinalIgnoreCase) && v.Length > 0) basedOn[sid] = v;
                            else if (sub.Tag.EndsWith("ppr", StringComparison.OrdinalIgnoreCase))
                            {
                                foreach (var pc in sub.Children)
                                {
                                    if (pc is MiniDom.Node.Elem(var pcel) && pcel.Tag.EndsWith("outlinelvl", StringComparison.OrdinalIgnoreCase))
                                    {
                                        var olv = pcel.Attrs.GetValueOrDefault("w:val") ?? pcel.Attrs.GetValueOrDefault("val");
                                        if (int.TryParse(olv, out var ol) && ol is >= 0 and <= 5 && !rawLevels.ContainsKey(sid))
                                            rawLevels[sid] = ol + 1;
                                    }
                                }
                            }
                        }
                    }
                }
                else Walk(el.Children);
            }
        }
        Walk(MiniDom.Parse(xml).Children);

        var resolved = new Dictionary<string, int>(rawLevels, StringComparer.Ordinal);
        foreach (var sid in basedOn.Keys)
        {
            if (resolved.ContainsKey(sid)) continue;
            string? cur = sid;
            var hops = 0;
            while (cur is not null && hops++ < 8)
            {
                if (resolved.TryGetValue(cur, out var lv)) { resolved[sid] = lv; break; }
                basedOn.TryGetValue(cur, out cur);
            }
        }
        return resolved;
    }

    private static DocxNumbering ParseDocxNumbering(string xml)
    {
        var outNum = new DocxNumbering();
        void Walk(List<MiniDom.Node> nodes)
        {
            foreach (var n in nodes)
            {
                if (n is not MiniDom.Node.Elem(var el)) continue;
                if (el.Tag.EndsWith("abstractnum", StringComparison.OrdinalIgnoreCase))
                {
                    var aid = el.Attrs.GetValueOrDefault("w:abstractnumid") ?? el.Attrs.GetValueOrDefault("abstractnumid") ?? "";
                    var lvls = new Dictionary<int, DocxNumbering.LevelFmt>();
                    foreach (var c in el.Children)
                    {
                        if (c is not MiniDom.Node.Elem(var cel) || !cel.Tag.EndsWith("lvl", StringComparison.OrdinalIgnoreCase)) continue;
                        var ilvlStr = cel.Attrs.GetValueOrDefault("w:ilvl") ?? cel.Attrs.GetValueOrDefault("ilvl");
                        var ilvl = int.TryParse(ilvlStr, out var iv) ? iv : 0;
                        var fmt = new DocxNumbering.LevelFmt();
                        foreach (var sc in cel.Children)
                        {
                            if (sc is not MiniDom.Node.Elem(var scel)) continue;
                            var v = scel.Attrs.GetValueOrDefault("w:val") ?? scel.Attrs.GetValueOrDefault("val") ?? "";
                            if (scel.Tag.EndsWith("start", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out var st)) fmt.Start = st;
                            else if (scel.Tag.EndsWith("numfmt", StringComparison.OrdinalIgnoreCase)) fmt.NumFmt = v;
                            else if (scel.Tag.EndsWith("lvltext", StringComparison.OrdinalIgnoreCase)) fmt.LvlText = v;
                        }
                        lvls[ilvl] = fmt;
                    }
                    if (aid.Length > 0) outNum.AbstractLevels[aid] = lvls;
                }
                else if (el.Tag is "w:num" or "num")
                {
                    var nid = el.Attrs.GetValueOrDefault("w:numid") ?? el.Attrs.GetValueOrDefault("numid") ?? "";
                    foreach (var c in el.Children)
                    {
                        if (c is MiniDom.Node.Elem(var cel) && cel.Tag.EndsWith("abstractnumid", StringComparison.OrdinalIgnoreCase))
                        {
                            var aid = cel.Attrs.GetValueOrDefault("w:val") ?? cel.Attrs.GetValueOrDefault("val") ?? "";
                            if (nid.Length > 0 && aid.Length > 0) outNum.NumToAbstract[nid] = aid;
                        }
                    }
                }
                else Walk(el.Children);
            }
        }
        Walk(MiniDom.Parse(xml).Children);
        return outNum;
    }

    private static Dictionary<string, string> ParseDocxFootnotes(string xml)
    {
        var outMap = new Dictionary<string, string>(StringComparer.Ordinal);
        static string CollectText(List<MiniDom.Node> nodes)
        {
            var sb = new StringBuilder();
            foreach (var n in nodes)
            {
                if (n is MiniDom.Node.Text(var t)) sb.Append(t);
                else if (n is MiniDom.Node.Elem(var el)) sb.Append(CollectText(el.Children));
            }
            return sb.ToString();
        }
        void Walk(List<MiniDom.Node> nodes)
        {
            foreach (var n in nodes)
            {
                if (n is not MiniDom.Node.Elem(var el)) continue;
                if (el.Tag is "w:footnote" or "footnote")
                {
                    var id = el.Attrs.GetValueOrDefault("w:id") ?? el.Attrs.GetValueOrDefault("id") ?? "";
                    if (id.Length > 0 && id is not ("0" or "-1"))
                    {
                        var txt = CollectText(el.Children).Trim();
                        if (txt.Length > 0) outMap[id] = txt;
                    }
                }
                else Walk(el.Children);
            }
        }
        Walk(MiniDom.Parse(xml).Children);
        return outMap;
    }

    private static MiniDom.Element? FindFirstTagSuffix(MiniDom.Element el, string suffix)
    {
        foreach (var c in el.Children)
        {
            if (c is not MiniDom.Node.Elem(var sub)) continue;
            if (sub.Tag.Equals(suffix, StringComparison.OrdinalIgnoreCase) || sub.Tag.EndsWith(":" + suffix, StringComparison.OrdinalIgnoreCase))
                return sub;
            if (FindFirstTagSuffix(sub, suffix) is { } found) return found;
        }
        return null;
    }

    private sealed class DocxRun
    {
        public string Text = "";
        public bool B, I, S, H, Raw;
        public int Sz;
    }

    private static string RenderDocxBody(
        string xml,
        Dictionary<string, int> styles,
        DocxNumbering numbering,
        Dictionary<string, string> footnotes,
        Dictionary<string, string> rIdImages,
        Dictionary<string, (string Type, string Target)> rels,
        string docTitle,
        List<ImportWarning> warnings)
    {
        if (FindFirstTagSuffix(MiniDom.Parse(xml), "body") is not { } bodyEl) return "";
        var rawItems = new List<(int? ExplicitHeading, int MaxFontHalfPt, string Text, bool IsTable)>();
        var usedFootnotes = new List<string>();
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);

        (int? ExplicitHeading, int MaxFontHalfPt, string Text, bool IsTable) RenderPara(MiniDom.Element pEl)
        {
            int? headingLv = null;
            string? numId = null;
            var ilvl = 0;
            bool? checkbox = null;

            foreach (var c in pEl.Children)
            {
                if (c is not MiniDom.Node.Elem(var cel) || !cel.Tag.EndsWith("ppr", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var ps in cel.Children)
                {
                    if (ps is not MiniDom.Node.Elem(var psel)) continue;
                    var v = psel.Attrs.GetValueOrDefault("w:val") ?? psel.Attrs.GetValueOrDefault("val") ?? "";
                    if (psel.Tag.EndsWith("pstyle", StringComparison.OrdinalIgnoreCase) && styles.TryGetValue(v, out var slv)) headingLv = slv;
                    else if (psel.Tag.EndsWith("outlinelvl", StringComparison.OrdinalIgnoreCase) && int.TryParse(v, out var ol) && ol is >= 0 and <= 5 && headingLv is null) headingLv = ol + 1;
                    else if (psel.Tag.EndsWith("numpr", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var nc in psel.Children)
                        {
                            if (nc is not MiniDom.Node.Elem(var ncel)) continue;
                            var nv = ncel.Attrs.GetValueOrDefault("w:val") ?? ncel.Attrs.GetValueOrDefault("val") ?? "";
                            if (ncel.Tag.EndsWith("ilvl", StringComparison.OrdinalIgnoreCase) && int.TryParse(nv, out var iv)) ilvl = iv;
                            else if (ncel.Tag.EndsWith("numid", StringComparison.OrdinalIgnoreCase)) numId = nv;
                        }
                    }
                }
            }

            var runs = new List<DocxRun>();
            var maxSz = 0;

            string FmtRuns(List<DocxRun> list)
            {
                var sb = new StringBuilder();
                foreach (var r in list)
                {
                    if (r.Raw) { sb.Append(r.Text); continue; }
                    var t = r.Text;
                    if (t is "☐" or "□") { checkbox ??= false; continue; }
                    if (t is "☑" or "☒") { checkbox ??= true; continue; }
                    if (r.H) t = $"=={t}==";
                    if (r.S) t = $"~~{t}~~";
                    if (r.I) t = $"*{t}*";
                    if (r.B) t = $"**{t}**";
                    sb.Append(t);
                }
                return sb.ToString();
            }

            void Collect(List<MiniDom.Node> nodes)
            {
                foreach (var node in nodes)
                {
                    if (node is not MiniDom.Node.Elem(var el)) continue;
                    if (el.Tag.EndsWith("sdt", StringComparison.OrdinalIgnoreCase))
                    {
                        if (FindFirstTagSuffix(el, "checkbox") is not null)
                        {
                            var ce = FindFirstTagSuffix(el, "checked");
                            var v = ce?.Attrs.GetValueOrDefault("w:val") ?? ce?.Attrs.GetValueOrDefault("w14:val") ?? ce?.Attrs.GetValueOrDefault("val") ?? "0";
                            checkbox = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                        }
                        if (FindFirstTagSuffix(el, "sdtcontent") is { } sc) Collect(sc.Children);
                    }
                    else if (el.Tag.EndsWith("hyperlink", StringComparison.OrdinalIgnoreCase))
                    {
                        var rid = el.Attrs.GetValueOrDefault("r:id") ?? el.Attrs.GetValueOrDefault("id") ?? "";
                        var href = rels.TryGetValue(rid, out var rel) ? rel.Target : null;
                        var before = runs.Count;
                        Collect(el.Children);
                        var sub = runs.GetRange(before, runs.Count - before);
                        runs.RemoveRange(before, runs.Count - before);
                        var lb = FmtRuns(sub);
                        if (!string.IsNullOrEmpty(href)) runs.Add(new DocxRun { Text = $"[{lb}]({href})", Raw = true });
                        else if (lb.Length > 0) runs.Add(new DocxRun { Text = lb, Raw = true });
                    }
                    else if (el.Tag.EndsWith("omathpara", StringComparison.OrdinalIgnoreCase))
                    {
                        var tex = ConvertOmmlToTex(el).Trim();
                        if (tex.Length > 0) runs.Add(new DocxRun { Text = $"$${tex}$$", Raw = true });
                    }
                    else if (el.Tag.EndsWith("omath", StringComparison.OrdinalIgnoreCase))
                    {
                        var tex = ConvertOmmlToTex(el).Trim();
                        if (tex.Length > 0) runs.Add(new DocxRun { Text = $"${tex}$", Raw = true });
                    }
                    else if (el.Tag.EndsWith("footnotereference", StringComparison.OrdinalIgnoreCase))
                    {
                        var fid = el.Attrs.GetValueOrDefault("w:id") ?? el.Attrs.GetValueOrDefault("id") ?? "";
                        if (fid.Length > 0 && fid is not ("0" or "-1"))
                        {
                            if (!usedFootnotes.Contains(fid)) usedFootnotes.Add(fid);
                            runs.Add(new DocxRun { Text = $"[^{fid}]", Raw = true });
                        }
                    }
                    else if (el.Tag == "r" || el.Tag.EndsWith(":r", StringComparison.OrdinalIgnoreCase))
                    {
                        bool b = false, itl = false, st = false, hl = false;
                        var sz = 0;
                        var rt = new StringBuilder();
                        foreach (var rc in el.Children)
                        {
                            if (rc is not MiniDom.Node.Elem(var sub)) continue;
                            if (sub.Tag.EndsWith("rpr", StringComparison.OrdinalIgnoreCase))
                            {
                                foreach (var rp in sub.Children)
                                {
                                    if (rp is not MiniDom.Node.Elem(var rpel)) continue;
                                    var v = (rpel.Attrs.GetValueOrDefault("w:val") ?? rpel.Attrs.GetValueOrDefault("val") ?? "").ToLowerInvariant();
                                    if (rpel.Tag is "w:b" or "b" && v is not ("0" or "false")) b = true;
                                    else if (rpel.Tag is "w:i" or "i" && v is not ("0" or "false")) itl = true;
                                    else if (rpel.Tag.EndsWith("strike", StringComparison.OrdinalIgnoreCase) && v is not ("0" or "false")) st = true;
                                    else if (rpel.Tag.EndsWith("highlight", StringComparison.OrdinalIgnoreCase) && v.Length > 0 && v != "none") hl = true;
                                    else if (rpel.Tag.EndsWith("shd", StringComparison.OrdinalIgnoreCase))
                                    {
                                        var fill = (rpel.Attrs.GetValueOrDefault("w:fill") ?? rpel.Attrs.GetValueOrDefault("fill") ?? "").ToLowerInvariant();
                                        if (fill.Length > 0 && fill is not ("auto" or "ffffff" or "none")) hl = true;
                                    }
                                    else if (rpel.Tag is "w:sz" or "sz" && int.TryParse(v, out var parsedSz)) sz = Math.Max(sz, parsedSz);
                                }
                            }
                            else if (sub.Tag is "w:t" or "t")
                            {
                                foreach (var tn in sub.Children) if (tn is MiniDom.Node.Text(var txt)) rt.Append(txt);
                            }
                            else if (sub.Tag.EndsWith("tab", StringComparison.OrdinalIgnoreCase)) rt.Append('\t');
                            else if (sub.Tag.EndsWith("br", StringComparison.OrdinalIgnoreCase)) rt.Append('\n');
                            else if (sub.Tag.EndsWith("footnotereference", StringComparison.OrdinalIgnoreCase))
                            {
                                var fid = sub.Attrs.GetValueOrDefault("w:id") ?? sub.Attrs.GetValueOrDefault("id") ?? "";
                                if (fid.Length > 0 && fid is not ("0" or "-1"))
                                {
                                    if (!usedFootnotes.Contains(fid)) usedFootnotes.Add(fid);
                                    if (rt.Length > 0) { runs.Add(new DocxRun { Text = rt.ToString(), B = b, I = itl, S = st, H = hl, Sz = sz }); rt.Clear(); }
                                    runs.Add(new DocxRun { Text = $"[^{fid}]", Raw = true });
                                }
                            }
                            else if (sub.Tag.EndsWith("drawing", StringComparison.OrdinalIgnoreCase) || sub.Tag.EndsWith("pict", StringComparison.OrdinalIgnoreCase))
                            {
                                var blip = FindFirstTagSuffix(sub, "blip");
                                var embed = blip?.Attrs.GetValueOrDefault("r:embed") ?? blip?.Attrs.GetValueOrDefault("embed");
                                if (embed is not null && rIdImages.TryGetValue(embed, out var imgPath))
                                {
                                    if (rt.Length > 0) { runs.Add(new DocxRun { Text = rt.ToString(), B = b, I = itl, S = st, H = hl, Sz = sz }); rt.Clear(); }
                                    runs.Add(new DocxRun { Text = $"![]({imgPath})", Raw = true });
                                }
                            }
                        }
                        maxSz = Math.Max(maxSz, sz);
                        if (rt.Length > 0)
                        {
                            if (runs.Count > 0 && !runs[^1].Raw && runs[^1].B == b && runs[^1].I == itl && runs[^1].S == st && runs[^1].H == hl)
                                runs[^1].Text += rt.ToString();
                            else runs.Add(new DocxRun { Text = rt.ToString(), B = b, I = itl, S = st, H = hl, Sz = sz });
                        }
                    }
                }
            }

            Collect(pEl.Children);
            var text = FmtRuns(runs).Trim();
            if (text.Length == 0) return (headingLv, maxSz, "", false);
            var indent = new string(' ', Math.Clamp(ilvl, 0, 8) * 2);
            if (checkbox is { } cb)
            {
                text = $"{indent}- [{(cb ? "x" : " ")}] {text}";
            }
            else if (numId is not null && numId != "0" && headingLv is null)
            {
                if (numbering.NumToAbstract.TryGetValue(numId, out var aid) &&
                    numbering.AbstractLevels.TryGetValue(aid, out var lvMap) &&
                    lvMap.TryGetValue(ilvl, out var fmt))
                {
                    var key = $"{numId}:{ilvl}";
                    var seq = (counters.TryGetValue(key, out var prev) ? prev : fmt.Start - 1) + 1;
                    counters[key] = seq;
                    if (fmt.NumFmt == "bullet") text = $"{indent}- {text}";
                    else if (fmt.NumFmt.Contains("chinese", StringComparison.OrdinalIgnoreCase))
                    {
                        var cn = ChineseNumeral(seq);
                        text = $"{indent}{fmt.LvlText.Replace($"%{ilvl + 1}", cn, StringComparison.Ordinal).Replace("%1", cn, StringComparison.Ordinal)}{text}";
                    }
                    else text = $"{indent}{seq}. {text}";
                }
                else text = $"{indent}- {text}";
            }
            return (headingLv, maxSz, text, false);
        }

        foreach (var child in bodyEl.Children)
        {
            if (child is not MiniDom.Node.Elem(var el)) continue;
            if (el.Tag == "p" || el.Tag.EndsWith(":p", StringComparison.OrdinalIgnoreCase))
            {
                var p = RenderPara(el);
                if (p.Text.Length > 0) rawItems.Add(p);
            }
            else if (el.Tag == "tbl" || el.Tag.EndsWith(":tbl", StringComparison.OrdinalIgnoreCase))
            {
                var grid = new List<List<string>>();
                var merged = 0;
                var maxCols = 0;
                foreach (var trN in el.Children)
                {
                    if (trN is not MiniDom.Node.Elem(var trEl) || !(trEl.Tag == "tr" || trEl.Tag.EndsWith(":tr", StringComparison.OrdinalIgnoreCase))) continue;
                    var rowVals = new List<string>();
                    foreach (var tcN in trEl.Children)
                    {
                        if (tcN is not MiniDom.Node.Elem(var tcEl) || !(tcEl.Tag == "tc" || tcEl.Tag.EndsWith(":tc", StringComparison.OrdinalIgnoreCase))) continue;
                        var span = 1;
                        var vCont = false;
                        if (FindFirstTagSuffix(tcEl, "tcpr") is { } tcPr)
                        {
                            if (FindFirstTagSuffix(tcPr, "gridspan") is { } gs &&
                                int.TryParse(gs.Attrs.GetValueOrDefault("w:val") ?? gs.Attrs.GetValueOrDefault("val"), out var gsv))
                                span = Math.Max(1, gsv);
                            if (FindFirstTagSuffix(tcPr, "vmerge") is { } vm &&
                                !(vm.Attrs.GetValueOrDefault("w:val") ?? vm.Attrs.GetValueOrDefault("val") ?? "").Equals("restart", StringComparison.OrdinalIgnoreCase))
                                vCont = true;
                        }
                        if (span > 1 || vCont) merged++;
                        var paras = tcEl.Children
                            .OfType<MiniDom.Node.Elem>()
                            .Where(pn => pn.El.Tag == "p" || pn.El.Tag.EndsWith(":p", StringComparison.OrdinalIgnoreCase))
                            .Select(pn => RenderPara(pn.El).Text)
                            .Where(s => s.Length > 0);
                        rowVals.Add(vCont ? "" : string.Join(' ', paras).Replace("|", "\\|", StringComparison.Ordinal));
                        for (var k = 1; k < span; k++) rowVals.Add("");
                    }
                    maxCols = Math.Max(maxCols, rowVals.Count);
                    if (rowVals.Count > 0) grid.Add(rowVals);
                }
                if (merged > 0) warnings.Add(new ImportWarning(docTitle, $"Word 表格含 {merged} 处合并单元格，值已放左上格"));
                if (maxCols > 0 && grid.Count > 0)
                {
                    string FmtRow(List<string> r) => "|" + string.Join('|', Enumerable.Range(0, maxCols).Select(i => $" {(i < r.Count ? r[i] : "")} ")) + "|";
                    var sep = "|" + string.Join('|', Enumerable.Repeat(" --- ", maxCols)) + "|";
                    var tblMd = string.Join('\n', new[] { FmtRow(grid[0]), sep }.Concat(grid.Skip(1).Select(FmtRow)));
                    rawItems.Add((null, 0, tblMd, true));
                }
            }
        }

        var inferredSizes = new Dictionary<int, int>();
        if (!rawItems.Any(i => i.ExplicitHeading is not null))
        {
            var large = rawItems.Where(i => !i.IsTable && i.MaxFontHalfPt >= 28 && i.Text.Length <= 80).Select(i => i.MaxFontHalfPt).Distinct().OrderDescending().Take(4).ToList();
            for (var idx = 0; idx < large.Count; idx++) if (large[idx] > 26) inferredSizes[large[idx]] = idx + 1;
        }
        var blocks = new List<string>();
        foreach (var item in rawItems)
        {
            if (item.IsTable) { blocks.Add(item.Text); continue; }
            var lv = item.ExplicitHeading ?? (inferredSizes.TryGetValue(item.MaxFontHalfPt, out var ilv) ? ilv : (int?)null);
            if (lv is { } hlv) blocks.Add(new string('#', Math.Clamp(hlv, 1, 6)) + " " + item.Text.Replace("**", "", StringComparison.Ordinal).Trim());
            else blocks.Add(item.Text);
        }
        foreach (var fid in usedFootnotes) if (footnotes.TryGetValue(fid, out var ft)) blocks.Add($"[^{fid}]: {ft}");
        return blocks.Count == 0 ? "" : string.Join("\n\n", blocks) + "\n";
    }

    private static string ChineseNumeral(int n)
    {
        string[] digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"];
        return n switch
        {
            <= 0 => "零",
            < 10 => digits[n],
            10 => "十",
            < 20 => "十" + digits[n % 10],
            < 100 => digits[n / 10] + "十" + (n % 10 == 0 ? "" : digits[n % 10]),
            _ => n.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static string ConvertOmmlToTex(MiniDom.Element el)
    {
        var colon = el.Tag.LastIndexOf(':');
        var local = colon >= 0 ? el.Tag[(colon + 1)..] : el.Tag;
        MiniDom.Element? Child(string name)
        {
            foreach (var c in el.Children)
            {
                if (c is not MiniDom.Node.Elem(var sub)) continue;
                var sc = sub.Tag.LastIndexOf(':');
                var sl = sc >= 0 ? sub.Tag[(sc + 1)..] : sub.Tag;
                if (sl == name) return sub;
            }
            return null;
        }
        static string RenderChildren(MiniDom.Element? t)
        {
            if (t is null) return "";
            var sb = new StringBuilder();
            foreach (var c in t.Children)
            {
                if (c is MiniDom.Node.Text(var tx)) sb.Append(tx);
                else if (c is MiniDom.Node.Elem(var sub)) sb.Append(ConvertOmmlToTex(sub));
            }
            return sb.ToString();
        }

        return local switch
        {
            "t" => string.Concat(el.Children.OfType<MiniDom.Node.Text>().Select(t => t.Value)),
            "f" => $"\\frac{{{RenderChildren(Child("num"))}}}{{{RenderChildren(Child("den"))}}}",
            "rad" => RenderChildren(Child("deg")).Trim() is { Length: > 0 } deg
                ? $"\\sqrt[{deg}]{{{RenderChildren(Child("e"))}}}"
                : $"\\sqrt{{{RenderChildren(Child("e"))}}}",
            "ssup" => $"{{{RenderChildren(Child("e"))}}}^{{{RenderChildren(Child("sup"))}}}",
            "ssub" => $"{{{RenderChildren(Child("e"))}}}_{{{RenderChildren(Child("sub"))}}}",
            "ssubsup" => $"{{{RenderChildren(Child("e"))}}}_{{{RenderChildren(Child("sub"))}}}^{{{RenderChildren(Child("sup"))}}}",
            "fpr" or "rpr" or "ctrlpr" or "narypr" or "radpr" or "dpr" or "mpr" or "eqarrpr" => "",
            _ => RenderChildren(el),
        };
    }

    private static ImportPlan ParseLakebook(List<ArchiveEntry> entries, string targetFolder)
    {
        var tocParents = new Dictionary<string, string>(StringComparer.Ordinal);
        var uuidTitle = new Dictionary<string, string>(StringComparer.Ordinal);
        var slugToFolders = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        if (entries.FirstOrDefault(e => e.Path.EndsWith("$meta.json", StringComparison.Ordinal)) is { } metaEntry)
        {
            try
            {
                var outer = JsonNode.Parse(Encoding.UTF8.GetString(metaEntry.Data)) as JsonObject;
                var metaNode = outer?["meta"];
                var metaObj = metaNode is JsonValue mv && mv.TryGetValue<string>(out var ms)
                    ? JsonNode.Parse(ms) as JsonObject
                    : metaNode as JsonObject;
                var tocYml = (metaObj?["book"] as JsonObject)?["tocYml"]?.GetValue<string>() ?? "";
                var cur = new Dictionary<string, string>(StringComparer.Ordinal);
                var items = new List<Dictionary<string, string>>();
                foreach (var rawLine in tocYml.Split('\n'))
                {
                    var tr = rawLine.Trim();
                    if (tr.StartsWith("- ", StringComparison.Ordinal))
                    {
                        if (cur.Count > 0) items.Add(new(cur, StringComparer.Ordinal));
                        cur.Clear();
                        var kv = tr[2..].Split(':', 2);
                        if (kv.Length == 2) cur[kv[0].Trim()] = kv[1].Trim().Trim('"', '\'');
                    }
                    else if (tr.Contains(':'))
                    {
                        var kv = tr.Split(':', 2);
                        cur[kv[0].Trim()] = kv[1].Trim().Trim('"', '\'');
                    }
                }
                if (cur.Count > 0) items.Add(cur);
                foreach (var it in items)
                {
                    var u = it.GetValueOrDefault("uuid", "");
                    uuidTitle[u] = it.GetValueOrDefault("title", "");
                    var p = it.GetValueOrDefault("parent_uuid", "");
                    if (p.Length > 0) tocParents[u] = p;
                }
                foreach (var it in items)
                {
                    var url = it.GetValueOrDefault("url", "");
                    if (url.Length == 0) continue;
                    var chain = new List<string>();
                    tocParents.TryGetValue(it.GetValueOrDefault("uuid", ""), out var p);
                    var g = 0;
                    while (!string.IsNullOrEmpty(p) && g++ < 16)
                    {
                        if (uuidTitle.TryGetValue(p, out var pt) && pt.Length > 0) chain.Insert(0, pt);
                        tocParents.TryGetValue(p, out p);
                    }
                    slugToFolders[url] = chain;
                }
            }
            catch { }
        }

        var rawDocs = new List<(string Slug, string Title, string? Created, string? Updated, string Asl, string Hash)>();
        var slugToTitle = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!entry.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || entry.Path.EndsWith("$meta.json", StringComparison.Ordinal)) continue;
            JsonObject? root = null;
            try { root = JsonNode.Parse(Encoding.UTF8.GetString(entry.Data)) as JsonObject; } catch { }
            if (root is null) continue;
            var doc = (root["doc"] as JsonObject) ?? root;
            var slug = doc["slug"]?.GetValue<string>() ?? StemOf(entry.Path);
            var title = (doc["title"]?.GetValue<string>() ?? slug).Trim();
            var bodyAsl = doc["body_asl"]?.GetValue<string>() ?? doc["body_draft_asl"]?.GetValue<string>() ?? doc["body"]?.GetValue<string>() ?? "";
            slugToTitle[slug] = title;
            rawDocs.Add((slug, title, doc["created_at"]?.GetValue<string>(), doc["updated_at"]?.GetValue<string>(), bodyAsl, Digest.Version(entry.Data)));
        }

        var docs = new List<ImportDocDraft>();
        foreach (var item in rawDocs)
        {
            var src = Regex.Replace(item.Asl, "<!doctype lake>", "", RegexOptions.IgnoreCase);
            src = YuqueCardRegex().Replace(src, m =>
            {
                var attrStr = m.Groups[1].Value;
                var name = (ExtractXmlAttr(attrStr, "name") ?? "").ToLowerInvariant();
                var rawVal = ExtractXmlAttr(attrStr, "value") ?? "";
                var jsonStr = rawVal.StartsWith("data:", StringComparison.Ordinal) ? SafeUrlDecode(rawVal[5..]) : "";
                JsonObject? dict = null;
                try { dict = JsonNode.Parse(jsonStr) as JsonObject; } catch { }
                return name switch
                {
                    "checkbox" => $"<input type=\"checkbox\"{(dict?["checked"]?.GetValue<bool>() == true ? " checked" : "")}> ",
                    "math" => $"<span data-latex=\"{PublishTreeWriter.HtmlEscape(dict?["code"]?.GetValue<string>() ?? "")}\"></span>",
                    "codeblock" => $"<pre data-lang=\"{PublishTreeWriter.HtmlEscape(dict?["mode"]?.GetValue<string>() ?? "")}\"><code>{PublishTreeWriter.HtmlEscape(dict?["code"]?.GetValue<string>() ?? "")}</code></pre>",
                    "hr" => "<hr>",
                    _ => "",
                };
            });

            var md = HtmlPaste.Convert(src).Markdown;
            md = YuqueInternalLinkRegex().Replace(md, m =>
            {
                var label = m.Groups[1].Value;
                var slug = m.Groups[2].Value;
                if (slugToTitle.TryGetValue(slug, out var targetTitle))
                {
                    var cleanT = ImportNames.CleanSegment(targetTitle);
                    return cleanT == label ? $"[[{cleanT}]]" : $"[[{cleanT}|{label}]]";
                }
                return m.Value;
            });
            md = AttachFrontMatter(md, false, item.Created, item.Updated, []);
            var folders = slugToFolders.GetValueOrDefault(item.Slug) ?? [];
            docs.Add(new ImportDocDraft(item.Slug, item.Hash, ImportNames.CleanRelativeDocPath(folders, item.Title), item.Title, md));
        }

        return new ImportPlan(ImportSourceKind.Lakebook, targetFolder, docs);
    }

    private static (string Prefix, string Uuid, string Ext)? NotionUuidSplit(string name)
    {
        var m = NotionUuidRegex().Match(name);
        return m.Success ? (m.Groups[1].Value.Trim(), m.Groups[2].Value.ToLowerInvariant(), m.Groups[3].Value) : null;
    }

    private static ImportPlan ParseNotion(List<ArchiveEntry> outerEntries, string targetFolder)
    {
        var allEntries = new List<ArchiveEntry>();
        foreach (var e in outerEntries)
        {
            if (!e.Path.Contains('/') && e.Path.StartsWith("Export-", StringComparison.Ordinal) &&
                e.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && SafeZip.IsZip(e.Data))
                allEntries.AddRange(SafeZip.Read(e.Data));
            else allEntries.Add(e);
        }

        var stripped = allEntries
            .Select(e => e with { Path = NotionRootPrefixRegex().Replace(e.Path, "") })
            .Where(e => e.Path.Length > 0 && e.Path != "index.html")
            .ToList();

        var uuidToTrueTitle = new Dictionary<string, string>(StringComparer.Ordinal);
        var uuidHasHtml = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in stripped)
        {
            var fn = NameOf(entry.Path);
            var ext = ExtOf(fn).ToLowerInvariant();
            if (ext is not ("html" or "htm" or "md" or "markdown")) continue;
            if (NotionUuidSplit(fn) is not { } sp) continue;
            var isHtml = ext is "html" or "htm";
            if (!isHtml && uuidHasHtml.Contains(sp.Uuid)) continue;
            if (isHtml) uuidHasHtml.Add(sp.Uuid);
            var text = WebCharset.Decode(entry.Data).Text;
            if (ExtractNotionTrueTitle(text, isHtml) is { Length: > 0 } t) uuidToTrueTitle[sp.Uuid] = t;
        }

        var pagesByUuid = new Dictionary<string, (string Uuid, List<string> CleanFolders, string Title, string CleanRel, ArchiveEntry Entry, bool IsHtml)>(StringComparer.Ordinal);
        var dbProps = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.Ordinal);
        var dbFolders = new List<(List<string> Folders, string Name, string Uuid)>();
        var rawAtts = new List<(List<string> CleanFolders, string OrigPath, ArchiveEntry Entry)>();

        foreach (var entry in stripped)
        {
            var segs = entry.Path.Split('/');
            var fn = segs[^1];
            var folderClean = segs[..^1].Select(seg =>
            {
                if (NotionUuidSplit(seg) is { } sp)
                    return ImportNames.CleanSegment(uuidToTrueTitle.GetValueOrDefault(sp.Uuid) ?? (sp.Prefix.Length == 0 ? "未命名" : sp.Prefix));
                return ImportNames.CleanSegment(seg);
            }).ToList();

            var ext = ExtOf(fn).ToLowerInvariant();
            if (ext == "csv")
            {
                if (NotionUuidSplit(fn) is { } sp)
                {
                    var isAll = fn.EndsWith("_all.csv", StringComparison.OrdinalIgnoreCase);
                    var dbTitle = ImportNames.CleanSegment(sp.Prefix.Length == 0 ? "数据库" : sp.Prefix);
                    var dbKey = string.Join('/', folderClean.Append(dbTitle));
                    if (isAll || !dbProps.ContainsKey(dbKey)) dbProps[dbKey] = ParseNotionCsv(WebCharset.Decode(entry.Data).Text);
                    if (!dbFolders.Any(d => d.Uuid == sp.Uuid)) dbFolders.Add((folderClean, dbTitle, sp.Uuid));
                }
                continue;
            }
            if (ext is "html" or "htm" or "md" or "markdown")
            {
                var sp = NotionUuidSplit(fn);
                var uuid = sp?.Uuid ?? entry.Path;
                var isHtml = ext is "html" or "htm";
                if (pagesByUuid.TryGetValue(uuid, out var existing) && existing.IsHtml && !isHtml) continue;
                var text = WebCharset.Decode(entry.Data).Text;
                var title = ExtractNotionTrueTitle(text, isHtml) ?? sp?.Prefix ?? StemOf(fn);
                if (title.Length == 0) title = "未命名";
                pagesByUuid[uuid] = (uuid, folderClean, title, ImportNames.CleanRelativeDocPath(folderClean, title), entry, isHtml);
            }
            else
            {
                rawAtts.Add((folderClean, entry.Path, entry));
            }
        }

        var attachments = new List<ImportAttachmentDraft>();
        var origAttToClean = new Dictionary<string, string>(StringComparer.Ordinal);
        var hashToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (cleanFolders, origPath, attEntry) in rawAtts)
        {
            var rawFn = NameOf(origPath);
            var ext = ExtOf(rawFn);
            var stem = NotionUuidSplit(rawFn)?.Prefix ?? StemOf(rawFn);
            var cleanName = ImportNames.CleanSegment(stem) + (ext.Length == 0 ? "" : $".{ext}");
            var pfx = cleanFolders.Count == 0 ? "附件" : $"{string.Join('/', cleanFolders)}/附件";
            var h = Digest.Version(attEntry.Data);
            if (!hashToAtt.TryGetValue(h, out var dest))
            {
                dest = $"{pfx}/{cleanName}";
                attachments.Add(new ImportAttachmentDraft(dest, attEntry.Data));
                hashToAtt[h] = dest;
            }
            origAttToClean[origPath] = dest;
            origAttToClean[SafeUrlDecode(origPath)] = dest;
        }

        var docs = new List<ImportDocDraft>();
        foreach (var (folders, dbName, uuid) in dbFolders)
        {
            if (!pagesByUuid.ContainsKey(uuid))
            {
                var dbPath = string.Join('/', folders.Append(dbName));
                docs.Add(new ImportDocDraft($"notion-db-{uuid}", Digest.Hex(dbPath), ImportNames.CleanRelativeDocPath(folders, dbName), dbName, $"# {dbName}\n\n```查询\n来自 {dbPath}\n```\n"));
            }
        }

        foreach (var uuid in pagesByUuid.Keys.Order(StringComparer.Ordinal))
        {
            var page = pagesByUuid[uuid];
            var rawText = WebCharset.Decode(page.Entry.Data).Text;
            string md;
            if (page.IsHtml)
            {
                var aStart = rawText.IndexOf("<article", StringComparison.OrdinalIgnoreCase);
                var aEnd = aStart >= 0 ? rawText.IndexOf("</article>", aStart, StringComparison.OrdinalIgnoreCase) : -1;
                var slice = aStart >= 0 && aEnd >= 0 ? rawText[aStart..(aEnd + "</article>".Length)] : rawText;
                md = HtmlPaste.Convert(slice).Markdown;
            }
            else md = rawText;

            var curOrigFolder = FolderOf(page.Entry.Path);
            var curCleanFolder = string.Join('/', page.CleanFolders);
            md = MarkdownLinkRegex().Replace(md, m =>
            {
                var isImg = m.Groups[1].Value.Length > 0;
                var label = m.Groups[2].Value;
                var rawHref = m.Groups[3].Value;
                if (rawHref.Contains("://", StringComparison.Ordinal) || rawHref.StartsWith('#') || rawHref.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    return m.Value;
                var dec1 = SafeUrlDecode(rawHref);
                var dec2 = SafeUrlDecode(dec1);
                var filePart = NameOf(dec2.Split('#', 2)[0]);
                if (!isImg && NotionUuidSplit(filePart) is { } sp && pagesByUuid.TryGetValue(sp.Uuid, out var targetPage))
                {
                    var targetStem = StemOf(targetPage.CleanRel);
                    var noExt = targetPage.CleanRel.EndsWith(".md", StringComparison.Ordinal) ? targetPage.CleanRel[..^3] : targetPage.CleanRel;
                    return label.Length == 0 || label == targetStem ? $"[[{noExt}]]" : $"[[{noExt}|{label}]]";
                }
                foreach (var cand in new[] { dec1, dec2, rawHref })
                {
                    var joined = curOrigFolder.Length == 0 ? cand : $"{curOrigFolder}/{cand}";
                    if ((origAttToClean.GetValueOrDefault(joined) ?? origAttToClean.GetValueOrDefault(cand)) is { } cleanAtt)
                    {
                        var rel = RelativePathBetween(curCleanFolder, cleanAtt);
                        return $"{(isImg ? "!" : "")}[{label}]({rel})";
                    }
                }
                return m.Value;
            });

            var parentDbKey = string.Join('/', page.CleanFolders);
            if (dbProps.TryGetValue(parentDbKey, out var rowMap) && rowMap.TryGetValue(page.Title, out var props) && props.Count > 0)
                md = PrependCustomYamlFields(md, props);

            docs.Add(new ImportDocDraft(uuid, Digest.Version(page.Entry.Data), page.CleanRel, page.Title, md));
        }

        return new ImportPlan(ImportSourceKind.Notion, targetFolder, docs, attachments);
    }

    private static string? ExtractNotionTrueTitle(string text, bool isHtml)
    {
        if (isHtml)
        {
            var m = Regex.Match(text, @"<title>([\s\S]*?)</title>", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var t = DecodeXmlEntities(m.Groups[1].Value).Trim();
                if (t.Length > 0) return t;
            }
        }
        else
        {
            foreach (var line in text.Split('\n').Take(5))
            {
                var tr = line.Trim();
                if (tr.StartsWith("# ", StringComparison.Ordinal))
                {
                    var t = tr[2..].Trim();
                    if (t.Length > 0) return t;
                }
            }
        }
        return null;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseNotionCsv(string csv)
    {
        var normalized = (csv.StartsWith('\uFEFF') ? csv[1..] : csv).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        var i = 0;
        while (i < normalized.Length)
        {
            var c = normalized[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < normalized.Length && normalized[i + 1] == '"') { cell.Append('"'); i += 2; continue; }
                    inQuotes = false;
                }
                else cell.Append(c);
            }
            else
            {
                switch (c)
                {
                    case '"': inQuotes = true; break;
                    case ',': row.Add(cell.ToString()); cell.Clear(); break;
                    case '\n': row.Add(cell.ToString()); rows.Add(row); row = []; cell.Clear(); break;
                    default: cell.Append(c); break;
                }
            }
            i++;
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        if (rows.Count < 2) return [];
        var headers = rows[0];
        HashSet<string> reserved = new(["color", "order", "pinned", "title"], StringComparer.OrdinalIgnoreCase);
        var outMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var r in rows.Skip(1))
        {
            var rowTitle = r.Count > 0 ? r[0].Trim() : "";
            if (rowTitle.Length == 0) continue;
            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var col = 1; col < Math.Min(headers.Count, r.Count); col++)
            {
                var v = r[col].Trim();
                if (v.Length == 0) continue;
                var k = headers[col].Trim();
                if (reserved.Contains(k)) k = "notion_" + k.ToLowerInvariant();
                props[k] = v;
            }
            outMap[rowTitle] = props;
        }
        return outMap;
    }

    private static ImportPlan ParseEnex(string xml, string? passphrase, string targetFolder)
    {
        var docs = new List<ImportDocDraft>();
        var attachments = new List<ImportAttachmentDraft>();
        var warnings = new List<ImportWarning>();
        var hashToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        var matches = EnexNoteRegex().Matches(xml);

        for (var idx = 0; idx < matches.Count; idx++)
        {
            var noteXml = matches[idx].Value;
            var title = DecodeXmlEntities(ExtractSimpleTag("title", noteXml) ?? $"笔记 {idx + 1}").Trim();
            var created = NormalizeEnexTs(ExtractSimpleTag("created", noteXml));
            var updated = NormalizeEnexTs(ExtractSimpleTag("updated", noteXml));
            var tags = ExtractAllSimpleTags("tag", noteXml).Select(t => DecodeXmlEntities(t).Trim()).ToList();

            var md5ToRel = new Dictionary<string, (string Path, bool IsImage)>(StringComparer.OrdinalIgnoreCase);
            foreach (var resXml in ExtractAllSimpleTags("resource", noteXml))
            {
                if (ExtractSimpleTag("data", resXml) is not { } b64) continue;
                byte[] rawBytes;
                try { rawBytes = Convert.FromBase64String(Regex.Replace(b64, @"\s+", "")); }
                catch { continue; }
                if (rawBytes.Length == 0) continue;

                var md5 = ImportCrypto.Md5Hex(rawBytes);
                var mime = (ExtractSimpleTag("mime", resXml) ?? "").ToLowerInvariant();
                var extFallback = mime.Contains("png", StringComparison.Ordinal) ? "png"
                    : mime.Contains("jp", StringComparison.Ordinal) ? "jpg"
                    : mime.Contains("gif", StringComparison.Ordinal) ? "gif"
                    : mime.Contains("pdf", StringComparison.Ordinal) ? "pdf" : "bin";
                var rawFn = ExtractSimpleTag("file-name", resXml) is { } fn ? DecodeXmlEntities(fn) : $"{md5[..8]}.{extFallback}";
                var ext = ExtOf(rawFn);
                if (ext.Length == 0) ext = extFallback;
                var cleanFile = $"{ImportNames.CleanSegment(StemOf(rawFn))}.{ext}";
                var sha = Digest.Version(rawBytes);
                if (!hashToAtt.TryGetValue(sha, out var saved))
                {
                    saved = $"附件/{cleanFile}";
                    attachments.Add(new ImportAttachmentDraft(saved, rawBytes));
                    hashToAtt[sha] = saved;
                }
                md5ToRel[md5] = (saved, mime.StartsWith("image/", StringComparison.Ordinal));
            }

            var enml = ExtractCdataOrText("content", noteXml);
            enml = XmlDeclAndDoctypeRegex().Replace(enml, "");
            enml = EnTodoRegex().Replace(enml, tm =>
                $"<input type=\"checkbox\"{(tm.Groups[1].Value.Contains("true", StringComparison.OrdinalIgnoreCase) ? " checked" : "")}> ");
            enml = EnCheckedLiRegex().Replace(enml, lm =>
                $"<li><input type=\"checkbox\"{(lm.Groups[2].Value.Equals("true", StringComparison.OrdinalIgnoreCase) ? " checked" : "")}> ");
            enml = EnMediaRegex().Replace(enml, mm =>
            {
                var hash = (ExtractXmlAttr(mm.Groups[1].Value, "hash") ?? "").ToLowerInvariant();
                if (md5ToRel.TryGetValue(hash, out var hit))
                {
                    return hit.IsImage
                        ? $"<img src=\"{PublishTreeWriter.HtmlEscape(hit.Path)}\" alt=\"{PublishTreeWriter.HtmlEscape(StemOf(hit.Path))}\">"
                        : $"<a href=\"{PublishTreeWriter.HtmlEscape(hit.Path)}\">{PublishTreeWriter.HtmlEscape(NameOf(hit.Path))}</a>";
                }
                warnings.Add(new ImportWarning(title, $"一处附件（hash={hash}）在导出包中找不到对应资源"));
                return "";
            });
            enml = EnCryptRegex().Replace(enml, cm =>
            {
                var cipher = (ExtractXmlAttr(cm.Groups[1].Value, "cipher") ?? "AES").ToUpperInvariant();
                var decrypted = cipher == "AES" && !string.IsNullOrEmpty(passphrase)
                    ? ImportCrypto.DecryptEvernoteENC0(cm.Groups[2].Value, passphrase)
                    : null;
                if (decrypted is not null) return decrypted;
                warnings.Add(new ImportWarning(title, $"包含未解密的 Evernote 加密片段（{cipher}），已留占位提示"));
                return "<p>（此处有未解密的 Evernote 加密内容）</p>";
            });

            var md = HtmlPaste.Convert(enml).Markdown;
            var extraTasks = new List<string>();
            foreach (var taskXml in ExtractAllSimpleTags("task", noteXml))
            {
                var tTitle = DecodeXmlEntities(ExtractSimpleTag("title", taskXml) ?? "").Trim();
                if (tTitle.Length == 0) continue;
                var status = (ExtractSimpleTag("taskStatus", taskXml) ?? "").ToLowerInvariant();
                var done = status is "completed" or "closed";
                var due = NormalizeEnexTs(ExtractSimpleTag("dueDate", taskXml));
                var duePart = due is { Length: >= 10 } ? $" @{due[..10]}" : "";
                extraTasks.Add($"- [{(done ? "x" : " ")}] {tTitle}{duePart}");
            }
            if (extraTasks.Count > 0) md = (md.Length == 0 ? "" : $"{md}\n\n") + string.Join('\n', extraTasks);
            md = AttachFrontMatter(md, false, created, updated, tags);
            docs.Add(new ImportDocDraft($"enex-{title}-{created ?? idx.ToString(CultureInfo.InvariantCulture)}", Digest.Hex(noteXml), ImportNames.CleanRelativeDocPath([], title), title, md));
        }

        return new ImportPlan(ImportSourceKind.Enex, targetFolder, docs, attachments, warnings);
    }

    private static string? NormalizeEnexTs(string? raw)
    {
        var r = raw?.Trim();
        if (string.IsNullOrEmpty(r)) return null;
        if (r.Length >= 15 && r[8] == 'T')
            return $"{r[..4]}-{r[4..6]}-{r[6..8]}T{r[9..11]}:{r[11..13]}:{r[13..15]}Z";
        return r;
    }

    private static ImportPlan ParseSiYuan(List<ArchiveEntry> entries, string targetFolder)
    {
        var syDocs = new List<(string Id, string Title, string[] Folders, JsonObject Root, string Hash)>();
        var blockToDocTitle = new Dictionary<string, string>(StringComparer.Ordinal);
        var refBlockIds = new HashSet<string>(StringComparer.Ordinal);

        void IndexBlocks(JsonObject node, string docTitle)
        {
            if (node["ID"]?.GetValue<string>() is { Length: > 0 } id) blockToDocTitle[id] = docTitle;
            if (node["Type"]?.GetValue<string>() == "NodeTextMark" &&
                (node["TextMarkType"]?.GetValue<string>() ?? "").Contains("block-ref", StringComparison.Ordinal) &&
                node["TextMarkBlockRefID"]?.GetValue<string>() is { Length: > 0 } rid)
                refBlockIds.Add(rid);
            if (node["Children"] is JsonArray arr)
                foreach (var c in arr.OfType<JsonObject>()) IndexBlocks(c, docTitle);
        }

        foreach (var entry in entries)
        {
            if (!entry.Path.EndsWith(".sy", StringComparison.OrdinalIgnoreCase)) continue;
            JsonObject? json = null;
            try { json = JsonNode.Parse(Encoding.UTF8.GetString(entry.Data)) as JsonObject; } catch { }
            if (json is null) continue;
            var docId = json["ID"]?.GetValue<string>() ?? StemOf(entry.Path);
            var title = ((json["Properties"] as JsonObject)?["title"]?.GetValue<string>() ?? StemOf(entry.Path)).Replace("\u200B", "", StringComparison.Ordinal);
            IndexBlocks(json, title);
            syDocs.Add((docId, title, FolderOf(entry.Path).Split('/', StringSplitOptions.RemoveEmptyEntries), json, Digest.Version(entry.Data)));
        }

        string RenderInlines(IEnumerable<JsonObject> nodes, string curTitle)
        {
            var sb = new StringBuilder();
            foreach (var n in nodes)
            {
                var tp = n["Type"]?.GetValue<string>() ?? "";
                var raw = (n["Data"]?.GetValue<string>() ?? "").Replace("\u200B", "", StringComparison.Ordinal);
                if (tp == "NodeText") sb.Append(raw);
                else if (tp == "NodeTextMark")
                {
                    var mt = n["TextMarkType"]?.GetValue<string>() ?? "";
                    var content = (n["TextMarkTextContent"]?.GetValue<string>() ?? raw).Replace("\u200B", "", StringComparison.Ordinal);
                    if (mt.Contains("block-ref", StringComparison.Ordinal))
                    {
                        var refId = n["TextMarkBlockRefID"]?.GetValue<string>() ?? "";
                        if (blockToDocTitle.TryGetValue(refId, out var targetDoc))
                        {
                            var pfx = targetDoc == curTitle ? "" : ImportNames.CleanSegment(targetDoc);
                            sb.Append($"[[{pfx}#^{refId}|{content}]]");
                        }
                        else sb.Append(content);
                    }
                    else if (mt.Contains("strong", StringComparison.Ordinal)) sb.Append($"**{content}**");
                    else if (mt.Contains("em", StringComparison.Ordinal)) sb.Append($"*{content}*");
                    else if (mt.Contains("code", StringComparison.Ordinal)) sb.Append($"`{content}`");
                    else if (mt.Contains("mark", StringComparison.Ordinal)) sb.Append($"=={content}==");
                    else sb.Append(content);
                }
                else if (n["Children"] is JsonArray arr)
                    sb.Append(RenderInlines(arr.OfType<JsonObject>(), curTitle));
            }
            return sb.ToString();
        }

        string RenderBlocks(IEnumerable<JsonObject> nodes, string curTitle)
        {
            var chunks = new List<string>();
            foreach (var n in nodes)
            {
                var tp = n["Type"]?.GetValue<string>() ?? "";
                var bid = n["ID"]?.GetValue<string>() ?? "";
                var sfx = bid.Length > 0 && refBlockIds.Contains(bid) ? $" ^{bid}" : "";
                var children = (n["Children"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
                if (tp == "NodeHeading")
                {
                    var lv = n["HeadingLevel"]?.GetValue<int>() ?? 1;
                    chunks.Add(new string('#', Math.Clamp(lv, 1, 6)) + " " + RenderInlines(children, curTitle) + sfx);
                }
                else if (tp == "NodeCodeBlock")
                {
                    var lang = "";
                    if (n["CodeBlockInfo"]?.GetValue<string>() is { Length: > 0 } cbi)
                    {
                        try { lang = Encoding.UTF8.GetString(Convert.FromBase64String(cbi)).Trim(); } catch { }
                    }
                    var code = (children.FirstOrDefault(c => c["Type"]?.GetValue<string>() == "NodeCodeBlockCode")?["Data"]?.GetValue<string>() ?? "").Replace("\u200B", "", StringComparison.Ordinal);
                    chunks.Add($"```{lang}\n{code}\n```");
                }
                else
                {
                    var txt = RenderInlines(children, curTitle);
                    if (txt.Length > 0) chunks.Add(txt + sfx);
                }
            }
            return string.Join("\n\n", chunks) + (chunks.Count == 0 ? "" : "\n");
        }

        var docs = syDocs.Select(doc =>
        {
            var children = (doc.Root["Children"] as JsonArray)?.OfType<JsonObject>() ?? [];
            var body = RenderBlocks(children, doc.Title);
            return new ImportDocDraft(doc.Id, doc.Hash, ImportNames.CleanRelativeDocPath(doc.Folders, doc.Title), doc.Title, body);
        }).ToList();
        return new ImportPlan(ImportSourceKind.Siyuan, targetFolder, docs);
    }

    private static ImportPlan ParseFlomo(List<ArchiveEntry> entries, string targetFolder)
    {
        var attachments = new List<ImportAttachmentDraft>();
        var fnToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        var hashToAtt = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) continue;
            var ext = ExtOf(entry.Path);
            var cleanFile = ImportNames.CleanSegment(StemOf(entry.Path)) + (ext.Length == 0 ? "" : $".{ext}");
            var h = Digest.Version(entry.Data);
            if (!hashToAtt.TryGetValue(h, out var dest))
            {
                dest = $"附件/{cleanFile}";
                attachments.Add(new ImportAttachmentDraft(dest, entry.Data));
                hashToAtt[h] = dest;
            }
            fnToAtt[NameOf(entry.Path)] = dest;
        }

        var byDay = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (entries.FirstOrDefault(e => e.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) is { } htmlEntry)
        {
            static string DomText(List<MiniDom.Node> nodes)
            {
                var sb = new StringBuilder();
                foreach (var n in nodes)
                {
                    if (n is MiniDom.Node.Text(var t)) sb.Append(t);
                    else if (n is MiniDom.Node.Elem(var el)) sb.Append(DomText(el.Children));
                }
                return sb.ToString();
            }
            static string Serialize(List<MiniDom.Node> nodes)
            {
                var sb = new StringBuilder();
                foreach (var n in nodes)
                {
                    if (n is MiniDom.Node.Text(var t)) sb.Append(PublishTreeWriter.HtmlEscape(t));
                    else if (n is MiniDom.Node.Elem(var el))
                    {
                        var attrs = string.Concat(el.Attrs.Select(kv => $" {kv.Key}=\"{PublishTreeWriter.HtmlEscape(kv.Value)}\""));
                        sb.Append($"<{el.Tag}{attrs}>{Serialize(el.Children)}</{el.Tag}>");
                    }
                }
                return sb.ToString();
            }
            void CollectFiles(List<MiniDom.Node> nodes, List<string> outList)
            {
                foreach (var n in nodes)
                {
                    if (n is not MiniDom.Node.Elem(var el)) continue;
                    if (el.Tag is "img" or "audio")
                    {
                        var fn = NameOf(el.Attrs.GetValueOrDefault("src", "").Trim()).Trim();
                        if (fnToAtt.TryGetValue(fn, out var att))
                            outList.Add(el.Tag == "img" ? $"![]({att})" : $"[{fn}]({att})");
                    }
                    CollectFiles(el.Children, outList);
                }
            }
            void Walk(List<MiniDom.Node> nodes)
            {
                foreach (var n in nodes)
                {
                    if (n is not MiniDom.Node.Elem(var el)) continue;
                    if (el.Tag == "div" && el.Attrs.GetValueOrDefault("class", "").Contains("memo", StringComparison.Ordinal))
                    {
                        var timeStr = "";
                        var contentMd = "";
                        var media = new List<string>();
                        foreach (var c in el.Children)
                        {
                            if (c is not MiniDom.Node.Elem(var cel)) continue;
                            var cls = cel.Attrs.GetValueOrDefault("class", "");
                            if (cls.Contains("time", StringComparison.Ordinal)) timeStr = DomText(cel.Children).Trim();
                            else if (cls.Contains("content", StringComparison.Ordinal))
                            {
                                contentMd = HtmlPaste.ToMarkdown(Serialize(cel.Children));
                                if (contentMd.StartsWith("\\#", StringComparison.Ordinal)) contentMd = contentMd[1..];
                            }
                            else if (cls.Contains("files", StringComparison.Ordinal)) CollectFiles(cel.Children, media);
                        }
                        var day = timeStr.Length >= 10 ? timeStr[..10] : "flomo";
                        var clock = timeStr.Length >= 16 ? timeStr[11..16] : "";
                        var block = clock.Length == 0 ? contentMd : $"### {clock}\n\n{contentMd}";
                        if (media.Count > 0) block += "\n\n" + string.Join('\n', media);
                        if (!byDay.TryGetValue(day, out var list)) byDay[day] = list = [];
                        list.Add(block);
                    }
                    else Walk(el.Children);
                }
            }
            Walk(MiniDom.Parse(WebCharset.Decode(htmlEntry.Data).Text).Children);
        }

        var docs = byDay.Keys.Order(StringComparer.Ordinal).Select(day =>
        {
            var body = $"# {day}\n\n" + string.Join("\n\n---\n\n", byDay[day]) + "\n";
            return new ImportDocDraft($"flomo-{day}", Digest.Hex(body), ImportNames.CleanRelativeDocPath([], day), day, body);
        }).ToList();
        return new ImportPlan(ImportSourceKind.Flomo, targetFolder, docs, attachments);
    }

    private static ImportPlan ParseWeRead(string text, string targetFolder)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var bookTitle = "微信读书笔记";
        var author = "";
        var idx = 0;
        while (idx < lines.Length && string.IsNullOrWhiteSpace(lines[idx])) idx++;
        if (idx < lines.Length)
        {
            var first = lines[idx].Trim();
            if (first.StartsWith('《') && first.EndsWith('》')) { bookTitle = first[1..^1]; idx++; }
            else if (!first.StartsWith('◆')) { bookTitle = first; idx++; }
        }
        if (idx < lines.Length)
        {
            var second = lines[idx].Trim();
            if (second.Length > 0 && !second.Contains("个笔记", StringComparison.Ordinal) && !second.StartsWith('◆')) { author = second; idx++; }
        }
        if (idx < lines.Length && lines[idx].Contains("个笔记", StringComparison.Ordinal)) idx++;

        var bodyLines = new List<string> { $"# {bookTitle}", "" };
        string? pendingDate = null;
        while (idx < lines.Length)
        {
            var tr = lines[idx++].Trim();
            if (tr.Length == 0) continue;
            if (tr.StartsWith('◆')) { bodyLines.Add($"## {tr[1..].Trim()}"); bodyLines.Add(""); }
            else if (tr.StartsWith(">>", StringComparison.Ordinal)) { bodyLines.Add($"> {tr[2..].Trim()}"); bodyLines.Add(""); }
            else if (tr.Contains("发表想法", StringComparison.Ordinal)) pendingDate = tr.Split(' ', 2)[0];
            else if (pendingDate is not null) { bodyLines.Add($"- 想法（{pendingDate}）：{tr}"); bodyLines.Add(""); pendingDate = null; }
            else { bodyLines.Add(tr); bodyLines.Add(""); }
        }
        var md = string.Join('\n', bodyLines).Trim() + "\n";
        if (author.Length > 0) md = PrependCustomYamlFields(md, new Dictionary<string, string> { ["author"] = author });
        return new ImportPlan(ImportSourceKind.Weread, targetFolder, [new ImportDocDraft($"weread-{bookTitle}", Digest.Hex(text), ImportNames.CleanRelativeDocPath([], bookTitle), bookTitle, md)]);
    }

    private static ImportPlan ParseLogseq(List<ArchiveEntry> entries, string targetFolder)
    {
        var mdFiles = new List<(ArchiveEntry Entry, string CleanRel, string DocTarget)>();
        var attachments = new List<ImportAttachmentDraft>();
        var uuidMap = new Dictionary<string, (string DocTarget, string ShortId)>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (entry.Path.StartsWith("logseq/", StringComparison.Ordinal)) continue;
            var ext = ExtOf(entry.Path).ToLowerInvariant();
            if (ext is "md" or "markdown")
            {
                var isJournal = entry.Path.StartsWith("journals/", StringComparison.Ordinal);
                var rawStem = SafeUrlDecode(StemOf(entry.Path));
                string cleanRel;
                if (isJournal) cleanRel = ImportNames.CleanRelativeDocPath(["日记"], rawStem.Replace('_', '-'));
                else
                {
                    var parts = rawStem.Split("___", StringSplitOptions.None);
                    cleanRel = ImportNames.CleanRelativeDocPath(parts[..^1], parts[^1]);
                }
                var docTarget = cleanRel.EndsWith(".md", StringComparison.Ordinal) ? cleanRel[..^3] : cleanRel;
                foreach (var line in WebCharset.Decode(entry.Data).Text.Split('\n'))
                {
                    var tr = line.Trim();
                    if (tr.StartsWith("id::", StringComparison.OrdinalIgnoreCase))
                    {
                        var uuid = tr[4..].Trim();
                        if (uuid.Length > 0)
                        {
                            var shortId = string.Concat(uuid.Where(char.IsLetterOrDigit).Take(8));
                            if (shortId.Length == 0) shortId = "blk";
                            uuidMap[uuid] = (docTarget, shortId);
                        }
                    }
                }
                mdFiles.Add((entry, cleanRel, docTarget));
            }
            else if (entry.Path.StartsWith("assets/", StringComparison.Ordinal))
            {
                attachments.Add(new ImportAttachmentDraft($"附件/{ImportNames.CleanSegment(StemOf(entry.Path))}.{ext}", entry.Data));
            }
        }

        var docs = mdFiles.Select(item =>
        {
            var lines = WebCharset.Decode(item.Entry.Data).Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var frontProps = new Dictionary<string, string>(StringComparer.Ordinal);
            var idx = 0;
            while (idx < lines.Length)
            {
                var l = lines[idx];
                if (string.IsNullOrWhiteSpace(l)) { idx++; continue; }
                if (!l.StartsWith(' ') && !l.StartsWith('\t') && !l.StartsWith('-') && l.Contains("::", StringComparison.Ordinal))
                {
                    var parts = l.Split("::", 2);
                    var k = parts[0].Trim();
                    if (k.Length > 0) frontProps[k] = parts[1].Trim();
                    idx++;
                }
                else break;
            }
            var outLines = new List<string>();
            while (idx < lines.Length)
            {
                var line = lines[idx++];
                var tabs = 0;
                while (tabs < line.Length && line[tabs] == '\t') tabs++;
                if (tabs > 0) line = new string(' ', tabs * 2) + line[tabs..];
                string? sched = null;
                string? bid = null;
                while (idx < lines.Length)
                {
                    var nt = lines[idx].Trim();
                    if (nt.StartsWith("SCHEDULED:", StringComparison.Ordinal) || nt.StartsWith("DEADLINE:", StringComparison.Ordinal))
                    {
                        var dm = LogseqDateRegex().Match(nt);
                        if (dm.Success) sched = dm.Groups[1].Value;
                        idx++;
                    }
                    else if (nt.StartsWith("id::", StringComparison.OrdinalIgnoreCase))
                    {
                        if (uuidMap.TryGetValue(nt[4..].Trim(), out var mapped)) bid = mapped.ShortId;
                        idx++;
                    }
                    else if (nt.StartsWith("collapsed::", StringComparison.OrdinalIgnoreCase)) idx++;
                    else break;
                }
                line = LogseqTodoRegex().Replace(line, m =>
                {
                    var done = m.Groups[2].Value is "DONE" or "CANCELED" or "CANCELLED";
                    return $"{m.Groups[1].Value}[{(done ? "x" : " ")}] ";
                });
                if (sched is not null) line += $" @{sched}";
                if (bid is not null) line += $" ^{bid}";
                line = LogseqBlockRefRegex().Replace(line, m =>
                    uuidMap.TryGetValue(m.Groups[1].Value, out var hit)
                        ? $"[[{(hit.DocTarget == item.DocTarget ? "" : hit.DocTarget)}#^{hit.ShortId}]]"
                        : m.Value);
                outLines.Add(line);
            }
            var md = string.Join('\n', outLines).Trim() + "\n";
            if (frontProps.Count > 0) md = PrependCustomYamlFields(md, frontProps);
            return new ImportDocDraft(item.Entry.Path, Digest.Version(item.Entry.Data), item.CleanRel, StemOf(item.CleanRel), md);
        }).ToList();

        return new ImportPlan(ImportSourceKind.Logseq, targetFolder, docs, attachments);
    }

    private static ImportPlan ParseRoam(byte[] jsonData, string targetFolder)
    {
        JsonArray? pages = null;
        try { pages = JsonNode.Parse(Encoding.UTF8.GetString(jsonData)) as JsonArray; } catch { }
        if (pages is null) return new ImportPlan(ImportSourceKind.Roam, targetFolder);

        var uidToPage = new Dictionary<string, string>(StringComparer.Ordinal);
        var refUids = new HashSet<string>(StringComparer.Ordinal);

        void Scan(JsonArray? list, string pageTitle)
        {
            if (list is null) return;
            foreach (var b in list.OfType<JsonObject>())
            {
                if (b["uid"]?.GetValue<string>() is { Length: > 0 } u) uidToPage[u] = pageTitle;
                if (b["string"]?.GetValue<string>() is { } s)
                    foreach (Match m in RoamBlockRefRegex().Matches(s)) refUids.Add(m.Groups[1].Value);
                Scan(b["children"] as JsonArray, pageTitle);
            }
        }
        foreach (var p in pages.OfType<JsonObject>())
            Scan(p["children"] as JsonArray, p["title"]?.GetValue<string>() ?? "未命名");

        List<string> RenderChildren(JsonArray? blocks, int depth, string selfClean)
        {
            if (blocks is null) return [];
            var outList = new List<string>();
            var indent = new string(' ', depth * 2);
            foreach (var b in blocks.OfType<JsonObject>())
            {
                var s = b["string"]?.GetValue<string>() ?? "";
                var uid = b["uid"]?.GetValue<string>() ?? "";
                var pfx = "- ";
                if (s.Contains("{{[[TODO]]}}", StringComparison.Ordinal)) { s = s.Replace("{{[[TODO]]}}", "", StringComparison.Ordinal).Trim(); pfx = "- [ ] "; }
                else if (s.Contains("{{[[DONE]]}}", StringComparison.Ordinal)) { s = s.Replace("{{[[DONE]]}}", "", StringComparison.Ordinal).Trim(); pfx = "- [x] "; }
                s = RoamHighlightRegex().Replace(s, "==$1==");
                s = RoamItalicRegex().Replace(s, "*$1*");
                s = RoamBlockRefRegex().Replace(s, m =>
                {
                    if (uidToPage.TryGetValue(m.Groups[1].Value, out var tp))
                    {
                        var ct = ImportNames.CleanSegment(tp);
                        return $"[[{(ct == selfClean ? "" : ct)}#^{m.Groups[1].Value}]]";
                    }
                    return m.Value;
                });
                var idTail = uid.Length > 0 && refUids.Contains(uid) ? $" ^{uid}" : "";
                outList.Add($"{indent}{pfx}{s}{idTail}");
                if (b["children"] is JsonArray ch && ch.Count > 0)
                    outList.AddRange(RenderChildren(ch, depth + 1, selfClean));
            }
            return outList;
        }

        var docs = pages.OfType<JsonObject>().Select(p =>
        {
            var title = p["title"]?.GetValue<string>() ?? "未命名";
            var cleanTitle = ImportNames.CleanSegment(title);
            var createdStr = p["create-time"]?.GetValue<long>() is { } ct ? DateTimeOffset.FromUnixTimeMilliseconds(ct).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null;
            var updatedStr = p["edit-time"]?.GetValue<long>() is { } et ? DateTimeOffset.FromUnixTimeMilliseconds(et).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null;
            var lines = RenderChildren(p["children"] as JsonArray, 0, cleanTitle);
            var md = $"# {title}\n\n" + string.Join('\n', lines) + "\n";
            md = AttachFrontMatter(md, false, createdStr, updatedStr, []);
            return new ImportDocDraft($"roam-{title}", Digest.Hex(md), ImportNames.CleanRelativeDocPath([], title), title, md);
        }).ToList();
        return new ImportPlan(ImportSourceKind.Roam, targetFolder, docs);
    }

    private static string AttachFrontMatter(string markdown, bool pinned, string? created, string? updated, IReadOnlyList<string> tags)
    {
        var fields = new List<(string Key, string Val)>();
        if (pinned) fields.Add(("pinned", "true"));
        if (!string.IsNullOrEmpty(created)) fields.Add(("created", YamlQuote(created)));
        if (!string.IsNullOrEmpty(updated)) fields.Add(("updated", YamlQuote(updated)));
        if (tags.Count > 0) fields.Add(("tags", "[" + string.Join(", ", tags.Select(t => YamlQuote(t.Replace(' ', '-')))) + "]"));
        if (fields.Count == 0) return markdown;
        return "---\n" + string.Join('\n', fields.Select(f => $"{f.Key}: {f.Val}")) + "\n---\n" + markdown;
    }

    private static string PrependCustomYamlFields(string markdown, IReadOnlyDictionary<string, string> fields)
    {
        if (fields.Count == 0) return markdown;
        var lines = string.Join('\n', fields.Keys.Order(StringComparer.Ordinal).Select(k => $"{k}: {YamlQuote(fields[k])}"));
        return $"---\n{lines}\n---\n{markdown}";
    }

    private static string YamlQuote(string v)
    {
        if (v.Length == 0) return "\"\"";
        if (v.IndexOfAny([':', '#', '[', ']', '\n']) >= 0 || v.StartsWith(' ') || v.EndsWith(' '))
            return "\"" + v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        return v;
    }

    private static string RelativePathBetween(string fromFolder, string toFile)
    {
        var fromSegs = fromFolder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var toSegs = toFile.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var common = 0;
        while (common < fromSegs.Length && common < toSegs.Length - 1 && fromSegs[common] == toSegs[common]) common++;
        var ups = Enumerable.Repeat("..", fromSegs.Length - common);
        return string.Join('/', ups.Concat(toSegs[common..]));
    }

    private static string SafeUrlDecode(string raw)
    {
        if (!raw.Contains('%')) return raw;
        try { return Uri.UnescapeDataString(raw); }
        catch { return raw; }
    }

    private static string? ExtractXmlAttr(string tagText, string name)
    {
        var m = Regex.Match(tagText, @"\b" + Regex.Escape(name) + @"\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? ExtractSimpleTag(string tag, string xml)
    {
        var m = Regex.Match(xml, $"<{tag}\\b[^>]*>([\\s\\S]*?)</{tag}>", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static List<string> ExtractAllSimpleTags(string tag, string xml) =>
        [.. Regex.Matches(xml, $"<{tag}\\b[^>]*>([\\s\\S]*?)</{tag}>", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value)];

    private static string ExtractCdataOrText(string tag, string xml)
    {
        if (ExtractSimpleTag(tag, xml)?.Trim() is not { } inner) return "";
        if (inner.StartsWith("<![CDATA[", StringComparison.Ordinal))
        {
            var end = inner.LastIndexOf("]]>", StringComparison.Ordinal);
            if (end >= 9) return inner[9..end];
        }
        return DecodeXmlEntities(inner);
    }

    private static string DecodeXmlEntities(string s) =>
        s.Replace("&lt;", "<", StringComparison.Ordinal)
         .Replace("&gt;", ">", StringComparison.Ordinal)
         .Replace("&quot;", "\"", StringComparison.Ordinal)
         .Replace("&apos;", "'", StringComparison.Ordinal)
         .Replace("&#39;", "'", StringComparison.Ordinal)
         .Replace("&nbsp;", " ", StringComparison.Ordinal)
         .Replace("&amp;", "&", StringComparison.Ordinal);
}

internal static class Node5LibraryHelpers
{
    private sealed class FolderImportSink(Folder folder, PlaceId place, Records records) : IImportSink
    {
        public byte[]? ReadExisting(string path)
        {
            try { return folder.Read(path); }
            catch { return null; }
        }

        public void Write(byte[] data, string path, bool isUpdate)
        {
            var clean = Paths.Check(path);
            string writtenPath;
            if (isUpdate && folder.Find(clean) is not null)
            {
                folder.Overwrite(data, clean);
                writtenPath = clean;
            }
            else
            {
                writtenPath = folder.Add(data, clean);
            }
            records.Note(writtenPath, data, place, null, folder);
        }

        public void DeleteHalfWritten(string path)
        {
            try
            {
                var clean = Paths.Check(path);
                folder.Trash(clean);
            }
            catch { }
        }
    }

    public static async Task<ImportOutcome> ExecuteImport(
        Sites sites,
        Docs docs,
        ImportPlan plan,
        PlaceId place,
        ImportLedger ledger,
        Func<bool>? isCancelled)
    {
        var target = sites.Writable(place);
        var outcome = await target.Run(folder =>
        {
            var sink = new FolderImportSink(folder, place, sites.Records);
            return NoteImporter.Execute(plan, sink, ledger, isCancelled);
        });
        docs.Wrote(place);
        return outcome;
    }
}
