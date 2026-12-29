using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markio.Text;

namespace Markio;

// MARK: - 属性字典 JSON 编解码（用于 catalog.sqlite）

internal static class PropsCodec
{
    public static string Encode(IReadOnlyDictionary<string, FrontValue> props)
    {
        if (props.Count == 0) return "{}";
        var root = new JsonObject();
        foreach (var (k, v) in props)
        {
            var box = new JsonObject();
            switch (v)
            {
                case FrontValue.Bool(var b):
                    box["t"] = "b";
                    box["v"] = b;
                    break;
                case FrontValue.Number(var n):
                    box["t"] = "n";
                    box["v"] = n;
                    break;
                case FrontValue.Text(var s):
                    box["t"] = "s";
                    box["v"] = s;
                    break;
                case FrontValue.List(var arr):
                    box["t"] = "l";
                    var ja = new JsonArray();
                    foreach (var item in arr) ja.Add(item);
                    box["v"] = ja;
                    break;
                case FrontValue.Raw(var r):
                    box["t"] = "r";
                    box["v"] = r;
                    break;
            }
            root[k] = box;
        }
        return root.ToJsonString();
    }

    public static IReadOnlyDictionary<string, FrontValue> Decode(string text)
    {
        if (string.IsNullOrEmpty(text) || text == "{}") return new Dictionary<string, FrontValue>();
        try
        {
            if (JsonNode.Parse(text) is not JsonObject obj) return new Dictionary<string, FrontValue>();
            var outDict = new Dictionary<string, FrontValue>(StringComparer.Ordinal);
            foreach (var (key, node) in obj)
            {
                if (node is not JsonObject box || box["t"]?.GetValue<string>() is not { } t) continue;
                switch (t)
                {
                    case "b" when box["v"] is { } bv:
                        outDict[key] = new FrontValue.Bool(bv.GetValue<bool>());
                        break;
                    case "n" when box["v"] is { } nv:
                        outDict[key] = new FrontValue.Number(nv.GetValue<double>());
                        break;
                    case "s" when box["v"] is { } sv:
                        outDict[key] = new FrontValue.Text(sv.GetValue<string>());
                        break;
                    case "l" when box["v"] is JsonArray arr:
                        outDict[key] = new FrontValue.List([.. arr.Select(x => x?.GetValue<string>() ?? "")]);
                        break;
                    case "r" when box["v"] is { } rv:
                        outDict[key] = new FrontValue.Raw(rv.GetValue<string>());
                        break;
                }
            }
            return outDict;
        }
        catch (JsonException)
        {
            return new Dictionary<string, FrontValue>();
        }
    }
}

// MARK: - 文集分章、章节号排序与 order 隔 10 最小重排

public enum BookSortMode
{
    Recent,
    Name,
    Custom,
}

public sealed record BookChapter(string Subfolder, IReadOnlyList<DocCard> Docs);

public static partial class ChapterOrder
{
    [GeneratedRegex(@"第?[零〇一二三四五六七八九十百]+[章节回篇卷部讲课集、.．，]|第[零〇一二三四五六七八九十百]+")]
    private static partial Regex ChapterRegex();

    private static readonly Dictionary<char, int> DigitsMap = new()
    {
        ['零'] = 0, ['〇'] = 0, ['一'] = 1, ['二'] = 2, ['三'] = 3, ['四'] = 4,
        ['五'] = 5, ['六'] = 6, ['七'] = 7, ['八'] = 8, ['九'] = 9,
    };

    public static string SortKey(string name) =>
        ChapterRegex().Replace(name, m => ParseChineseChapterNumber(m.Value) is { } num ? $"{num} " : m.Value);

    private static int? ParseChineseChapterNumber(string slice)
    {
        var value = 0;
        var section = 0;
        var hasDigits = false;
        foreach (var ch in slice)
        {
            if (DigitsMap.TryGetValue(ch, out var d))
            {
                section = d;
                hasDigits = true;
            }
            else if (ch is '十' or '百')
            {
                var unit = ch == '百' ? 100 : 10;
                value += Math.Max(section, 1) * unit;
                section = 0;
                hasDigits = true;
            }
        }
        return hasDigits ? value + section : null;
    }

