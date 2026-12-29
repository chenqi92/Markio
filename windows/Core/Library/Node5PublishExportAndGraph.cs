using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Markio.Text;
using Markio.Writing;
using MiniDom = Markio.Text.HtmlPaste.MiniDom;

namespace Markio;

// MARK: - 发布整合、图床（PicGo/PicList 与 S3 直传）及服务端公众号草稿箱客户端

public sealed record ImageBedS3Config(
    string Endpoint,
    string Bucket,
    string AccessKeyId,
    string SecretAccessKey,
    string PublicBaseUrl,
    string Region = "auto",
    string Prefix = "img");

public sealed record ImageBedPicGoConfig(
    string Host = "127.0.0.1",
    int Port = 36677,
    string Key = "",
    bool AllowNonLoopbackHttp = false);

public abstract record ImageBedVerifyDiagnostic
{
    private ImageBedVerifyDiagnostic() { }
    public sealed record Ok(string PublicUrl) : ImageBedVerifyDiagnostic;
    public sealed record ForbiddenNotPublic : ImageBedVerifyDiagnostic { public static readonly ForbiddenNotPublic It = new(); }
    public sealed record ForcesAttachmentDownload : ImageBedVerifyDiagnostic { public static readonly ForcesAttachmentDownload It = new(); }
    public sealed record WrongContentType(string ContentType) : ImageBedVerifyDiagnostic;
    public sealed record NotFoundOrUnreachable(int Status) : ImageBedVerifyDiagnostic;
}

public sealed record PublishPrecheckNotice(
    bool IsClippedSource,
    string? SourceUrl = null,
    string? CopyrightReminder = null);

public static class NotePublisher
{
    public static PublishPrecheckNotice PrecheckPublicNotice(string markdown)
    {
        var fm = Analysis.Analyze(markdown).Front;
        if (fm?["source"] is FrontValue.Text(var src) &&
            (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return new PublishPrecheckNotice(true, src, "这篇是剪来的，公开发布要有作者同意。");
        }
        return new PublishPrecheckNotice(false);
    }

    public static WeChatRenderedArticle PrepareWeChat(
        string markdown,
        string fallbackTitle = "",
        WeChatTheme theme = WeChatTheme.WarmMagazine,
        Func<string, byte[]?>? loadImageData = null)
    {
        var loader = loadImageData ?? (_ => null);
        return PublishTreeWriter.RenderWeChat(
            markdown,
            fallbackTitle,
            theme,
            imageResolver: target =>
            {
                if (loader(target) is not { Length: > 0 } raw) return null;
                var clean = ImportCrypto.StripJpegGpsExif(raw);
                if (clean.Length > 1_000_000) return null;
                var mime = ImportCrypto.SniffImageType(clean)?.Mime ?? "image/png";
                var w = ImageSize.Of(clean)?.Width;
                var dataUrl = $"data:{mime};base64,{Convert.ToBase64String(clean)}";
                return new WeChatImageAsset(dataUrl, w);
            });
    }

    internal static async Task<bool> CheckServerWeChatEnabled(string serverBaseUrl, string token, ITransport transport, CancellationToken cancel = default)
    {
        if (!Uri.TryCreate(serverBaseUrl.TrimEnd('/') + "/api/v1/wechat", UriKind.Absolute, out var url)) return false;
        try
        {
            var reply = await transport.Send(new HttpAsk("GET", url, HttpAsk.Table(("Authorization", $"Bearer {token}"))), cancel);
            if (reply.Status != 200) return false;
            var obj = JsonNode.Parse(Encoding.UTF8.GetString(reply.Body)) as JsonObject;
            return obj?["enabled"]?.GetValue<bool>() == true;
        }
        catch
        {
            return false;
        }
    }

    internal static async Task<string> SaveToServerWeChatDraft(
        string serverBaseUrl,
        string token,
        WeChatRenderedArticle article,
        ITransport transport,
        string author = "",
        string digest = "",
        string sourceUrl = "",
        string coverDataUrl = "",
        string? existingMediaId = null,
        CancellationToken cancel = default)
    {
        if (article.CharacterCount >= 20_000)
            throw new Trouble(TroubleCode.TooLarge, "文章带样式超过 2 万字符，微信草稿接口不收，请改用“拷到公众号”粘贴。");
        if (!Uri.TryCreate(serverBaseUrl.TrimEnd('/') + "/api/v1/wechat/draft", UriKind.Absolute, out var url))
            throw new Trouble(TroubleCode.BadServer, "服务端地址无效");

        var payload = new JsonObject
        {
            ["title"] = article.Title.Length > 32 ? article.Title[..32] : article.Title,
            ["author"] = author.Length > 16 ? author[..16] : author,
            ["digest"] = digest.Length > 120 ? digest[..120] : digest,
            ["content"] = article.Html,
            ["content_source_url"] = sourceUrl,
        };
        if (coverDataUrl.Length > 0) payload["cover_data_url"] = coverDataUrl;
        if (!string.IsNullOrEmpty(existingMediaId)) payload["media_id"] = existingMediaId;

        var ask = new HttpAsk(
            "POST",
            url,
            HttpAsk.Table(("Authorization", $"Bearer {token}"), ("Content-Type", "application/json; charset=utf-8")),
            Encoding.UTF8.GetBytes(payload.ToJsonString()));
        var reply = await transport.Send(ask, cancel);
        JsonObject? obj = null;
        try { obj = JsonNode.Parse(Encoding.UTF8.GetString(reply.Body)) as JsonObject; } catch { }
        if (reply.IsDone && obj?["media_id"]?.GetValue<string>() is { Length: > 0 } mediaId)
            return mediaId;
        var msg = obj?["error"]?.GetValue<string>() ?? $"保存到公众号草稿箱失败（{reply.Status}）";
        throw new Trouble(TroubleCode.BadServer, msg);
    }
}

public static class ImageBedClient
{
    public static bool IsLoopbackHost(string rawHost)
    {
        var h = rawHost.Trim('[', ']').ToLowerInvariant();
        return h is "127.0.0.1" or "localhost" or "::1";
    }

    internal static async Task<bool> ProbePicGo(ImageBedPicGoConfig config, ITransport transport, CancellationToken cancel = default)
    {
        if (!IsLoopbackHost(config.Host) && !config.AllowNonLoopbackHttp)
            throw new Trouble(TroubleCode.NoPermission, "PicGo/PicList 默认只允许本机回环地址（127.0.0.1 / localhost）");
        if (!Uri.TryCreate($"http://{config.Host}:{config.Port}/heartbeat", UriKind.Absolute, out var url))
            throw new Trouble(TroubleCode.BadServer, "PicGo 地址格式不对");
        var reply = await transport.Send(new HttpAsk("POST", url, HttpAsk.Table(("Content-Type", "application/json")), "{}"u8.ToArray()), cancel);
        if (!reply.IsDone) return false;
        try
        {
            return (JsonNode.Parse(Encoding.UTF8.GetString(reply.Body)) as JsonObject)?["success"]?.GetValue<bool>() == true;
        }
        catch { return false; }
    }

