using System.Text.Json.Nodes;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class CaretTests
{
    private static CaretStep Step(string name) => Enum.Parse<CaretStep>(name.Replace("_", "", StringComparison.Ordinal), ignoreCase: true);

    /// <summary>一个动作。只有名字的写成文字，带内容的写成 <c>{"名字": 内容}</c>。</summary>
    private static CaretAction Action(JsonNode? node)
    {
        if (node is JsonValue)
        {
            return node.GetValue<string>() switch
            {
                "enter" => CaretAction.Enter,
                "tab" => CaretAction.Tab,
                "back_tab" => CaretAction.BackTab,
                "add_above" => CaretAction.AddAbove,
                "add_below" => CaretAction.AddBelow,
                "next" => CaretAction.Next,
                "all" => CaretAction.All,
                "split" => CaretAction.Split,
                "single" => CaretAction.Single,
                "everything" => CaretAction.Everything,
                var step => new CaretAction.Move(Step(step)),
            };
        }
        var (name, value) = Assert.Single((JsonObject)node!);
        return name switch
        {
            "type" => new CaretAction.Type(value!.GetValue<string>()),
            "paste" => new CaretAction.Paste(value!.GetValue<string>()),
            "delete" => new CaretAction.Delete(Step(value!.GetValue<string>())),
            "select" => new CaretAction.Select(Step(value!.GetValue<string>())),
            "column" when value is JsonArray { Count: 4 } at => new CaretAction.Box(at[0]!.GetValue<int>(), at[1]!.GetValue<int>(), at[2]!.GetValue<int>(), at[3]!.GetValue<int>()),
            _ => throw new InvalidDataException($"不认识的动作 {name}"),
        };
    }

    [Fact]
    public void 每条用例()
    {
        foreach (var item in Case.Load("carets.json", "text", "language", "do", "result"))
        {
            var (from, language) = (new Marked(item.Text("text"), hasCarets: true), item.TryText("language"));
            var actions = item["do"] is JsonArray list ? list.Select(Action).ToList() : [Action(item["do"])];
            // Markdown 有没有语法树都一样。
            foreach (var isPlain in language == "markdown" ? (bool[])[false, true] : [true])
            {
                if (isPlain && item.Name.Contains("代码块", StringComparison.Ordinal)) continue;
                var (draft, carets, screen, edits) = (new Draft(from.Text, isPlain, language), new Carets(from.Carets), from.Text, 0);
                foreach (var action in actions)
                {
                    // 不带撤销的那一条路，结果一样。
                    var (same, after) = carets.Act(action, screen, language);
                    var change = draft.Act(action, ref carets);
                    if (language is null) Assert.Equal((change, carets), (same, after));
                    screen = screen.With(change.Edits);
                    Assert.Equal(carets.Ranges, change.Carets);
                    edits += change.Edits.Count == 0 ? 0 : 1;
                }
                Assert.Equal((item.Name, item.Text("result")), (item.Name, Marked.Put(carets.All, draft.Text)));
                Assert.Equal(screen, draft.Text);
                Assert.True(draft.CanUndo == edits > 0, $"{item.Name}：没有改字的不算一步");
                if (edits == 0) continue;
                // 撤销回到原来，重做回到做完，光标也都回去。
                TextChange? last = null;
                while (draft.Undo() is { } change) last = change;
                Assert.Equal(from.Text, draft.Text);
                if (actions.Count == 1) Assert.Equal(new Carets(from.Carets).Ranges, last!.Carets);
                while (draft.Redo() is { } change) last = change;
                Assert.Equal(screen, draft.Text);
                if (actions.Count == 1) Assert.Equal(carets.Ranges, last!.Carets);
            }
        }
    }

    /// <summary>几个光标接着打的字，撤销一次全回去，光标也回到原来那几处。</summary>
    [Fact]
    public void 几个光标连着打字算一步()
    {
        var now = 0.0;
        var draft = new Draft("甲\n乙\n丙", isPlain: true) { Clock = () => TimeSpan.FromSeconds(now += 0.1) };
        var carets = new Carets([Span.At(1), Span.At(3), Span.At(5)]);
        foreach (var letter in "abc") draft.Act(new CaretAction.Type(letter.ToString()), ref carets);
        draft.Act(new CaretAction.Delete(CaretStep.Left), ref carets);
        Assert.Equal("甲ab\n乙ab\n丙ab", draft.Text);
        Assert.Equal([Span.At(1), Span.At(3), Span.At(5)], draft.Undo()!.Carets);
        Assert.Equal("甲\n乙\n丙", draft.Text);
        Assert.False(draft.CanUndo);
        Assert.Equal([Span.At(3), Span.At(7), Span.At(11)], draft.Redo()!.Carets);
    }

    [Fact]
    public void 拷贝几段一段一行()
    {
        var carets = new Carets([new Span(0, 1), Span.At(2), new Span(3, 5)]);
        Assert.Equal("甲\n丁戊", carets.Words("甲乙丙丁戊"));
    }

    /// <summary>别处把文字改短了，再动光标不能崩。</summary>
    [Fact]
    public void 出界的光标收回来()
    {
        var (draft, carets) = (new Draft("茶", isPlain: true), new Carets([Span.At(5), Span.At(9)]));
        draft.Act(new CaretAction.Type("叶"), ref carets);
        Assert.Equal(("茶叶", 1), (draft.Text, carets.All.Count));
    }
}