    public static List<DocCard> Sort(IEnumerable<DocCard> cards, BookSortMode mode)
    {
        var list = cards.ToList();
        list.Sort((a, b) =>
        {
            if (a.IsPinned != b.IsPinned) return a.IsPinned ? -1 : 1;
            switch (mode)
            {
                case BookSortMode.Recent:
                    var cmp = b.Modified.CompareTo(a.Modified);
                    return cmp != 0 ? cmp : CompareByChapterName(a, b);
                case BookSortMode.Name:
                    return CompareByChapterName(a, b);
                case BookSortMode.Custom:
                    if (a.Order is { } oa && b.Order is { } ob && oa != ob) return oa.CompareTo(ob);
                    if (a.Order is not null && b.Order is null) return -1;
                    if (a.Order is null && b.Order is not null) return 1;
                    return CompareByChapterName(a, b);
                default:
                    return CompareByChapterName(a, b);
            }
        });
        return list;
    }

    public static int CompareByChapterName(DocCard a, DocCard b)
    {
        var cmp = Natural.Compare(SortKey(a.Name), SortKey(b.Name));
        return cmp != 0 ? cmp : string.CompareOrdinal(a.Path, b.Path);
    }

    public static List<BookChapter> Chapters(IEnumerable<DocCard> cards, string bookFolder, BookSortMode mode)
    {
        var prefix = bookFolder.Length == 0 ? "" : bookFolder + "/";
        var grouped = new Dictionary<string, List<DocCard>>(StringComparer.Ordinal);
        foreach (var card in cards)
        {
            var rel = prefix.Length > 0 && card.Path.StartsWith(prefix, StringComparison.Ordinal)
                ? card.Path[prefix.Length..]
                : card.Path;
            var slash = rel.IndexOf('/');
            var sub = slash >= 0 ? rel[..slash] : "";
            if (!grouped.TryGetValue(sub, out var bucket)) grouped[sub] = bucket = [];
            bucket.Add(card);
        }
        var keys = grouped.Keys.ToList();
        keys.Sort((a, b) =>
        {
            if ((a.Length == 0) != (b.Length == 0)) return a.Length == 0 ? -1 : 1;
            return Natural.Compare(SortKey(a), SortKey(b));
        });
        return [.. keys.Select(k => new BookChapter(k, Sort(grouped[k], mode)))];
    }

    public static List<(DocId Id, int Order)> MinimalOrderUpdates(IReadOnlyList<DocCard> current, DocId movedId, int toIndex)
    {
        var list = current.ToList();
        var fromIndex = list.FindIndex(c => c.Id == movedId);
        if (fromIndex < 0) return [];
        var item = list[fromIndex];
        list.RemoveAt(fromIndex);
        var clamped = Math.Clamp(toIndex, 0, list.Count);
        list.Insert(clamped, item);

        var prevOrder = clamped > 0 ? list[clamped - 1].Order : null;
        var nextOrder = clamped + 1 < list.Count ? list[clamped + 1].Order : null;

        if (prevOrder is { } p && nextOrder is { } n && n - p >= 2)
        {
            var mid = p + (n - p) / 2;
            return item.Order == mid ? [] : [(item.Id, mid)];
        }
        if (prevOrder is null && nextOrder is { } firstNext && clamped == 0)
        {
            var candidate = firstNext - 10;
            if (candidate > 0) return item.Order == candidate ? [] : [(item.Id, candidate)];
        }
        if (prevOrder is { } lastPrev && nextOrder is null && clamped == list.Count - 1)
        {
            var candidate = ((lastPrev / 10) + 1) * 10;
            var target = candidate > lastPrev ? candidate : lastPrev + 10;
            return item.Order == target ? [] : [(item.Id, target)];
        }

        var updates = new List<(DocId Id, int Order)>();
        for (var idx = 0; idx < list.Count; idx++)
        {
            var wanted = (idx + 1) * 10;
            if (list[idx].Order != wanted) updates.Add((list[idx].Id, wanted));
        }
        return updates;
    }
}