    internal static async Task<string> UploadToPicGo(
        byte[] imageData,
        ImageBedPicGoConfig config,
        ITransport transport,
        CancellationToken cancel = default)
    {
        if (imageData.Length == 0) throw new Trouble(TroubleCode.Other, "图片内容为空，不向 PicGo 发送请求");
        if (!IsLoopbackHost(config.Host) && !config.AllowNonLoopbackHttp)
            throw new Trouble(TroubleCode.NoPermission, "PicGo/PicList 非本机 HTTP 上传需先确认");

        var cleaned = ImportCrypto.StripJpegGpsExif(imageData);
        var (ext, mime) = ImportCrypto.SniffImageType(cleaned) ?? ("png", "image/png");
        var hash12 = Digest.Version(cleaned)[..12];
        var fileName = $"{hash12}.{ext}";

        var urlStr = $"http://{config.Host}:{config.Port}/upload";
        if (config.Key.Length > 0 && IsLoopbackHost(config.Host))
            urlStr += $"?key={Uri.EscapeDataString(config.Key)}";
        if (!Uri.TryCreate(urlStr, UriKind.Absolute, out var url))
            throw new Trouble(TroubleCode.BadServer, "PicGo 地址无效");

        var boundary = $"MarkioPicGoBoundary{hash12}";
        using var bodyMs = new MemoryStream();
        bodyMs.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\n"));
        bodyMs.Write(Encoding.UTF8.GetBytes($"Content-Disposition: form-data; name=\"files\"; filename=\"{fileName}\"\r\n"));
        bodyMs.Write(Encoding.UTF8.GetBytes($"Content-Type: {mime}\r\n\r\n"));
        bodyMs.Write(cleaned);
        bodyMs.Write(Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n"));

        var headers = HttpAsk.Table(("Content-Type", $"multipart/form-data; boundary={boundary}"));
        if (config.Key.Length > 0)
        {
            headers["Authorization"] = $"Bearer {config.Key}";
            headers["X-PicGo-Secret"] = config.Key;
        }

        var reply = await transport.Send(new HttpAsk("POST", url, headers, bodyMs.ToArray()), cancel);
        JsonObject? obj = null;
        try { obj = JsonNode.Parse(Encoding.UTF8.GetString(reply.Body)) as JsonObject; } catch { }
        if (obj?["success"]?.GetValue<bool>() != true)
        {
            var msg = obj?["message"]?.GetValue<string>() ?? "PicGo/PicList 上传失败";
            throw new Trouble(TroubleCode.BadServer, msg);
        }
        var results = (obj["result"] as JsonArray)?.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? [];
        if (results.Count != 1) throw new Trouble(TroubleCode.BadServer, "PicGo 返回的网址数量与上传图片数不符");
        return results[0];
    }

    internal static async Task<(string PublicUrl, ImageBedVerifyDiagnostic Diagnostic)> UploadToS3(
        byte[] imageData,
        ImageBedS3Config config,
        ITransport transport,
        DateTimeOffset? now = null,
        CancellationToken cancel = default)
    {
        var publicBase = config.PublicBaseUrl.Trim();
        if (publicBase.Length == 0 || (!publicBase.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !publicBase.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            throw new Trouble(TroubleCode.Other, "请先填写图床公开访问域名（不能用上传端点地址代替）");
        if (!Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var endpointUrl))
            throw new Trouble(TroubleCode.BadServer, "S3 端点地址格式不对");

        var cleaned = ImportCrypto.StripJpegGpsExif(imageData);
        if (ImportCrypto.SniffImageType(cleaned) is not var (ext, mime))
            throw new Trouble(TroubleCode.Unreadable, "不支持的图片格式");

        var hash12 = Digest.Version(cleaned)[..12];
        var folder = config.Prefix.Trim('/', ' ');
        var objectKey = folder.Length == 0 ? $"{hash12}.{ext}" : $"{folder}/{hash12}.{ext}";

        var signer = new S3Signer(endpointUrl, config.Region, config.Bucket, config.AccessKeyId, config.SecretAccessKey);
        var extraHeaders = HttpAsk.Table(
            ("content-type", mime),
            ("cache-control", "public, max-age=31536000, immutable"));
        var isHostStyle = signer.IsHosted ||
            endpointUrl.Host.Contains(".aliyuncs.com", StringComparison.OrdinalIgnoreCase) ||
            endpointUrl.Host.Contains(".myqcloud.com", StringComparison.OrdinalIgnoreCase);

        var putAsk = signer.Sign("PUT", objectKey, HttpAsk.Table(), extraHeaders, cleaned, isHostStyle, now ?? DateTimeOffset.UtcNow);
        var putReply = await transport.Send(putAsk, cancel);
        if (!putReply.IsDone)
            throw new Trouble(TroubleCode.BadServer, $"S3 图床上传失败（{putReply.Status}）");

        var trimmedBase = publicBase.TrimEnd('/');
        var encodedKey = StaticSiteHtmlWriter.EncodePathSegments(objectKey);
        var publicUrlStr = $"{trimmedBase}/{encodedKey}";
        var diag = await VerifyPublicImageUrl(publicUrlStr, transport, cancel);
        return (publicUrlStr, diag);
    }

    internal static async Task<ImageBedVerifyDiagnostic> VerifyPublicImageUrl(string publicUrlStr, ITransport transport, CancellationToken cancel = default)
    {
        if (!Uri.TryCreate(publicUrlStr, UriKind.Absolute, out var url))
            return new ImageBedVerifyDiagnostic.NotFoundOrUnreachable(0);
        var reply = await transport.Send(new HttpAsk("GET", url, HttpAsk.Table()), cancel);
        if (reply.Status == 403) return ImageBedVerifyDiagnostic.ForbiddenNotPublic.It;
        if (reply.Status != 200) return new ImageBedVerifyDiagnostic.NotFoundOrUnreachable(reply.Status);

        var cd = (reply.Header("content-disposition") ?? "").ToLowerInvariant();
        var ossForce = (reply.Header("x-oss-force-download") ?? "").ToLowerInvariant();
        var cosForce = (reply.Header("x-cos-force-download") ?? "").ToLowerInvariant();
        if (cd.Contains("attachment", StringComparison.Ordinal) || ossForce == "true" || cosForce == "true")
            return ImageBedVerifyDiagnostic.ForcesAttachmentDownload.It;

        var ct = (reply.Header("content-type") ?? "").ToLowerInvariant();
        if (ct.Contains("application/octet-stream", StringComparison.Ordinal))
            return new ImageBedVerifyDiagnostic.WrongContentType(ct);
        return new ImageBedVerifyDiagnostic.Ok(publicUrlStr);
    }
}

// MARK: - Word (.docx) 打包器与 XSD 结构顺序校验器

public static class DocxExporter
{
    private const int MaxWidthEmu = 5_731_510;
    private const int MaxHeightEmu = 8_863_330;

    private static readonly string[] PPrOrder =
    [
        "w:pStyle", "w:keepNext", "w:keepLines", "w:pageBreakBefore", "w:framePr", "w:widowControl",
        "w:numPr", "w:suppressLineNumbers", "w:pBdr", "w:shd", "w:tabs", "w:suppressAutoHyphens",
        "w:kinsoku", "w:wordWrap", "w:overflowPunct", "w:topLinePunct", "w:autoSpaceDE", "w:autoSpaceDN",
        "w:bidi", "w:adjustRightInd", "w:snapToGrid", "w:spacing", "w:ind", "w:contextualSpacing",
        "w:mirrorIndents", "w:suppressOverlap", "w:jc", "w:textDirection", "w:textAlignment",
        "w:textboxTightWrap", "w:outlineLvl", "w:divId", "w:cnfStyle",
    ];

    private static readonly string[] TblPrOrder =
    [
        "w:tblStyle", "w:tblpPr", "w:tblOverlap", "w:bidiVisual", "w:tblStyleRowBandSize", "w:tblStyleColBandSize",
        "w:tblW", "w:jc", "w:tblCellSpacing", "w:tblInd", "w:tblBorders", "w:shd", "w:tblLayout",
        "w:tblCellMar", "w:tblLook", "w:tblCaption", "w:tblDescription",
    ];

    public static (byte[] Data, IReadOnlyList<string> Warnings) Export(
        string markdown,
        string title = "未命名",
        string author = "Markio",
        Func<string, byte[]?>? loadImageData = null)
    {
        var loader = loadImageData ?? (_ => null);
        var resolvedMedia = new Dictionary<string, (string Ext, byte[] Data, int Cx, int Cy)>(StringComparer.Ordinal);

        var draft = DocxXmlWriter.Write(
            markdown,
            title,
            author,
            imageSizer: target =>
            {
                if (resolvedMedia.TryGetValue(target, out var cached)) return (cached.Ext, cached.Cx, cached.Cy);
                if (loader(target) is not { Length: > 0 } raw) return null;
                var clean = ImportCrypto.StripJpegGpsExif(raw);
                var rawExt = ImportCrypto.SniffImageType(clean)?.Ext ?? "png";
                var ext = rawExt == "jpg" ? "jpeg" : rawExt;
                var (w, h) = ImageSize.Of(clean) ?? (600, 400);
                var rawCx = w * 9525.0;
                var rawCy = h * 9525.0;
                var scale = Math.Min(1.0, Math.Min(MaxWidthEmu / Math.Max(1.0, rawCx), MaxHeightEmu / Math.Max(1.0, rawCy)));
                var cx = Math.Max(9525, (int)(rawCx * scale));
                var cy = Math.Max(9525, (int)(rawCy * scale));
                resolvedMedia[target] = (ext, clean, cx, cy);
                return (ext, cx, cy);
            });

        var zipItems = new List<SafeZip.WriteItem>();
        foreach (var path in draft.XmlParts.Keys.Order(StringComparer.Ordinal))
            zipItems.Add(new SafeZip.WriteItem(path, Encoding.UTF8.GetBytes(draft.XmlParts[path]), Compress: true));
        foreach (var img in draft.Images)
            if (resolvedMedia.TryGetValue(img.TargetPath, out var media))
                zipItems.Add(new SafeZip.WriteItem($"word/media/{img.MediaFileName}", media.Data, Compress: false));

        return (SafeZip.Write(zipItems), draft.Warnings);
    }

    public static void ValidateStructure(byte[] zipData)
    {
        var entries = SafeZip.ReadEntries(zipData);
        var byPath = entries.ToDictionary(e => e.Path, e => e.Data, StringComparer.Ordinal);

        string[] baseRequired =
        [
            "[Content_Types].xml", "_rels/.rels", "docProps/core.xml",
            "word/document.xml", "word/_rels/document.xml.rels",
            "word/styles.xml", "word/numbering.xml", "word/settings.xml",
        ];
        foreach (var req in baseRequired)
            if (!byPath.ContainsKey(req))
                throw new ImportTrouble.Corrupted($"DOCX 缺少必需部件：{req}");

        var xmlSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };

        foreach (var (path, data) in byPath)
        {
            if (!path.EndsWith(".xml", StringComparison.Ordinal) && !path.EndsWith(".rels", StringComparison.Ordinal)) continue;
            ValidateDocxXmlPart(path, data, xmlSettings);
        }

        if (byPath.TryGetValue("word/_rels/document.xml.rels", out var relData))
        {
            var dom = MiniDom.Parse(Encoding.UTF8.GetString(relData));
            foreach (var rel in WebClipper.CollectAll(dom, el => el.Tag == "relationship"))
            {
                if (rel.Attrs.GetValueOrDefault("targetmode", "").Equals("external", StringComparison.OrdinalIgnoreCase)) continue;
                var target = rel.Attrs.GetValueOrDefault("target", "");
                if (target.Length > 0)
                {
                    var full = target.StartsWith('/') ? target[1..] : $"word/{target}";
                    if (!byPath.ContainsKey(full))
                        throw new ImportTrouble.Corrupted($"DOCX 关系引用了不存在的内部部件：{full}");
                }
            }
        }
    }

    private static void ValidateDocxXmlPart(string path, byte[] data, XmlReaderSettings settings)
    {
        var stack = new List<string>();
        var childSeqIndex = new List<int>();
        var seenNumInNumbering = false;
        var seenDocPrIds = new HashSet<int>();
        var tcHasParagraphStack = new List<bool>();
        var trCellCountStack = new List<int>();

        using var ms = new MemoryStream(data, writable: false);
        using var reader = XmlReader.Create(ms, settings);

        try
        {
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    var elementName = reader.Name;
                    var isEmpty = reader.IsEmptyElement;
                    var parent = stack.Count > 0 ? stack[^1] : null;

                    if (parent is not null)
                    {
                        if (parent == "w:pPr")
                        {
                            var pos = Array.IndexOf(PPrOrder, elementName);
                            if (pos >= 0)
                            {
                                var lastPos = childSeqIndex[^1];
                                if (pos < lastPos) throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:pPr 子元素顺序违反 XSD：{elementName}");
                                childSeqIndex[^1] = pos;
                            }
                        }
                        else if (parent == "w:tblPr")
                        {
                            var pos = Array.IndexOf(TblPrOrder, elementName);
                            if (pos >= 0)
                            {
                                var lastPos = childSeqIndex[^1];
                                if (pos < lastPos) throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:tblPr 子元素顺序违反 XSD：{elementName}");
                                childSeqIndex[^1] = pos;
                            }
                        }
                        else if (parent == "w:numbering")
                        {
                            if (elementName == "w:num") seenNumInNumbering = true;
                            else if (elementName == "w:abstractNum" && seenNumInNumbering)
                                throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:numbering 中 w:abstractNum 必须全部排在 w:num 之前");
                        }
                    }

                    if (elementName == "w:ilvl" && int.TryParse(reader.GetAttribute("w:val"), out var lv) && lv is < 0 or > 8)
                        throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:ilvl 超出 0..8 范围：{lv}");

                    if (elementName == "wp:docPr" && int.TryParse(reader.GetAttribute("id"), out var id))
                    {
                        if (id <= 0 || id > 2_147_483_646 || !seenDocPrIds.Add(id))
                            throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：wp:docPr id 非法或重复：{id}");
                    }

                    if (elementName is "m:oMath" or "m:oMathPara")
                    {
                        if (!stack.Contains("w:p"))
                            throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：{elementName} 必须位于 w:p 内部");
                        if (elementName == "m:oMath" && stack.Contains("m:oMath"))
                            throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：m:oMath 不能嵌套 m:oMath");
                    }

                    if (elementName == "w:tr") trCellCountStack.Add(0);
                    if (elementName == "w:tc")
                    {
                        if (trCellCountStack.Count > 0)
                        {
                            trCellCountStack[^1]++;
                            if (trCellCountStack[^1] > 63)
                                throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:tr 单元格超过 63 列上限");
                        }
                        tcHasParagraphStack.Add(false);
                    }
                    if (elementName == "w:p" && tcHasParagraphStack.Count > 0)
                        tcHasParagraphStack[^1] = true;

                    if (isEmpty)
                    {
                        if (elementName == "w:tc")
                        {
                            var hasP = tcHasParagraphStack[^1];
                            tcHasParagraphStack.RemoveAt(tcHasParagraphStack.Count - 1);
                            if (!hasP) throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:tc 单元格内缺少必需的 w:p");
                        }
                        if (elementName == "w:tr")
                        {
                            var count = trCellCountStack[^1];
                            trCellCountStack.RemoveAt(trCellCountStack.Count - 1);
                            if (count == 0) throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:tr 不能为空行");
                        }
                    }
                    else
                    {
                        stack.Add(elementName);
                        childSeqIndex.Add(-1);
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    var elementName = reader.Name;
                    if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                    if (childSeqIndex.Count > 0) childSeqIndex.RemoveAt(childSeqIndex.Count - 1);

                    if (elementName == "w:tc" && tcHasParagraphStack.Count > 0)
                    {
                        var hasP = tcHasParagraphStack[^1];
                        tcHasParagraphStack.RemoveAt(tcHasParagraphStack.Count - 1);
                        if (!hasP) throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:tc 单元格内缺少必需的 w:p");
                    }
                    if (elementName == "w:tr" && trCellCountStack.Count > 0)
                    {
                        var count = trCellCountStack[^1];
                        trCellCountStack.RemoveAt(trCellCountStack.Count - 1);
                        if (count == 0) throw new ImportTrouble.Corrupted($"DOCX XSD 结构校验失败（{path}）：w:tr 不能为空行");
                    }
                }
            }
        }
        catch (ImportTrouble) { throw; }
        catch (Exception ex) { throw new ImportTrouble.Corrupted($"DOCX XML 部件语法错误（{path}）：{ex.Message}"); }
    }
}

// MARK: - EPUB 3.3 电子书导出器与结构自检器（`mimetype` 首项 STORED 0-extra + OPF 3.0 + nav + NCX）

public sealed record EpubChapterInput(string Title, string Markdown, string SourcePath = "");

public static class EpubExporter
{
    public static byte[] Export(
        string title,
        IReadOnlyList<EpubChapterInput> chapters,
        string author = "Markio",
        string? identifierSeed = null,
        string modifiedIso = "2026-12-24T00:00:00Z",
        Func<string, byte[]?>? loadImageData = null)
    {
        var loader = loadImageData ?? (_ => null);
        var bookUid = DeterministicUuidUrn(identifierSeed ?? $"{title}|{author}");
        var effectiveChapters = chapters.Count == 0 ? [new EpubChapterInput(title, $"# {title}\n")] : chapters;

        var pathToChapterHref = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var idx = 0; idx < effectiveChapters.Count; idx++)
        {
            var ch = effectiveChapters[idx];
            if (ch.SourcePath.Length == 0) continue;
            var file = $"c{(idx + 1):D3}.xhtml";
            pathToChapterHref[ch.SourcePath] = file;
            var stem = StaticSiteExporter.StripExt(ch.SourcePath);
            pathToChapterHref[stem] = file;
            var slash = stem.LastIndexOf('/');
            pathToChapterHref[slash >= 0 ? stem[(slash + 1)..] : stem] = file;
        }

        var mediaItems = new List<(string Id, string Href, string Mime, byte[] Data)>();
        var imageMap = new Dictionary<string, string>(StringComparer.Ordinal);

