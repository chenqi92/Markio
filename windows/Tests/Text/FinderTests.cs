using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class FinderTests
{
    private static List<Case> All => Case.Load("find.json", "text", "words", "regex", "case", "whole", "hits", "within", "from", "next", "previous", "with", "result", "error", "glob", "paths", "keeps", "names", "sorted");

    private static bool Is(Case item, string key) => item[key]?.GetValue<bool>() ?? false;

    [Fact]
    public void 每条用例都查了一样()
    {
        foreach (var item in All) Assert.True(new[] { "hits", "next", "result", "error", "keeps", "sorted" }.Any(item.Has), item.Name);
    }

    [Fact]
    public void 找和换()
    {
        foreach (var item in All.Where(it => it.Has("words")))
        {
            var query = new Query(item.Text("words"), Is(item, "regex"), Is(item, "case"), Is(item, "whole"));
            if (item.TryText("error") is { } why)
            {
                Assert.Equal((item.Name, why), (item.Name, Assert.Throws<QueryException>(() => new Finder(query)).Message));
                continue;
            }
            var (text, finder) = (item.Text("text"), new Finder(query));
            var hits = finder.All(text, item.TryText("within") is { } within ? new Marked(within).Ranges : null);
            if (item.TryText("hits") is { } want) Assert.Equal((item.Name, want), (item.Name, Marked.Put(hits.Select(it => it.Range), text)));
            foreach (var key in (string[])["next", "previous"])
            {
                if (!item.Has(key)) continue;
                var found = Finder.Next(Assert.Single(new Marked(item.Text("from")).Ranges), hits, key == "previous");
                Assert.Equal((item.Name, item.TryText(key)), (item.Name, found is { } at ? Marked.Put([hits[at].Range], text) : null));
            }
            if (item.TryText("result") is not { } result) continue;
            var change = finder.Change(hits, text, item.Text("with"));
            Assert.Equal((item.Name, result), (item.Name, text.With(change.Edits)));
            Assert.Equal(hits.Select(it => finder.Replacement(it, text, item.Text("with"))), change.Edits.Select(it => it.Text).Reverse());
        }
    }

    [Fact]
    public void 通配()
    {
        foreach (var item in All.Where(it => it.Has("glob")))
        {
            var glob = new Glob(item.Text("glob"));
            Assert.Equal((IEnumerable<string>)[item.Name, .. Case.Strings(item["keeps"])], [item.Name, .. Case.Strings(item["paths"]).Where(glob.Holds)]);
        }
    }

    [Fact]
    public void 自然顺序()
    {
        foreach (var item in All.Where(it => it.Has("names")))
        {
            var (names, want) = (Case.Strings(item["names"]), Case.Strings(item["sorted"]));
            Assert.Equal((IEnumerable<string>)[item.Name, .. want], [item.Name, .. names.Order(Comparer<string>.Create(Natural.Compare))]);
            Assert.Equal((IEnumerable<string>)[item.Name, .. want], [item.Name, .. Natural.Sorted(names, it => it)]);
        }
    }

    /// <summary>一个个比和一次排好的先后要一样，汉字照拼音。</summary>
    [Fact]
    public void 汉字照拼音排_两种排法一样()
    {
        Assert.Equal(["阿", "茶", "水", "中"], Natural.Sorted(["中", "水", "阿", "茶"], it => it));
        var dice = new Dice(5);
        string[] pieces = ["茶", "水", "a", "B", "é", "9", "10", "_", " ", "🍵", "。", "Ａ", "ㄅ", "ア", "\u0301", "-", "'"];
        for (var round = 0; round < 60; round++)
        {
            var names = Enumerable.Range(0, 30).Select(_ => string.Concat(Enumerable.Range(0, dice.Roll(1, 4)).Select(_ => pieces[dice.Roll(0, pieces.Length - 1)]))).ToList();
            Assert.Equal(names.OrderBy(it => it, Comparer<string>.Create(Natural.Compare)), Natural.Sorted(names, it => it));
        }
    }

    [Fact]
    public void 先停在这么多处()
    {
        Assert.Equal(3, new Finder(new Query("茶")).All("茶茶茶茶", most: 3).Count);
        Assert.Equal(3, new Finder(new Query("茶", IsRegex: true)).All("茶茶茶茶", most: 3).Count);
        Assert.Equal([new Span(0, 1), new Span(1, 2), new Span(3, 4)], new Finder(new Query("茶")).All("茶茶茶茶", [new Span(0, 2), new Span(3, 4)], 3).Select(it => it.Range));
    }

    /// <summary>平常的找和正则两条路，照字面找的结果要一样。</summary>
    [Fact]
    public void 两条路找到的一样()
    {
        var dice = new Dice(21);
        string[] pieces = ["a", "A", "b", "茶", "🍵", " ", "\n", "\r\n", "_", "1", "é", "."];
        for (var round = 0; round < 300; round++)
        {
            // 直接写在正则里的 \r\n 就只认 \r\n，和照字面找的不一样。
            var (text, words) = (Pick(30), Pick(3).Replace("\r\n", "\n"));
            foreach (var (isCase, isWhole) in ((bool, bool)[])[(false, false), (true, false), (false, true), (true, true)])
            {
                var plain = new Finder(new Query(words, IsCaseSensitive: isCase, IsWholeWord: isWhole)).All(text);
                var regex = new Finder(new Query(Regex.Escape(words), true, isCase, isWhole)).All(text);
                Assert.True(plain.Select(it => it.Range).SequenceEqual(regex.Select(it => it.Range)), $"{text.Show()} 里找 {words.Show()}：{Marked.Put(plain.Select(it => it.Range), text).Show()} {Marked.Put(regex.Select(it => it.Range), text).Show()}");
            }
        }

        string Pick(int most) => string.Concat(Enumerable.Range(0, dice.Roll(1, most)).Select(_ => pieces[dice.Roll(0, pieces.Length - 1)]));
    }

    /// <summary>别的端的正则认的写法，这里换成一样的意思。</summary>
    [Theory]
    [InlineData("a🍵b", "[🍵茶]", "a‹🍵›b")]
    [InlineData("a🍵🍵b", "🍵+", "a‹🍵🍵›b")]
    [InlineData("a🍵b", "[^ab]", "a‹🍵›b")]
    [InlineData("😀a🙏", "[😀-🙏]", "‹😀›a‹🙏›")]
    [InlineData("𠮷a，", "\\w", "‹𠮷›‹a›，")]
    [InlineData("𠮷a，🍵", "\\W", "𠮷a‹，›‹🍵›")]
    [InlineData("茶𠮷tea", "\\p{Han}+", "‹茶𠮷›tea")]
    [InlineData("a.b axb", "\\Qa.b\\E", "‹a.b› axb")]
    [InlineData("aaab", "a++b", "‹aaab›")]
    [InlineData("aaa", "a++a", "aaa")]
    [InlineData("a\r\nb\rc", "\\R", "a‹\r\n›b‹\r›c")]
    [InlineData("a\r\nb", "a[^x]b", "a\r\nb")]
    [InlineData("a\nb", "(?s)a.b", "‹a\nb›")]
    [InlineData("a\nb", "(?s:a.)b", "‹a\nb›")]
    [InlineData("a\r\nb\r\n", "b$", "a\r\n‹b›\r\n")]
    [InlineData("🍵", "\\x{1F375}", "‹🍵›")]
    [InlineData("a]b", "[]]", "a‹]›b")]
    [InlineData("a-b", "[a-]", "‹a›‹-›b")]
    [InlineData("a1b", "[[:digit:]]", "a‹1›b")]
    [InlineData("aa ab", "(a)\\1", "‹aa› ab")]
    public void 换个写法意思一样(string text, string words, string want) =>
        Assert.Equal(want, Marked.Put(new Finder(new Query(words, true, true)).All(text).Select(it => it.Range), text));

    /// <summary>起了名字的组也从左往右编号。</summary>
    [Fact]
    public void 起了名字的组照样编号()
    {
        var finder = new Finder(new Query(@"(?<year>\d{4})-(\d\d)(?<rest>.*)\k<year>", true));
        var hit = Assert.Single(finder.All("2026-12 和 2026"));
        Assert.Equal("12/2026 和 ", finder.Replacement(hit, "2026-12 和 2026", "$2/$1$3"));
    }

    /// <summary>选中的一段里找，不许把外面的也吃进去，可是看得见。</summary>
    [Fact]
    public void 选中的里面找不过界()
    {
        var text = "第一行\nabcd\n第三行";
        Assert.Equal([new Span(4, 6)], new Finder(new Query("a.*", true)).All(text, [new Span(4, 6)]).Select(it => it.Range));
        Assert.Equal([new Span(4, 5)], new Finder(new Query("a.*(?=b)", true)).All(text, [new Span(4, 6)]).Select(it => it.Range));
        Assert.Empty(new Finder(new Query("ab$", true)).All(text, [new Span(4, 6)]));
    }

    /// <summary>很长的一行试得太久，不能因为它别的行也找不到了。</summary>
    [Fact]
    public void 太长的一行不连累别的行()
    {
        var (long_, finder) = ("ab".Repeat(200_000), new Finder(new Query("(?:a|b)*z", true)));
        var text = $"az\n{long_}\nabz\n{long_}\nz";
        Assert.Equal(["az", "abz", "z"], finder.All(text).Select(it => text.Cut(it.Range)));
        // 看前看后的，只能一行一行地跳过去。
        var hard = new Finder(new Query("(?:a|b)*(?<!q)z", true));
        Assert.Equal(["az", "abz", "z"], hard.All(text).Select(it => text.Cut(it.Range)));
    }

    [Theory]
    [InlineData("(a+)+(?<!q)$c", 40)]
    [InlineData("(?:a|aa)+(?<!q)$c", 4_000_000)]
    public void 试起来没完没了的也停得下来(string words, int count)
    {
        var (text, finder) = (new string('a', count) + "\rb", new Finder(new Query(words, true)));
        using var stop = new CancellationTokenSource();
        // 不用定时器：别的测试占满线程池时它会来晚，那时已经自己找完了。
        new Thread(() => { Thread.Sleep(100); stop.Cancel(); }) { IsBackground = true }.Start();
        var clock = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => finder.All(text, cancel: stop.Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"等了 {clock.Elapsed}");
    }

    [Fact]
    public void 取消了照字面找的也停()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new Finder(new Query("b")).All(new string('a', 100), cancel: stop.Token));
    }

    /// <summary>快速打开时名字像不像。</summary>
    [Fact]
    public void 像不像()
    {
        var all = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Case.Folder, "quick.json")))!;
        Assert.Equal(["about", "match", "order"], all.Select(it => it.Key).Order());
        foreach (var node in (JsonArray)all["match"]!)
        {
            var item = new Case("quick.json", (JsonObject)node!);
            var found = Guess.Of(item.Text("words"), item.Text("file"), item.TryText("path") ?? "");
            var want = item["marks"] is JsonArray marks ? string.Concat(marks.Select(it => $"{it![0]}-{it[1]} ")) : null;
            Assert.Equal((item.Name, want), (item.Name, found is null ? null : string.Concat(found.Marks.Select(it => $"{it.Start}-{it.End} "))));
        }
        foreach (var node in (JsonArray)all["order"]!)
        {
            var item = new Case("quick.json", (JsonObject)node!);
            var names = Case.Strings(item["names"]);
            var paths = item.Has("paths") ? Case.Strings(item["paths"]) : names;
            var scores = names.Zip(paths).Select(it => Guess.Of(item.Text("words"), it.First, it.Second)?.Score ?? int.MinValue).ToList();
            Assert.True(scores.Zip(scores.Skip(1)).All(it => it.First > it.Second), $"{item.Name}：{string.Join(" ", scores)}");
        }
    }
}
