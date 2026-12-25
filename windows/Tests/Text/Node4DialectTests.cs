using System.Text;
using System.Text.Json.Nodes;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class Node4DialectTests
{
    private static JsonObject LoadJson(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Case.Folder, name)))!.AsObject();

    [Fact]
    public void 表格加删挪对齐()
    {
        foreach (var item in Case.Load("table.json", "text", "at", "do", "result", "to"))
        {
            var text = item.Text("text");
            var atArr = item["at"]!.AsArray();
            var pos = new TableEdit.CellPos(atArr[0]!.GetValue<int>(), atArr[1]!.GetValue<int>());
            var doObj = item["do"]!.AsObject().Single();
            var arg = doObj.Value?.GetValue<string>();
            TableEdit.Action action = doObj.Key switch
            {
                "insert_row" => new TableEdit.Action.InsertRow(TableEdit.ParseDirection(arg)!.Value),
                "remove_row" => new TableEdit.Action.RemoveRow(),
                "move_row" => new TableEdit.Action.MoveRow(TableEdit.ParseDirection(arg)!.Value),
                "insert_column" => new TableEdit.Action.InsertColumn(TableEdit.ParseDirection(arg)!.Value),
                "remove_column" => new TableEdit.Action.RemoveColumn(),
                "move_column" => new TableEdit.Action.MoveColumn(TableEdit.ParseDirection(arg)!.Value),
                "align" => new TableEdit.Action.Align(TableEdit.ParseAlignment(arg)!.Value),
                _ => throw new InvalidDataException($"未知动作 {doObj.Key}"),
            };
            var got = TableEdit.Apply(action, pos, text);
            if (item.TryText("result") is { } want)
            {
                Assert.NotNull(got);
                Assert.Equal(want, got!.Text);
                if (item["to"] is JsonArray toArr && toArr.Count == 2)
                {
                    Assert.Equal(new TableEdit.CellPos(toArr[0]!.GetValue<int>(), toArr[1]!.GetValue<int>()), got.To);
                }
            }
            else
            {
                Assert.Null(got);
            }
        }
    }

    [Fact]
    public void 排版打字配对与弯引号()
    {
        foreach (var item in Case.Load("typing.json", "text", "do", "result", "quotes"))
        {
            var (plain, sel) = ParseTypingCursor(item.Text("text"));
            var quotes = item["quotes"]?.GetValue<bool>() ?? false;
            var job = item["do"]!.AsObject();
            var got = job["type"] is { } tp
                ? PageTyping.Type(tp.GetValue<string>(), plain, sel, quotes)
                : PageTyping.Backspace(plain, sel);
            if (item.TryText("result") is { } want)
            {
                Assert.NotNull(got);
                Assert.Equal(want, FormatTypingCursor(got!.Text, got.Selection));
            }
            else
            {
                Assert.Null(got);
            }
        }
    }

    [Fact]
    public void 中英文之间加空格()
    {
        foreach (var item in Case.Load("spacing.json", "text", "out"))
        {
            Assert.Equal(item.TryText("out"), CjkSpacing.Format(item.Text("text")));
        }
    }

    [Fact]
    public void 粘贴HTML转Markdown()
    {
        foreach (var item in Case.Load("paste.json", "html", "out"))
        {
            Assert.Equal(item.Text("out"), HtmlPaste.ToMarkdown(item.Text("html")));
        }
    }

    [Fact]
    public void 没连上的提及与连上()
    {
        var file = LoadJson("mention.json");
        foreach (var raw in file["cases"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var aliases = obj["aliases"] is JsonArray arr ? arr.Select(x => x!.GetValue<string>()).ToArray() : [];
            var want = obj["out"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
            var got = Mentions.Find(obj["text"]!.GetValue<string>(), obj["title"]!.GetValue<string>(), aliases).Select(h => h.MarkedLine).ToArray();
            Assert.Equal(want, got);
        }
        foreach (var raw in file["link"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var aliases = obj["aliases"] is JsonArray arr ? arr.Select(x => x!.GetValue<string>()).ToArray() : [];
            var at = obj["at"]?.GetValue<int>() ?? 0;
            var got = Mentions.Link(obj["text"]!.GetValue<string>(), at, obj["title"]!.GetValue<string>(), aliases);
            Assert.Equal(obj["result"]!.GetValue<string>(), got);
        }
    }

    [Fact]
    public void 按属性查询()
    {
        var file = LoadJson("view.json");
        var now = file["now"]!.GetValue<string>();
        var docs = file["docs"]!.AsArray().Select(raw =>
        {
            var d = raw!.AsObject();
            var props = new Dictionary<string, FrontValue>(StringComparer.Ordinal);
            if (d["props"] is JsonObject pMap)
            {
                foreach (var (k, v) in pMap) props[k] = ToFrontValue(v);
            }
            return new PropQuery.DocEntry(d["path"]!.GetValue<string>(), props);
        }).ToList();

        foreach (var raw in file["cases"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var eval = PropQuery.Run(obj["text"]!.GetValue<string>(), docs, now);
            if (obj["error"] is { } errNode)
            {
                Assert.Equal(errNode.GetValue<int>(), eval.ErrorLine);
                continue;
            }
            Assert.Null(eval.ErrorLine);
            Assert.Equal(obj["out"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray(), eval.Paths);
            if (obj["as"] is { } asNode) Assert.Equal(asNode.GetValue<string>(), PropQuery.LabelOf(eval.Layout));
            if (obj["columns"] is JsonArray colArr) Assert.Equal(colArr.Select(x => x!.GetValue<string>()).ToArray(), eval.Columns);
            if (obj["by"] is { } byNode) Assert.Equal(byNode.GetValue<string>(), eval.GroupBy);
            if (obj["groups"] is JsonArray grpArr)
            {
                var wantGroups = grpArr.Select(g =>
                {
                    var pair = g!.AsArray();
                    return (pair[0]!.GetValue<string>(), (IReadOnlyList<string>)pair[1]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
                }).ToArray();
                Assert.Equal(wantGroups.Length, eval.Groups.Count);
                for (var i = 0; i < wantGroups.Length; i++)
                {
                    Assert.Equal(wantGroups[i].Item1, eval.Groups[i].Key);
                    Assert.Equal(wantGroups[i].Item2, eval.Groups[i].Paths);
                }
            }
        }
    }

    [Fact]
    public void 模板变量与日期展开()
    {
        var file = LoadJson("template.json");
        var now = Templates.Moment.Parse(file["now"]!.GetValue<string>())!.Value;
        var title = file["title"]!.GetValue<string>();
        var folder = file["folder"]!.GetValue<string>();

        foreach (var raw in file["cases"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var expanded = Templates.Expand(obj["text"]!.GetValue<string>(), title, folder, now);
            var formatted = expanded.Cursor is { } c ? expanded.Text[..c] + "‸" + expanded.Text[c..] : expanded.Text;
            Assert.Equal(obj["out"]!.GetValue<string>(), formatted);
        }
    }

    [Fact]
    public void 待办的日子解析补全分组与写回()
    {
        var file = LoadJson("dates.json");
        var now = Templates.Moment.Parse(file["now"]!.GetValue<string>())!.Value;

        foreach (var raw in file["tasks"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var parsed = TaskDates.Parse(obj["text"]!.GetValue<string>());
            Assert.Equal(obj["day"]?.GetValue<string>(), parsed.Day?.Formatted);
            Assert.Equal(obj["at"]?.GetValue<string>(), parsed.At);
            Assert.Equal(obj["show"]?.GetValue<string>(), parsed.Show);
        }
        foreach (var raw in file["type"]!.AsArray())
        {
            var obj = raw!.AsObject();
            Assert.Equal(obj["out"]?.GetValue<string>(), TaskDates.Complete(obj["word"]!.GetValue<string>(), now));
        }
        foreach (var raw in file["group"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var day = obj["day"]?.GetValue<string>() is { } ds ? CalendarDay.Parse(ds) : null;
            var at = obj["at"]?.GetValue<string>();
            Assert.Equal(obj["out"]!.GetValue<string>(), TaskDates.CodeOf(TaskDates.Group(day, at, now)));
        }
        foreach (var raw in file["set"]!.AsArray())
        {
            var obj = raw!.AsObject();
            var day = obj["day"]?.GetValue<string>() is { } ds ? CalendarDay.Parse(ds) : null;
            var at = obj["at"]?.GetValue<string>();
            Assert.Equal(obj["result"]?.GetValue<string>(), TaskDates.SetDate(obj["text"]!.GetValue<string>(), day, at));
        }
    }

    private static (string Plain, Span Selection) ParseTypingCursor(string marked)
    {
        var sb = new StringBuilder(marked.Length);
        int? caret = null, selStart = null, selEnd = null;
        foreach (var ch in marked)
        {
            if (ch == '‸') caret = sb.Length;
            else if (ch == '‹') selStart = sb.Length;
            else if (ch == '›') selEnd = sb.Length;
            else sb.Append(ch);
        }
        if (selStart is { } s && selEnd is { } e) return (sb.ToString(), new Span(s, e));
        var c = caret ?? sb.Length;
        return (sb.ToString(), new Span(c, c));
    }

    private static string FormatTypingCursor(string text, Span sel) =>
        sel.IsEmpty
            ? text[..sel.Start] + "‸" + text[sel.Start..]
            : text[..sel.Start] + "‹" + text[sel.Start..sel.End] + "›" + text[sel.End..];

    private static FrontValue ToFrontValue(JsonNode? node) => node switch
    {
        JsonArray arr => new FrontValue.List([.. arr.Select(x => x!.GetValue<string>())]),
        JsonValue val when val.TryGetValue<bool>(out var b) => new FrontValue.Bool(b),
        JsonValue val when val.TryGetValue<double>(out var n) => new FrontValue.Number(n),
        JsonValue val when val.TryGetValue<string>(out var s) => new FrontValue.Text(s),
        _ => new FrontValue.Raw(""),
    };
}