        string? RegisterImage(string target)
        {
            if (imageMap.TryGetValue(target, out var existing)) return $"../{existing}";
            if (loader(target) is not { Length: > 0 } raw) return null;
            var clean = ImportCrypto.StripJpegGpsExif(raw);
            if (ImportCrypto.SniffImageType(clean) is not var (ext, mime)) return null;
            var idx = mediaItems.Count + 1;
            var href = $"img/p{idx}.{ext}";
            mediaItems.Add(($"img{idx}", href, mime, clean));
            imageMap[target] = href;
            return $"../{href}";
        }

        var renderedChapters = effectiveChapters.Select((input, idx) =>
        {
            var cid = $"c{idx + 1}";
            var fileName = $"c{(idx + 1):D3}.xhtml";
            var xhtml = EpubXhtmlWriter.WriteChapter(
                input.Markdown,
                input.Title,
                idx + 1,
                "../book.css",
                imageHrefResolver: RegisterImage,
                docHrefResolver: (targetPath, _) => targetPath.Length == 0 ? null : pathToChapterHref.GetValueOrDefault(targetPath));
            return (Id: cid, FileName: fileName, Chapter: xhtml);
        }).ToList();

        const string containerXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/package.opf" media-type="application/oebps-package+xml"/></rootfiles></container>
            """;

        const string bookCss = """
            body{line-height:1.7;margin:0;padding:0 4%}
            h1,h2,h3,h4,h5,h6{line-height:1.35;break-after:avoid}
            pre{white-space:pre-wrap;overflow-wrap:anywhere;padding:.7em;background:#f6f6f6;font-size:.85em}
            img,svg{max-width:100%}
            table{border-collapse:collapse;width:100%}
            td,th{border:1px solid #bfbfbf;padding:.3em .6em}
            blockquote{margin:1em 0;padding-left:1em;border-left:.2em solid #bfbfbf}
            """;

        var manifestSb = new StringBuilder();
        manifestSb.Append("<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>\n");
        manifestSb.Append("<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>\n");
        manifestSb.Append("<item id=\"css\" href=\"book.css\" media-type=\"text/css\"/>");
        foreach (var m in mediaItems)
            manifestSb.Append($"\n<item id=\"{m.Id}\" href=\"{m.Href}\" media-type=\"{m.Mime}\"/>");

        var spineSb = new StringBuilder();
        foreach (var ch in renderedChapters)
        {
            var props = new List<string>();
            if (ch.Chapter.HasMathML) props.Add("mathml");
            if (ch.Chapter.HasSvg) props.Add("svg");
            var propAttr = props.Count == 0 ? "" : $" properties=\"{string.Join(' ', props)}\"";
            manifestSb.Append($"\n<item id=\"{ch.Id}\" href=\"text/{ch.FileName}\" media-type=\"application/xhtml+xml\"{propAttr}/>");
            spineSb.Append($"<itemref idref=\"{ch.Id}\"/>");
        }

        var cleanModified = modifiedIso.Length == 20 && modifiedIso.EndsWith('Z') && modifiedIso.Contains('T')
            ? modifiedIso : "2026-12-24T00:00:00Z";
        var opfXml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="zh-Hans">
            <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:identifier id="uid">{PublishTreeWriter.HtmlEscape(bookUid)}</dc:identifier>
            <dc:title>{PublishTreeWriter.HtmlEscape(title)}</dc:title>
            <dc:language>zh-Hans</dc:language>
            <dc:creator>{PublishTreeWriter.HtmlEscape(author)}</dc:creator>
            <meta property="dcterms:modified">{cleanModified}</meta>
            </metadata>
            <manifest>
            {manifestSb}
            </manifest>
            <spine toc="ncx">{spineSb}</spine>
            </package>
            """;

        var navItems = new StringBuilder();
        var ncxPoints = new StringBuilder();
        var navSeq = 1;
        foreach (var ch in renderedChapters)
        {
            var label = ch.Chapter.Title.Length == 0 ? title : ch.Chapter.Title;
            var subHeadings = ch.Chapter.Headings.Where(h => h.Level == 2).ToList();
            if (subHeadings.Count == 0)
            {
                navItems.Append($"<li><a href=\"text/{ch.FileName}\">{PublishTreeWriter.HtmlEscape(label)}</a></li>");
                ncxPoints.Append($"<navPoint id=\"n{navSeq++}\"><navLabel><text>{PublishTreeWriter.HtmlEscape(label)}</text></navLabel><content src=\"text/{ch.FileName}\"/></navPoint>");
            }
            else
            {
                var pId = navSeq++;
                navItems.Append($"<li><a href=\"text/{ch.FileName}\">{PublishTreeWriter.HtmlEscape(label)}</a><ol>");
                ncxPoints.Append($"<navPoint id=\"n{pId}\"><navLabel><text>{PublishTreeWriter.HtmlEscape(label)}</text></navLabel><content src=\"text/{ch.FileName}\"/>");
                foreach (var sub in subHeadings)
                {
                    navItems.Append($"<li><a href=\"text/{ch.FileName}#{sub.Id}\">{PublishTreeWriter.HtmlEscape(sub.Title)}</a></li>");
                    ncxPoints.Append($"<navPoint id=\"n{navSeq++}\"><navLabel><text>{PublishTreeWriter.HtmlEscape(sub.Title)}</text></navLabel><content src=\"text/{ch.FileName}#{sub.Id}\"/></navPoint>");
                }
                navItems.Append("</ol></li>");
                ncxPoints.Append("</navPoint>");
            }
        }

        var navXhtml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" lang="zh-Hans" xml:lang="zh-Hans"><head><meta charset="UTF-8"/><title>目录</title></head><body>
            <nav epub:type="toc"><h1>目录</h1><ol>{navItems}</ol></nav>
            </body></html>
            """;

        var tocNcx = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1" xml:lang="zh-Hans"><head><meta name="dtb:uid" content="{PublishTreeWriter.HtmlEscape(bookUid)}"/></head><docTitle><text>{PublishTreeWriter.HtmlEscape(title)}</text></docTitle><navMap>{ncxPoints}</navMap></ncx>
            """;

        var zipItems = new List<SafeZip.WriteItem>
        {
            new("mimetype", "application/epub+zip"u8.ToArray(), Compress: false),
            new("META-INF/container.xml", Encoding.UTF8.GetBytes(containerXml), Compress: true),
            new("OEBPS/package.opf", Encoding.UTF8.GetBytes(opfXml), Compress: true),
            new("OEBPS/nav.xhtml", Encoding.UTF8.GetBytes(navXhtml), Compress: true),
            new("OEBPS/toc.ncx", Encoding.UTF8.GetBytes(tocNcx), Compress: true),
            new("OEBPS/book.css", Encoding.UTF8.GetBytes(bookCss), Compress: true),
        };
        foreach (var ch in renderedChapters)
            zipItems.Add(new SafeZip.WriteItem($"OEBPS/text/{ch.FileName}", Encoding.UTF8.GetBytes(ch.Chapter.Xhtml), Compress: true));
        foreach (var m in mediaItems)
            zipItems.Add(new SafeZip.WriteItem($"OEBPS/{m.Href}", m.Data, Compress: false));

        return SafeZip.Write(zipItems);
    }

    private static string DeterministicUuidUrn(string seed)
    {
        var hex = Digest.Hex(seed);
        if (hex.Length < 32) return "urn:uuid:5a0c6f0e-3a55-4b7c-9d3c-2f1f6f0b7a11";
        var chars = hex[..32].ToCharArray();
        chars[12] = '5';
        chars[16] = '9';
        var s = new string(chars);
        return $"urn:uuid:{s[..8]}-{s[8..12]}-{s[12..16]}-{s[16..20]}-{s[20..32]}";
    }
}

public static class EpubValidator
{
    public static void Validate(byte[] zipData)
    {
        if (zipData.Length < 58 || zipData[0] != 0x50 || zipData[1] != 0x4B || zipData[2] != 0x03 || zipData[3] != 0x04)
            throw new ImportTrouble.Corrupted("EPUB 不是合法的 ZIP 文件");

        var method = zipData[8] | (zipData[9] << 8);
        var nameLen = zipData[26] | (zipData[27] << 8);
        var extraLen = zipData[28] | (zipData[29] << 8);

        if (nameLen != 8 || Encoding.UTF8.GetString(zipData, 30, 8) != "mimetype")
            throw new ImportTrouble.Corrupted("EPUB PKG_006：第一个条目必须是 mimetype");
        if (method != 0)
            throw new ImportTrouble.Corrupted("EPUB PKG_007：mimetype 必须为 STORED 未压缩");
        if (extraLen != 0)
            throw new ImportTrouble.Corrupted("EPUB PKG_005：mimetype 本地头不能含 extra 字段");
        if (Encoding.UTF8.GetString(zipData, 38, 20) != "application/epub+zip")
            throw new ImportTrouble.Corrupted("EPUB PKG_007：mimetype 内容不符");

        var entries = SafeZip.ReadEntries(zipData);
        var byPath = entries.ToDictionary(e => e.Path, e => e.Data, StringComparer.Ordinal);

        var xmlSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };

        foreach (var (path, data) in byPath)
        {
            if (!path.EndsWith(".xml", StringComparison.Ordinal) && !path.EndsWith(".opf", StringComparison.Ordinal) &&
                !path.EndsWith(".xhtml", StringComparison.Ordinal) && !path.EndsWith(".ncx", StringComparison.Ordinal))
                continue;
            var text = Encoding.UTF8.GetString(data);
            if (text.Contains("<!ENTITY", StringComparison.OrdinalIgnoreCase))
                throw new ImportTrouble.Corrupted($"EPUB 安全拒绝含实体声明的 XML（{path}）");
            var xmlForReader = Regex.Replace(text, @"<!DOCTYPE\s+html\s*>", "", RegexOptions.IgnoreCase);
            try
            {
                using var sr = new StringReader(xmlForReader);
                using var reader = XmlReader.Create(sr, xmlSettings);
                while (reader.Read()) { }
            }
            catch (Exception ex)
            {
                throw new ImportTrouble.Corrupted($"EPUB RSC_005：XML/XHTML 语法错误（{path}）：{ex.Message}");
            }
        }

        if (!byPath.TryGetValue("OEBPS/package.opf", out var opfData))
            throw new ImportTrouble.Corrupted("EPUB 缺少 OEBPS/package.opf");
        var opfDom = MiniDom.Parse(Encoding.UTF8.GetString(opfData));

        var dcId = WebClipper.FindFirst(opfDom, el => el.Tag is "dc:identifier" or "identifier") is { } idEl
            ? WebClipper.DomText(idEl).Trim() : "";
        if (dcId.Length == 0) throw new ImportTrouble.Corrupted("EPUB 缺少 dc:identifier");

        var manifestPaths = new HashSet<string>(StringComparer.Ordinal);
        var idToHref = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in WebClipper.CollectAll(opfDom, el => el.Tag == "item"))
        {
            if (!item.Attrs.TryGetValue("id", out var id) || !item.Attrs.TryGetValue("href", out var href)) continue;
            var fullPath = $"OEBPS/{href}";
            if (!byPath.TryGetValue(fullPath, out var itemData))
                throw new ImportTrouble.Corrupted($"EPUB RSC_007：清单引用的文件不存在（{fullPath}）");
            manifestPaths.Add(fullPath);
            idToHref[id] = fullPath;

            if (fullPath.EndsWith(".xhtml", StringComparison.Ordinal) && href != "nav.xhtml")
            {
                var text = Encoding.UTF8.GetString(itemData);
                var props = item.Attrs.GetValueOrDefault("properties", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                var actualHasMath = text.Contains("<math ", StringComparison.Ordinal) || text.Contains("<math>", StringComparison.Ordinal);
                var actualHasSvg = text.Contains("<svg ", StringComparison.Ordinal) || text.Contains("<svg>", StringComparison.Ordinal);
                if (actualHasMath != props.Contains("mathml"))
                    throw new ImportTrouble.Corrupted($"EPUB OPF_014/015：mathml 属性声明与正文不一致（{fullPath}）");
                if (actualHasSvg != props.Contains("svg"))
                    throw new ImportTrouble.Corrupted($"EPUB OPF_014/015：svg 属性声明与正文不一致（{fullPath}）");
            }
        }

        foreach (var path in byPath.Keys)
        {
            if (path != "mimetype" && !path.StartsWith("META-INF/", StringComparison.Ordinal) && path != "OEBPS/package.opf")
            {
                if (!manifestPaths.Contains(path))
                    throw new ImportTrouble.Corrupted($"EPUB RSC_008：包内存在未列入清单的文件（{path}）");
            }
        }

        if (byPath.TryGetValue("OEBPS/toc.ncx", out var ncxData))
        {
            var ncxDom = MiniDom.Parse(Encoding.UTF8.GetString(ncxData));
            var uidMeta = WebClipper.FindFirst(ncxDom, el => el.Tag == "meta" && el.Attrs.GetValueOrDefault("name") == "dtb:uid");
            if (uidMeta?.Attrs.GetValueOrDefault("content") != dcId)
                throw new ImportTrouble.Corrupted("EPUB NCX dtb:uid 与 OPF dc:identifier 不一致");
        }

        if (!byPath.TryGetValue("OEBPS/nav.xhtml", out var navData))
            throw new ImportTrouble.Corrupted("EPUB 缺少 OEBPS/nav.xhtml");
        var navDom = MiniDom.Parse(Encoding.UTF8.GetString(navData));
        var tocNavs = WebClipper.CollectAll(navDom, el => el.Tag == "nav" && el.Attrs.GetValueOrDefault("epub:type") == "toc");
        if (tocNavs.Count != 1)
            throw new ImportTrouble.Corrupted("EPUB nav.xhtml 必须恰好含一个 epub:type=\"toc\"");

        var spineOrder = WebClipper.CollectAll(opfDom, el => el.Tag == "itemref")
            .Select(el => el.Attrs.TryGetValue("idref", out var ir) && idToHref.TryGetValue(ir, out var h) ? h : null)
            .Where(h => h is not null)
            .ToList();

        var lastSpineIndex = -1;
        foreach (var a in WebClipper.CollectAll(tocNavs[0], el => el.Tag == "a"))
        {
            var href = a.Attrs.GetValueOrDefault("href", "");
            if (href.Length == 0) continue;
            if (href.Contains("://", StringComparison.Ordinal))
                throw new ImportTrouble.Corrupted($"EPUB NAV_010：目录内不能包含外链（{href}）");
            var parts = href.Split('#', 2);
            var targetFile = $"OEBPS/{parts[0]}";
            if (!byPath.TryGetValue(targetFile, out var targetData))
                throw new ImportTrouble.Corrupted($"EPUB RSC_007：目录目标不存在（{targetFile}）");
            var sIdx = spineOrder.IndexOf(targetFile);
            if (sIdx >= 0)
            {
                if (sIdx < lastSpineIndex)
                    throw new ImportTrouble.Corrupted("EPUB NAV_011：目录顺序与 spine 不一致");
                lastSpineIndex = sIdx;
            }
            if (parts.Length == 2)
            {
                var anchor = parts[1];
                if (!Encoding.UTF8.GetString(targetData).Contains($"id=\"{anchor}\"", StringComparison.Ordinal))
                    throw new ImportTrouble.Corrupted($"EPUB RSC_012：目录指向的锚点不存在（{href}）");
            }
        }
    }
}

// MARK: - PDF 末尾增量补丁器（追加大纲 `/Outlines`、`/Lang (zh-CN)` 与康熙/CJK 部首字 → 统一汉字 `/ToUnicode`）

public sealed record PdfOutlineHeading(int Level, string Title, int PageIndex, double YPoints = 780.0);

public static class PdfTailPatcher
{
    public static readonly IReadOnlyDictionary<int, int> RadicalToIdeograph = BuildRadicalMap();