// MARK: - 字数与资料库统计

public sealed record TextStats(int Characters, int Words, int Paragraphs, int Punctuation, int ReadingMinutes)
{
    public static TextStats Of(string text)
    {
        if (string.IsNullOrEmpty(text)) return new TextStats(0, 0, 0, 0, 0);
        var chars = 0;
        var words = 0;
        var punct = 0;
        var inLatinWord = false;

        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (inLatinWord) { words++; inLatinWord = false; }
                continue;
            }
            chars++;
            var v = rune.Value;
            var isCjk = v is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF)
                or (>= 0x20000 and <= 0x2FA1F) or (>= 0x3040 and <= 0x30FF);
            if (isCjk)
            {
                if (inLatinWord) { words++; inLatinWord = false; }
                words++;
            }
            else if (Rune.IsLetterOrDigit(rune) || v == '_')
            {
                inLatinWord = true;
            }
            else
            {
                if (inLatinWord) { words++; inLatinWord = false; }
                if (Rune.IsPunctuation(rune) || Rune.IsSymbol(rune)) punct++;
            }
        }
        if (inLatinWord) words++;

        var paras = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("\n\n", StringSplitOptions.None)
            .Count(p => !string.IsNullOrWhiteSpace(p));
        var minutes = words == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(words / 350.0));
        return new TextStats(chars, words, paras, punct, minutes);
    }
}

public sealed record MonthlyWriting(string Month, int Words, int Docs);

// MARK: - 五种拷贝格式（Markdown / 带样式 / HTML / 纯文字 / 微信公众号内联样式）

public enum CopyFormat
{
    Markdown,
    RichText,
    Html,
    PlainText,
    WeChat,
}

public static class CopyFormatRenderer
{
    public static string Render(CopyFormat format, string markdown) => format switch
    {
        CopyFormat.Markdown => markdown,
        CopyFormat.PlainText => string.Join("\n\n", Analysis.Analyze(markdown).Blocks.Where(b => b.Kind != BlockKind.Credential).Select(b => b.Text)),
        CopyFormat.Html or CopyFormat.RichText => BodyHtml(markdown),
        CopyFormat.WeChat => RenderWeChatInlineHtml(markdown),
        _ => markdown,
    };

    private static string RenderWeChatInlineHtml(string source)
    {
        var styled = BodyHtml(source);
        (string Tag, string Style)[] tagStyles =
        [
            ("h1", "font-size:22px;font-weight:700;line-height:1.4;margin:24px 0 12px;color:#1f2328;"),
            ("h2", "font-size:19px;font-weight:700;line-height:1.45;margin:20px 0 10px;padding-bottom:6px;border-bottom:1px solid #e5e7eb;color:#1f2328;"),
            ("h3", "font-size:17px;font-weight:600;line-height:1.5;margin:16px 0 8px;color:#1f2328;"),
            ("h4", "font-size:15px;font-weight:600;line-height:1.5;margin:14px 0 6px;color:#1f2328;"),
            ("p", "font-size:15px;line-height:1.8;margin:0 0 14px;color:#2b2f36;"),
            ("blockquote", "margin:14px 0;padding:10px 14px;border-left:3px solid #8b949e;background:#f6f8fa;color:#57606a;"),
            ("pre", "margin:14px 0;padding:12px 14px;background:#f6f8fa;border-radius:6px;overflow-x:auto;font-family:Menlo,Consolas,monospace;font-size:13px;line-height:1.6;color:#1f2328;"),
            ("code", "padding:2px 5px;background:#f3f4f6;border-radius:4px;font-family:Menlo,Consolas,monospace;font-size:13px;color:#1f2328;"),
            ("ul", "margin:0 0 14px;padding-left:22px;line-height:1.8;color:#2b2f36;"),
            ("ol", "margin:0 0 14px;padding-left:22px;line-height:1.8;color:#2b2f36;"),
            ("li", "font-size:15px;line-height:1.8;margin:4px 0;color:#2b2f36;"),
            ("table", "width:100%;border-collapse:collapse;margin:14px 0;font-size:14px;"),
            ("th", "border:1px solid #d0d7de;padding:8px 10px;background:#f6f8fa;font-weight:600;text-align:left;color:#1f2328;"),
            ("td", "border:1px solid #d0d7de;padding:8px 10px;color:#2b2f36;"),
            ("a", "color:#0969da;text-decoration:underline;"),
            ("hr", "border:none;border-top:1px solid #d0d7de;margin:20px 0;"),
            ("img", "max-width:100%;height:auto;border-radius:4px;display:block;margin:12px auto;"),
        ];
        foreach (var (tag, css) in tagStyles)
        {
            styled = styled
                .Replace($"<{tag}>", $"<{tag} style=\"{css}\">", StringComparison.Ordinal)
                .Replace($"<{tag} ", $"<{tag} style=\"{css}\" ", StringComparison.Ordinal);
        }
        return $"<section style=\"font-family:-apple-system,BlinkMacSystemFont,'PingFang SC','Microsoft YaHei',sans-serif;font-size:15px;line-height:1.8;color:#2b2f36;\">{styled}</section>";
    }

