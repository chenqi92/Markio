using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Markio.Text;
using MiniDom = Markio.Text.HtmlPaste.MiniDom;

namespace Markio;

// MARK: - 网页剪藏、收件箱队列、本机回环端口服务与订阅阅读引擎

public sealed record ClipExtraction(
    string NormalizedUrl,
    bool IsBlocked = false,
    string? BlockMessage = null,
    string Title = "",
    string Author = "",
    string Site = "",
    string Published = "",
    string MarkdownBody = "",
    IReadOnlyList<string>? ImageUrls = null,
    bool UsedFullPageFallback = false)
{
    public IReadOnlyList<string> Images => ImageUrls ?? [];
}

public abstract record DuplicateClipDecision
{
    private DuplicateClipDecision() { }
    public sealed record None : DuplicateClipDecision { public static readonly None It = new(); }
    public sealed record CanReplace(string ExistingPath) : DuplicateClipDecision;
    public sealed record EditedLocallyMustSaveBeside(string ExistingPath) : DuplicateClipDecision;
}

public sealed record ClipInboxItem(
    string Via,
    string Url,
    int V = 1,
    string? Id = null,
    string At = "",
    string Base = "",
    string Title = "",
    string Html = "",
    string Selection = "")
{
    public string ItemId { get; } = Id ?? Guid.NewGuid().ToString("D");
}

public sealed class ClipInboxQueue
{
    private readonly Lock gate = new();
    public string DirectoryPath { get; }

    public ClipInboxQueue(string directoryPath)
    {
        DirectoryPath = directoryPath;
        Directory.CreateDirectory(directoryPath);
    }

    public void Enqueue(ClipInboxItem item)
    {
        var json = new JsonObject
        {
            ["v"] = item.V,
            ["id"] = item.ItemId,
            ["at"] = item.At,
            ["via"] = item.Via,
            ["url"] = item.Url,
            ["base"] = item.Base,
            ["title"] = item.Title,
            ["html"] = item.Html,
            ["selection"] = item.Selection,
        }.ToJsonString();

        lock (gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            var tmp = Path.Combine(DirectoryPath, $".tmp-{item.ItemId}.json");
            var dst = Path.Combine(DirectoryPath, $"clip-{item.ItemId}.json");
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, dst, overwrite: true);
        }
    }

    public List<ClipInboxItem> PendingItems()
    {
        lock (gate)
        {
            if (!Directory.Exists(DirectoryPath)) return [];
            var list = new List<ClipInboxItem>();
            foreach (var file in Directory.GetFiles(DirectoryPath, "clip-*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is not JsonObject obj) continue;
                    list.Add(new ClipInboxItem(
                        Via: obj["via"]?.GetValue<string>() ?? "",
                        Url: obj["url"]?.GetValue<string>() ?? "",
                        V: obj["v"]?.GetValue<int>() ?? 1,
                        Id: obj["id"]?.GetValue<string>(),
                        At: obj["at"]?.GetValue<string>() ?? "",
                        Base: obj["base"]?.GetValue<string>() ?? "",
                        Title: obj["title"]?.GetValue<string>() ?? "",
                        Html: obj["html"]?.GetValue<string>() ?? "",
                        Selection: obj["selection"]?.GetValue<string>() ?? ""));
                }
                catch { }
            }
            return list;
        }
    }

    public void MarkProcessed(string id)
    {
        lock (gate)
        {
            var p = Path.Combine(DirectoryPath, $"clip-{id}.json");
            if (File.Exists(p)) File.Delete(p);
        }
    }
}

public static class WebClipper
{
    public const string BrowserOpenMessage = "这个网站要先在浏览器里打开。打开以后用分享，或者用扩展收。";
    public const int MaxImagesPerClip = 100;

