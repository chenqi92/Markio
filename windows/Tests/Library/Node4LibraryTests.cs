using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

public class Node4LibraryTests : LibraryBench
{
    [Fact]
    public void 目录库升级覆盖旧库与断在中间与升级两次()
    {
        var dir = Path.Combine(Path.GetTempPath(), "markio-n4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var docId = Guid.NewGuid();
            var placeId = Guid.NewGuid();

            // 1. 旧第 1 版 catalog.sqlite：只有旧的 12 列
            var v1File = Path.Combine(dir, "v1", "catalog.sqlite");
            using (var legacy = Database.Precious(v1File, layout: 1, """
                CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                                   aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER)
                """))
            {
                legacy.Run("INSERT INTO docs VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12)",
                    docId, placeId, "茶/龙井.md", "12-100", "h1", "龙井茶", "春茶明前", 42, "西湖龙井",
                    DateTimeOffset.FromUnixTimeSeconds(1000), DateTimeOffset.FromUnixTimeSeconds(1200), null);
            }

            using (var upgraded = new Shelf(v1File))
            {
                var card = Assert.NotNull(upgraded.Card(docId));
                Assert.Equal("龙井茶", card.Name);
                Assert.Equal(42, card.Words);
                Assert.Null(card.Order);
                Assert.False(card.IsPinned);
                Assert.Null(card.Color);
            }

            // 2. 升级两次
            using (var db = Database.Precious(v1File, layout: Shelf.CurrentLayout, Shelf.Schema, Shelf.Migrate))
            {
                Shelf.Migrate(db, 2);
            }
            using (var reopened = new Shelf(v1File))
            {
                var card = Assert.NotNull(reopened.Card(docId));
                Assert.Equal("龙井茶", card.Name);
                Assert.Equal("茶/龙井.md", card.Path);
            }

            // 3. 断在升级中间：已加前两列，user_version 仍为 1
            var halfFile = Path.Combine(dir, "half", "catalog.sqlite");
            using (var partial = Database.Precious(halfFile, layout: 1, """
                CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                                   aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER,
                                   sort_order INTEGER, pinned INTEGER NOT NULL DEFAULT 0)
                """))
            {
                partial.Run("INSERT INTO docs VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14)",
                    docId, placeId, "茶/岩茶.md", "20-200", "h2", "岩茶", "武夷水仙", 88, "",
                    DateTimeOffset.FromUnixTimeSeconds(2000), null, null, 30, 1);
            }
            using (var recovered = new Shelf(halfFile))
            {
                var card = Assert.NotNull(recovered.Card(docId));
                Assert.Equal("岩茶", card.Name);
                Assert.Equal(30, card.Order);
                Assert.True(card.IsPinned);
                Assert.Null(card.Color);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 章节号排序与置顶与隔10最小重排()
    {
        var place = Guid.NewGuid();
        DocCard MakeCard(string name, string path, int? order = null, bool pinned = false) =>
            new(Guid.NewGuid(), place, path, name, "", DateTimeOffset.UtcNow, Order: order, IsPinned: pinned);

        var c1 = MakeCard("第二章 水", "书/第二章 水.md");
        var c2 = MakeCard("第十章 火", "书/第十章 火.md");
        var c3 = MakeCard("第九章 木", "书/第九章 木.md");
        var pin = MakeCard("序言", "书/序言.md", pinned: true);

        var byName = ChapterOrder.Sort([c2, c1, c3, pin], BookSortMode.Name);
        Assert.Equal(["序言", "第二章 水", "第九章 木", "第十章 火"], byName.Select(c => c.Name));

        var a = MakeCard("甲", "甲.md", order: 10);
        var b = MakeCard("乙", "乙.md", order: 20);
        var c = MakeCard("丙", "丙.md", order: 30);
        var updates = ChapterOrder.MinimalOrderUpdates([a, b, c], c.Id, 1);
        Assert.Equal([(c.Id, 15)], updates);
    }

    [Fact]
    public void 嵌入最多套三层且遇环即停()
    {
        var docs = new Dictionary<string, string>
        {
            ["甲.md"] = "开头\n![[乙#一节]]",
            ["乙.md"] = "# 一节\n乙的话 ![[丙]]\n# 二节\n不该带进来",
            ["丙.md"] = "丙的话 ![[丁]]",
            ["丁.md"] = "第四层不展开 ![[甲]]",
            ["环.md"] = "自己 ![[环]]",
        };
        var catalog = new Catalog(docs.Keys);
        var embeds = EmbedResolver.ResolveEmbeds(docs["甲.md"], "甲.md", catalog, docs.GetValueOrDefault);
        Assert.Single(embeds);
        var first = embeds.Values.First();
        Assert.Equal("乙.md", first.Path);
        Assert.Contains("乙的话", first.Body);
        Assert.DoesNotContain("不该带进来", first.Body);
        Assert.Single(first.Nested);
        Assert.Equal("丙.md", first.Nested[0].Path);
        Assert.Single(first.Nested[0].Nested);
        Assert.Equal("丁.md", first.Nested[0].Nested[0].Path);
        Assert.Empty(first.Nested[0].Nested[0].Nested);

        Assert.Empty(EmbedResolver.ResolveEmbeds(docs["环.md"], "环.md", catalog, docs.GetValueOrDefault));
    }

    [Fact]
    public void 附件盘点包含嵌入与HTML与正在写的草稿()
    {
        var nodes = new[]
        {
            new FileNode("记.md", FileKind.Doc) { Size = 10, Modified = DateTimeOffset.UtcNow },
            new FileNode("附件/一.png", FileKind.Picture) { Size = 120, Modified = DateTimeOffset.UtcNow },
            new FileNode("附件/二.png", FileKind.Picture) { Size = 240, Modified = DateTimeOffset.UtcNow },
            new FileNode("附件/三.png", FileKind.Picture) { Size = 360, Modified = DateTimeOffset.UtcNow },
            new FileNode("附件/孤儿.pdf", FileKind.Other) { Size = 500, Modified = DateTimeOffset.UtcNow },
        };
        var saved = new Dictionary<string, string> { ["记.md"] = "![[附件/一.png]]\n<img src=\"附件/二.png\">" };
        var drafts = new Dictionary<string, string> { ["记.md"] = "![[附件/一.png]]\n<img src=\"附件/二.png\">\n![](附件/三.png)" };
        var usages = AttachmentAudit.Scan(nodes, saved, drafts);
        Assert.Equal(["附件/孤儿.pdf"], usages.Where(u => u.IsUnused).Select(u => u.Path));
    }

    [Fact]
    public void 字数统计与公众号内联样式拷贝()
    {
        var stats = TextStats.Of("春茶 2026，好喝！\n\n第二段 CSharp 语言。");
        Assert.Equal(11, stats.Words);
        Assert.Equal(2, stats.Paragraphs);
        Assert.True(stats.Punctuation >= 3);
        Assert.Equal(1, stats.ReadingMinutes);

        var wechat = CopyFormatRenderer.Render(CopyFormat.WeChat, "## 春茶\n\n喝茶有益。");
        Assert.Contains("<h2 style=\"", wechat);
        Assert.Contains("<p style=\"", wechat);
        Assert.DoesNotContain("purple", wechat, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task 跨来源搬移先写好核对再把原件进回收站()
    {
        var desk = await Desk(("茶.md", "![茶](附件/茶.png)\n正文"));
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];
        await desk.Library.Write(png, "附件/茶.png", desk.Place);
        var second = await desk.Library.AddOwn("第二处");
        await desk.Library.Refresh(desk.Place);
        await desk.Library.Refresh(second.Id);

        var doc = await desk.Card("茶.md");
        var moved = await desk.Library.MoveAcrossPlaces(doc.Id, second.Id, "文集");
        Assert.Equal(second.Id, moved.Place);
        Assert.Equal("文集/茶.md", moved.Path);
        Assert.Equal(png, await desk.Library.Read("文集/附件/茶.png", second.Id));
        Assert.Null(desk.Folder.Text("茶.md"));
        Assert.Contains(await desk.Library.Binned(), b => b.Place == desk.Place && b.Path == "茶.md");
    }
}