    private static Dictionary<int, int> BuildRadicalMap()
    {
        int[] kangxi214 =
        [
            0x4E00, 0x4E28, 0x4E36, 0x4E3F, 0x4E59, 0x4E85, 0x4E8C, 0x4EA0, 0x4EBA, 0x513F,
            0x5165, 0x516B, 0x5182, 0x5196, 0x51AB, 0x51E0, 0x51F5, 0x5200, 0x529B, 0x52F9,
            0x5315, 0x531A, 0x5338, 0x5341, 0x535C, 0x5369, 0x5382, 0x53B6, 0x53C8, 0x53E3,
            0x56D7, 0x571F, 0x58EB, 0x5902, 0x590A, 0x5915, 0x5927, 0x5973, 0x5B50, 0x5B80,
            0x5BF8, 0x5C0F, 0x5C22, 0x5C38, 0x5C6E, 0x5C71, 0x5DDB, 0x5DE5, 0x5DF1, 0x5DFE,
            0x5E72, 0x5E7A, 0x5E7F, 0x5EF4, 0x5EFE, 0x5F0B, 0x5F13, 0x5F50, 0x5F61, 0x5F73,
            0x5FC3, 0x6208, 0x6236, 0x624B, 0x652F, 0x6534, 0x6587, 0x6597, 0x65A4, 0x65B9,
            0x65E0, 0x65E5, 0x66F0, 0x6708, 0x6728, 0x6B20, 0x6B62, 0x6B79, 0x6BB3, 0x6BCB,
            0x6BD4, 0x6BDB, 0x6C0F, 0x6C14, 0x6C34, 0x706B, 0x722A, 0x7236, 0x723B, 0x723F,
            0x7247, 0x7259, 0x725B, 0x72AC, 0x7384, 0x7389, 0x74DC, 0x74E6, 0x7518, 0x751F,
            0x7528, 0x7530, 0x758B, 0x7592, 0x7676, 0x767D, 0x76AE, 0x76BF, 0x76EE, 0x77DB,
            0x77E2, 0x77F3, 0x793A, 0x79B8, 0x79BE, 0x7A74, 0x7ACB, 0x7AF9, 0x7C73, 0x7CF8,
            0x7F36, 0x7F51, 0x7F8A, 0x7FBD, 0x8001, 0x800C, 0x8012, 0x8033, 0x807F, 0x8089,
            0x81E3, 0x81EA, 0x81F3, 0x81FC, 0x820C, 0x821B, 0x821F, 0x826E, 0x8272, 0x8278,
            0x864D, 0x866B, 0x8840, 0x884C, 0x8863, 0x897E, 0x898B, 0x89D2, 0x8A00, 0x8C37,
            0x8C46, 0x8C55, 0x8C78, 0x8C9D, 0x8D64, 0x8D70, 0x8DB3, 0x8EAB, 0x8ECA, 0x8F9B,
            0x8FB0, 0x8FB5, 0x9091, 0x9149, 0x91C6, 0x91CC, 0x91D1, 0x9577, 0x9580, 0x961C,
            0x96B6, 0x96B9, 0x96E8, 0x9751, 0x975E, 0x9762, 0x9769, 0x97CB, 0x97ED, 0x97F3,
            0x9801, 0x98A8, 0x98DB, 0x98DF, 0x9996, 0x9999, 0x99AC, 0x9AA8, 0x9AD8, 0x9ADF,
            0x9B25, 0x9B2F, 0x9B32, 0x9B3C, 0x9B5A, 0x9CE5, 0x9E75, 0x9E7F, 0x9EA5, 0x9EBB,
            0x9EC3, 0x9ECD, 0x9ED1, 0x9EF9, 0x9EFD, 0x9F0E, 0x9F13, 0x9F20, 0x9F3B, 0x9F4A,
            0x9F52, 0x9F8D, 0x9F9C, 0x9FA0,
        ];
        var map = new Dictionary<int, int>(260);
        for (var i = 0; i < kangxi214.Length; i++) map[0x2F00 + i] = kangxi214[i];

        (int, int)[] supplement =
        [
            (0x2E81, 0x5382), (0x2E84, 0x4E59), (0x2E85, 0x4EBB), (0x2E88, 0x5200), (0x2E89, 0x5202),
            (0x2E8E, 0x5140), (0x2E95, 0x5F50), (0x2E96, 0x5FC4), (0x2E97, 0x624C), (0x2E99, 0x6535),
            (0x2EA1, 0x6C35), (0x2EA3, 0x706C), (0x2EA8, 0x72AD), (0x2EAA, 0x758B), (0x2EAD, 0x793B),
            (0x2EAF, 0x7CF9), (0x2EB9, 0x8002), (0x2EBC, 0x6708), (0x2EBE, 0x8279), (0x2EC2, 0x8864),
            (0x2EC5, 0x89C1), (0x2ECA, 0x8DB3), (0x2ECB, 0x8F66), (0x2ECC, 0x8FB6), (0x2ED6, 0x9485),
            (0x2ED7, 0x957F), (0x2ED8, 0x95E8), (0x2EDB, 0x98CE), (0x2EDC, 0x98DE), (0x2EDE, 0x9963),
            (0x2EE0, 0x9A6C), (0x2EE5, 0x9C7C), (0x2EE6, 0x9E1F), (0x2EE8, 0x9EA6), (0x2EE9, 0x9EC4),
            (0x2EEB, 0x9F50), (0x2EED, 0x9F7F), (0x2EEE, 0x9F99), (0x2EEF, 0x9F9F),
        ];
        foreach (var (k, v) in supplement) map[k] = v;
        return map;
    }

    public static byte[] Patch(
        byte[] pdfData,
        string? title = null,
        IReadOnlyList<PdfOutlineHeading>? headings = null)
    {
        var latin = Encoding.Latin1.GetString(pdfData);
        if (latin.Contains("/Encrypt", StringComparison.Ordinal)) return pdfData;
        var startXrefPos = latin.LastIndexOf("startxref", StringComparison.Ordinal);
        if (startXrefPos < 0) return pdfData;

        var afterStart = latin[(startXrefPos + "startxref".Length)..].TrimStart(' ', '\r', '\n');
        var digits = string.Concat(afterStart.TakeWhile(char.IsAsciiDigit));
        if (!int.TryParse(digits, out var oldStartXref) || oldStartXref <= 0 || oldStartXref >= pdfData.Length) return pdfData;

        var xrefTail = latin[oldStartXref..];
        if (!xrefTail.StartsWith("xref", StringComparison.Ordinal)) return pdfData;
        var trailerIdx = xrefTail.IndexOf("trailer", StringComparison.Ordinal);
        if (trailerIdx < 0) return pdfData;

        var trailerStr = xrefTail[(trailerIdx + "trailer".Length)..];
        if (ExtractRefObjectId(trailerStr, "/Root") is not { } rootObjId ||
            ExtractRefObjectId(trailerStr, "/Size") is not { } oldSize)
            return pdfData;

        var objOffsets = ParseClassicXref(xrefTail[..trailerIdx]);
        if (!objOffsets.TryGetValue(rootObjId, out var rootOffset) ||
            ReadObjectDict(latin, rootOffset, rootObjId) is not { } rootDictBody)
            return pdfData;

        var updatedObjects = new List<(int Id, byte[] Bytes)>();
        foreach (var (objId, offset) in objOffsets.OrderBy(kv => kv.Key))
        {
            if (TryPatchToUnicodeObject(pdfData, objId, offset) is { } patchedObj)
                updatedObjects.Add((objId, patchedObj));
        }

        var nextObjId = oldSize;
        int? outlinesRootId = null;
        if (headings is { Count: > 0 })
        {
            var pageObjIds = CollectPageObjectIds(latin, objOffsets);
            var rootId = nextObjId++;
            outlinesRootId = rootId;
            var itemIds = headings.Select(_ => nextObjId++).ToArray();
            for (var idx = 0; idx < headings.Count; idx++)
            {
                var h = headings[idx];
                var myId = itemIds[idx];
                var prevPart = idx > 0 ? $" /Prev {itemIds[idx - 1]} 0 R" : "";
                var nextPart = idx + 1 < itemIds.Length ? $" /Next {itemIds[idx + 1]} 0 R" : "";
                var titleHex = Utf16BeHex(h.Title);
                var destPart = pageObjIds.Count > 0
                    ? $" /Dest [{pageObjIds[Math.Clamp(h.PageIndex - 1, 0, pageObjIds.Count - 1)]} 0 R /XYZ 0 {(int)h.YPoints} 0]"
                    : "";
                var objStr = $"{myId} 0 obj\n<< /Title <{titleHex}> /Parent {rootId} 0 R{prevPart}{nextPart}{destPart} >>\nendobj\n";
                updatedObjects.Add((myId, Encoding.UTF8.GetBytes(objStr)));
            }
            var rootOutlineStr = $"{rootId} 0 obj\n<< /Type /Outlines /First {itemIds[0]} 0 R /Last {itemIds[^1]} 0 R /Count {itemIds.Length} >>\nendobj\n";
            updatedObjects.Add((rootId, Encoding.UTF8.GetBytes(rootOutlineStr)));
        }

        var infoObjId = ExtractRefObjectId(trailerStr, "/Info");
        if (!string.IsNullOrEmpty(title))
        {
            var iid = nextObjId++;
            infoObjId = iid;
            var infoStr = $"{iid} 0 obj\n<< /Title <{Utf16BeHex(title)}> /Producer (Markio) >>\nendobj\n";
            updatedObjects.Add((iid, Encoding.UTF8.GetBytes(infoStr)));
        }

        var patchedRootDict = rootDictBody;
        if (!patchedRootDict.Contains("/Lang", StringComparison.Ordinal))
            patchedRootDict += " /Lang (zh-CN)";
        if (outlinesRootId is { } orId)
        {
            patchedRootDict = StripDictKey(patchedRootDict, "/Outlines");
            patchedRootDict += $" /Outlines {orId} 0 R /PageMode /UseOutlines";
        }
        if (updatedObjects.Count == 0 && patchedRootDict == rootDictBody) return pdfData;

        updatedObjects.Add((rootObjId, Encoding.UTF8.GetBytes($"{rootObjId} 0 obj\n<<{patchedRootDict}>>\nendobj\n")));
        updatedObjects.Sort((a, b) => a.Id.CompareTo(b.Id));

        using var outMs = new MemoryStream(pdfData.Length + 4096);
        outMs.Write(pdfData);
        if (pdfData.Length == 0 || pdfData[^1] != 0x0A) outMs.WriteByte(0x0A);

        var newOffsets = new List<(int Id, int Offset)>();
        foreach (var (id, bytes) in updatedObjects)
        {
            newOffsets.Add((id, (int)outMs.Position));
            outMs.Write(bytes);
        }

        var newXrefOffset = (int)outMs.Position;
        var xrefSb = new StringBuilder("xref\n0 1\n0000000000 65535 f \n");
        var i = 0;
        while (i < newOffsets.Count)
        {
            var runEnd = i + 1;
            while (runEnd < newOffsets.Count && newOffsets[runEnd].Id == newOffsets[runEnd - 1].Id + 1) runEnd++;
            xrefSb.Append($"{newOffsets[i].Id} {runEnd - i}\n");
            for (var j = i; j < runEnd; j++)
                xrefSb.Append($"{newOffsets[j].Offset:D10} 00000 n \n");
            i = runEnd;
        }

        var trailerSb = new StringBuilder($"trailer\n<< /Size {nextObjId} /Root {rootObjId} 0 R");
        if (infoObjId is { } infId) trailerSb.Append($" /Info {infId} 0 R");
        trailerSb.Append($" /Prev {oldStartXref} >>\nstartxref\n{newXrefOffset}\n%%EOF\n");
        outMs.Write(Encoding.UTF8.GetBytes(xrefSb.ToString() + trailerSb));
        return outMs.ToArray();
    }