    private static readonly HashSet<string> TrackingParamExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "spm", "from", "isappinstalled", "scene", "clicktime", "enterid", "fbclid", "gclid", "msclkid", "igshid", "mc_cid", "mc_eid", "mkt_tok", "wt_mc", "_hsenc", "_hsmi", "spm_id_from", "vd_source",
    };

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "comment", "comments", "disqus", "related", "recommend", "sidebar", "footer", "nav", "navbar", "breadcrumb", "share", "social", "reward", "donate", "sponsor", "advert", "ad-box", "banner", "popup", "modal", "login", "signup", "qrcode", "copyright", "toolbar", "toc",
    };

    public static string NormalizeUrl(string rawUrl)
    {
        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;
        var host = uri.Host.ToLowerInvariant();
        var isWeChat = host.EndsWith("mp.weixin.qq.com", StringComparison.Ordinal);

        var keptPairs = new List<(string Key, string Val)>();
        var q = uri.Query;
        if (q.StartsWith('?')) q = q[1..];
        if (q.Length > 0)
        {
            foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                var k = kv[0];
                var v = kv.Length > 1 ? kv[1] : "";
                var lk = k.ToLowerInvariant();
                if (isWeChat)
                {
                    if (lk is "__biz" or "mid" or "idx" or "sn") keptPairs.Add((k, v));
                }
                else
                {
                    if (lk.StartsWith("utm_", StringComparison.Ordinal) || TrackingParamExact.Contains(lk)) continue;
                    keptPairs.Add((k, v));
                }
            }
        }

        var builder = new UriBuilder(uri.Scheme.ToLowerInvariant(), host, uri.IsDefaultPort ? -1 : uri.Port)
        {
            Path = uri.AbsolutePath.Length > 1 && uri.AbsolutePath.EndsWith('/') ? uri.AbsolutePath.TrimEnd('/') : uri.AbsolutePath,
            Fragment = "",
            Query = keptPairs.Count == 0 ? "" : string.Join('&', keptPairs.Select(p => p.Val.Length == 0 ? p.Key : $"{p.Key}={p.Val}")),
        };
        return builder.Uri.AbsoluteUri;
    }

    public static bool IsPrivateOrLoopbackHost(string rawHost)
    {
        var h = rawHost.Trim().Trim('[', ']').ToLowerInvariant();
        if (h.Length == 0) return true;
        if (h is "localhost" or "::1" or "0.0.0.0" or "::" || h.EndsWith(".localhost", StringComparison.Ordinal) || h.EndsWith(".local", StringComparison.Ordinal))
            return true;

        if (IPAddress.TryParse(h, out var ip))
        {
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
            {
                int b0 = bytes[0], b1 = bytes[1];
                if (b0 is 0 or 10 or 127) return true;
                if (b0 == 169 && b1 == 254) return true;
                if (b0 == 172 && b1 is >= 16 and <= 31) return true;
                if (b0 == 192 && b1 == 168) return true;
                if (b0 == 100 && b1 is >= 64 and <= 127) return true;
            }
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
            {
                if ((bytes[0] & 0xFE) == 0xFC) return true;
                if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return true;
            }
        }
        return false;
    }

    public static ClipExtraction Extract(
        string url,
        int status = 200,
        string html = "",
        string? baseUrl = null,
        string? selectionHtml = null)
    {
        var normUrl = NormalizeUrl(url);
        var host = Uri.TryCreate(normUrl, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";

        if (IsAntiBotOrLoginGate(status, html))
            return new ClipExtraction(normUrl, IsBlocked: true, BlockMessage: BrowserOpenMessage);

        var dom = MiniDom.Parse(html);
        var docBaseHref = FindFirst(dom, el => el.Tag == "base" && el.Attrs.TryGetValue("href", out var bh) && bh.Length > 0)?.Attrs.GetValueOrDefault("href");
        var effectiveBase = ResolveBaseUrl(normUrl, baseUrl, docBaseHref);
        var meta = ExtractMetadata(dom, host);

        if (!string.IsNullOrWhiteSpace(selectionHtml))
        {
            var rewrittenSel = RewriteRelativeUrls(MiniDom.Parse(selectionHtml), effectiveBase);
            var selMd = HtmlPaste.Convert(SerializeChildren(rewrittenSel.Children)).Markdown.Trim();
            return new ClipExtraction(normUrl, Title: meta.Title, Author: meta.Author, Site: meta.Site, Published: meta.Published, MarkdownBody: selMd, ImageUrls: ExtractImageUrls(selMd));
        }

        var sitePicked = PickSiteSpecificNode(dom, host);
        string bodyMd;
        var usedFallback = false;

        if (sitePicked is not null)
        {
            var cleaned = CleanContentSubtree(sitePicked, effectiveBase, keepHiddenForWeChat: host.Contains("mp.weixin.qq.com", StringComparison.Ordinal));
            bodyMd = HtmlPaste.Convert(SerializeElement(cleaned), keepVisibilityHidden: host.Contains("mp.weixin.qq.com", StringComparison.Ordinal)).Markdown.Trim();
        }
        else
        {
            var picked = PickReadabilityCandidate(dom);
            if (picked is not null)
            {
                var cleaned = CleanContentSubtree(picked, effectiveBase, keepHiddenForWeChat: false);
                bodyMd = HtmlPaste.Convert(SerializeElement(cleaned)).Markdown.Trim();
            }
            else bodyMd = "";

            if (bodyMd.EnumerateRunes().Count(r => !Rune.IsWhiteSpace(r)) < 20)
            {
                var bodyEl = FindFirst(dom, el => el.Tag == "body") ?? dom;
                var wholeCleaned = CleanWholePageFallback(bodyEl, effectiveBase);
                var fallbackMd = HtmlPaste.Convert(SerializeChildren(wholeCleaned.Children)).Markdown.Trim();
                if (fallbackMd.Length > bodyMd.Length)
                {
                    bodyMd = fallbackMd;
                    usedFallback = true;
                }
            }
        }

        bodyMd = StripLeadingDuplicateH1(bodyMd, meta.Title);
        return new ClipExtraction(normUrl, Title: meta.Title, Author: meta.Author, Site: meta.Site, Published: meta.Published, MarkdownBody: bodyMd, ImageUrls: ExtractImageUrls(bodyMd), UsedFullPageFallback: usedFallback);
    }

    public static string FormatClippedMarkdown(ClipExtraction clip, string clippedDateIso)
    {
        var lines = new List<string> { "---" };
        if (clip.Title.Length > 0) lines.Add($"title: {YamlSafe(clip.Title)}");
        lines.Add($"source: {YamlSafe(clip.NormalizedUrl)}");
        if (clip.Author.Length > 0) lines.Add($"author: {YamlSafe(clip.Author)}");
        if (clip.Site.Length > 0) lines.Add($"site: {YamlSafe(clip.Site)}");
        if (clip.Published.Length > 0) lines.Add($"published: {YamlSafe(clip.Published)}");
        lines.Add($"clipped: {YamlSafe(clippedDateIso)}");
        lines.Add("---");
        lines.Add("");
        if (clip.Title.Length > 0)
        {
            lines.Add($"# {clip.Title}");
            lines.Add("");
        }
        lines.Add(clip.MarkdownBody);
        return string.Join('\n', lines).Trim() + "\n";
    }

    public static DuplicateClipDecision CheckDuplicate(
        string normalizedUrl,
        IReadOnlyList<(string Path, string Markdown)> existingDocs,
        IReadOnlyDictionary<string, string>? recordedClipHashes = null)
    {
        var hashes = recordedClipHashes ?? new Dictionary<string, string>();
        foreach (var (path, md) in existingDocs)
        {
            var a = Analysis.Analyze(md);
            if (a.Front?["source"] is not FrontValue.Text(var src) || NormalizeUrl(src) != normalizedUrl) continue;
            if (hashes.TryGetValue(path, out var origHash))
            {
                var curBodyHash = Digest.Hex(StripFrontMatterAndH1(md));
                return curBodyHash == origHash
                    ? new DuplicateClipDecision.CanReplace(path)
                    : new DuplicateClipDecision.EditedLocallyMustSaveBeside(path);
            }
            return new DuplicateClipDecision.EditedLocallyMustSaveBeside(path);
        }
        return DuplicateClipDecision.None.It;
    }

    private static string StripFrontMatterAndH1(string md)
    {
        var s = md;
        if (s.StartsWith("---\n", StringComparison.Ordinal))
        {
            var close = s.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (close >= 0) s = s[(close + 5)..];
        }
        s = s.Trim();
        if (s.StartsWith("# ", StringComparison.Ordinal))
        {
            var nl = s.IndexOf('\n');
            s = nl >= 0 ? s[(nl + 1)..].Trim() : "";
        }
        return s;
    }

    private static string YamlSafe(string s)
    {
        if (s.IndexOfAny([':', '#', '"', '\'', '[', ']', '\n']) >= 0 || s.StartsWith(' ') || s.EndsWith(' '))
            return "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        return s;
    }

    private static bool IsAntiBotOrLoginGate(int status, string html)
    {
        if (status is 401 or 403 or 429 or 521) return true;
        var low = html.ToLowerInvariant();
        if (low.Contains("cf-turnstile", StringComparison.Ordinal) ||
            low.Contains("challenge-platform", StringComparison.Ordinal) ||
            low.Contains("just a moment...", StringComparison.Ordinal) ||
            low.Contains("g-recaptcha", StringComparison.Ordinal) ||
            low.Contains("h-captcha", StringComparison.Ordinal) ||
            low.Contains("verify you are human", StringComparison.Ordinal))
            return true;
        if (html.Length < 4000 && (html.Contains("环境异常", StringComparison.Ordinal) || html.Contains("完成验证后即可继续访问", StringComparison.Ordinal) || html.Contains("安全验证", StringComparison.Ordinal)))
            return true;
        return false;
    }

    private static (string Title, string Author, string Site, string Published) ExtractMetadata(MiniDom.Element dom, string host)
    {
        var ogTitle = "";
        var metaAuthor = "";
        var ogSite = "";
        var published = "";

        foreach (var m in CollectAll(dom, el => el.Tag == "meta"))
        {
            var prop = (m.Attrs.GetValueOrDefault("property") ?? m.Attrs.GetValueOrDefault("name") ?? "").ToLowerInvariant();
            var content = m.Attrs.GetValueOrDefault("content", "").Trim();
            if (content.Length == 0) continue;
            switch (prop)
            {
                case "og:title" or "twitter:title": if (ogTitle.Length == 0) ogTitle = content; break;
                case "author" or "article:author": if (metaAuthor.Length == 0) metaAuthor = content; break;
                case "og:site_name": if (ogSite.Length == 0) ogSite = content; break;
                case "article:published_time" or "pubdate" or "publishdate" or "date": if (published.Length == 0) published = NormalizeDatePrefix(content); break;
            }
        }

        foreach (var sc in CollectAll(dom, el => el.Tag == "script" && el.Attrs.GetValueOrDefault("type", "").Contains("ld+json", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (JsonNode.Parse(DomText(sc)) is JsonObject obj)
                {
                    if (ogTitle.Length == 0 && obj["headline"]?.GetValue<string>() is { Length: > 0 } hl) ogTitle = hl.Trim();
                    if (published.Length == 0 && obj["datePublished"]?.GetValue<string>() is { Length: > 0 } dp) published = NormalizeDatePrefix(dp);
                    if (metaAuthor.Length == 0)
                    {
                        if (obj["author"] is JsonValue av && av.TryGetValue<string>(out var asStr)) metaAuthor = asStr.Trim();
                        else if (obj["author"] is JsonObject ao && ao["name"]?.GetValue<string>() is { } an) metaAuthor = an.Trim();
                    }
                }
            }
            catch { }
        }

        if (host.Contains("mp.weixin.qq.com", StringComparison.Ordinal))
        {
            if (FindFirst(dom, el => el.Attrs.GetValueOrDefault("id") == "activity-name") is { } wxTitle)
            {
                var t = DomText(wxTitle).Trim();
                if (t.Length > 0) ogTitle = t;
            }
            if (FindFirst(dom, el => el.Attrs.GetValueOrDefault("id") == "js_name") is { } wxSite)
            {
                var s = DomText(wxSite).Trim();
                if (s.Length > 0) ogSite = s;
            }
            if (metaAuthor.Length == 0 && FindFirst(dom, el => HasClass(el, "rich_media_meta_text")) is { } wxAuthor)
                metaAuthor = DomText(wxAuthor).Trim();
        }

        if (ogTitle.Length == 0 && FindFirst(dom, el => el.Tag == "title") is { } titleEl)
        {
            var rawT = DomText(titleEl).Trim();
            foreach (var sep in new[] { " - ", " | ", " — ", " _ " })
            {
                var idx = rawT.LastIndexOf(sep, StringComparison.Ordinal);
                if (idx >= rawT.Length / 3)
                {
                    var suffix = rawT[(idx + sep.Length)..].Trim();
                    if (ogSite.Length == 0 && suffix.Length <= 24) ogSite = suffix;
                    rawT = rawT[..idx].Trim();
                    break;
                }
            }
            ogTitle = rawT;
        }
        if (ogTitle.Length == 0 && FindFirst(dom, el => el.Tag == "h1") is { } h1) ogTitle = DomText(h1).Trim();
        if (published.Length == 0 && FindFirst(dom, el => el.Tag == "time" && el.Attrs.ContainsKey("datetime")) is { } timeEl)
            published = NormalizeDatePrefix(timeEl.Attrs.GetValueOrDefault("datetime", ""));

        return (ogTitle, metaAuthor, ogSite, published);
    }

    private static string NormalizeDatePrefix(string raw)
    {
        var t = raw.Trim();
        return t.Length >= 10 && t[4] == '-' && t[7] == '-' ? t[..10] : t;
    }

    private static MiniDom.Element? PickSiteSpecificNode(MiniDom.Element dom, string host)
    {
        if (host.Contains("mp.weixin.qq.com", StringComparison.Ordinal))
            return FindFirst(dom, el => el.Attrs.GetValueOrDefault("id") == "js_content");
        if (host.Contains("zhihu.com", StringComparison.Ordinal))
            return FindFirst(dom, el => HasClass(el, "Post-RichTextContainer") || HasClass(el, "RichContent-inner") || HasClass(el, "RichText"));
        if (host.Contains("jianshu.com", StringComparison.Ordinal))
            return FindFirst(dom, el => el.Tag == "article" || HasClass(el, "_2rhmJa"));
        if (host.Contains("csdn.net", StringComparison.Ordinal))
            return FindFirst(dom, el => el.Attrs.GetValueOrDefault("id") == "content_views" || el.Attrs.GetValueOrDefault("id") == "article_content");
        if (host.Contains("sspai.com", StringComparison.Ordinal))
            return FindFirst(dom, el => HasClass(el, "wangEditor-txt") || HasClass(el, "article-body"));
        if (host.Contains("github.com", StringComparison.Ordinal))
            return FindFirst(dom, el => HasClass(el, "markdown-body"));
        return null;
    }

    private static MiniDom.Element? PickReadabilityCandidate(MiniDom.Element dom)
    {
        var articles = CollectAll(dom, el => el.Tag == "article" && !IsNoiseElement(el));
        if (articles.Count == 1 && TextLength(articles[0]) >= 60) return articles[0];

        HashSet<string> containerTags = ["article", "main", "section", "div"];
        MiniDom.Element? best = null;
        var bestScore = 0.0;

        foreach (var cand in CollectAll(dom, el => containerTags.Contains(el.Tag)))
        {
            if (IsNoiseElement(cand)) continue;
            var txt = DomText(cand);
            var len = txt.EnumerateRunes().Count(r => !Rune.IsWhiteSpace(r));
            if (len < 40) continue;

            var linkChars = CollectAll(cand, el => el.Tag == "a").Sum(a => DomText(a).Length);
            var linkDensity = (double)linkChars / Math.Max(1, txt.Length);
            if (linkDensity > 0.55) continue;

            var pCount = CollectAll(cand, el => el.Tag == "p").Count;
            var punctCount = txt.Count(ch => ch is '，' or '。' or '；' or '！' or '？' or ',' or '.');
            var score = len * (1.0 - linkDensity) + pCount * 28.0 + punctCount * 14.0;
            if (cand.Tag == "article") score *= 1.35;
            else if (cand.Tag == "main") score *= 1.2;
            var clsId = (cand.Attrs.GetValueOrDefault("class", "") + " " + cand.Attrs.GetValueOrDefault("id", "")).ToLowerInvariant();
            if (clsId.Contains("content", StringComparison.Ordinal) || clsId.Contains("article", StringComparison.Ordinal) ||
                clsId.Contains("post", StringComparison.Ordinal) || clsId.Contains("entry", StringComparison.Ordinal))
                score *= 1.25;

            if (score > bestScore)
            {
                bestScore = score;
                best = cand;
            }
        }
        return best;
    }

    private static bool IsNoiseElement(MiniDom.Element el)
    {
        if (el.Tag is "nav" or "footer" or "aside" or "form" or "dialog") return true;
        var role = el.Attrs.GetValueOrDefault("role", "").ToLowerInvariant();
        if (role is "navigation" or "banner" or "contentinfo" or "complementary") return true;
        var combined = (el.Attrs.GetValueOrDefault("class", "") + " " + el.Attrs.GetValueOrDefault("id", "")).ToLowerInvariant();
        if (combined.Length == 0) return false;
        foreach (var tok in Regex.Split(combined, @"[^a-z0-9]+"))
            if (tok.Length > 0 && NoiseTokens.Contains(tok)) return true;
        return false;
    }

    private static MiniDom.Element CleanContentSubtree(MiniDom.Element root, string baseUrl, bool keepHiddenForWeChat)
    {
        MiniDom.Element? Clean(MiniDom.Element el, bool isRoot)
        {
            if (!isRoot && IsNoiseElement(el)) return null;
            if (el.Tag is "script" or "style" or "noscript" or "iframe" or "svg" or "button" or "input" or "form")
            {
                if (!(el.Tag == "input" && el.Attrs.GetValueOrDefault("type", "").Equals("checkbox", StringComparison.OrdinalIgnoreCase)))
                    return null;
            }
            var attrs = RewriteElementAttrs(el.Tag, el.Attrs, baseUrl, keepHiddenForWeChat);
            var kids = new List<MiniDom.Node>();
            foreach (var c in el.Children)
            {
                if (c is MiniDom.Node.Text) kids.Add(c);
                else if (c is MiniDom.Node.Elem(var sub) && Clean(sub, isRoot: false) is { } cleanedSub) kids.Add(new MiniDom.Node.Elem(cleanedSub));
            }
            return new MiniDom.Element(el.Tag, attrs, kids);
        }
        return Clean(root, isRoot: true) ?? new MiniDom.Element("div", []);
    }

    private static MiniDom.Element CleanWholePageFallback(MiniDom.Element body, string baseUrl)
    {
        MiniDom.Element? Clean(MiniDom.Element el)
        {
            if (el.Tag is "script" or "style" or "noscript" or "nav" or "footer" or "header" or "aside" or "form") return null;
            var attrs = RewriteElementAttrs(el.Tag, el.Attrs, baseUrl, false);
            var kids = new List<MiniDom.Node>();
            foreach (var c in el.Children)
            {
                if (c is MiniDom.Node.Text) kids.Add(c);
                else if (c is MiniDom.Node.Elem(var sub) && Clean(sub) is { } cs) kids.Add(new MiniDom.Node.Elem(cs));
            }
            return new MiniDom.Element(el.Tag, attrs, kids);
        }
        return Clean(body) ?? new MiniDom.Element("div", []);
    }

    private static MiniDom.Element RewriteRelativeUrls(MiniDom.Element el, string baseUrl)
    {
        var attrs = RewriteElementAttrs(el.Tag, el.Attrs, baseUrl, false);
        var kids = el.Children.Select<MiniDom.Node, MiniDom.Node>(c => c switch
        {
            MiniDom.Node.Text t => t,
            MiniDom.Node.Elem e => new MiniDom.Node.Elem(RewriteRelativeUrls(e.El, baseUrl)),
            _ => c,
        }).ToList();
        return new MiniDom.Element(el.Tag, attrs, kids);
    }

    private static Dictionary<string, string> RewriteElementAttrs(string tag, Dictionary<string, string> attrs, string baseUrl, bool keepHidden)
    {
        var outAttrs = new Dictionary<string, string>(attrs, StringComparer.Ordinal);
        if (keepHidden && outAttrs.TryGetValue("style", out var st) && st.Contains("visibility", StringComparison.OrdinalIgnoreCase))
            outAttrs.Remove("style");

        if (tag == "a" && outAttrs.TryGetValue("href", out var href))
        {
            if (href.Trim().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) outAttrs.Remove("href");
            else outAttrs["href"] = ResolveRelativeUrl(href, baseUrl);
        }
        if (tag is "img" or "source")
        {
            foreach (var k in new[] { "data-src", "data-original", "data-actualsrc", "src" })
            {
                if (outAttrs.TryGetValue(k, out var v) && v.Length > 0 && !v.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase))
                    outAttrs[k] = ResolveRelativeUrl(v, baseUrl);
            }
        }
        return outAttrs;
    }

    public static string ResolveRelativeUrl(string raw, string pageUrl, string? baseHref = null)
    {
        var s = raw.Trim();
        if (s.Length == 0 || s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || s.StartsWith('#') || s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return s;
        var effectiveBase = ResolveBaseUrl(pageUrl, null, baseHref);
        if (s.StartsWith("//", StringComparison.Ordinal))
        {
            var scheme = Uri.TryCreate(effectiveBase, UriKind.Absolute, out var bu) ? bu.Scheme : "https";
            return $"{scheme}:{s}";
        }
        if (Uri.TryCreate(effectiveBase, UriKind.Absolute, out var baseUri) && Uri.TryCreate(baseUri, s, out var resolved))
            return resolved.AbsoluteUri;
        return s;
    }

    private static string ResolveBaseUrl(string pageUrl, string? explicitBase, string? docBaseHref)
    {
        var anchor = !string.IsNullOrEmpty(explicitBase) ? explicitBase : pageUrl;
        if (!string.IsNullOrEmpty(docBaseHref))
        {
            if (Uri.TryCreate(docBaseHref, UriKind.Absolute, out var abs) && !string.IsNullOrEmpty(abs.Host)) return abs.AbsoluteUri;
            if (Uri.TryCreate(anchor, UriKind.Absolute, out var baseU) && Uri.TryCreate(baseU, docBaseHref, out var rel)) return rel.AbsoluteUri;
        }
        return anchor;
    }

    private static string StripLeadingDuplicateH1(string md, string title)
    {
        if (title.Length == 0 || !md.StartsWith("# ", StringComparison.Ordinal)) return md;
        var nl = md.IndexOf('\n');
        var firstLine = (nl >= 0 ? md[2..nl] : md[2..]).Trim();
        return firstLine == title.Trim() ? (nl >= 0 ? md[(nl + 1)..].Trim() : "") : md;
    }

    private static List<string> ExtractImageUrls(string md) =>
        [.. Analysis.Analyze(md).Links.Where(l => l.Kind == LinkKind.Image && l.IsExternal).Select(l => l.Target).Distinct(StringComparer.Ordinal).Take(MaxImagesPerClip)];

    private static int TextLength(MiniDom.Element el) => DomText(el).EnumerateRunes().Count(r => !Rune.IsWhiteSpace(r));

    internal static bool HasClass(MiniDom.Element el, string token) =>
        el.Attrs.TryGetValue("class", out var cls) &&
        cls.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(t => t.Equals(token, StringComparison.OrdinalIgnoreCase));

    internal static MiniDom.Element? FindFirst(MiniDom.Element root, Func<MiniDom.Element, bool> predicate)
    {
        if (predicate(root)) return root;
        foreach (var c in root.Children)
            if (c is MiniDom.Node.Elem(var sub) && FindFirst(sub, predicate) is { } hit) return hit;
        return null;
    }

    internal static List<MiniDom.Element> CollectAll(MiniDom.Element root, Func<MiniDom.Element, bool> predicate)
    {
        var list = new List<MiniDom.Element>();
        void Visit(MiniDom.Element el)
        {
            if (predicate(el)) list.Add(el);
            foreach (var c in el.Children) if (c is MiniDom.Node.Elem(var sub)) Visit(sub);
        }
        Visit(root);
        return list;
    }

    internal static string DomText(MiniDom.Element el)
    {
        var sb = new StringBuilder();
        foreach (var c in el.Children)
        {
            if (c is MiniDom.Node.Text(var t)) sb.Append(t);
            else if (c is MiniDom.Node.Elem(var sub)) sb.Append(DomText(sub));
        }
        return sb.ToString();
    }

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    internal static string SerializeElement(MiniDom.Element el)
    {
        if (el.Tag == "root") return SerializeChildren(el.Children);
        var attrs = string.Concat(el.Attrs.Keys.Order(StringComparer.Ordinal).Select(k => $" {k}=\"{PublishTreeWriter.HtmlEscape(el.Attrs[k])}\""));
        return VoidTags.Contains(el.Tag) ? $"<{el.Tag}{attrs}/>" : $"<{el.Tag}{attrs}>{SerializeChildren(el.Children)}</{el.Tag}>";
    }

    internal static string SerializeChildren(List<MiniDom.Node> nodes)
    {
        var sb = new StringBuilder();
        foreach (var n in nodes)
        {
            if (n is MiniDom.Node.Text(var t)) sb.Append(PublishTreeWriter.HtmlEscape(t));
            else if (n is MiniDom.Node.Elem(var el)) sb.Append(SerializeElement(el));
        }
        return sb.ToString();
    }
}

// MARK: - 本机剪藏回环端口服务（默认关，只听 `127.0.0.1` 的 `27182..27186`，六位码配对，只写不读）

public sealed record PairedClipExtension(string Id, string ExtensionName, string TokenHash, DateTimeOffset PairedAt);

public sealed class PendingClipPairSession(string pairId, string code, string extensionName, DateTimeOffset expiresAt)
{
    public string PairId { get; } = pairId;
    public string Code { get; } = code;
    public string ExtensionName { get; } = extensionName;
    public bool Approved { get; set; }
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
}

public sealed class ClipLoopbackServer : IDisposable
{
    public static readonly int[] CandidatePorts = [27182, 27183, 27184, 27185, 27186];
    public const int MaxPayloadBytes = 20 * 1024 * 1024;

    private readonly string? stateFilePath;
    private readonly Action<PendingClipPairSession>? onPairRequested;
    private readonly Func<ClipInboxItem, string> onSaveClip;
    private readonly Lock gate = new();
    private TcpListener? listener;
    private int boundPort;
    private readonly Dictionary<string, PendingClipPairSession> pendingPairs = new(StringComparer.Ordinal);
    private readonly List<PairedClipExtension> pairedExtensions = [];

    public ClipLoopbackServer(
        Func<ClipInboxItem, string> onSaveClip,
        string? stateFilePath = null,
        Action<PendingClipPairSession>? onPairRequested = null)
    {
        this.onSaveClip = onSaveClip;
        this.stateFilePath = stateFilePath;
        this.onPairRequested = onPairRequested;

        if (stateFilePath is not null && File.Exists(stateFilePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(stateFilePath, Encoding.UTF8)) is JsonArray arr)
                {
                    foreach (var m in arr.OfType<JsonObject>())
                    {
                        var id = m["id"]?.GetValue<string>();
                        var th = m["tokenHash"]?.GetValue<string>();
                        if (id is not null && th is not null)
                            pairedExtensions.Add(new PairedClipExtension(id, m["extensionName"]?.GetValue<string>() ?? "Browser", th, DateTimeOffset.UtcNow));
                    }
                }
            }
            catch { }
        }
    }

    public bool IsRunning { get { lock (gate) return listener is not null; } }
    public int Port { get { lock (gate) return boundPort; } }
    public List<PairedClipExtension> PairedList { get { lock (gate) return [.. pairedExtensions]; } }

    public int Start(IReadOnlyList<int>? preferredPorts = null)
    {
        lock (gate) { if (listener is not null) return boundPort; }
        TcpListener? bound = null;
        foreach (var p in preferredPorts ?? CandidatePorts)
        {
            try
            {
                var cand = new TcpListener(IPAddress.Loopback, p);
                cand.Start();
                bound = cand;
                break;
            }
            catch { }
        }
        if (bound is null) throw new ImportTrouble.Corrupted("本机剪藏端口（27182–27186）均被占用");
        var actualPort = ((IPEndPoint)bound.LocalEndpoint).Port;
        lock (gate)
        {
            listener = bound;
            boundPort = actualPort;
        }
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await bound.AcceptTcpClientAsync(); }
                catch { break; }
                _ = Task.Run(() => HandleClient(client, actualPort));
            }
        });
        return actualPort;
    }

    public void Stop()
    {
        TcpListener? old;
        lock (gate)
        {
            old = listener;
            listener = null;
            boundPort = 0;
        }
        try { old?.Stop(); } catch { }
    }

    public void Dispose() => Stop();

    public void ApprovePairing(string pairId)
    {
        lock (gate)
        {
            if (pendingPairs.TryGetValue(pairId, out var session)) session.Approved = true;
        }
    }

    public void RevokePairedExtension(string id)
    {
        lock (gate)
        {
            pairedExtensions.RemoveAll(e => e.Id == id);
            PersistPairedLocked();
        }
    }

    public (int Status, Dictionary<string, string> Headers, byte[] Body) HandleHttpRequest(
        string method,
        string path,
        IReadOnlyDictionary<string, string> headers,
        byte[] body,
        int? activePort = null)
    {
        var portToCheck = activePort ?? Port;
        var lowerHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in headers) lowerHeaders[k] = v;

        var hostHeader = lowerHeaders.GetValueOrDefault("host", "").Trim();
        if (hostHeader != $"127.0.0.1:{portToCheck}")
            return JsonReply(403, new JsonObject { ["error"] = "Host 头不合法，拒绝访问" });

        var origin = lowerHeaders.GetValueOrDefault("origin", "").Trim();
        var allowedOrigin = origin.StartsWith("chrome-extension://", StringComparison.Ordinal) ||
                            origin.StartsWith("moz-extension://", StringComparison.Ordinal);

        if (method == "OPTIONS")
        {
            if (!allowedOrigin) return JsonReply(403, new JsonObject { ["error"] = "Origin 不受信任" });
            return (204, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Access-Control-Allow-Origin"] = origin,
                ["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS",
                ["Access-Control-Allow-Headers"] = "Authorization, Content-Type",
            }, []);
        }

        var extra = allowedOrigin
            ? new Dictionary<string, string>(StringComparer.Ordinal) { ["Access-Control-Allow-Origin"] = origin }
            : new Dictionary<string, string>(StringComparer.Ordinal);

        if (method == "GET" && path == "/clip/health")
        {
            bool hasPaired;
            lock (gate) hasPaired = pairedExtensions.Count > 0;
            return JsonReply(200, new JsonObject { ["app"] = "markio", ["protocol"] = 1, ["paired"] = hasPaired }, extra);
        }

        if (!allowedOrigin) return JsonReply(403, new JsonObject { ["error"] = "只允许浏览器剪藏扩展访问" }, extra);
        if (method != "POST" || !lowerHeaders.GetValueOrDefault("content-type", "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            return JsonReply(415, new JsonObject { ["error"] = "请求格式须为 application/json" }, extra);
        if (body.Length > MaxPayloadBytes)
            return JsonReply(413, new JsonObject { ["error"] = "剪藏内容超过 20 MB 上限" }, extra);

        JsonObject? payload = null;
        try { payload = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; } catch { }

        if (path == "/clip/pair/start")
        {
            var extName = (payload?["extension"]?.GetValue<string>() ?? "").Trim();
            if (extName.Length == 0) extName = "Markio Web Clipper";
            var pairId = Guid.NewGuid().ToString("D");
            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            var session = new PendingClipPairSession(pairId, code, extName, DateTimeOffset.UtcNow.AddSeconds(120));
            lock (gate) pendingPairs[pairId] = session;
            onPairRequested?.Invoke(session);
            return JsonReply(200, new JsonObject { ["pairId"] = pairId, ["code"] = code }, extra);
        }

        if (path == "/clip/pair/confirm")
        {
            if (payload?["pairId"]?.GetValue<string>() is not { } pairId)
                return JsonReply(400, new JsonObject { ["error"] = "缺少 pairId" }, extra);

            var now = DateTimeOffset.UtcNow;
            PendingClipPairSession? approvedSession = null;
            int statusFlag;
            lock (gate)
            {
                if (!pendingPairs.TryGetValue(pairId, out var s) || s.ExpiresAt < now)
                {
                    pendingPairs.Remove(pairId);
                    statusFlag = -1;
                }
                else if (!s.Approved)
                {
                    statusFlag = 0;
                }
                else
                {
                    pendingPairs.Remove(pairId);
                    approvedSession = s;
                    statusFlag = 1;
                }
            }
            if (statusFlag < 0) return JsonReply(410, new JsonObject { ["error"] = "配对已过期" }, extra);
            if (statusFlag == 0) return JsonReply(202, new JsonObject { ["status"] = "pending" }, extra);

            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var tokenHash = Digest.Hex(token);
            lock (gate)
            {
                pairedExtensions.Add(new PairedClipExtension(Guid.NewGuid().ToString("D"), approvedSession!.ExtensionName, tokenHash, now));
                PersistPairedLocked();
            }
            return JsonReply(200, new JsonObject { ["status"] = "approved", ["token"] = token }, extra);
        }

        if (path == "/clip/save")
        {
            var auth = lowerHeaders.GetValueOrDefault("authorization", "");
            if (!auth.StartsWith("Bearer ", StringComparison.Ordinal))
                return JsonReply(401, new JsonObject { ["error"] = "未配对或缺少口令" }, extra);

            var tokenHash = Digest.Hex(auth["Bearer ".Length..].Trim());
            bool valid;
            lock (gate) valid = pairedExtensions.Any(p => p.TokenHash == tokenHash);
            if (!valid) return JsonReply(401, new JsonObject { ["error"] = "配对口令无效或已撤销" }, extra);

            var url = payload?["url"]?.GetValue<string>() ?? "";
            if (url.Length == 0) return JsonReply(400, new JsonObject { ["error"] = "缺少网页网址" }, extra);

            var item = new ClipInboxItem(
                Via: "extension",
                Url: url,
                Base: payload?["base"]?.GetValue<string>() ?? url,
                Title: payload?["title"]?.GetValue<string>() ?? "",
                Html: payload?["html"]?.GetValue<string>() ?? "",
                Selection: payload?["selection"]?.GetValue<string>() ?? "");

            try
            {
                var savedPath = onSaveClip(item);
                return JsonReply(200, new JsonObject { ["ok"] = true, ["path"] = savedPath }, extra);
            }
            catch (Exception ex)
            {
                return JsonReply(422, new JsonObject { ["error"] = ex.Message }, extra);
            }
        }

        return JsonReply(404, new JsonObject { ["error"] = "未知接口" }, extra);
    }

    private void HandleClient(TcpClient client, int port)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            try
            {
                using var stream = client.GetStream();
                using var raw = new MemoryStream();
                var buf = new byte[16_384];
                var headerEnd = -1;
                var contentLength = 0;

                while (raw.Length < MaxPayloadBytes + 32_768)
                {
                    var n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    raw.Write(buf, 0, n);
                    if (headerEnd < 0)
                    {
                        var span = raw.GetBuffer().AsSpan(0, (int)raw.Length);
                        var idx = span.IndexOf("\r\n\r\n"u8);
                        if (idx >= 0)
                        {
                            headerEnd = idx + 4;
                            var headStr = Encoding.UTF8.GetString(span[..idx]);
                            foreach (var line in headStr.Split("\r\n"))
                            {
                                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                                    int.TryParse(line["Content-Length:".Length..].Trim(), out var cl))
                                    contentLength = cl;
                            }
                        }
                    }
                    if (headerEnd >= 0 && raw.Length >= headerEnd + contentLength) break;
                }
                if (headerEnd < 0) return;

                var allBytes = raw.GetBuffer();
                var headLines = Encoding.UTF8.GetString(allBytes, 0, headerEnd - 4).Split("\r\n");
                var reqParts = headLines[0].Split(' ');
                if (reqParts.Length < 2) return;
                var hdrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in headLines.Skip(1))
                {
                    var c = line.IndexOf(':');
                    if (c > 0) hdrs[line[..c].Trim()] = line[(c + 1)..].Trim();
                }
                var bodyLen = Math.Max(0, Math.Min(contentLength, (int)raw.Length - headerEnd));
                var body = allBytes.AsSpan(headerEnd, bodyLen).ToArray();

                var resp = HandleHttpRequest(reqParts[0], reqParts[1], hdrs, body, port);
                var statusText = resp.Status switch { 200 => "OK", 202 => "Accepted", 204 => "No Content", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
                var sb = new StringBuilder($"HTTP/1.1 {resp.Status} {statusText}\r\nContent-Length: {resp.Body.Length}\r\nConnection: close\r\n");
                foreach (var (k, v) in resp.Headers) sb.Append($"{k}: {v}\r\n");
                sb.Append("\r\n");
                stream.Write(Encoding.UTF8.GetBytes(sb.ToString()));
                if (resp.Body.Length > 0) stream.Write(resp.Body);
            }
            catch { }
        }
    }

    private void PersistPairedLocked()
    {
        if (stateFilePath is null) return;
        var arr = new JsonArray();
        foreach (var e in pairedExtensions)
        {
            arr.Add(new JsonObject
            {
                ["id"] = e.Id,
                ["extensionName"] = e.ExtensionName,
                ["tokenHash"] = e.TokenHash,
            });
        }
        try
        {
            if (Path.GetDirectoryName(stateFilePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllText(stateFilePath, arr.ToJsonString(), Encoding.UTF8);
        }
        catch { }
    }

    private static (int Status, Dictionary<string, string> Headers, byte[] Body) JsonReply(
        int status,
        JsonObject obj,
        Dictionary<string, string>? extra = null)
    {
        var hdrs = extra is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(extra, StringComparer.Ordinal);
        hdrs["Content-Type"] = "application/json; charset=utf-8";
        return (status, hdrs, Encoding.UTF8.GetBytes(obj.ToJsonString()));
    }
}

// MARK: - RSS 2.0 / RSS 1.0 (RDF) / Atom 1.0 / JSON Feed 1.1 / OPML 2.0 订阅解析与本地存储

public sealed class FeedSubscription(
    string title,
    string feedUrl,
    string siteUrl = "",
    string group = "")
{
    public string Title { get; set; } = title;
    public string FeedUrl { get; set; } = feedUrl;
    public string SiteUrl { get; set; } = siteUrl;
    public string Group { get; set; } = group;
    public string? Etag { get; set; }
    public string? LastModified { get; set; }
    public string? LastBodyHash { get; set; }
    public DateTimeOffset NextFetchAt { get; set; } = DateTimeOffset.MinValue;
    public int ConsecutiveFailures { get; set; }
    public bool IsGone { get; set; }
    public string? LastError { get; set; }
}

public sealed class FeedItem(
    string id,
    string feedUrl,
    string title,
    string url,
    string author,
    DateTimeOffset publishedAt,
    string contentHtml,
    string markdown)
{
    public string Id { get; } = id;
    public string FeedUrl { get; } = feedUrl;
    public string Title { get; set; } = title;
    public string Url { get; } = url;
    public string Author { get; } = author;
    public DateTimeOffset PublishedAt { get; } = publishedAt;
    public string ContentHtml { get; set; } = contentHtml;
    public string Markdown { get; set; } = markdown;
    public bool IsRead { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public bool IsStarred { get; set; }
}

public sealed record ParsedFeed(string Title, string SiteUrl, int? TtlMinutes, IReadOnlyList<FeedItem> Items);

public static class FeedEngine
{
    public sealed record DiscoveredFeed(string Title, string Url);

    public static ParsedFeed ParseFeed(byte[] data, string baseUrl, string? httpContentType = null) =>
        ParseFeed(WebCharset.Decode(data, httpContentType).Text, baseUrl);

    public static ParsedFeed ParseFeed(string raw, string baseUrl)
    {
        var trimmed = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith('{')) return ParseJsonFeed(trimmed, baseUrl);
        return ParseXmlFeed(trimmed, baseUrl);
    }

    public static List<FeedSubscription> ParseOpml(string raw)
    {
        var cleaned = StripXmlDeclaration(RepairDirtyXml(raw));
        var subs = new List<FeedSubscription>();
        var groupStack = new List<(int Depth, string Name)>();

        using var sr = new StringReader(cleaned);
        using var reader = XmlReader.Create(sr, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            CheckCharacters = false,
        });

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName.Equals("outline", StringComparison.OrdinalIgnoreCase))
            {
                var depth = reader.Depth;
                while (groupStack.Count > 0 && groupStack[^1].Depth >= depth) groupStack.RemoveAt(groupStack.Count - 1);

                var xmlUrl = GetAttrCaseBlind(reader, "xmlUrl");
                var title = (GetAttrCaseBlind(reader, "title") ?? GetAttrCaseBlind(reader, "text") ?? "").Trim();
                var htmlUrl = (GetAttrCaseBlind(reader, "htmlUrl") ?? "").Trim();

                if (!string.IsNullOrWhiteSpace(xmlUrl))
                {
                    var group = groupStack.Count > 0 ? groupStack[^1].Name : "";
                    subs.Add(new FeedSubscription(title.Length == 0 ? xmlUrl.Trim() : title, xmlUrl.Trim(), htmlUrl, group));
                }
                else if (title.Length > 0 && !reader.IsEmptyElement)
                {
                    groupStack.Add((depth, title));
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName.Equals("outline", StringComparison.OrdinalIgnoreCase))
            {
                var depth = reader.Depth;
                while (groupStack.Count > 0 && groupStack[^1].Depth >= depth) groupStack.RemoveAt(groupStack.Count - 1);
            }
        }
        return [.. subs.DistinctBy(s => s.FeedUrl, StringComparer.Ordinal)];
    }

    public static string ExportOpml(IReadOnlyList<FeedSubscription> subscriptions, string title = "Markio 订阅")
    {
        var sb = new StringBuilder($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<opml version=\"2.0\"><head><title>{PublishTreeWriter.HtmlEscape(title)}</title></head><body>\n");
        foreach (var grp in subscriptions.GroupBy(s => s.Group, StringComparer.Ordinal))
        {
            if (grp.Key.Length == 0)
            {
                foreach (var s in grp)
                {
                    var htmlAttr = s.SiteUrl.Length == 0 ? "" : $" htmlUrl=\"{PublishTreeWriter.HtmlEscape(s.SiteUrl)}\"";
                    sb.Append($"  <outline type=\"rss\" text=\"{PublishTreeWriter.HtmlEscape(s.Title)}\" title=\"{PublishTreeWriter.HtmlEscape(s.Title)}\" xmlUrl=\"{PublishTreeWriter.HtmlEscape(s.FeedUrl)}\"{htmlAttr}/>\n");
                }
            }
            else
            {
                sb.Append($"  <outline text=\"{PublishTreeWriter.HtmlEscape(grp.Key)}\" title=\"{PublishTreeWriter.HtmlEscape(grp.Key)}\">\n");
                foreach (var s in grp)
                {
                    var htmlAttr = s.SiteUrl.Length == 0 ? "" : $" htmlUrl=\"{PublishTreeWriter.HtmlEscape(s.SiteUrl)}\"";
                    sb.Append($"    <outline type=\"rss\" text=\"{PublishTreeWriter.HtmlEscape(s.Title)}\" title=\"{PublishTreeWriter.HtmlEscape(s.Title)}\" xmlUrl=\"{PublishTreeWriter.HtmlEscape(s.FeedUrl)}\"{htmlAttr}/>\n");
                }
                sb.Append("  </outline>\n");
            }
        }
        sb.Append("</body></opml>\n");
        return sb.ToString();
    }

    public static List<DiscoveredFeed> DiscoverFeedUrls(string inHtml, string pageUrl)
    {
        var dom = MiniDom.Parse(inHtml);
        var baseHref = WebClipper.FindFirst(dom, el => el.Tag == "base" && el.Attrs.TryGetValue("href", out var h) && h.Length > 0)?.Attrs.GetValueOrDefault("href");
        HashSet<string> mimes = new(["application/rss+xml", "application/atom+xml", "application/feed+json", "application/json"], StringComparer.OrdinalIgnoreCase);
        var found = new List<DiscoveredFeed>();

        foreach (var link in WebClipper.CollectAll(dom, el => el.Tag == "link"))
        {
            var rels = link.Attrs.GetValueOrDefault("rel", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (!rels.Contains("alternate", StringComparer.OrdinalIgnoreCase)) continue;
            var mime = link.Attrs.GetValueOrDefault("type", "").Split(';', 2)[0].Trim();
            if (mimes.Contains(mime) && link.Attrs.TryGetValue("href", out var href) && href.Length > 0)
            {
                var resolved = WebClipper.ResolveRelativeUrl(href, pageUrl, baseHref);
                if (!found.Any(f => f.Url == resolved))
                    found.Add(new DiscoveredFeed(link.Attrs.GetValueOrDefault("title", ""), resolved));
            }
        }
        return found;
    }

    private static ParsedFeed ParseJsonFeed(string raw, string baseUrl)
    {
        JsonObject? obj = null;
        try { obj = JsonNode.Parse(raw) as JsonObject; } catch { }
        if (obj is null || !(obj["version"]?.GetValue<string>() ?? "").StartsWith("https://jsonfeed.org/version/", StringComparison.Ordinal))
            throw new ImportTrouble.Corrupted("不是合法的 JSON Feed");

        var feedTitle = (obj["title"]?.GetValue<string>() ?? "").Trim();
        var homeUrl = obj["home_page_url"]?.GetValue<string>() is { } hp ? WebClipper.ResolveRelativeUrl(hp, baseUrl) : "";
        var items = new List<FeedItem>();

        if (obj["items"] is JsonArray rawItems)
        {
            foreach (var it in rawItems.OfType<JsonObject>())
            {
                var id = it["id"]?.ToString() ?? "";
                var url = it["url"]?.GetValue<string>() is { } u ? WebClipper.ResolveRelativeUrl(u, baseUrl)
                    : it["external_url"]?.GetValue<string>() is { } eu ? WebClipper.ResolveRelativeUrl(eu, baseUrl) : "";
                var title = (it["title"]?.GetValue<string>() ?? "").Trim();
                var author = (it["authors"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["name"]?.GetValue<string>()
                    ?? (it["author"] as JsonObject)?["name"]?.GetValue<string>() ?? "";
                var pubStr = it["date_published"]?.GetValue<string>() ?? it["date_modified"]?.GetValue<string>() ?? "";
                var pubDate = ParseFeedDate(pubStr) ?? DateTimeOffset.UtcNow;

                string contentHtml, markdown;
                if (it["content_html"]?.GetValue<string>() is { Length: > 0 } htmlVal)
                {
                    contentHtml = SanitizeFeedHtml(htmlVal, url.Length == 0 ? baseUrl : url);
                    markdown = HtmlPaste.Convert(contentHtml).Markdown;
                }
                else
                {
                    var txt = it["content_text"]?.GetValue<string>() ?? it["summary"]?.GetValue<string>() ?? "";
                    contentHtml = $"<p>{PublishTreeWriter.HtmlEscape(txt)}</p>";
                    markdown = txt;
                }
                var finalId = id.Length > 0 ? id : url.Length > 0 ? WebClipper.NormalizeUrl(url) : Digest.Hex($"{title}|{pubStr}");
                var finalTitle = title.Length > 0 ? title : markdown.Split('\n')[0].Trim() is { Length: > 0 } l0 ? l0[..Math.Min(40, l0.Length)] : "无题";
                items.Add(new FeedItem(finalId, baseUrl, finalTitle, url, author, pubDate, contentHtml, markdown));
            }
        }
        return new ParsedFeed(feedTitle, homeUrl, null, items);
    }

    private sealed class RawXmlEntry
    {
        public string Id = "", Title = "", Link = "", Author = "", Date = "", Desc = "", Encoded = "", XmlBase = "";
        public bool GuidPerma = true;
    }

    private static ParsedFeed ParseXmlFeed(string raw, string baseUrl)
    {
        var cleaned = StripXmlDeclaration(RepairDirtyXml(raw));
        var recognized = false;
        var kind = "";
        var feedTitle = "";
        var siteUrl = "";
        int? ttl = null;
        var entries = new List<RawXmlEntry>();
        RawXmlEntry? cur = null;
        var inEntryAuthor = false;
        var inFeedAuthor = false;
        var baseStack = new List<string> { baseUrl };

        using var sr = new StringReader(cleaned);
        using var reader = XmlReader.Create(sr, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            CheckCharacters = false,
        });

        var currentLocal = "";
        var currentNs = "";
        var textBuf = new StringBuilder();

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var local = reader.LocalName.ToLowerInvariant();
                var ns = reader.NamespaceURI.ToLowerInvariant();
                var isEmpty = reader.IsEmptyElement;
                var inherited = baseStack[^1];
                var ownBase = reader.GetAttribute("xml:base") is { Length: > 0 } xb ? WebClipper.ResolveRelativeUrl(xb, inherited) : inherited;
                baseStack.Add(ownBase);

                if (!recognized)
                {
                    if (local == "rss") { recognized = true; kind = "rss"; }
                    else if (local == "rdf") { recognized = true; kind = "rdf"; }
                    else if (local == "feed") { recognized = true; kind = "atom"; }
                    if (isEmpty) baseStack.RemoveAt(baseStack.Count - 1);
                    continue;
                }

                textBuf.Clear();
                currentLocal = local;
                currentNs = ns;

                if (kind is "rss" or "rdf" && local == "item")
                {
                    var about = reader.GetAttribute("about", "http://www.w3.org/1999/02/22-rdf-syntax-ns#") ?? reader.GetAttribute("rdf:about") ?? "";
                    cur = new RawXmlEntry { Id = about, XmlBase = ownBase };
                }
                else if (kind == "atom" && local == "entry")
                {
                    cur = new RawXmlEntry { XmlBase = ownBase };
                }
                else if (local == "author" && !isEmpty)
                {
                    if (cur is not null) inEntryAuthor = true;
                    else inFeedAuthor = true;
                }
                else if (kind == "atom" && local == "link")
                {
                    var rel = (reader.GetAttribute("rel") ?? "alternate").ToLowerInvariant();
                    var href = reader.GetAttribute("href");
                    if (rel == "alternate" && !string.IsNullOrEmpty(href))
                    {
                        var resolved = WebClipper.ResolveRelativeUrl(href, ownBase);
                        if (cur is not null) { if (cur.Link.Length == 0) cur.Link = resolved; }
                        else if (siteUrl.Length == 0) siteUrl = resolved;
                    }
                }
                else if (local == "guid" && string.Equals(reader.GetAttribute("isPermaLink"), "false", StringComparison.OrdinalIgnoreCase))
                {
                    if (cur is not null) cur.GuidPerma = false;
                }

                if (isEmpty) baseStack.RemoveAt(baseStack.Count - 1);
            }
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                textBuf.Append(reader.Value);
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                var local = reader.LocalName.ToLowerInvariant();
                var ns = reader.NamespaceURI.ToLowerInvariant();
                var curBase = baseStack.Count > 1 ? baseStack[^1] : baseUrl;
                if (baseStack.Count > 1) baseStack.RemoveAt(baseStack.Count - 1);
                var v = textBuf.ToString().Trim();

                if (local == "author")
                {
                    if (cur is not null) { if (v.Length > 0 && cur.Author.Length == 0) cur.Author = v; inEntryAuthor = false; }
                    else inFeedAuthor = false;
                    textBuf.Clear();
                    continue;
                }
                if ((kind is "rss" or "rdf" && local == "item") || (kind == "atom" && local == "entry"))
                {
                    if (cur is not null) entries.Add(cur);
                    cur = null;
                    textBuf.Clear();
                    continue;
                }
                if (cur is not null)
                {
                    if (inEntryAuthor && local == "name" && v.Length > 0) cur.Author = v;
                    else if ((local == "guid" || (kind == "atom" && local == "id")) && v.Length > 0) cur.Id = v;
                    else if (local == "title") cur.Title = WebClipper.DomText(MiniDom.Parse(v));
                    else if (local == "link" && kind != "atom" && v.Length > 0) cur.Link = WebClipper.ResolveRelativeUrl(v, curBase);
                    else if ((local == "creator" || (ns.Contains("dc/elements", StringComparison.Ordinal) && local == "creator")) && v.Length > 0) cur.Author = v;
                    else if (local is "pubdate" or "published" or "date" && cur.Date.Length == 0) cur.Date = v;
                    else if (local == "updated" && cur.Date.Length == 0) cur.Date = v;
                    else if ((local == "encoded" || (kind == "atom" && local == "content")) && v.Length > 0) cur.Encoded = v;
                    else if (local is "description" or "summary" && v.Length > 0) cur.Desc = v;
                }
                else if (!inFeedAuthor)
                {
                    if (local == "title" && feedTitle.Length == 0) feedTitle = WebClipper.DomText(MiniDom.Parse(v));
                    else if (local == "link" && kind != "atom" && siteUrl.Length == 0 && v.Length > 0) siteUrl = WebClipper.ResolveRelativeUrl(v, curBase);
                    else if (local == "ttl" && int.TryParse(v, out var parsedTtl) && parsedTtl > 0) ttl = parsedTtl;
                }
                textBuf.Clear();
                _ = currentLocal;
                _ = currentNs;
            }
        }

        if (!recognized) throw new ImportTrouble.Corrupted("未知的 XML 订阅格式");

        var outItems = entries.Select(e =>
        {
            var link = e.Link;
            if (link.Length == 0 && e.GuidPerma && (e.Id.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || e.Id.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                link = e.Id;
            var itemId = e.Id.Length > 0 ? e.Id : link.Length > 0 ? WebClipper.NormalizeUrl(link) : Digest.Hex($"{e.Title}|{e.Date}");
            var rawBody = e.Encoded.Length > 0 ? e.Encoded : e.Desc;
            var itemBase = link.Length > 0 ? link : e.XmlBase.Length > 0 ? e.XmlBase : baseUrl;
            var safeHtml = SanitizeFeedHtml(rawBody, itemBase);
            return new FeedItem(
                itemId,
                baseUrl,
                e.Title.Length > 0 ? e.Title : link.Length > 0 ? link : "无题",
                link,
                e.Author,
                ParseFeedDate(e.Date) ?? DateTimeOffset.UtcNow,
                safeHtml,
                HtmlPaste.Convert(safeHtml).Markdown);
        }).ToList();

        return new ParsedFeed(feedTitle, siteUrl, ttl, outItems);
    }

    internal static string SanitizeFeedHtml(string html, string baseUrl, bool keepRemoteImages = true)
    {
        HashSet<string> forbidden = ["script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "link", "meta", "form"];
        MiniDom.Element? Clean(MiniDom.Element el)
        {
            if (forbidden.Contains(el.Tag)) return null;
            if (el.Tag == "img" && !keepRemoteImages) return null;
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in el.Attrs)
            {
                var lk = k.ToLowerInvariant();
                if (lk.StartsWith("on", StringComparison.Ordinal) || lk == "style") continue;
                if (lk is "href" or "src" && v.Trim().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) continue;
                attrs[k] = lk is "href" or "src" ? WebClipper.ResolveRelativeUrl(v, baseUrl) : v;
            }
            var kids = new List<MiniDom.Node>();
            foreach (var c in el.Children)
            {
                if (c is MiniDom.Node.Text) kids.Add(c);
                else if (c is MiniDom.Node.Elem(var sub) && Clean(sub) is { } cs) kids.Add(new MiniDom.Node.Elem(cs));
            }
            return new MiniDom.Element(el.Tag, attrs, kids);
        }
        return Clean(MiniDom.Parse(html)) is { } root ? WebClipper.SerializeChildren(root.Children) : "";
    }

    private static string? GetAttrCaseBlind(XmlReader reader, string name)
    {
        if (!reader.HasAttributes) return null;
        for (var i = 0; i < reader.AttributeCount; i++)
        {
            reader.MoveToAttribute(i);
            if (reader.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                var v = reader.Value;
                reader.MoveToElement();
                return v;
            }
        }
        reader.MoveToElement();
        return null;
    }

    private static string StripXmlDeclaration(string xml)
    {
        var t = xml.Trim();
        if (t.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            var end = t.IndexOf("?>", StringComparison.Ordinal);
            if (end >= 0) return t[(end + 2)..];
        }
        return t;
    }

    private static string RepairDirtyXml(string xml)
    {
        var sb = new StringBuilder(xml.Length);
        foreach (var ch in xml)
            if (ch is '\t' or '\n' or '\r' or >= ' ') sb.Append(ch);
        return sb.ToString()
            .Replace("&nbsp;", "&#160;", StringComparison.Ordinal)
            .Replace("&mdash;", "&#8212;", StringComparison.Ordinal)
            .Replace("&ndash;", "&#8211;", StringComparison.Ordinal)
            .Replace("&hellip;", "&#8230;", StringComparison.Ordinal)
            .Replace("&copy;", "&#169;", StringComparison.Ordinal);
    }

    public static DateTimeOffset? ParseFeedDate(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return null;
        if (HttpDate.Read(s) is { } hd) return hd;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) return dto;
        return null;
    }
}

