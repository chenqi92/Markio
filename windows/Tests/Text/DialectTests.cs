using System.Text.Json.Nodes;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class DialectTests
{
    private static readonly string[] Markdown =
    [
        "basics", "callouts", "cjk", "code", "credentials", "footnotes", "ignored", "links", "math", "properties", "public", "safety", "tags", "tasks",
    ];

    public static TheoryData<string> Files => [.. Markdown];

    [Fact]
    public void 文件一个没漏()
    {
        var found = Directory.GetFiles(Path.Combine(Case.Folder, "markdown"), "*.json").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
        Assert.Equal(Markdown, found);
        var others = Directory.GetFiles(Case.Folder, "*.json").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
        Assert.Equal(
        [
            "anchors", "carets", "compare", "dates", "edit", "encoding", "find", "handoff", "heading", "history", "lines", "mention",
            "paste", "quick", "rename", "resolve", "retag", "skipped", "spacing", "table", "template", "tree", "typing", "view",
        ], others);
    }

    /// <summary><c>html</c> 和 <c>public_html</c> 是渲染器的事，这里不看。</summary>
    [Theory, MemberData(nameof(Files))]
    public void 分析(string file)
    {
        foreach (var item in Case.Load($"markdown/{file}.json", "text", "analysis", "aliases", "html", "public_html"))
        {
            var text = item.Text("text");
            var found = Analysis.Analyze(text);
            var wrong = item.Has("analysis") ? Case.Mismatch(Case.Json(found, text), item["analysis"]) : null;
            Assert.True(wrong is null, $"{item.Name}{wrong}\n{text.Show()}");
            if (item.Has("aliases")) Assert.Equal(Case.Strings(item["aliases"]), found.Front!.Aliases());
        }
    }

    [Fact]
    public void 标题的锚点()
    {
        foreach (var item in Case.Load("anchors.json", "headings", "anchors"))
        {
            var anchors = new Anchors();
            Assert.Equal(Case.Strings(item["anchors"]), Case.Strings(item["headings"]).Select(anchors.Assign));
        }
    }

    [Fact]
    public void 哪里不一样()
    {
        foreach (var item in Case.Load("compare.json", "old", "new", "marks"))
        {
            var now = item.Text("new");
            Assert.Equal(Case.Strings(item["marks"]), Compare.Marks(item.Text("old"), now).Select(span => now[span.Start..span.End]));
        }
    }

    [Fact]
    public void 链接指到哪里()
    {
        foreach (var item in Case.Load("resolve.json", "files", "aliases", "from", "targets"))
        {
            var (files, from) = (Catalog(item), item.Text("from"));
            foreach (var (target, want) in item.Table("targets"))
            {
                var found = Links.Resolve(target, from, files);
                Assert.True(found.SequenceEqual(Case.Strings(want)), $"{item.Name}：{target} 找到 {string.Join("、", found)}");
            }
        }
    }

    [Fact]
    public void 改名以后链接怎么写()
    {
        foreach (var item in Case.Load("rename.json", "files", "aliases", "from", "to", "documents"))
        {
            var files = Catalog(item);
            foreach (var (path, texts) in item.Table("documents"))
            {
                var pair = Case.Strings(texts);
                Assert.Equal(2, pair.Length);
                var changed = Links.Retarget(pair[0], path, item.Text("from"), item.Text("to"), files);
                Assert.True(changed == (pair[0] == pair[1] ? null : pair[1]), $"{item.Name}：{path} 改成了 {changed.Show()}");
            }
        }
    }

    [Fact]
    public void 标题换了说法链接怎么跟()
    {
        foreach (var item in Case.Load("heading.json", "path", "files", "aliases", "heading", "to", "documents", "left", "error"))
        {
            var (files, path, to, at) = (Catalog(item), item.Text("path"), item.Text("to"), item["heading"]!.GetValue<int>());
            var own = Case.Strings(item.Table("documents")[path])[0];
            if (item.TryText("error") is { } error)
            {
                Assert.Equal(error, Assert.Throws<EditException>(() => Edits.SetHeading(at, to, own)).Failure.ToString().ToLowerInvariant());
                continue;
            }
            var edited = Edits.Apply(Edits.SetHeading(at, to, own), own);
            var job = Reheading.Of(path, Analysis.Analyze(own).Headings, Analysis.Analyze(edited).Headings, files);
            Assert.True(job is not null, item.Name);
            foreach (var (place, texts) in item.Table("documents"))
            {
                var pair = Case.Strings(texts);
                Assert.Equal(2, pair.Length);
                var text = place == path ? edited : pair[0];
                var change = job.In(text, place);
                var now = Edits.Apply(change.Edits, text);
                Assert.True(now == pair[1], $"{item.Name}：{place} 改成了 {now.Show()}");
                var left = item.Has("left") && item.Table("left").ContainsKey(place) ? Case.Strings(item.Table("left")[place]) : [];
                Assert.True(left.SequenceEqual(change.Left.Select(text.Cut)), $"{item.Name}：{place} 剩下 {string.Join("、", change.Left.Select(text.Cut))}");
            }
        }
    }

    [Fact]
    public void 带走几篇怎么抄()
    {
        foreach (var item in Case.Load("handoff.json", "files", "aliases", "docs", "linked", "without", "out", "left", "secrets"))
        {
            var texts = item.Table("files").ToDictionary(it => it.Key, it => it.Value?.GetValue<string>());
            var files = new Catalog(texts.Keys);
            if (item.Has("aliases")) foreach (var (path, names) in item.Table("aliases")) foreach (var alias in Case.Strings(names)) files.AddAlias(alias, path);
            var job = new Handoff(Case.Strings(item["docs"]), item["linked"]?.GetValue<bool>() ?? false, files, texts.GetValueOrDefault);
            var without = item.Has("without") ? Case.Strings(item["without"]).ToHashSet() : [];
            var found = job.Copies.Where(copy => !without.Contains(copy.From)).ToDictionary(copy => copy.To, copy => copy.IsDoc ? job.TextOf(copy.From, without) : copy.From);
            Assert.Equal(item.Table("out").Select(it => it.Key).Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
            foreach (var (path, want) in item.Table("out")) Assert.True(found[path] == want!.GetValue<string>(), $"{item.Name}：{path} 写成了 {found[path].Show()}");
            var left = item.Has("left") ? ((JsonArray)item["left"]!).Select(Case.Strings).ToList() : [];
            Assert.Equal(left, job.Missed.Select(one => (string[])[one.Path, one.Link, one.Why.ToString().ToLowerInvariant()]));
            Assert.Equal(item["secrets"]?.GetValue<int>() ?? 0, job.Secrets);
            // 只看抄出去的这些，每个链接都找得到。
            foreach (var copy in job.Copies.Where(copy => copy.IsDoc))
            {
                var text = found[copy.To];
                foreach (var link in Analysis.Analyze(text).Links)
                {
                    if (link.IsExternal || link.Target.Length == 0 || Links.Join(Links.Folder(copy.To), Target.Decode(link.Target)) is not { } goal || found.ContainsKey(goal)) continue;
                    Assert.True(without.Count > 0 || left.Exists(one => one[1] == text.Cut(link.Range)), $"{item.Name}：{copy.To} 里的 {text.Cut(link.Range)}");
                }
            }
        }
    }

    [Fact]
    public void 最小改动()
    {
        foreach (var item in Case.Load("edit.json", "text", "do", "result", "error"))
        {
            var text = item.Text("text");
            var (verb, job) = Assert.Single(item.Table("do"));
            string? result = null, failure = null;
            try
            {
                result = Edits.Apply(Do(verb, (JsonObject)job!, text), text);
            }
            catch (EditException error)
            {
                failure = error.Failure.ToString().ToLowerInvariant();
            }
            Assert.True(result == item.TryText("result"), $"{item.Name}：{result.Show()}");
            Assert.True(failure == item.TryText("error"), $"{item.Name}：{failure}");
        }
    }

    private static Values<TextEdit> Do(string verb, JsonObject job, string text)
    {
        var found = Analysis.Analyze(text);
        return verb switch
        {
            "set_field" => Edits.SetField(Text("key"), Case.Value(job["value"]), text),
            "remove_field" => Edits.RemoveField(Text("key"), text),
            "set_task" => Edits.SetTask(found.Tasks[job["task"]!.GetValue<int>()], job["done"]!.GetValue<bool>(), text),
            "set_link_target" => Edits.SetTarget(found.Links[job["link"]!.GetValue<int>()], Text("target"), text),
            _ => throw new InvalidDataException($"不认识的动作 {verb}"),
        };

        string Text(string key) => job[key]!.GetValue<string>();
    }

    [Fact]
    public void 编码()
    {
        foreach (var item in Case.Load("encoding.json", "bytes", "text", "encoding", "newline", "error", "binary"))
        {
            var bytes = Convert.FromHexString(item.Text("bytes").Replace(" ", "", StringComparison.Ordinal));
            Assert.True(TextCodec.IsBinary(bytes) == (item["binary"]?.GetValue<bool>() ?? false), item.Name);
            if (item.Has("error"))
            {
                Assert.Throws<CodecException>(() => TextCodec.Decode(bytes));
                continue;
            }
            var read = TextCodec.Decode(bytes);
            Assert.True(read.Text == item.Text("text"), $"{item.Name}：{read.Text.Show()}");
            Assert.Equal(item.Text("encoding"), Case.NameOf(read.Encoding));
            Assert.Equal(item.Text("newline"), Case.NameOf(read.Newline));
            Assert.Equal(bytes, TextCodec.Encode(read.Text, read.Encoding));
        }
    }

    private static Catalog Catalog(Case item)
    {
        var files = new Catalog(Case.Strings(item["files"]));
        if (!item.Has("aliases")) return files;
        foreach (var (path, names) in item.Table("aliases"))
        {
            foreach (var alias in Case.Strings(names)) files.AddAlias(alias, path);
        }
        return files;
    }

    [Fact]
    public void 对不上要说出来()
    {
        var mine = JsonNode.Parse("""{"a": [{"b": 1, "c": null}]}""");
        Assert.Null(Mismatch("""{"a": [{"b": 1}]}"""));
        Assert.NotNull(Mismatch("""{"a": [{"b": 2}]}"""));
        Assert.NotNull(Mismatch("""{"a": []}"""));
        Assert.NotNull(Mismatch("""{"d": null}"""));
        Assert.Throws<InvalidDataException>(() => Case.Load("markdown/basics.json", "text"));

        string? Mismatch(string want) => Case.Mismatch(mine, JsonNode.Parse(want));
    }
}
