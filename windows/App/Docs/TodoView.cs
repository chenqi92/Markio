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

        public sealed record Task(Todo Todo, bool IsFirst) : Item;
    }

    private readonly AppModel model;
    private readonly ListPane pane = new(new Bar("待办"));

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public TodoView(AppModel model)
    {
        this.model = model;
        model.Changed += Fetch;
        Fetch();
    }

    public void Leave() => model.Changed -= Fetch;

    private async void Fetch()
    {
        if (!model.IsLoaded || await model.Attempt(() => model.Library.Todos()) is not { } todos) return;
        var items = new List<Item>();
        foreach (var own in todos.GroupBy(it => it.Card.Id))
        {
            items.Add(new Item.Head(own.First().Card));
            items.AddRange(own.Select((todo, at) => new Item.Task(todo, at == 0)));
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
            Width = 18, Height = 18, BorderBrush = Worn.Brush(Use.Edge), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 5)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var words = Make.Words(todo.Text, Voice.Text, Worn.Skin.Type.RowSize, leading: 1.45, lines: 4);
        words.Margin = new Thickness(8, 9, 10, 9);
        var line = Make.Line(
            "40,*", 0, new Flat(box, $"做完了：{todo.Text}", () => model.Complete(todo)) { HorizontalAlignment = HorizontalAlignment.Stretch },
            new Flat(words, todo.Text, () => model.Show(todo.Card.Id, Span.At(todo.Mark))) { HorizontalAlignment = HorizontalAlignment.Stretch });
        return item.IsFirst ? line : Make.Column(0, Make.Hairline(margin: new Thickness(48, 0, 12, 0)), line);
    }
}