public sealed class FeedStore
{
    private readonly Lock gate = new();
    private readonly List<FeedSubscription> subscriptions = [];
    private readonly Dictionary<string, List<FeedItem>> itemsByFeed = new(StringComparer.Ordinal);
    public string StorageDirectory { get; }

    public FeedStore(string storageDirectory)
    {
        StorageDirectory = storageDirectory;
        Directory.CreateDirectory(storageDirectory);
    }

    public bool HasSubscriptions { get { lock (gate) return subscriptions.Count > 0; } }
    public List<FeedSubscription> AllSubscriptions { get { lock (gate) return [.. subscriptions]; } }

    public List<FeedItem> Items(string? feedUrl = null)
    {
        lock (gate)
        {
            var src = feedUrl is not null
                ? (itemsByFeed.GetValueOrDefault(feedUrl) ?? [])
                : itemsByFeed.Values.SelectMany(x => x);
            return [.. src.OrderByDescending(i => i.PublishedAt)];
        }
    }

    public void AddSubscription(FeedSubscription sub)
    {
        lock (gate)
        {
            if (!subscriptions.Any(s => s.FeedUrl == sub.FeedUrl)) subscriptions.Add(sub);
        }
    }

    public void RemoveSubscription(string feedUrl)
    {
        lock (gate)
        {
            subscriptions.RemoveAll(s => s.FeedUrl == feedUrl);
            itemsByFeed.Remove(feedUrl);
        }
    }

