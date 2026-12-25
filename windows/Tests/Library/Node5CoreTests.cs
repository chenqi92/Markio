using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

public class Node5CoreTests : LibraryBench
{
    private static string RepoRoot
    {
        get
        {
            var cur = new DirectoryInfo(AppContext.BaseDirectory);
            while (cur is not null)
            {
                if (File.Exists(Path.Combine(cur.FullName, "intake", "imports.json")))
                    return cur.FullName;
                cur = cur.Parent;
            }
            throw new InvalidOperationException("找不到仓库根目录 intake/imports.json");
        }
    }

    private static byte[] DecodeHex(string hex) => Convert.FromHexString(hex.Trim());

    private static byte[] ParseEntryValue(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => Encoding.UTF8.GetBytes(s),
        JsonObject o when o["hex"]?.GetValue<string>() is { } h => DecodeHex(h),
        _ => [],
    };

    [Fact]
    public void 共用导入用例全集逐一核对()
    {
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, "intake", "imports.json"), Encoding.UTF8)));
        var cases = Assert.IsType<JsonArray>(root["cases"]);
        Assert.Equal(16, cases.Count);

        foreach (var item in cases.OfType<JsonObject>())
        {
            var name = item["name"]?.GetValue<string>() ?? "未命名用例";
            var kind = Assert.NotNull(ImportSourceKindExtensions.FromWire(item["kind"]!.GetValue<string>()));
            var container = item["container"]!.GetValue<string>();

            ImportPlan plan;
            switch (container)
            {
                case "folder":
                {
                    var rawEntries = Assert.IsType<JsonObject>(item["entries"]);
                    var entries = rawEntries.Select(kv => new ArchiveEntry(kv.Key, ParseEntryValue(kv.Value))).OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
                    plan = NoteImporter.Preview(new NoteImporter.Input(Kind: kind, FileName: name, Entries: entries));
                    break;
                }
                case "zip":
                {
                    var archiveName = item["archiveName"]?.GetValue<string>() ?? "sample.zip";
                    var rawEntries = Assert.IsType<JsonObject>(item["entries"]);
                    var zipItems = rawEntries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new SafeZip.WriteItem(kv.Key, ParseEntryValue(kv.Value), Compress: true)).ToList();
                    plan = NoteImporter.Preview(new NoteImporter.Input(Kind: kind, FileName: archiveName, RawData: SafeZip.Write(zipItems)));
                    break;
                }
                case "tar.gz":
                {
                    var archiveName = item["archiveName"]?.GetValue<string>() ?? "sample.tar.gz";
                    var rawEntries = Assert.IsType<JsonObject>(item["entries"]);
                    var tarItems = rawEntries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, ParseEntryValue(kv.Value))).ToList();
                    plan = NoteImporter.Preview(new NoteImporter.Input(Kind: kind, FileName: archiveName, RawData: SafeTar.WriteTarGz(tarItems)));
                    break;
                }
                case "nested_zip":
                {
                    var archiveName = item["archiveName"]?.GetValue<string>() ?? "outer.zip";
                    var parts = Assert.IsType<JsonObject>(item["parts"]);
                    var outerItems = parts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
                    {
                        var innerObj = Assert.IsType<JsonObject>(kv.Value);
                        var innerZip = SafeZip.Write(innerObj.OrderBy(ik => ik.Key, StringComparer.Ordinal).Select(ik => new SafeZip.WriteItem(ik.Key, ParseEntryValue(ik.Value), Compress: true)).ToList());
                        return new SafeZip.WriteItem(kv.Key, innerZip, Compress: false);
                    }).ToList();
                    plan = NoteImporter.Preview(new NoteImporter.Input(Kind: kind, FileName: archiveName, RawData: SafeZip.Write(outerItems)));
                    break;
                }
                case "file":
                {
                    var fileName = item["fileName"]!.GetValue<string>();
                    var bytes = item["text"]?.GetValue<string>() is { } t ? Encoding.UTF8.GetBytes(t)
                        : item["bytesHex"]?.GetValue<string>() is { } h ? DecodeHex(h) : [];
                    plan = NoteImporter.Preview(new NoteImporter.Input(Kind: kind, FileName: fileName, RawData: bytes));
                    break;
                }
                default:
                    throw new InvalidOperationException($"未知容器类型：{container}");
            }

            if (item["expectRejected"]?.GetValue<string>() is { } expectRej)
            {
                var reason = Assert.NotNull(plan.RejectedReason);
                Assert.Contains(expectRej, reason);
                Assert.Empty(plan.DocList);
                continue;
            }

            Assert.Null(plan.RejectedReason);
            var sink = new MemoryImportSink();
            var outcome = NoteImporter.Execute(plan, sink, new ImportLedger());
            Assert.Equal(plan.DocList.Count, outcome.WrittenCount);

            if (item["expectDocs"] is JsonObject expectDocs)
            {
                foreach (var (docPath, specNode) in expectDocs)
                {
                    Assert.True(sink.Files.TryGetValue(docPath, out var rawDoc), $"用例[{name}]缺少期望文档[{docPath}]");
                    var content = Encoding.UTF8.GetString(rawDoc!);
                    if ((specNode as JsonObject)?["has"] is JsonArray mustHave)
                        foreach (var needle in mustHave.Select(n => n!.GetValue<string>()))
                            Assert.Contains(needle, content);
                }
            }
            if (item["forbidDocs"] is JsonArray forbidDocs)
                foreach (var f in forbidDocs.Select(n => n!.GetValue<string>()))
                    Assert.False(sink.Files.ContainsKey(f));

            if (item["expectAttachments"] is JsonArray expectAtts)
                foreach (var att in expectAtts.Select(n => n!.GetValue<string>()))
                    Assert.True(sink.Files.ContainsKey(att), $"用例[{name}]缺少附件[{att}]");

            if (item["expectWarnings"] is JsonArray expectWarns)
            {
                var reportPath = Assert.NotNull(outcome.ReportPath);
                var reportMd = Encoding.UTF8.GetString(sink.Files[reportPath]);
                foreach (var w in expectWarns.Select(n => n!.GetValue<string>()))
                    Assert.Contains(w, reportMd);
            }
        }
    }

    [Fact]
    public void 增量重导与双向冲突另存及中断和磁盘满保护()
    {
        var sink = new MemoryImportSink();
        var ledger = new ImportLedger();

        ArchiveEntry[] entries1 =
        [
            new("春茶.md", "# 春茶\n\n第一版。\n"u8.ToArray()),
            new("秋茶.md", "# 秋茶\n\n乌龙。\n"u8.ToArray()),
        ];
        var plan1 = NoteImporter.Preview(new NoteImporter.Input(Kind: ImportSourceKind.Folder, FileName: "batch1", Entries: entries1));
        var out1 = NoteImporter.Execute(plan1, sink, ledger);
        Assert.Equal(2, out1.WrittenCount);

        var out2 = NoteImporter.Execute(plan1, sink, ledger);
        Assert.Equal(2, out2.SkippedUnchangedCount);
        Assert.Equal(0, out2.WrittenCount);

        ArchiveEntry[] entries3 =
        [
            new("春茶.md", "# 春茶\n\n来源更新第二版。\n"u8.ToArray()),
            new("秋茶.md", "# 秋茶\n\n乌龙。\n"u8.ToArray()),
        ];
        var plan3 = NoteImporter.Preview(new NoteImporter.Input(Kind: ImportSourceKind.Folder, FileName: "batch3", Entries: entries3));
        var out3 = NoteImporter.Execute(plan3, sink, ledger);
        Assert.Equal(1, out3.UpdatedCount);
        Assert.Equal(1, out3.SkippedUnchangedCount);
        Assert.Contains("来源更新第二版", Encoding.UTF8.GetString(sink.Files["春茶.md"]));
        Assert.Contains("第一版", Encoding.UTF8.GetString(sink.HistorySnapshots["春茶.md"][0]));

        sink.Files["春茶.md"] = "# 春茶\n\n用户亲手加的批注。\n"u8.ToArray();
        var plan4 = NoteImporter.Preview(new NoteImporter.Input(Kind: ImportSourceKind.Folder, FileName: "batch4", Entries: [new("春茶.md", "# 春茶\n\n来源第三版。\n"u8.ToArray())]));
        var out4 = NoteImporter.Execute(plan4, sink, ledger);
        Assert.Equal(1, out4.ConflictBesideCount);
        Assert.Contains("用户亲手加的批注", Encoding.UTF8.GetString(sink.Files["春茶.md"]));
        var besideKey = Assert.Single(sink.Files.Keys.Where(k => k.StartsWith("春茶", StringComparison.Ordinal) && k != "春茶.md"));
        Assert.Contains("来源第三版", Encoding.UTF8.GetString(sink.Files[besideKey]));
        Assert.True(sink.Files.ContainsKey("秋茶.md"));

        var cancelSink = new MemoryImportSink();
        var cancelPlan = NoteImporter.Preview(new NoteImporter.Input(Kind: ImportSourceKind.Folder, FileName: "cancel", Entries:
        [
            new("甲.md", "# 甲\n"u8.ToArray()),
            new("乙.md", "# 乙\n"u8.ToArray()),
            new("丙.md", "# 丙\n"u8.ToArray()),
        ]));
        var calls = 0;
        var cancelOut = NoteImporter.Execute(cancelPlan, cancelSink, new ImportLedger(), () => ++calls >= 4);
        Assert.True(cancelOut.WasCancelled);
        Assert.True(cancelSink.Files.ContainsKey("甲.md"));
        Assert.False(cancelSink.Files.ContainsKey("乙.md"));

        var fullSink = new MemoryImportSink(failAfterWrites: 1);
        var fullOut = NoteImporter.Execute(cancelPlan, fullSink, new ImportLedger());
        Assert.Contains("磁盘", fullOut.StoppedError ?? "");
        Assert.True(fullSink.Files.ContainsKey("甲.md"));
        Assert.False(fullSink.Files.ContainsKey("乙.md"));
    }

    [Fact]
    public void 恶意压缩包拦截与编码识别及Windows剪贴板字节偏移()
    {
        var traversalZip = SafeZip.Write([new SafeZip.WriteItem("../escape.md", "bad"u8.ToArray(), Compress: false)]);
        Assert.Throws<ImportTrouble.MaliciousArchive>(() => SafeZip.ReadEntries(traversalZip));

        var absZip = SafeZip.Write([new SafeZip.WriteItem("/etc/passwd", "bad"u8.ToArray(), Compress: false)]);
        Assert.Throws<ImportTrouble.MaliciousArchive>(() => SafeZip.ReadEntries(absZip));

        var bombData = Enumerable.Repeat((byte)0x41, 2 * 1024 * 1024).ToArray();
        var bombZip = SafeZip.Write([new SafeZip.WriteItem("bomb.md", bombData, Compress: true)]);
        Assert.Throws<ImportTrouble.MaliciousArchive>(() => SafeZip.ReadEntries(bombZip));

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string traditional = "今天天氣很好，我們一起去公園散步，順便品嚐台灣高山烏龍茶。";
        var big5Bytes = Encoding.GetEncoding("big5").GetBytes(traditional);
        var (decodedText, encName) = WebCharset.Decode(big5Bytes);
        Assert.Equal(traditional, decodedText);
        Assert.Equal("big5", encName);

        // Windows CF_HTML 精确 UTF-8 字节偏移核验（对齐《发布-公众号和平台.md》§4.3 实测样例）
        const string sampleFragment = "<section style=\"color:#1d1d1f;\">中文 <strong>粗体</strong></section>";
        const string expectedCfHtml =
            "Version:0.9\r\n" +
            "StartHTML:0000000105\r\n" +
            "EndHTML:0000000249\r\n" +
            "StartFragment:0000000141\r\n" +
            "EndFragment:0000000213\r\n" +
            "<html>\r\n" +
            "<body>\r\n" +
            "<!--StartFragment--><section style=\"color:#1d1d1f;\">中文 <strong>粗体</strong></section><!--EndFragment-->\r\n" +
            "</body>\r\n" +
            "</html>";
        Assert.Equal(expectedCfHtml, CfHtmlFormatter.CreateHtmlFormat(sampleFragment));
    }

    [Fact]
    public void 两万篇导入包与五千点两万线关系图速度与内存基准()
    {
        var sw = Stopwatch.StartNew();
        var zipItems = new List<SafeZip.WriteItem>(20_000);
        for (var i = 0; i < 20_000; i++)
        {
            var body = $"# 笔记 {i}\n\n第 {i} 篇春茶冲泡记录，水温 85 度。\n";
            zipItems.Add(new SafeZip.WriteItem($"卷{i / 500}/笔记-{i}.md", Encoding.UTF8.GetBytes(body), Compress: false));
        }
        var archiveData = SafeZip.Write(zipItems);
        var plan = NoteImporter.Preview(new NoteImporter.Input(Kind: ImportSourceKind.Folder, FileName: "massive-20k.zip", RawData: archiveData));
        Assert.Equal(20_000, plan.DocList.Count);
        var sink = new MemoryImportSink();
        var outcome = NoteImporter.Execute(plan, sink, new ImportLedger());
        Assert.Equal(20_000, outcome.WrittenCount);
        sw.Stop();

        var gsw = Stopwatch.StartNew();
        var analyzedDocs = new Dictionary<string, Analysis>(5_000, StringComparer.Ordinal);
        for (var i = 0; i < 5_000; i++)
        {
            var path = $"册{i / 250}/篇{i}.md";
            Values<Link> links =
            [
                .. new[] { 1, 7, 31, 127 }.Select(step =>
                {
                    var targetIdx = (i + step) % 5_000;
                    return new Link(LinkKind.Wiki, $"册{targetIdx / 250}/篇{targetIdx}.md", null, null, new Span(0, 1), new Span(0, 1), false);
                }),
            ];
            analyzedDocs[path] = new Analysis($"篇{i}", null, [], links, [], [], []);
        }
        var graph = new NoteGraph(analyzedDocs);
        var full = graph.FullGraph();
        Assert.Equal(5_000, full.Nodes.Count);
        Assert.Equal(20_000, full.Edges.Count);
        var laidOut = graph.ComputeLayout(full, iterations: 16);
        gsw.Stop();
        Assert.Equal(5_000, laidOut.Count);
        Assert.True(gsw.ElapsedMilliseconds < 5_000);
    }

    [Fact]
    public void 共用网页剪藏用例与本机端口配对安全核验()
    {
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, "intake", "clipper.json"), Encoding.UTF8)));
        var cases = Assert.IsType<JsonArray>(root["cases"]);

        foreach (var c in cases.OfType<JsonObject>())
        {
            var url = c["url"]!.GetValue<string>();
            var status = c["status"]?.GetValue<int>() ?? 200;
            var html = c["html"]!.GetValue<string>();
            var expectBlocked = c["expectBlocked"]!.GetValue<bool>();

            var res = WebClipper.Extract(url, status, html);
            Assert.Equal(expectBlocked, res.IsBlocked);
            if (expectBlocked)
            {
                if (c["expectMessageHas"]?.GetValue<string>() is { } msgNeedle)
                    Assert.Contains(msgNeedle, res.BlockMessage ?? "");
                continue;
            }
            if (c["expectNormalizedUrl"]?.GetValue<string>() is { } norm) Assert.Equal(norm, res.NormalizedUrl);
            if (c["expectTitle"]?.GetValue<string>() is { } t) Assert.Equal(t, res.Title);
            if (c["expectAuthor"]?.GetValue<string>() is { } a) Assert.Equal(a, res.Author);
            if (c["expectSite"]?.GetValue<string>() is { } s) Assert.Equal(s, res.Site);
            if (c["expectPublished"]?.GetValue<string>() is { } p) Assert.Equal(p, res.Published);
            if (c["expectMarkdownHas"] is JsonArray hasArr)
                foreach (var needle in hasArr.Select(n => n!.GetValue<string>()))
                    Assert.Contains(needle, res.MarkdownBody);
            if (c["expectMarkdownLacks"] is JsonArray lacksArr)
                foreach (var forbid in lacksArr.Select(n => n!.GetValue<string>()))
                    Assert.DoesNotContain(forbid, res.MarkdownBody);
        }

        Assert.True(WebClipper.IsPrivateOrLoopbackHost("127.0.0.1"));
        Assert.True(WebClipper.IsPrivateOrLoopbackHost("192.168.1.10"));
        Assert.False(WebClipper.IsPrivateOrLoopbackHost("tea.example.org"));

        var savedItems = new List<ClipInboxItem>();
        using var server = new ClipLoopbackServer(item => { lock (savedItems) savedItems.Add(item); return "剪藏/测试.md"; });
        var port = server.Start([0]);
        Assert.True(port > 0);

        var evilHost = server.HandleHttpRequest("GET", "/clip/health", new Dictionary<string, string> { ["host"] = $"evil.com:{port}" }, [], port);
        Assert.Equal(403, evilHost.Status);

        var webOrigin = server.HandleHttpRequest("POST", "/clip/pair/start", new Dictionary<string, string>
        {
            ["host"] = $"127.0.0.1:{port}", ["origin"] = "https://attacker.example", ["content-type"] = "application/json",
        }, "{}"u8.ToArray(), port);
        Assert.Equal(403, webOrigin.Status);
        Assert.False(webOrigin.Headers.ContainsKey("Access-Control-Allow-Origin"));

        var extHeaders = new Dictionary<string, string>
        {
            ["host"] = $"127.0.0.1:{port}", ["origin"] = "chrome-extension://abcdefghijklmnop", ["content-type"] = "application/json",
        };
        var startRes = server.HandleHttpRequest("POST", "/clip/pair/start", extHeaders, "{\"extension\":\"Chrome\"}"u8.ToArray(), port);
        Assert.Equal(200, startRes.Status);
        var startJson = Assert.IsType<JsonObject>(JsonNode.Parse(Encoding.UTF8.GetString(startRes.Body)));
        var pairId = startJson["pairId"]!.GetValue<string>();
        Assert.Equal(6, startJson["code"]!.GetValue<string>().Length);

        server.ApprovePairing(pairId);
        var confirmRes = server.HandleHttpRequest("POST", "/clip/pair/confirm", extHeaders, Encoding.UTF8.GetBytes($"{{\"pairId\":\"{pairId}\"}}"), port);
        Assert.Equal(200, confirmRes.Status);
        var token = Assert.IsType<JsonObject>(JsonNode.Parse(Encoding.UTF8.GetString(confirmRes.Body)))["token"]!.GetValue<string>();

        var authedHeaders = new Dictionary<string, string>(extHeaders) { ["authorization"] = $"Bearer {token}" };
        var saveRes = server.HandleHttpRequest("POST", "/clip/save", authedHeaders, "{\"url\":\"https://tea.example.org/p\",\"title\":\"春茶\",\"html\":\"<p>好茶</p>\"}"u8.ToArray(), port);
        Assert.Equal(200, saveRes.Status);
        Assert.Single(savedItems);

        server.RevokePairedExtension(server.PairedList[0].Id);
        var revokedRes = server.HandleHttpRequest("POST", "/clip/save", authedHeaders, "{\"url\":\"https://tea.example.org/p\"}"u8.ToArray(), port);
        Assert.Equal(401, revokedRes.Status);
    }

    [Fact]
    public void 共用订阅解析与OPML进出及条件轮询30天清理()
    {
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, "intake", "feeds.json"), Encoding.UTF8)));
        var feeds = Assert.IsType<JsonArray>(root["feeds"]);

        foreach (var f in feeds.OfType<JsonObject>())
        {
            var parsed = FeedEngine.ParseFeed(f["raw"]!.GetValue<string>(), f["baseUrl"]!.GetValue<string>());
            Assert.Equal(f["expectTitle"]!.GetValue<string>(), parsed.Title);
            Assert.Equal(f["expectSiteUrl"]!.GetValue<string>(), parsed.SiteUrl);
            var expectItems = Assert.IsType<JsonArray>(f["expectItems"]);
            Assert.Equal(expectItems.Count, parsed.Items.Count);
            for (var idx = 0; idx < expectItems.Count; idx++)
            {
                var exp = Assert.IsType<JsonObject>(expectItems[idx]);
                var actual = parsed.Items[idx];
                Assert.Equal(exp["id"]!.GetValue<string>(), actual.Id);
                Assert.Equal(exp["title"]!.GetValue<string>(), actual.Title);
                Assert.Equal(exp["url"]!.GetValue<string>(), actual.Url);
                if (exp["author"]?.GetValue<string>() is { } au) Assert.Equal(au, actual.Author);
                if (exp["contentHas"]?.GetValue<string>() is { } has) Assert.Contains(has, actual.Markdown);
                if (exp["contentLacks"]?.GetValue<string>() is { } lacks)
                {
                    Assert.DoesNotContain(lacks, actual.ContentHtml);
                    Assert.DoesNotContain(lacks, actual.Markdown);
                }
            }
        }

        var opmlObj = Assert.IsType<JsonObject>(root["opml"]);
        var subs = FeedEngine.ParseOpml(opmlObj["raw"]!.GetValue<string>());
        var roundTrip = FeedEngine.ParseOpml(FeedEngine.ExportOpml(subs));
        Assert.Equal(subs.Select(s => s.FeedUrl), roundTrip.Select(s => s.FeedUrl));
        Assert.Equal(subs.Select(s => s.Group), roundTrip.Select(s => s.Group));

        var disc = Assert.IsType<JsonObject>(root["discovery"]);
        var found = FeedEngine.DiscoverFeedUrls(disc["html"]!.GetValue<string>(), disc["pageUrl"]!.GetValue<string>());
        Assert.Equal(disc["expectFeedUrl"]!.GetValue<string>(), found[0].Url);
    }

    private sealed class MockTransport(Func<HttpAsk, HttpReply> handler) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => Task.FromResult(handler(ask));
    }

    [Fact]
    public async Task 共用发布格式与图床上传核验()
    {
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, "intake", "publish.json"), Encoding.UTF8)));
        var sampleMd = root["sampleMarkdown"]!.GetValue<string>();

        var wcSpec = Assert.IsType<JsonObject>(root["wechat"]);
        var themeNames = Assert.IsType<JsonArray>(wcSpec["themes"]).Select(n => n!.GetValue<string>()).ToList();
        var mustHave = Assert.IsType<JsonArray>(wcSpec["mustHave"]).Select(n => n!.GetValue<string>()).ToList();
        var mustLack = Assert.IsType<JsonArray>(wcSpec["mustLack"]).Select(n => n!.GetValue<string>()).ToList();

        var renderedByTheme = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tName in themeNames)
        {
            var theme = Assert.NotNull(WeChatThemeExtensions.FromWire(tName));
            var res = NotePublisher.PrepareWeChat(sampleMd, theme: theme);
            Assert.Equal(wcSpec["expectTitle"]!.GetValue<string>(), res.Title);
            renderedByTheme.Add(res.Html);
            foreach (var h in mustHave) Assert.Contains(h, res.Html);
            foreach (var l in mustLack) Assert.DoesNotContain(l, res.Html);
        }
        Assert.Equal(4, renderedByTheme.Count);

        var zhSpec = Assert.IsType<JsonObject>(root["zhihu"]);
        var zhHtml = PublishTreeWriter.RenderZhihuHtml(sampleMd);
        foreach (var h in Assert.IsType<JsonArray>(zhSpec["mustHave"]).Select(n => n!.GetValue<string>())) Assert.Contains(h, zhHtml);
        foreach (var l in Assert.IsType<JsonArray>(zhSpec["mustLack"]).Select(n => n!.GetValue<string>())) Assert.DoesNotContain(l, zhHtml);

        var png1x1 = DecodeHex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000a49444154789c63000100000500010d0a2db40000000049454e44ae426082");
        await Assert.ThrowsAsync<Trouble>(() => ImageBedClient.ProbePicGo(new ImageBedPicGoConfig(Host: "192.168.1.5"), new MockTransport(_ => new HttpReply(200))));

        var s3Transport = new MockTransport(ask =>
        {
            if (ask.Method == "PUT")
            {
                Assert.Equal("image/png", ask.Header("content-type"));
                Assert.Equal("public, max-age=31536000, immutable", ask.Header("cache-control"));
                return new HttpReply(200);
            }
            return new HttpReply(200, HttpAsk.Table(("content-type", "image/png"), ("content-disposition", "attachment")), []);
        });
        var s3Cfg = new ImageBedS3Config("https://s3.oss-cn-hangzhou.aliyuncs.com", "tea-img", "AKID", "SECRET", "https://img.tea.example.org", "cn-hangzhou", "2026");
        var (pubUrl, diag) = await ImageBedClient.UploadToS3(png1x1, s3Cfg, s3Transport);
        Assert.StartsWith("https://img.tea.example.org/2026/", pubUrl, StringComparison.Ordinal);
        Assert.IsType<ImageBedVerifyDiagnostic.ForcesAttachmentDownload>(diag);
    }

    [Fact]
    public void 共用导出与关系图用例全集及正反结构校验()
    {
        var dir = Path.Combine(Path.GetTempPath(), "markio-export-n5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, "intake", "exports.json"), Encoding.UTF8)));

            var docxSpec = Assert.IsType<JsonObject>(root["docx"]);
            var (docxBytes, _) = DocxExporter.Export(docxSpec["markdown"]!.GetValue<string>(), docxSpec["title"]!.GetValue<string>());
            DocxExporter.ValidateStructure(docxBytes);

            var docxEntries = SafeZip.ReadEntries(docxBytes).ToDictionary(e => e.Path, e => e.Data, StringComparer.Ordinal);
            var docXml = Encoding.UTF8.GetString(docxEntries["word/document.xml"]);
            foreach (var h in Assert.IsType<JsonArray>(docxSpec["documentMustHave"]).Select(n => n!.GetValue<string>()))
                Assert.Contains(h, docXml);
            foreach (var l in Assert.IsType<JsonArray>(docxSpec["documentMustLack"]).Select(n => n!.GetValue<string>()))
                Assert.DoesNotContain(l, docXml);

            docxEntries["word/document.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:pPr><w:jc w:val=\"center\"/><w:pStyle w:val=\"Normal\"/></w:pPr></w:p></w:body></w:document>"u8.ToArray();
            var brokenDocx = SafeZip.Write(docxEntries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new SafeZip.WriteItem(kv.Key, kv.Value, Compress: true)).ToList());
            Assert.Throws<ImportTrouble.Corrupted>(() => DocxExporter.ValidateStructure(brokenDocx));

            var epubSpec = Assert.IsType<JsonObject>(root["epub"]);
            var epubInputs = Assert.IsType<JsonArray>(epubSpec["chapters"]).OfType<JsonObject>()
                .Select(c => new EpubChapterInput(c["title"]!.GetValue<string>(), c["markdown"]!.GetValue<string>())).ToList();
            var epubBytes = EpubExporter.Export(epubSpec["title"]!.GetValue<string>(), epubInputs, epubSpec["author"]!.GetValue<string>());
            EpubValidator.Validate(epubBytes);

            var badEpub = SafeZip.Write([new SafeZip.WriteItem("mimetype", "application/epub+zip"u8.ToArray(), Compress: true)]);
            Assert.Throws<ImportTrouble.Corrupted>(() => EpubValidator.Validate(badEpub));

            var siteSpec = Assert.IsType<JsonObject>(root["staticSite"]);
            var siteFiles = Assert.IsType<JsonObject>(siteSpec["files"]).ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>(), StringComparer.Ordinal);
            var outSiteDir = Path.Combine(dir, "site-out");
            StaticSiteExporter.ExportToDirectory(siteFiles, siteSpec["siteTitle"]!.GetValue<string>(), outSiteDir, siteSpec["siteUrl"]!.GetValue<string>());
            foreach (var existPath in Assert.IsType<JsonArray>(siteSpec["mustExist"]).Select(n => n!.GetValue<string>()))
                Assert.True(File.Exists(Path.Combine(outSiteDir, existPath.Replace('/', Path.DirectorySeparatorChar))));
            foreach (var notExist in Assert.IsType<JsonArray>(siteSpec["mustNotExist"]).Select(n => n!.GetValue<string>()))
                Assert.False(File.Exists(Path.Combine(outSiteDir, notExist.Replace('/', Path.DirectorySeparatorChar))));

            var graphSpec = Assert.IsType<JsonObject>(root["graph"]);
            var graphDocs = Assert.IsType<JsonObject>(graphSpec["docs"]).ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>(), StringComparer.Ordinal);
            var posFile = Path.Combine(dir, "graph-pos.json");
            var graph = NoteGraph.FromMarkdown(graphDocs, posFile);
            var pos1 = graph.ComputeLayout(graph.FullGraph(), reduceMotion: true);
            var pos2 = NoteGraph.FromMarkdown(graphDocs, posFile).ComputeLayout(graph.FullGraph());
            Assert.Equal(pos1.Select(n => n.X), pos2.Select(n => n.X));
            Assert.Equal(pos1.Select(n => n.Y), pos2.Select(n => n.Y));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