    public static (string Patched, bool Changed) RewriteToUnicodeCMap(string cmap)
    {
        var changed = false;
        var lines = cmap.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.EndsWith("beginbfchar", StringComparison.Ordinal))
            {
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("endbfchar", StringComparison.Ordinal))
                {
                    var tokens = ExtractHexBrackets(lines[i]);
                    if (tokens.Count == 2 &&
                        int.TryParse(tokens[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var dstVal) &&
                        RadicalToIdeograph.TryGetValue(dstVal, out var mapped))
                    {
                        lines[i] = $"<{tokens[0]}> <{mapped:X4}>";
                        changed = true;
                    }
                    i++;
                }
            }
            else if (trimmed.EndsWith("beginbfrange", StringComparison.Ordinal))
            {
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("endbfrange", StringComparison.Ordinal))
                {
                    var tokens = ExtractHexBrackets(lines[i]);
                    if (tokens.Count == 3 && !lines[i].Contains('[') &&
                        int.TryParse(tokens[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lo) &&
                        int.TryParse(tokens[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hi) &&
                        int.TryParse(tokens[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var startDst) &&
                        hi >= lo && hi - lo <= 512)
                    {
                        var hit = false;
                        var arr = new List<string>(hi - lo + 1);
                        for (var step = 0; step <= hi - lo; step++)
                        {
                            var code = startDst + step;
                            if (RadicalToIdeograph.TryGetValue(code, out var mapped))
                            {
                                arr.Add($"<{mapped:X4}>");
                                hit = true;
                            }
                            else arr.Add($"<{code:X4}>");
                        }
                        if (hit)
                        {
                            lines[i] = $"<{tokens[0]}> <{tokens[1]}> [{string.Join(' ', arr)}]";
                            changed = true;
                        }
                    }
                    i++;
                }
            }
            i++;
        }
        return (string.Join('\n', lines), changed);
    }

    private static byte[]? TryPatchToUnicodeObject(byte[] pdfData, int objId, int offset)
    {
        if (offset < 0 || offset >= pdfData.Length) return null;
        var slice = Encoding.Latin1.GetString(pdfData, offset, Math.Min(4096, pdfData.Length - offset));
        if (!slice.StartsWith($"{objId} 0 obj", StringComparison.Ordinal)) return null;
        var streamPos = slice.IndexOf("stream", StringComparison.Ordinal);
        if (streamPos < 0) return null;
        var headerPart = slice[..streamPos];
        var dataStart = offset + streamPos + "stream".Length;
        if (dataStart < pdfData.Length && pdfData[dataStart] == 0x0D) dataStart++;
        if (dataStart < pdfData.Length && pdfData[dataStart] == 0x0A) dataStart++;
        if (ExtractRefObjectId(headerPart, "/Length") is not { } len || len <= 0 || dataStart + len > pdfData.Length)
            return null;

        var rawStream = pdfData.AsSpan(dataStart, len).ToArray();
        var isFlate = headerPart.Contains("/FlateDecode", StringComparison.Ordinal);
        var decodedBytes = isFlate ? ZlibDecompress(rawStream) : rawStream;
        if (decodedBytes is null) return null;

        var cmapStr = Encoding.Latin1.GetString(decodedBytes);
        if (!cmapStr.Contains("/CIDInit", StringComparison.Ordinal) ||
            (!cmapStr.Contains("beginbfchar", StringComparison.Ordinal) && !cmapStr.Contains("beginbfrange", StringComparison.Ordinal)))
            return null;

        var (patchedStr, changed) = RewriteToUnicodeCMap(cmapStr);
        if (!changed) return null;

        var newStreamData = isFlate ? ZlibCompress(Encoding.UTF8.GetBytes(patchedStr)) : Encoding.UTF8.GetBytes(patchedStr);
        var filterDict = isFlate ? "/Filter /FlateDecode " : "";
        using var outMs = new MemoryStream();
        outMs.Write(Encoding.UTF8.GetBytes($"{objId} 0 obj\n<< {filterDict}/Length {newStreamData.Length} >>\nstream\n"));
        outMs.Write(newStreamData);
        outMs.Write("\nendstream\nendobj\n"u8);
        return outMs.ToArray();
    }

    internal static byte[]? ZlibDecompress(byte[] data)
    {
        if (data.Length == 0) return [];
        try
        {
            using var src = new MemoryStream(data, writable: false);
            using var zs = new ZLibStream(src, CompressionMode.Decompress);
            using var dst = new MemoryStream();
            zs.CopyTo(dst);
            return dst.ToArray();
        }
        catch { return null; }
    }

    internal static byte[] ZlibCompress(byte[] data)
    {
        using var dst = new MemoryStream();
        using (var zs = new ZLibStream(dst, CompressionLevel.Optimal, leaveOpen: true))
        {
            zs.Write(data, 0, data.Length);
        }
        return dst.ToArray();
    }

    private static List<string> ExtractHexBrackets(string line)
    {
        var res = new List<string>();
        var cur = 0;
        while (cur < line.Length)
        {
            var lt = line.IndexOf('<', cur);
            if (lt < 0) break;
            var gt = line.IndexOf('>', lt + 1);
            if (gt < 0) break;
            var inner = line[(lt + 1)..gt].Trim();
            if (inner.Length > 0 && inner.All(Uri.IsHexDigit)) res.Add(inner);
            cur = gt + 1;
        }
        return res;
    }

    private static Dictionary<int, int> ParseClassicXref(string text)
    {
        var map = new Dictionary<int, int>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var parts = lines[i].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], out var firstId) && int.TryParse(parts[1], out var count))
            {
                for (var step = 0; step < count && i + 1 + step < lines.Length; step++)
                {
                    var fields = lines[i + 1 + step].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length >= 3 && fields[2] == "n" && int.TryParse(fields[0], out var off))
                        map[firstId + step] = off;
                }
                i += count + 1;
                continue;
            }
            i++;
        }
        return map;
    }

    private static List<int> CollectPageObjectIds(string latin, Dictionary<int, int> objOffsets)
    {
        var pages = new List<int>();
        foreach (var (id, off) in objOffsets.OrderBy(kv => kv.Key))
        {
            if (ReadObjectDict(latin, off, id) is { } dict &&
                dict.Contains("/Type /Page", StringComparison.Ordinal) &&
                !dict.Contains("/Type /Pages", StringComparison.Ordinal))
                pages.Add(id);
        }
        return pages;
    }

    private static string? ReadObjectDict(string latin, int offset, int expectedId)
    {
        if (offset < 0 || offset >= latin.Length) return null;
        var sub = latin.Substring(offset, Math.Min(4096, latin.Length - offset));
        if (!sub.StartsWith($"{expectedId} 0 obj", StringComparison.Ordinal)) return null;
        var open = sub.IndexOf("<<", StringComparison.Ordinal);
        var endObj = sub.IndexOf("endobj", StringComparison.Ordinal);
        if (open < 0 || endObj < open) return null;
        var between = sub[(open + 2)..endObj];
        var close = between.LastIndexOf(">>", StringComparison.Ordinal);
        return close >= 0 ? between[..close] : null;
    }

    private static string StripDictKey(string dict, string key)
    {
        var idx = dict.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return dict;
        var tail = dict[(idx + key.Length)..].TrimStart(' ');
        var k = 0;
        while (k < tail.Length && (char.IsAsciiDigit(tail[k]) || tail[k] is ' ' or 'R')) k++;
        return dict[..idx] + tail[k..];
    }

    private static int? ExtractRefObjectId(string text, string key)
    {
        var idx = text.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return null;
        var rest = text[(idx + key.Length)..].TrimStart(' ', '\n', '\r');
        var digits = string.Concat(rest.TakeWhile(char.IsAsciiDigit));
        return int.TryParse(digits, out var id) ? id : null;
    }

    private static string Utf16BeHex(string text)
    {
        var sb = new StringBuilder("FEFF");
        foreach (var ch in text) sb.Append($"{(int)ch:X4}");
        return sb.ToString();
    }
}

// MARK: - 文件夹转静态网站导出器（公开清单预检、大小写/NFC 重名消解、逐段编码链接、离线中文二元分词搜索、原子替换）

public sealed record StaticSitePreflight(
    IReadOnlyList<string> ExportedPaths,
    IReadOnlyList<string> SkippedPrivateOrDraft,
    IReadOnlyList<string> ClippedCopyrightPaths,
    IReadOnlyList<string> ReferencedAttachments,
    IReadOnlyList<string> UnreferencedAttachments,
    IReadOnlyList<(string Source, string HtmlPath)> CollisionRenames,
    int TotalBytes,
    IReadOnlyList<(string Path, int Bytes)> LargestFive);