    public static string BodyHtml(string markdown)
    {
        var about = Analysis.Analyze(markdown);
        var outLines = new List<string>();
        foreach (var block in about.Blocks)
        {
            if (block.Kind == BlockKind.Credential) continue;
            var slice = markdown[block.Range.Start..block.Range.End].Trim();
            switch (block.Kind)
            {
                case BlockKind.Heading:
                    var level = Math.Clamp(slice.TakeWhile(c => c == '#').Count(), 1, 6);
                    outLines.Add($"<h{level}>{EscapeHtml(block.Text)}</h{level}>");
                    break;
                case BlockKind.Code:
                    outLines.Add($"<pre><code>{EscapeHtml(block.Text)}</code></pre>");
                    break;
                case BlockKind.Quote or BlockKind.Callout:
                    outLines.Add($"<blockquote><p>{EscapeHtml(block.Text)}</p></blockquote>");
                    break;
                case BlockKind.Table:
                    outLines.Add(RenderTableHtml(slice));
                    break;
                case BlockKind.ListItem:
                    outLines.Add($"<p>• {EscapeHtml(block.Text)}</p>");
                    break;
                default:
                    if (block.Text.Length > 0) outLines.Add($"<p>{EscapeHtml(block.Text)}</p>");
                    break;
            }
        }
        return string.Join("\n", outLines);
    }

    private static string RenderTableHtml(string tableMd)
    {
        var lines = tableMd.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        if (lines.Length < 2) return $"<p>{EscapeHtml(tableMd)}</p>";
        string[] SplitRow(string line)
        {
            var s = line.Trim();
            if (s.StartsWith('|')) s = s[1..];
            if (s.EndsWith('|')) s = s[..^1];
            return [.. s.Split('|').Select(c => EscapeHtml(c.Trim()))];
        }
        var head = string.Concat(SplitRow(lines[0]).Select(h => $"<th>{h}</th>"));
        var rows = string.Concat(lines.Skip(2).Select(r => "<tr>" + string.Concat(SplitRow(r).Select(c => $"<td>{c}</td>")) + "</tr>"));
        return $"<table><thead><tr>{head}</tr></thead><tbody>{rows}</tbody></table>";
    }

    private static string EscapeHtml(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}

// MARK: - 嵌入展开（`![[甲]]`、`![[甲#节]]`，最多套三层，自己套自己就停）

public sealed record EmbeddedNote(string Path, string Title, string? Anchor, string Body, IReadOnlyList<EmbeddedNote> Nested);

public static class EmbedResolver
{
    public const int MaxDepth = 3;

    public static Dictionary<Span, EmbeddedNote> ResolveEmbeds(string text, string fromPath, Catalog catalog, Func<string, string?> readDoc) =>
        ResolveRecursive(text, fromPath, catalog, readDoc, [fromPath], 1);