    public void MarkRead(string feedUrl, string itemId, bool isRead = true, DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        lock (gate)
        {
            if (itemsByFeed.TryGetValue(feedUrl, out var list) && list.FirstOrDefault(i => i.Id == itemId) is { } it)
            {
                it.IsRead = isRead;
                it.ReadAt = isRead ? ts : null;
            }
        }
    }

    public void ToggleStar(string feedUrl, string itemId)
    {
        lock (gate)
        {
            if (itemsByFeed.TryGetValue(feedUrl, out var list) && list.FirstOrDefault(i => i.Id == itemId) is { } it)
                it.IsStarred = !it.IsStarred;
        }
    }

    public void PruneOldItems(DateTimeOffset? now = null)
    {
        var cutoff = (now ?? DateTimeOffset.UtcNow).AddDays(-30);
        lock (gate)
        {
            foreach (var key in itemsByFeed.Keys.ToList())
            {
                var kept = itemsByFeed[key].Where(item => item.IsStarred || !(item.IsRead && item.ReadAt is { } r && r < cutoff)).ToList();
                var starred = kept.Where(i => i.IsStarred);
                var unstarred = kept.Where(i => !i.IsStarred).OrderByDescending(i => i.PublishedAt).Take(500);
                itemsByFeed[key] = [.. starred, .. unstarred];
            }
        }
    }