public static class StaticSiteExporter
{
    public static bool ShouldSkipNote(string relativePath, string markdown)
    {
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s.StartsWith('.') || s is "回收站" or "模板" ||
                              s.Equals("templates", StringComparison.OrdinalIgnoreCase) ||
                              s.Equals(".trash", StringComparison.OrdinalIgnoreCase)))
            return true;

        var fm = Analysis.Analyze(markdown).Front;
        if (fm is not null &&
            (fm["private"] is FrontValue.Bool(true) || fm["draft"] is FrontValue.Bool(true) || fm["publish"] is FrontValue.Bool(false)))
            return true;

        return false;
    }

    public static StaticSitePreflight Preflight(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyDictionary<string, byte[]>? attachments = null)
    {
        var attMap = attachments ?? new Dictionary<string, byte[]>();
        var plan = BuildSitePlan(files, attMap);
        var sized = new List<(string Path, int Bytes)>();
        foreach (var p in plan.ExportedPaths)
            sized.Add((p, Encoding.UTF8.GetByteCount(files.GetValueOrDefault(p, ""))));
        foreach (var a in plan.ReferencedAttachments)
            sized.Add((a, attMap.TryGetValue(a, out var b) ? b.Length : 0));

        var total = sized.Sum(s => s.Bytes);
        var top5 = sized.OrderByDescending(s => s.Bytes).Take(5).ToList();
        return new StaticSitePreflight(
            plan.ExportedPaths,
            plan.Skipped,
            plan.ClippedPaths,
            plan.ReferencedAttachments,
            plan.UnreferencedAttachments,
            plan.Collisions,
            total,
            top5);
    }

    public static Dictionary<string, byte[]> BuildFiles(
        IReadOnlyDictionary<string, string> files,
        string siteTitle,
        string siteUrl = "",
        string author = "Markio",
        IReadOnlyDictionary<string, byte[]>? attachments = null)
    {
        var attMap = attachments ?? new Dictionary<string, byte[]>();
        var plan = BuildSitePlan(files, attMap);
        var outMap = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [".nojekyll"] = [],
            ["style.css"] = Encoding.UTF8.GetBytes(SiteCss),
            ["search.js"] = Encoding.UTF8.GetBytes(OfflineSearchJs),
        };

        var cleanSiteUrl = siteUrl.Trim().TrimEnd('/');
        var searchEntries = new JsonArray();
        var feedEntries = new List<(string Title, string HtmlPath, string Updated, string Excerpt)>();

        foreach (var srcPath in plan.ExportedPaths)
        {
            if (!files.TryGetValue(srcPath, out var md) || !plan.SourceToHtmlPath.TryGetValue(srcPath, out var htmlPath)) continue;
            var analysis = Analysis.Analyze(md);
            var fileName = srcPath.Contains('/') ? srcPath[(srcPath.LastIndexOf('/') + 1)..] : srcPath;
            var pageTitle = analysis.Title ?? StripExt(fileName);
            var depth = htmlPath.Count(c => c == '/');
            var rootPrefix = depth > 0 ? string.Concat(Enumerable.Repeat("../", depth)) : "";

            var (articleHtml, _) = StaticSiteHtmlWriter.RenderArticleBody(
                md,
                resolveDocHref: (target, anchor) =>
                    ResolveNoteTarget(target, srcPath, plan.LookupToHtmlPath) is { } dstHtml
                        ? StaticSiteHtmlWriter.RelativeEncodedHref(htmlPath, dstHtml, anchor)
                        : null,
                resolveAssetHref: assetTarget =>
                    ResolveAssetTarget(assetTarget, srcPath, attMap) is { } dstAsset
                        ? StaticSiteHtmlWriter.RelativeEncodedHref(htmlPath, dstAsset)
                        : null);

            var feedLinkTag = cleanSiteUrl.Length == 0 ? "" : $"<link rel=\"alternate\" type=\"application/atom+xml\" href=\"{rootPrefix}feed.xml\">";
            var fullHtml = $"<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>{PublishTreeWriter.HtmlEscape(pageTitle)} - {PublishTreeWriter.HtmlEscape(siteTitle)}</title><link rel=\"stylesheet\" href=\"{rootPrefix}style.css\">{feedLinkTag}</head><body data-root=\"{rootPrefix}\"><header class=\"site-head\"><a class=\"site-brand\" href=\"{rootPrefix}index.html\">{PublishTreeWriter.HtmlEscape(siteTitle)}</a><input id=\"site-search-input\" type=\"search\" placeholder=\"搜索笔记…\"><div id=\"site-search-results\"></div></header><main><article>{articleHtml}</article></main><script src=\"{rootPrefix}search-data.js\" defer></script><script src=\"{rootPrefix}search.js\" defer></script></body></html>";
            outMap[htmlPath] = Encoding.UTF8.GetBytes(fullHtml);

            var plainExcerpt = string.Join(' ', analysis.Blocks.Where(b => b.Kind != BlockKind.Credential).Select(b => b.Text)).Trim();
            searchEntries.Add(new JsonObject
            {
                ["u"] = StaticSiteHtmlWriter.EncodePathSegments(htmlPath),
                ["t"] = pageTitle,
                ["x"] = plainExcerpt.Length > 4000 ? plainExcerpt[..4000] : plainExcerpt,
            });

            var updatedDate = analysis.Front?["updated"] is FrontValue.Text(var u) && u.Length >= 10 ? u[..10]
                : analysis.Front?["date"] is FrontValue.Text(var d) && d.Length >= 10 ? d[..10]
                : "2026-12-24";
            feedEntries.Add((pageTitle, htmlPath, updatedDate, plainExcerpt.Length > 240 ? plainExcerpt[..240] : plainExcerpt));
        }

        if (!outMap.ContainsKey("index.html"))
        {
            var listSb = new StringBuilder($"<h1>{PublishTreeWriter.HtmlEscape(siteTitle)}</h1><ul class=\"note-list\">");
            foreach (var item in feedEntries)
            {
                var href = StaticSiteHtmlWriter.EncodePathSegments(item.HtmlPath);
                listSb.Append($"<li><a href=\"{PublishTreeWriter.HtmlEscape(href)}\">{PublishTreeWriter.HtmlEscape(item.Title)}</a></li>");
            }
            listSb.Append("</ul>");
            var indexPage = $"<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>{PublishTreeWriter.HtmlEscape(siteTitle)}</title><link rel=\"stylesheet\" href=\"style.css\"></head><body data-root=\"\"><header class=\"site-head\"><a class=\"site-brand\" href=\"index.html\">{PublishTreeWriter.HtmlEscape(siteTitle)}</a><input id=\"site-search-input\" type=\"search\" placeholder=\"搜索笔记…\"><div id=\"site-search-results\"></div></header><main><article>{listSb}</article></main><script src=\"search-data.js\" defer></script><script src=\"search.js\" defer></script></body></html>";
            outMap["index.html"] = Encoding.UTF8.GetBytes(indexPage);
        }

        var homeLink404 = cleanSiteUrl.Length == 0 ? "" : $"<p><a href=\"{PublishTreeWriter.HtmlEscape(cleanSiteUrl)}/index.html\">返回首页</a></p>";
        var page404 = $"<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>未找到页面 - {PublishTreeWriter.HtmlEscape(siteTitle)}</title></head><body><main style=\"max-width:640px;margin:64px auto;padding:0 20px;\"><h1>未找到这一页</h1>{homeLink404}</main></body></html>";
        outMap["404.html"] = Encoding.UTF8.GetBytes(page404);

        var safeJson = searchEntries.ToJsonString()
            .Replace("<", "\\u003c", StringComparison.Ordinal)
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal);
        outMap["search-data.js"] = Encoding.UTF8.GetBytes($"window.siteSearch={safeJson};\n");

        foreach (var assetPath in plan.ReferencedAttachments)
            if (attMap.TryGetValue(assetPath, out var raw))
                outMap[assetPath] = ImportCrypto.StripJpegGpsExif(raw);

        if (cleanSiteUrl.Length > 0)
        {
            var atom = new StringBuilder();
            atom.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
            atom.Append($"<feed xmlns=\"http://www.w3.org/2005/Atom\" xml:lang=\"zh-CN\"><title>{PublishTreeWriter.HtmlEscape(siteTitle)}</title><id>{PublishTreeWriter.HtmlEscape(cleanSiteUrl)}/</id><updated>2026-12-24T00:00:00Z</updated><author><name>{PublishTreeWriter.HtmlEscape(author)}</name></author><link rel=\"self\" href=\"{PublishTreeWriter.HtmlEscape(cleanSiteUrl)}/feed.xml\"/><link href=\"{PublishTreeWriter.HtmlEscape(cleanSiteUrl)}/\"/>\n");
            foreach (var item in feedEntries.Take(20))
            {
                var absHref = $"{cleanSiteUrl}/{StaticSiteHtmlWriter.EncodePathSegments(item.HtmlPath)}";
                var uid = "urn:uuid:" + Digest.Hex(item.HtmlPath)[..32];
                var esc2 = PublishTreeWriter.HtmlEscape(PublishTreeWriter.HtmlEscape(item.Excerpt));
                atom.Append($"<entry><title>{PublishTreeWriter.HtmlEscape(item.Title)}</title><id>{uid}</id><link href=\"{PublishTreeWriter.HtmlEscape(absHref)}\"/><updated>{item.Updated}T00:00:00Z</updated><content type=\"html\">&lt;p&gt;{esc2}&lt;/p&gt;</content></entry>\n");
            }
            atom.Append("</feed>\n");
            outMap["feed.xml"] = Encoding.UTF8.GetBytes(atom.ToString());

            var sitemap = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
            foreach (var item in feedEntries.Take(50_000))
            {
                var absHref = $"{cleanSiteUrl}/{StaticSiteHtmlWriter.EncodePathSegments(item.HtmlPath)}";
                if (absHref.Length < 2048)
                    sitemap.Append($"<url><loc>{PublishTreeWriter.HtmlEscape(absHref)}</loc><lastmod>{item.Updated}</lastmod></url>\n");
            }
            sitemap.Append("</urlset>\n");
            outMap["sitemap.xml"] = Encoding.UTF8.GetBytes(sitemap.ToString());
        }

        return outMap;
    }

    public static void ExportToDirectory(
        IReadOnlyDictionary<string, string> files,
        string siteTitle,
        string destinationDirectory,
        string siteUrl = "",
        string author = "Markio",
        IReadOnlyDictionary<string, byte[]>? attachments = null)
    {
        if (Directory.Exists(destinationDirectory))
        {
            var entries = Directory.GetFileSystemEntries(destinationDirectory);
            var markerExists = File.Exists(Path.Combine(destinationDirectory, ".nojekyll")) &&
                               File.Exists(Path.Combine(destinationDirectory, "search-data.js"));
            if (entries.Length > 0 && !markerExists)
                throw new ImportTrouble.UnsupportedFormat("目标文件夹里已有其他非网站导出的文件，为防误删已停止，请换一个空文件夹。");
        }

        var built = BuildFiles(files, siteTitle, siteUrl, author, attachments);
        var fullDest = Path.GetFullPath(destinationDirectory);
        var parent = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".{Path.GetFileName(fullDest)}-staging-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(staging);

        try
        {
            foreach (var (relPath, data) in built)
            {
                var dst = Path.Combine(staging, relPath.Replace('/', Path.DirectorySeparatorChar));
                if (Path.GetDirectoryName(dst) is { Length: > 0 } d) Directory.CreateDirectory(d);
                File.WriteAllBytes(dst, data);
            }
            if (Directory.Exists(fullDest))
            {
                var backup = Path.Combine(parent, $".{Path.GetFileName(fullDest)}-old-{Guid.NewGuid().ToString("N")[..6]}");
                Directory.Move(fullDest, backup);
                try
                {
                    Directory.Move(staging, fullDest);
                    Directory.Delete(backup, recursive: true);
                }
                catch
                {
                    try { Directory.Move(backup, fullDest); } catch { }
                    throw;
                }
            }
            else
            {
                Directory.Move(staging, fullDest);
            }
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    private sealed class SitePlan
    {
        public List<string> ExportedPaths { get; } = [];
        public List<string> Skipped { get; } = [];
        public List<string> ClippedPaths { get; } = [];
        public Dictionary<string, string> SourceToHtmlPath { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> LookupToHtmlPath { get; } = new(StringComparer.Ordinal);
        public List<(string Source, string HtmlPath)> Collisions { get; } = [];
        public List<string> ReferencedAttachments { get; set; } = [];
        public List<string> UnreferencedAttachments { get; set; } = [];
    }

    private static SitePlan BuildSitePlan(IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, byte[]> attachments)
    {
        var plan = new SitePlan();
        var usedHtmlLower = new HashSet<string>(StringComparer.Ordinal);

        var sortedKeys = files.Keys.Order(Comparer<string>.Create((a, b) =>
        {
            var aStem = StripExt(a);
            var bStem = StripExt(b);
            if (aStem == bStem)
            {
                var aIsMd = a.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
                var bIsMd = b.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
                if (aIsMd != bIsMd) return aIsMd ? -1 : 1;
            }
            return string.CompareOrdinal(a, b);
        })).ToList();

        var hasRootIndexMd = sortedKeys.Any(k => k.Normalize(NormalizationForm.FormC).Equals("index.md", StringComparison.OrdinalIgnoreCase));

        foreach (var rawKey in sortedKeys)
        {
            var nfcPath = rawKey.Normalize(NormalizationForm.FormC);
            var md = files.GetValueOrDefault(rawKey, "");
            if (ShouldSkipNote(nfcPath, md))
            {
                plan.Skipped.Add(rawKey);
                continue;
            }
            plan.ExportedPaths.Add(rawKey);
            if (NotePublisher.PrecheckPublicNotice(md).IsClippedSource) plan.ClippedPaths.Add(rawKey);

            var dir = ParentDir(nfcPath);
            var fileName = dir.Length == 0 ? nfcPath : nfcPath[(dir.Length + 1)..];
            var stem = StripExt(fileName);

            var candidateBase = dir.Length == 0 && stem.Equals("index", StringComparison.OrdinalIgnoreCase) ? "index"
                : dir.Length == 0 && !hasRootIndexMd && stem.Equals("readme", StringComparison.OrdinalIgnoreCase) ? "index"
                : dir.Length == 0 ? stem : $"{dir}/{stem}";

            var htmlPath = $"{candidateBase}.html";
            var foldKey = htmlPath.ToLowerInvariant();
            if (!usedHtmlLower.Add(foldKey))
            {
                var n = 2;
                while (!usedHtmlLower.Add($"{candidateBase.ToLowerInvariant()}-{n}.html")) n++;
                htmlPath = $"{candidateBase}-{n}.html";
                plan.Collisions.Add((rawKey, htmlPath));
            }
            plan.SourceToHtmlPath[rawKey] = htmlPath;

            foreach (var k in new[] { nfcPath, candidateBase, StripExt(nfcPath), stem })
            {
                var lk = k.Normalize(NormalizationForm.FormC).ToLowerInvariant();
                plan.LookupToHtmlPath.TryAdd(lk, htmlPath);
            }
        }

        var refSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var srcPath in plan.ExportedPaths)
        {
            if (!files.TryGetValue(srcPath, out var md)) continue;
            foreach (var link in Analysis.Analyze(md).Links)
            {
                if (!link.IsExternal && ResolveAssetTarget(link.Target, srcPath, attachments) is { } resolved)
                    refSet.Add(resolved);
            }
        }
        plan.ReferencedAttachments = [.. attachments.Keys.Where(refSet.Contains).Order(StringComparer.Ordinal)];
        plan.UnreferencedAttachments = [.. attachments.Keys.Where(k => !refSet.Contains(k)).Order(StringComparer.Ordinal)];
        return plan;
    }

    private static string? ResolveNoteTarget(string rawTarget, string fromSource, Dictionary<string, string> lookup)
    {
        var decoded = SafePercentDecode(rawTarget).Normalize(NormalizationForm.FormC);
        if (decoded.Length == 0) return null;
        var dir = ParentDir(fromSource.Normalize(NormalizationForm.FormC));
        var candidates = dir.Length == 0 ? new[] { decoded } : new[] { $"{dir}/{decoded}", decoded };
        foreach (var c in candidates)
        {
            var norm = NormalizeRelativePath(c).ToLowerInvariant();
            if (lookup.TryGetValue(norm, out var hit)) return hit;
            if (lookup.TryGetValue(StripExt(norm), out var hit2)) return hit2;
        }
        return null;
    }

    private static string? ResolveAssetTarget(string rawTarget, string fromSource, IReadOnlyDictionary<string, byte[]> attachments)
    {
        var decoded = SafePercentDecode(rawTarget).Normalize(NormalizationForm.FormC);
        if (decoded.Length == 0) return null;
        var dir = ParentDir(fromSource.Normalize(NormalizationForm.FormC));
        var candidates = dir.Length == 0
            ? new[] { NormalizeRelativePath(decoded) }
            : new[] { NormalizeRelativePath($"{dir}/{decoded}"), NormalizeRelativePath(decoded) };
        return candidates.FirstOrDefault(attachments.ContainsKey);
    }

    private static string SafePercentDecode(string s)
    {
        if (!s.Contains('%')) return s;
        try { return Uri.UnescapeDataString(s); } catch { return s; }
    }

    private static string NormalizeRelativePath(string path)
    {
        var stack = new List<string>();
        foreach (var seg in path.Split('/'))
        {
            if (seg is "." or "") continue;
            if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); }
            else stack.Add(seg);
        }
        return string.Join('/', stack);
    }

    internal static string ParentDir(string path) => path.LastIndexOf('/') is >= 0 and var s ? path[..s] : "";

    internal static string StripExt(string path)
    {
        var slash = path.LastIndexOf('/');
        var dot = path.LastIndexOf('.');
        return dot > slash + 1 ? path[..dot] : path;
    }

    private const string SiteCss = """
        :root{color-scheme:light dark;--bg:#faf9f5;--fg:#1d1d1f;--muted:#6b7280;--accent:#1f5f8b;--border:#e5e2dc;--card:#f2f0ea;--scrollbar-thumb:color-mix(in srgb,var(--muted) 45%,transparent);--scrollbar-track:transparent}
        @media(prefers-color-scheme:dark){:root{--bg:#161718;--fg:#e8e6e1;--muted:#9ca3af;--accent:#5ca4d6;--border:#2d3034;--card:#202225}}
        @media(prefers-contrast:more){:root{--scrollbar-thumb:var(--fg)}}
        *{box-sizing:border-box;scrollbar-width:thin;scrollbar-color:var(--scrollbar-thumb) var(--scrollbar-track)}
        @supports not (scrollbar-color:auto){*{scrollbar-width:auto}::-webkit-scrollbar{width:5px;height:5px}::-webkit-scrollbar-track,::-webkit-scrollbar-corner{background:var(--scrollbar-track)}::-webkit-scrollbar-thumb{background:var(--scrollbar-thumb);border-radius:999px}}
        body{margin:0;background:var(--bg);color:var(--fg);font:16px/1.75 -apple-system,BlinkMacSystemFont,"PingFang SC","Microsoft YaHei",sans-serif}
        .site-head{max-width:760px;margin:0 auto;padding:18px 20px;display:flex;gap:16px;align-items:center;border-bottom:1px solid var(--border);position:relative}
        .site-brand{font-weight:700;color:var(--fg);text-decoration:none}
        #site-search-input{margin-left:auto;padding:6px 10px;border:1px solid var(--border);border-radius:6px;background:var(--card);color:var(--fg)}
        #site-search-results{position:absolute;right:20px;top:56px;background:var(--card);border:1px solid var(--border);border-radius:8px;max-width:360px;z-index:20}
        #site-search-results a{display:block;padding:8px 12px;color:var(--fg);text-decoration:none;border-bottom:1px solid var(--border)}
        main{max-width:760px;margin:28px auto;padding:0 20px 64px}
        a{color:var(--accent)}pre{padding:14px;border-radius:8px;background:var(--card);overflow-x:auto}
        img{max-width:100%}table{border-collapse:collapse;width:100%}td,th{border:1px solid var(--border);padding:8px 10px}
        blockquote,.mk-callout{margin:16px 0;padding:10px 14px;border-left:3px solid var(--accent);background:var(--card)}
        """;

    private const string OfflineSearchJs = """
        (function(){
          const fold=s=>s.normalize('NFKC').toLowerCase();
          const C='\\p{sc=Han}\\p{sc=Hiragana}\\p{sc=Katakana}\\p{sc=Hangul}';
          const word=new RegExp('['+C+']+|[\\p{L}\\p{N}_]+','gu'), cjk=new RegExp('['+C+']','u');
          function terms(s){
            const o=[];
            for(const [w] of fold(s).matchAll(word)){
              if(!cjk.test(w)){o.push(w);continue;}
              const c=[...w];
              if(c.length<2)o.push(w);
              for(let i=0;i+1<c.length;i++)o.push(c[i]+c[i+1]);
            }
            return o;
          }
          function find(q){
            const data=window.siteSearch||[];
            const ts=[...new Set(terms(q))];
            if(!ts.length)return[];
            const strict=data.map(d=>{
              const t=fold(d.t),x=fold(d.x);let s=0;
              for(const k of ts){const a=t.includes(k),b=x.includes(k);if(!a&&!b)return null;s+=a?5:1;}
              return{u:d.u,t:d.t,s};
            }).filter(Boolean).sort((a,b)=>b.s-a.s);
            if(strict.length)return strict.slice(0,12);
            const minHits=Math.ceil(ts.length/2);
            return data.map(d=>{
              const t=fold(d.t),x=fold(d.x);let hits=0,s=0;
              for(const k of ts){const a=t.includes(k),b=x.includes(k);if(a||b){hits++;s+=a?5:1;}}
              return hits>=minHits?{u:d.u,t:d.t,s}:null;
            }).filter(Boolean).sort((a,b)=>b.s-a.s).slice(0,12);
          }
          window.markioSiteFind=find;
          document.addEventListener('DOMContentLoaded',()=>{
            const input=document.getElementById('site-search-input'),box=document.getElementById('site-search-results');
            if(!input||!box)return;
            const root=document.body.getAttribute('data-root')||'';
            input.addEventListener('input',()=>{
              const items=find(input.value);
              box.innerHTML=items.map(it=>'<a href="'+root+it.u+'">'+it.t.replace(/[<>&]/g,'')+'</a>').join('');
            });
          });
        })();
        """;
}