    private static Dictionary<Span, EmbeddedNote> ResolveRecursive(
        string text, string fromPath, Catalog catalog, Func<string, string?> readDoc, HashSet<string> visited, int depth)
    {
        if (depth > MaxDepth) return [];
        var about = Analysis.Analyze(text);
        var result = new Dictionary<Span, EmbeddedNote>();
        foreach (var link in about.Links)
        {
            if (link.Kind != LinkKind.Embed || link.IsExternal || link.Target.Length == 0) continue;
            var targetPath = Links.Resolve(link.Target, fromPath, catalog).FirstOrDefault();
            if (targetPath is null || !Paths.IsDoc(targetPath) || visited.Contains(targetPath)) continue;
            if (readDoc(targetPath) is not { } rawTarget) continue;
            var extracted = ExtractSection(rawTarget, link.Anchor);
            var nextVisited = new HashSet<string>(visited, StringComparer.Ordinal) { targetPath };
            IReadOnlyList<EmbeddedNote> nested = depth < MaxDepth
                ? [.. ResolveRecursive(extracted, targetPath, catalog, readDoc, nextVisited, depth + 1).Values]
                : [];
            var title = Analysis.Analyze(rawTarget).Title ?? Paths.Stem(targetPath);
            result[link.Range] = new EmbeddedNote(targetPath, title, link.Anchor, extracted, nested);
        }
        return result;
    }

    public static string ExtractSection(string text, string? anchor)
    {
        var about = Analysis.Analyze(text);
        if (string.IsNullOrEmpty(anchor))
        {
            var start = about.Front is { } f ? Math.Min(text.Length, f.Range.End + 1) : 0;
            return text[start..].Trim();
        }
        if (anchor.StartsWith('^'))
        {
            var blockId = anchor[1..];
            var block = about.Blocks.FirstOrDefault(b => b.Id == blockId);
            if (block is null) return "";
            var slice = text[block.Range.Start..block.Range.End].Trim();
            return Regex.Replace(slice, @"\s+\^" + Regex.Escape(blockId) + "$", "").Trim();
        }
        if (Links.Heading(anchor, about.Headings) is not { } idx) return "";
        var target = about.Headings[idx];
        var secStart = target.Range.Start;
        int? secEnd = null;
        for (var k = idx + 1; k < about.Headings.Count; k++)
        {
            if (about.Headings[k].Level <= target.Level)
            {
                secEnd = about.Headings[k].Range.Start;
                break;
            }
        }
        return text[secStart..(secEnd ?? text.Length)].Trim();
    }
}

// MARK: - 附件盘点（嵌入、链接、HTML `<img>`/`<a>` 以及正在写而未落盘的草稿）

public sealed record AttachmentUsage(string Path, long Size, bool IsPicture, IReadOnlyList<string> UsedBy)
{
    public bool IsUnused => UsedBy.Count == 0;
}

public static partial class AttachmentAudit
{
    [GeneratedRegex(@"<(?:img|a|source|video|audio)\b[^>]*?\b(?:src|href)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrRegex();

    public static List<AttachmentUsage> Scan(
        IReadOnlyList<FileNode> files,
        IReadOnlyDictionary<string, string> docTexts,
        IReadOnlyDictionary<string, string>? openDrafts = null)
    {
        var attachmentNodes = files.Where(n => n.Kind is not (FileKind.Folder or FileKind.Doc) && !n.IsAside).ToList();
        if (attachmentNodes.Count == 0) return [];

        var mergedDocs = new Dictionary<string, string>(docTexts, StringComparer.Ordinal);
        if (openDrafts is not null)
        {
            foreach (var (k, v) in openDrafts) mergedDocs[k] = v;
        }
        var catalog = new Catalog(attachmentNodes.Select(n => n.Path).Concat(mergedDocs.Keys).Distinct(StringComparer.Ordinal));

        var references = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (docPath, text) in mergedDocs)
        {
            foreach (var rawTarget in ExtractAllTargets(text))
            {
                var decoded = Uri.UnescapeDataString(rawTarget);
                foreach (var resolved in Links.Resolve(decoded, docPath, catalog))
                {
                    if (!Paths.IsDoc(resolved))
                    {
                        if (!references.TryGetValue(resolved, out var set)) references[resolved] = set = new HashSet<string>(StringComparer.Ordinal);
                        set.Add(docPath);
                    }
                }
            }
        }

        attachmentNodes.Sort((a, b) => Natural.Compare(a.Path, b.Path));
        return [.. attachmentNodes.Select(node =>
        {
            var users = references.TryGetValue(node.Path, out var set) ? set.ToList() : [];
            users.Sort(Natural.Compare);
            return new AttachmentUsage(node.Path, Math.Max(0L, node.Size), node.Kind == FileKind.Picture, users);
        })];
    }

    private static List<string> ExtractAllTargets(string text)
    {
        var about = Analysis.Analyze(text);
        var outList = about.Links.Where(l => !l.IsExternal && l.Target.Length > 0).Select(l => l.Target).ToList();
        foreach (Match match in HtmlAttrRegex().Matches(text))
        {
            var raw = match.Groups[1].Value.Trim();
            if (raw.Length > 0 && !raw.Contains("://", StringComparison.Ordinal) &&
                !raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith('#'))
            {
                var hash = raw.IndexOf('#');
                outList.Add(hash >= 0 ? raw[..hash] : raw);
            }
        }
        return outList;
    }
}

// MARK: - FileLibrary 内部实现

internal static class Node4LibraryHelpers
{
    public static async Task<IReadOnlyList<AttachmentUsage>> ScanAttachments(
        Sites sites, Keeper keeper, PlaceId place, IReadOnlyDictionary<DocId, string>? openDrafts)
    {
        var tree = sites.Records.Shelf.Tree(place);
        if (tree.IsPartial)
        {
            await keeper.Surveyed(place);
            tree = sites.Records.Shelf.Tree(place);
        }
        var allNodes = tree.Files("");
        var rows = sites.Records.Shelf.Rows(place);
        var docTexts = await sites.FolderOf(place).Run(folder =>
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, _) in rows)
            {
                try
                {
                    if (Reading.TryDecode(folder.Read(path)) is { Text: var t }) map[path] = t;
                }
                catch (Exception) { }
            }
            return map;
        });

