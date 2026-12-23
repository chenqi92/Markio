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

    /// <summary>库模式的，这一端还没做。做了一份就从这里去掉一份。</summary>
    private static readonly string[] Owed = ["carets", "find", "history", "lines", "quick", "retag", "tree"];

    [Fact]
    public void 文件一个没漏()
    {
        var found = Directory.GetFiles(Path.Combine(Case.Folder, "markdown"), "*.json").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
        Assert.Equal(Markdown, found);
        var others = Directory.GetFiles(Case.Folder, "*.json").Select(Path.GetFileNameWithoutExtension).Except(Owed).Order(StringComparer.Ordinal);
        Assert.Equal(["anchors", "compare", "edit", "encoding", "rename", "resolve", "skipped"], others);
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
