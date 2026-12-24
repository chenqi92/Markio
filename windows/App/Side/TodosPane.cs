using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Text;

namespace Markio.Ui.Side;

/// <summary>没做完的事，按文档分开。勾了停一下才拿走，见 <see cref="Chores"/>。</summary>
internal sealed partial class TodosPane : Grid, IPart
{
    private readonly AppModel model;
    private readonly Chores chores;
    private readonly Rows rows = new();
    private FrameworkElement? empty;

    public TodosPane(AppModel model)
    {
        (this.model, chores) = (model, new Chores(model));
        rows.View.Margin = new Thickness(0, 0, 0, 16);
        Children.Add(Rows.Scroll(rows.View));
        this.Named("待办");
        chores.Changed += Build;
        model.Changed += Load;
        Load();
    }

    public void Leave()
    {
        chores.Changed -= Build;
        model.Changed -= Load;
        model.Finish(chores.Finish);
    }

    public void Enter()
    {
    }

    private void Load() => _ = chores.Load();

    private void Build()
    {
        var items = new List<Rows.Item>();
        foreach (var own in (chores.All ?? []).GroupBy(todo => todo.Card.Id))
        {
            var card = own.First().Card;
            items.Add(new Rows.Item(("head", card.Id, card.Name), () => Head(card)));
            foreach (var todo in own)
            {
                var (isDone, canDo) = (chores.IsDone(todo), model.CanWrite(todo.Card));
                items.Add(new Rows.Item((todo.Card.Id, todo.Mark, todo.Text, isDone, canDo), () => Row(todo, isDone, canDo)));
            }
        }
        rows.Show(items);
        if (empty is not null) Children.Remove(empty);
        empty = chores.All is { Count: 0 } ? TagsPane.Note("没有没做完的事") : null;
        if (empty is not null) Children.Add(empty);
    }

    private static TextBlock Head(DocCard card)
    {
        var words = Make.Words(card.Name, Voice.Ui, 12.5, 600, Use.SideInk2);
        words.Margin = new Thickness(17, 12, 14, 4);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level2);
        return words;
    }

    private Grid Row(Todo todo, bool isDone, bool canDo)
    {
        var box = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 4)), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        if (isDone) (box.Background, box.Child) = (Worn.Brush(Use.Accent), Make.Icon(Glyph.Check, 13, Use.OnAccent).With(it => it.HorizontalAlignment = HorizontalAlignment.Center));
        else (box.BorderBrush, box.BorderThickness) = (Worn.Brush(Use.SideInk2), new Thickness(1.3));
        var words = Make.Words(todo.Text, Voice.Ui, SideRow.Size, use: isDone ? Use.SideInk2 : Use.SideInk, leading: 1.45, lines: 3);
        (words.Margin, words.TextDecorations) = (new Thickness(4, 4, 6, 4), isDone ? TextDecorations.Strikethrough : TextDecorations.None);
        var line = Make.Line("26,*", 0,
            new Flat(box, isDone ? $"还没做完：{todo.Text}" : $"做完了：{todo.Text}", () => _ = model.Attempt(() => chores.Tick(todo))) { IsEnabled = canDo, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, AllowFocusOnInteraction = false },
            new Flat(words, todo.Text, () => model.Glance(todo.Card.Id, Span.At(todo.Mark))) { HorizontalAlignment = HorizontalAlignment.Stretch });
        line.Margin = new Thickness(11, 0, 8, 0);
        return line;
    }
}