        var draftByPath = new Dictionary<string, string>(StringComparer.Ordinal);
        if (openDrafts is not null)
        {
            foreach (var (id, draft) in openDrafts)
            {
                if (sites.Records.Shelf.KnownOf(id) is { } known && known.Place == place)
                    draftByPath[known.Path] = draft;
            }
        }
        return AttachmentAudit.Scan(allNodes, docTexts, draftByPath);
    }

    public static async Task<DocCard> MoveAcrossPlaces(
        FileLibrary lib, Sites sites, Docs docs, Keeper keeper, DocId id, PlaceId targetPlace, string targetFolder)
    {
        var sourceRow = sites.Records.Shelf.Find(id) ?? throw Sites.Gone();
        if (sourceRow.Place == targetPlace)
        {
            var dest = Paths.Join(targetFolder, Paths.Name(sourceRow.Path));
            await lib.Move(id, dest);
            return await lib.Card(id);
        }

        var srcFiles = sites.Writable(sourceRow.Place);
        var dstFiles = sites.Writable(targetPlace);
        var rawData = await srcFiles.Run(f => f.Read(sourceRow.Path));
        var decoded = Reading.TryDecode(rawData);
        var docText = decoded?.Text ?? Encoding.UTF8.GetString(rawData);
        var encoding = decoded?.Encoding ?? TextEncoding.Utf8;
        var srcLinksCatalog = sites.Records.Shelf.Links(sourceRow.Place);
        var about = Analysis.Analyze(docText);

        var localAttachments = new List<(Link Link, string SrcPath, byte[] Data)>();
        for (var i = 0; i < about.Links.Count; i++)
        {
            var link = about.Links[i];
            if (link.IsExternal || link.Target.Length == 0 || link.TargetRange.IsEmpty) continue;
            var resolved = Links.Resolve(link.Target, sourceRow.Path, srcLinksCatalog).FirstOrDefault();
            if (resolved is null || Paths.IsDoc(resolved)) continue;
            try
            {
                var attBytes = await srcFiles.Run(f => f.Read(resolved));
                localAttachments.Add((link, resolved, attBytes));
            }
            catch (Exception) { }
        }

        var baseGoalDoc = Paths.Check(Paths.Join(targetFolder, Paths.Name(sourceRow.Path)));
        var newDocId = await dstFiles.Run(dst =>
        {
            var targetDocPath = Paths.Numbered(baseGoalDoc).First(c => dst.Find(c) is null);
            var attFolder = Paths.Join(Paths.Folder(targetDocPath), "附件");
            var updatedText = docText;

            for (var i = localAttachments.Count - 1; i >= 0; i--)
            {
                var entry = localAttachments[i];
                var attGoal = Paths.Check(Paths.Join(attFolder, Paths.Name(entry.SrcPath)));
                var writtenAttPath = dst.Add(entry.Data, attGoal);
                var verifiedAtt = dst.Read(writtenAttPath);
                if (!verifiedAtt.AsSpan().SequenceEqual(entry.Data))
                    throw new Trouble(TroubleCode.Other, "目标来源附件校验不一致，已中止搬移");
                sites.Records.Note(writtenAttPath, entry.Data, targetPlace, null, dst);

                var rel = RelativeDocLinkPath(targetDocPath, writtenAttPath);
                var currentLink = Analysis.Analyze(updatedText).Links.FirstOrDefault(l => l.Range == entry.Link.Range);
                if (currentLink is not null)
                {
                    try
                    {
                        updatedText = Edits.Apply(Edits.SetTarget(currentLink, rel, updatedText), updatedText);
                    }
                    catch (EditException) { }
                }
            }

            byte[] encodedOut;
            try { encodedOut = TextCodec.Encode(updatedText, encoding); }
            catch (CodecException) { encodedOut = Encoding.UTF8.GetBytes(updatedText); }

            var writtenDocPath = dst.Add(encodedOut, targetDocPath);
            var verifiedDoc = dst.Read(writtenDocPath);
            if (!verifiedDoc.AsSpan().SequenceEqual(encodedOut))
                throw new Trouble(TroubleCode.Other, "目标来源正文校验不一致，原文档未改动");
            return sites.Records.Note(writtenDocPath, encodedOut, targetPlace, null, dst).Id ?? throw Sites.Gone();
        });
        docs.Wrote(targetPlace);

        var remainingUsages = await ScanAttachments(sites, keeper, sourceRow.Place, null);
        await lib.Trash(id);
        foreach (var attPath in localAttachments.Select(a => a.SrcPath).Distinct(StringComparer.Ordinal))
        {
            var otherUsers = remainingUsages.FirstOrDefault(u => u.Path == attPath)?.UsedBy.Where(p => p != sourceRow.Path).ToList() ?? [];
            if (otherUsers.Count == 0)
            {
                try { await lib.Trash(attPath, sourceRow.Place); }
                catch (Exception) { }
            }
        }
        return await lib.Card(newDocId);
    }

    private static string RelativeDocLinkPath(string fromDocPath, string toTargetPath)
    {
        var fromFolder = Paths.Folder(fromDocPath);
        var fromParts = fromFolder.Length == 0 ? [] : fromFolder.Split('/');
        var toParts = toTargetPath.Split('/');
        var common = 0;
        while (common < fromParts.Length && common < toParts.Length - 1 && fromParts[common] == toParts[common])
            common++;
        var ups = Enumerable.Repeat("..", fromParts.Length - common);
        var downs = toParts.Skip(common);
        return string.Join("/", ups.Concat(downs));
    }

    public static IReadOnlyList<MonthlyWriting> ComputeMonthlyWriting(Sites sites)
    {
        var buckets = new SortedDictionary<string, (int Words, int Docs)>(StringComparer.Ordinal);
        foreach (var card in sites.Records.Shelf.Cards())
        {
            var key = card.Modified.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var cur = buckets.GetValueOrDefault(key);
            buckets[key] = (cur.Words + card.Words, cur.Docs + 1);
        }
        return [.. buckets.Select(kv => new MonthlyWriting(kv.Key, kv.Value.Words, kv.Value.Docs))];
    }
}
