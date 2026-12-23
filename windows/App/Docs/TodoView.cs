using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>所有文档里没做完的事，按哪一篇归在一起。</summary>
internal sealed partial class TodoView : IPane
{
    private abstract record Item
    {
        public sealed record Head(DocCard Card) : Item;

        public sealed record Task(Todo Todo, bool IsFirst, bool IsDone, bool CanDo) : Item;
    }

    private readonly AppModel model;
    private readonly ListPane pane = new(new Bar("待办"));
    private IReadOnlyList<Todo> all = [];

    /// <summary>点过了、还没写进文件的，先打上勾。</summary>
    private readonly HashSet<(DocId, int)> done = [];

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public TodoView(AppModel model)
    {
        this.model = model;
        model.Changed += Look;
        Look();
    }

    public void Leave() => model.Changed -= Look;

    private void Look() => _ = model.Attempt(Fetch);

    private async Task Fetch()
    {
        if (!model.IsLoaded) return;
        all = await model.Library.Todos();
        Build();
    }

    /// <summary>方框当场就打上勾，写进文件、重新取来以后这一行才走。没写成，勾又退回去。</summary>
    private async Task Finish(Todo todo)
    {
        if (!done.Add((todo.Card.Id, todo.Mark))) return;
        Build();
        await model.Complete(todo);
        done.Remove((todo.Card.Id, todo.Mark));
        await Fetch();
    }

    private void Build()
    {
        var items = new List<Item>();
        foreach (var own in all.GroupBy(it => it.Card.Id))
        {
            items.Add(new Item.Head(own.First().Card));
            items.AddRange(own.Select((todo, at) => new Item.Task(todo, at == 0, done.Contains((todo.Card.Id, todo.Mark)), model.CanWrite(todo.Card))));
        }
        if (items.Count == 0) pane.Show(Make.Empty(Glyph.Check, "没有没做完的事"));
        else pane.Show([.. items.Select(item => new Rows.Item(item, () => item is Item.Task task ? Row(task) : Head(((Item.Head)item).Card)))]);
    }

    private static TextBlock Head(DocCard card)
    {
        var words = Make.Words(card.Name, Voice.Ui, 13, 550, Use.Ink2);
        words.Margin = new Thickness(12, 16, 12, 6);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level2);
        return words;
    }

    private UIElement Row(Item.Task item)
    {
        var todo = item.Todo;
        var box = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 5)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        if (item.IsDone) (box.Background, box.Child) = (Worn.Brush(Use.Accent), Make.Icon(Glyph.Check, 15, Use.OnAccent).With(it => it.HorizontalAlignment = HorizontalAlignment.Center));
        else (box.BorderBrush, box.BorderThickness) = (Worn.Brush(Use.Edge), new Thickness(1.5));
        var words = Make.Words(todo.Text, Voice.Text, Worn.Skin.Type.RowSize, use: item.IsDone ? Use.Ink3 : Use.Ink, leading: 1.45, lines: 4);
        words.Margin = new Thickness(8, 9, 10, 9);
        var line = Make.Line(
            "40,*", 0, new Flat(box, $"做完了：{todo.Text}", () => _ = model.Attempt(() => Finish(todo))) { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = item.CanDo },
            new Flat(words, todo.Text, () => model.Show(todo.Card.Id, Span.At(todo.Mark))) { HorizontalAlignment = HorizontalAlignment.Stretch });
        return item.IsFirst ? line : Make.Column(0, Make.Hairline(margin: new Thickness(48, 0, 12, 0)), line);
    }
}