// MARK: - 笔记关系图（1–3 跳近邻、全库按文集具名色上色无紫色、孤岛计数、无障碍清单、5000 点 20000 线网格加速布局与位置持久化）

public enum GraphBookColor
{
    Teal,
    Amber,
    Moss,
    Coral,
    Cobalt,
    Ochre,
    Slate,
    Cedar,
}

public sealed record GraphNode(
    string Path,
    string Title,
    string Book,
    GraphBookColor Color,
    IReadOnlyList<string> Tags,
    string Excerpt,
    int Degree,
    double X = 0.0,
    double Y = 0.0);

public sealed record GraphEdge(string Source, string Target);

public sealed record GraphAccessibleRow(
    string Path,
    string Title,
    string Book,
    IReadOnlyList<string> OutgoingTitles,
    IReadOnlyList<string> IncomingTitles);

public sealed record GraphSnapshot(
    IReadOnlyList<GraphNode> Nodes,
    IReadOnlyList<GraphEdge> Edges,
    int IsolatedCount,
    IReadOnlyList<GraphAccessibleRow> AccessibleRows);

public sealed class NoteGraph
{
    private sealed record DocMeta(
        string Path,
        string Title,
        string Book,
        GraphBookColor Color,
        IReadOnlyList<string> Tags,
        string Excerpt);

    private readonly Dictionary<string, DocMeta> docsByPath;
    private readonly Dictionary<string, HashSet<string>> outgoing;
    private readonly Dictionary<string, HashSet<string>> incoming;
    private readonly string? storageFilePath;
    private readonly Lock gate = new();
    private readonly Dictionary<string, (double X, double Y)> savedPositions = new(StringComparer.Ordinal);

    public static NoteGraph FromMarkdown(IReadOnlyDictionary<string, string> documents, string? storageFilePath = null) =>
        new(documents.ToDictionary(kv => kv.Key, kv => Analysis.Analyze(kv.Value), StringComparer.Ordinal), storageFilePath);