    public Dictionary<string, string> ConditionalHeaders(string feedUrl)
    {
        var hdrs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Accept"] = "application/feed+json, application/atom+xml, application/rss+xml, application/xml;q=0.9, */*;q=0.1",
            ["User-Agent"] = "Markio/2.0",
        };
        FeedSubscription? sub;
        lock (gate) sub = subscriptions.FirstOrDefault(s => s.FeedUrl == feedUrl);
        if (sub is not null)
        {
            if (!string.IsNullOrEmpty(sub.Etag)) hdrs["If-None-Match"] = sub.Etag;
            if (!string.IsNullOrEmpty(sub.LastModified)) hdrs["If-Modified-Since"] = sub.LastModified;
        }
        return hdrs;
    }

    public int ApplyFetchResponse(
        string feedUrl,
        int status,
        IReadOnlyDictionary<string, string> headers,
        byte[] body,
        DateTimeOffset? now = null,
        long defaultIntervalSeconds = 3600)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        var lower = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in headers) lower[k] = v;

        lock (gate)
        {
            if (subscriptions.FirstOrDefault(s => s.FeedUrl == feedUrl) is not { } sub) return 0;

            if (status == 410)
            {
                sub.IsGone = true;
                sub.LastError = "对方已关闭此订阅源（410）";
                sub.NextFetchAt = DateTimeOffset.MaxValue;
                return 0;
            }
            if (status == 304)
            {
                sub.ConsecutiveFailures = 0;
                sub.LastError = null;
                sub.NextFetchAt = ts.AddSeconds(NextDelay(lower, null, defaultIntervalSeconds));
                return 0;
            }
            if (status is 429 or 503)
            {
                sub.ConsecutiveFailures++;
                var retrySec = long.TryParse(lower.GetValueOrDefault("retry-after", "").Trim(), out var rs) ? rs : 4 * 3600L;
                sub.NextFetchAt = ts.AddSeconds(Math.Clamp(retrySec, 60L, 86_400L));
                return 0;
            }
            if (status is < 200 or > 299)
            {
                sub.ConsecutiveFailures++;
                var expHours = (long)Math.Min(24.0, Math.Pow(2.0, Math.Max(0, sub.ConsecutiveFailures - 1)));
                sub.NextFetchAt = ts.AddSeconds(expHours * 3600L);
                return 0;
            }

            var bodyHash = Digest.Version(body);
            if (sub.LastBodyHash == bodyHash)
            {
                sub.ConsecutiveFailures = 0;
                if (lower.TryGetValue("etag", out var et0)) sub.Etag = et0;
                if (lower.TryGetValue("last-modified", out var lm0)) sub.LastModified = lm0;
                sub.NextFetchAt = ts.AddSeconds(NextDelay(lower, null, defaultIntervalSeconds));
                return 0;
            }

            ParsedFeed parsed;
            try { parsed = FeedEngine.ParseFeed(body, feedUrl, lower.GetValueOrDefault("content-type")); }
            catch { sub.ConsecutiveFailures++; return 0; }

            if (sub.Title.Length == 0 || sub.Title == sub.FeedUrl) sub.Title = parsed.Title;
            if (sub.SiteUrl.Length == 0) sub.SiteUrl = parsed.SiteUrl;
            sub.Etag = lower.GetValueOrDefault("etag");
            sub.LastModified = lower.GetValueOrDefault("last-modified");
            sub.LastBodyHash = bodyHash;
            sub.ConsecutiveFailures = 0;
            sub.NextFetchAt = ts.AddSeconds(NextDelay(lower, parsed.TtlMinutes, defaultIntervalSeconds));

            if (!itemsByFeed.TryGetValue(feedUrl, out var existing)) itemsByFeed[feedUrl] = existing = [];
            var added = 0;
            foreach (var incoming in parsed.Items)
            {
                if (existing.FirstOrDefault(i => i.Id == incoming.Id) is { } prev)
                {
                    prev.Title = incoming.Title;
                    prev.ContentHtml = incoming.ContentHtml;
                    prev.Markdown = incoming.Markdown;
                }
                else
                {
                    existing.Add(incoming);
                    added++;
                }
            }
            return added;
        }
    }

    public (string SuggestedFileName, string Markdown) RenderNoteMarkdownForKeeping(FeedItem item, string clippedIso)
    {
        string subTitle;
        lock (gate) subTitle = subscriptions.FirstOrDefault(s => s.FeedUrl == item.FeedUrl)?.Title ?? "";
        var shanghai = item.PublishedAt.ToOffset(TimeSpan.FromHours(8));
        var pubDate = shanghai.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var clip = new ClipExtraction(
            NormalizedUrl: item.Url.Length == 0 ? item.FeedUrl : WebClipper.NormalizeUrl(item.Url),
            Title: item.Title,
            Author: item.Author,
            Site: subTitle,
            Published: pubDate,
            MarkdownBody: item.Markdown);
        return ($"{ImportNames.CleanSegment(item.Title, "订阅留存")}.md", WebClipper.FormatClippedMarkdown(clip, clippedIso));
    }

    private static long NextDelay(Dictionary<string, string> lower, int? ttlMinutes, long baseSec)
    {
        var sec = baseSec;
        if (lower.TryGetValue("cache-control", out var cc))
        {
            foreach (var part in cc.ToLowerInvariant().Split(','))
            {
                var kv = part.Trim().Split('=', 2);
                if (kv.Length == 2 && kv[0] == "max-age" && long.TryParse(kv[1], out var ma))
                    sec = Math.Max(sec, ma);
            }
        }
        if (ttlMinutes is { } ttl && ttl > 0) sec = Math.Max(sec, ttl * 60L);
        return Math.Clamp(sec, 900L, 86_400L);
    }
}