    public NoteGraph(IReadOnlyDictionary<string, Analysis> analyzedDocuments, string? storageFilePath = null)
    {
        this.storageFilePath = storageFilePath;
        if (storageFilePath is not null && File.Exists(storageFilePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(storageFilePath, Encoding.UTF8)) is JsonObject root)
                {
                    foreach (var (k, v) in root)
                    {
                        if (v is JsonArray { Count: 2 } arr &&
                            arr[0]?.GetValue<double>() is { } x &&
                            arr[1]?.GetValue<double>() is { } y)
                        {
                            savedPositions[k] = (x, y);
                        }
                    }
                }
            }
            catch { }
        }

        var sortedPaths = analyzedDocuments.Keys.Order(StringComparer.Ordinal).ToList();
        var booksOrder = new List<string>();
        var bookColorMap = new Dictionary<string, GraphBookColor>(StringComparer.Ordinal);
        var palette = Enum.GetValues<GraphBookColor>();

        var lookup = new Dictionary<string, string>(sortedPaths.Count * 3, StringComparer.Ordinal);
        foreach (var path in sortedPaths)
        {
            var slash = path.IndexOf('/');
            var book = slash >= 0 ? path[..slash] : "根目录";
            if (!bookColorMap.ContainsKey(book))
            {
                bookColorMap[book] = palette[booksOrder.Count % palette.Length];
                booksOrder.Add(book);
            }
            var nfc = path.Normalize(NormalizationForm.FormC);
            var noExt = StaticSiteExporter.StripExt(nfc);
            var lastSlash = noExt.LastIndexOf('/');
            var shortName = lastSlash >= 0 ? noExt[(lastSlash + 1)..] : noExt;
            foreach (var key in new[] { nfc.ToLowerInvariant(), noExt.ToLowerInvariant(), shortName.ToLowerInvariant() })
                lookup.TryAdd(key, path);
        }

        var metaMap = new Dictionary<string, DocMeta>(sortedPaths.Count, StringComparer.Ordinal);
        var outEdges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var inEdges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var path in sortedPaths)
        {
            if (!analyzedDocuments.TryGetValue(path, out var a)) continue;
            var fileName = path.LastIndexOf('/') is >= 0 and var ls ? path[(ls + 1)..] : path;
            var title = a.Title ?? StaticSiteExporter.StripExt(fileName);
            var slash = path.IndexOf('/');
            var book = slash >= 0 ? path[..slash] : "根目录";
            var color = bookColorMap.GetValueOrDefault(book, GraphBookColor.Teal);
            var tags = a.Tags.Select(t => t.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var rawEx = string.Join(' ', a.Blocks.Where(b => b.Kind is not (BlockKind.Credential or BlockKind.Heading)).Select(b => b.Text));
            var excerpt = rawEx.Length > 120 ? rawEx[..120] : rawEx;
            metaMap[path] = new DocMeta(path, title, book, color, tags, excerpt);

            var dir = StaticSiteExporter.ParentDir(path);
            foreach (var link in a.Links)
            {
                if (link.IsExternal || link.Kind == LinkKind.Image || link.Target.Length == 0) continue;
                var rawT = link.Target.Normalize(NormalizationForm.FormC);
                var candidates = dir.Length == 0 ? new[] { rawT } : new[] { $"{dir}/{rawT}", rawT };
                string? resolved = null;
                foreach (var c in candidates)
                {
                    var lk = c.ToLowerInvariant();
                    if (lookup.TryGetValue(lk, out var hit) || lookup.TryGetValue(StaticSiteExporter.StripExt(lk), out hit))
                    {
                        resolved = hit;
                        break;
                    }
                }
                if (resolved is not null && resolved != path)
                {
                    if (!outEdges.TryGetValue(path, out var os)) outEdges[path] = os = new(StringComparer.Ordinal);
                    os.Add(resolved);
                    if (!inEdges.TryGetValue(resolved, out var ins)) inEdges[resolved] = ins = new(StringComparer.Ordinal);
                    ins.Add(path);
                }
            }
        }

        docsByPath = metaMap;
        outgoing = outEdges;
        incoming = inEdges;
    }

    public GraphSnapshot Neighborhood(
        string center,
        int maxHops = 1,
        string? filterBook = null,
        string? filterTag = null)
    {
        if (!docsByPath.ContainsKey(center))
            return new GraphSnapshot([], [], 0, []);

        var clampedHops = Math.Clamp(maxHops, 1, 3);
        var visited = new HashSet<string>(StringComparer.Ordinal) { center };
        var frontier = new HashSet<string>(StringComparer.Ordinal) { center };

        for (var h = 0; h < clampedHops; h++)
        {
            var next = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cur in frontier)
            {
                var outs = outgoing.GetValueOrDefault(cur);
                var ins = incoming.GetValueOrDefault(cur);
                if (outs is not null)
                    foreach (var nb in outs)
                        if (visited.Add(nb) && MatchesFilter(nb, filterBook, filterTag)) next.Add(nb);
                        else if (!MatchesFilter(nb, filterBook, filterTag)) visited.Remove(nb);
                if (ins is not null)
                    foreach (var nb in ins)
                        if (visited.Add(nb) && MatchesFilter(nb, filterBook, filterTag)) next.Add(nb);
                        else if (!MatchesFilter(nb, filterBook, filterTag)) visited.Remove(nb);
            }
            if (next.Count == 0) break;
            frontier = next;
        }
        return BuildSnapshot(visited, 0);
    }

    public GraphSnapshot FullGraph(
        string? filterBook = null,
        string? filterTag = null,
        bool includeIsolated = false)
    {
        var candidates = docsByPath.Keys.Where(p => MatchesFilter(p, filterBook, filterTag)).ToList();
        var candidateSet = candidates.ToHashSet(StringComparer.Ordinal);
        var connected = new HashSet<string>(StringComparer.Ordinal);
        var isolated = 0;

        foreach (var p in candidates)
        {
            var deg = (outgoing.TryGetValue(p, out var os) ? os.Count(candidateSet.Contains) : 0) +
                      (incoming.TryGetValue(p, out var ins) ? ins.Count(candidateSet.Contains) : 0);
            if (deg == 0)
            {
                isolated++;
                if (includeIsolated) connected.Add(p);
            }
            else connected.Add(p);
        }
        return BuildSnapshot(connected, isolated);
    }

    public List<GraphNode> DragNode(string path, double toX, double toY, GraphSnapshot snapshot)
    {
        var nodes = snapshot.Nodes.ToList();
        var idx = nodes.FindIndex(n => n.Path == path);
        if (idx < 0) return nodes;
        nodes[idx] = nodes[idx] with { X = toX, Y = toY };

        const double minGap = 48.0;
        for (var i = 0; i < nodes.Count; i++)
        {
            if (i == idx) continue;
            var dx = nodes[i].X - toX;
            var dy = nodes[i].Y - toY;
            var distSq = dx * dx + dy * dy;
            if (distSq < minGap * minGap)
            {
                var dist = Math.Max(1.0, Math.Sqrt(distSq));
                var push = (minGap - dist) * 0.65;
                nodes[i] = nodes[i] with
                {
                    X = nodes[i].X + (dx / dist) * push,
                    Y = nodes[i].Y + (dy / dist) * push,
                };
            }
        }
        PersistPositions(nodes);
        return nodes;
    }

    public List<GraphNode> ComputeLayout(
        GraphSnapshot snapshot,
        int iterations = 24,
        bool reduceMotion = false)
    {
        _ = reduceMotion;
        var nodes = snapshot.Nodes.ToList();
        var n = nodes.Count;
        if (n <= 1) return nodes;

        var indexByPath = new Dictionary<string, int>(n * 2, StringComparer.Ordinal);
        for (var i = 0; i < n; i++) indexByPath[nodes[i].Path] = i;

        var edgeU = new int[snapshot.Edges.Count];
        var edgeV = new int[snapshot.Edges.Count];
        var edgeCount = 0;
        foreach (var e in snapshot.Edges)
        {
            if (indexByPath.TryGetValue(e.Source, out var u) && indexByPath.TryGetValue(e.Target, out var v))
            {
                edgeU[edgeCount] = u;
                edgeV[edgeCount] = v;
                edgeCount++;
            }
        }

        Dictionary<string, (double X, double Y)> existingMap;
        lock (gate) existingMap = new(savedPositions, StringComparer.Ordinal);

        var allSaved = true;
        var radius = Math.Max(120.0, Math.Sqrt(n) * 28.0);
        var xs = new double[n];
        var ys = new double[n];
        for (var i = 0; i < n; i++)
        {
            if (existingMap.TryGetValue(nodes[i].Path, out var pos))
            {
                xs[i] = pos.X;
                ys[i] = pos.Y;
                nodes[i] = nodes[i] with { X = pos.X, Y = pos.Y };
            }
            else
            {
                allSaved = false;
                var angle = i * 2.399963229728653;
                var r = radius * Math.Sqrt((i + 1.0) / n);
                xs[i] = Math.Cos(angle) * r;
                ys[i] = Math.Sin(angle) * r;
            }
        }
        if (allSaved) return nodes;

        var k = Math.Max(42.0, Math.Sqrt((radius * radius * 4.0) / n));
        var cellSize = k * 2.0;
        var dispX = new double[n];
        var dispY = new double[n];

        var totalIters = Math.Max(4, iterations);
        (long Ox, long Oy)[] neighborOffsets = [(0, 0), (1, 0), (0, 1), (1, 1), (-1, 1)];
        var maxRepelSq = (k * 2.2) * (k * 2.2);

        for (var step = 0; step < totalIters; step++)
        {
            var temp = radius * 0.25 * (1.0 - (double)step / totalIters);
            Array.Clear(dispX);
            Array.Clear(dispY);

            var grid = new Dictionary<long, List<int>>(n);
            for (var i = 0; i < n; i++)
            {
                var gx = (long)Math.Floor(xs[i] / cellSize);
                var gy = (long)Math.Floor(ys[i] / cellSize);
                var key = (gx << 32) ^ (gy & 0xFFFF_FFFFL);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new(4);
                list.Add(i);
            }

            foreach (var (key, bucket) in grid)
            {
                var gx = key >> 32;
                var gy = (long)(int)(key & 0xFFFF_FFFFL);
                foreach (var (ox, oy) in neighborOffsets)
                {
                    var nKey = ((gx + ox) << 32) ^ ((gy + oy) & 0xFFFF_FFFFL);
                    if (!grid.TryGetValue(nKey, out var other)) continue;
                    if (ox == 0 && oy == 0)
                    {
                        for (var a = 0; a < bucket.Count; a++)
                            for (var b = a + 1; b < bucket.Count; b++)
                                ApplyRepulsion(bucket[a], bucket[b], k, maxRepelSq, xs, ys, dispX, dispY);
                    }
                    else
                    {
                        foreach (var u in bucket)
                            foreach (var v in other)
                                ApplyRepulsion(u, v, k, maxRepelSq, xs, ys, dispX, dispY);
                    }
                }
            }

            for (var ei = 0; ei < edgeCount; ei++)
            {
                var u = edgeU[ei];
                var v = edgeV[ei];
                var dx = xs[v] - xs[u];
                var dy = ys[v] - ys[u];
                var dist = Math.Max(1.0, Math.Sqrt(dx * dx + dy * dy));
                var force = (dist * dist) / k;
                var fx = (dx / dist) * force * 0.5;
                var fy = (dy / dist) * force * 0.5;
                dispX[u] += fx; dispY[u] += fy;
                dispX[v] -= fx; dispY[v] -= fy;
            }

            for (var i = 0; i < n; i++)
            {
                dispX[i] -= xs[i] * 0.02;
                dispY[i] -= ys[i] * 0.02;
                var d = Math.Sqrt(dispX[i] * dispX[i] + dispY[i] * dispY[i]);
                if (d > 0.0)
                {
                    var stepLen = Math.Min(d, temp);
                    xs[i] += (dispX[i] / d) * stepLen;
                    ys[i] += (dispY[i] / d) * stepLen;
                }
            }
        }

        for (var i = 0; i < n; i++)
        {
            nodes[i] = nodes[i] with
            {
                X = Math.Round(xs[i] * 100.0) / 100.0,
                Y = Math.Round(ys[i] * 100.0) / 100.0,
            };
        }
        PersistPositions(nodes);
        return nodes;
    }

    private static void ApplyRepulsion(
        int u, int v, double k, double maxSq,
        double[] xs, double[] ys, double[] dispX, double[] dispY)
    {
        var dx = xs[u] - xs[v];
        var dy = ys[u] - ys[v];
        var distSq = dx * dx + dy * dy;
        if (distSq > maxSq) return;
        if (distSq < 0.01) { dx = 0.5; dy = 0.5; }
        var dist = Math.Max(0.5, Math.Sqrt(dx * dx + dy * dy));
        var force = (k * k) / dist;
        var fx = (dx / dist) * force;
        var fy = (dy / dist) * force;
        dispX[u] += fx; dispY[u] += fy;
        dispX[v] -= fx; dispY[v] -= fy;
    }

    private bool MatchesFilter(string path, string? book, string? tag)
    {
        if (!docsByPath.TryGetValue(path, out var meta)) return false;
        if (!string.IsNullOrEmpty(book) && meta.Book != book) return false;
        if (!string.IsNullOrEmpty(tag) && !meta.Tags.Any(t => t == tag || t.StartsWith(tag + "/", StringComparison.Ordinal)))
            return false;
        return true;
    }

    private GraphSnapshot BuildSnapshot(HashSet<string> includedPaths, int isolatedCount)
    {
        var sorted = includedPaths.Order(StringComparer.Ordinal).ToList();
        Dictionary<string, (double X, double Y)> saved;
        lock (gate) saved = new(savedPositions, StringComparer.Ordinal);

        var edges = new List<GraphEdge>();
        foreach (var src in sorted)
        {
            if (outgoing.TryGetValue(src, out var outs))
                foreach (var dst in outs.Order(StringComparer.Ordinal))
                    if (includedPaths.Contains(dst)) edges.Add(new GraphEdge(src, dst));
        }

        var nodes = new List<GraphNode>(sorted.Count);
        var rows = new List<GraphAccessibleRow>(sorted.Count);
        foreach (var path in sorted)
        {
            if (!docsByPath.TryGetValue(path, out var m)) continue;
            var outs = outgoing.TryGetValue(path, out var os) ? os.Where(includedPaths.Contains).Order(StringComparer.Ordinal).ToList() : [];
            var ins = incoming.TryGetValue(path, out var insSet) ? insSet.Where(includedPaths.Contains).Order(StringComparer.Ordinal).ToList() : [];
            var pos = saved.TryGetValue(path, out var savedPos) ? savedPos : (X: 0.0, Y: 0.0);
            nodes.Add(new GraphNode(path, m.Title, m.Book, m.Color, m.Tags, m.Excerpt, outs.Count + ins.Count, pos.X, pos.Y));
            rows.Add(new GraphAccessibleRow(
                path,
                m.Title,
                m.Book,
                [.. outs.Select(o => docsByPath.GetValueOrDefault(o)?.Title).OfType<string>()],
                [.. ins.Select(i => docsByPath.GetValueOrDefault(i)?.Title).OfType<string>()]));
        }
        return new GraphSnapshot(nodes, edges, isolatedCount, rows);
    }

    private void PersistPositions(List<GraphNode> nodes)
    {
        JsonObject? root = null;
        lock (gate)
        {
            foreach (var n in nodes) savedPositions[n.Path] = (n.X, n.Y);
            if (storageFilePath is not null && savedPositions.Count > 0)
            {
                root = new JsonObject();
                foreach (var (k, p) in savedPositions)
                    root[k] = new JsonArray(p.X, p.Y);
            }
        }
        if (storageFilePath is not null && root is not null)
        {
            try
            {
                if (Path.GetDirectoryName(storageFilePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                File.WriteAllText(storageFilePath, root.ToJsonString(), Encoding.UTF8);
            }
            catch { }
        }
    }
}
