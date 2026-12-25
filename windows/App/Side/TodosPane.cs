using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Text;

namespace Markio.Ui.Side;

/// <summary>没做完的事，按“过了、今天、以后、没定日子”分四组，无 200 条上限，能钉在桌面一角。勾了停一下才拿走，见 <see cref="Chores"/>。</summary>
internal sealed partial class TodosPane : Grid, IPart
{
    private readonly AppModel model;
    private readonly Chores chores;
    private readonly Rows rows = new();
    private FrameworkElement? empty;

    public TodosPane(AppModel model)
    {
        (this.model, chores) = (model, new Chores(model));
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var pinBar = Make.Line("*,Auto", 4,
            Make.Words("待办", Voice.Ui, 12, 600, Use.SideInk2).With(t => t.Margin = new Thickness(14, 0, 0, 0)),
            Flat.Icon(Glyph.Pin, "钉在角上的待办", () => PinnedTodoWindow.Toggle(model), 15, Use.SideInk2));
        pinBar.Padding = new Thickness(0, 2, 8, 2);
        rows.View.Margin = new Thickness(0, 0, 0, 16);
        var scroll = Rows.Scroll(rows.View);
        SetRow(scroll, 1);
        Children.Add(pinBar);
        Children.Add(scroll);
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
        foreach (var (bucket, title, bucketItems) in chores.Grouped())
        {
            items.Add(new Rows.Item(("bucket", bucket, bucketItems.Count), () => BucketHead(title, bucketItems.Count, bucket == TaskDates.Bucket.Over)));
            foreach (var dt in bucketItems)
            {
                var todo = dt.Todo;
                var (isDone, canDo) = (chores.IsDone(todo), model.CanWrite(todo.Card));
                items.Add(new Rows.Item((todo.Card.Id, todo.Mark, todo.Text, isDone, canDo), () => Row(dt, isDone, canDo)));
            }
        }
        rows.Show(items);
        if (empty is not null) Children.Remove(empty);
        empty = chores.All is { Count: 0 } ? TagsPane.Note("没有没做完的事").With(e => SetRow(e, 1)) : null;
        if (empty is not null) Children.Add(empty);
        _ = CheckFirstTimedNotificationConsent();
    }

    private async Task CheckFirstTimedNotificationConsent()
    {
        if (model.Memory.TodoNotificationsAsked || XamlRoot is not { } root) return;
        var all = chores.All;
        if (all is null || !all.Any(t => TaskDates.Parse(t.Text).At is not null)) return;
        model.Memory.TodoNotificationsAsked = true;
        var allow = await Menus.Ask(root, "待办到点时发本地通知？", null, "开启通知");
        model.Memory.TodoNotificationsEnabled = allow;
        if (allow) Platform.SyncTodoNotifications(all, true);
    }

    private static TextBlock BucketHead(string title, int count, bool isOverdue)
    {
        var words = Make.Words($"{title}　{count}", Voice.Ui, 12.5, 600, isOverdue ? Use.Bad : Use.SideInk2);
        words.Margin = new Thickness(17, 12, 14, 4);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level2);
        return words;
    }

    private Grid Row(Chores.DatedTodo dt, bool isDone, bool canDo)
    {
        var todo = dt.Todo;
        var box = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 4)), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        if (isDone) (box.Background, box.Child) = (Worn.Brush(Use.Accent), Make.Icon(Glyph.Check, 13, Use.OnAccent).With(it => it.HorizontalAlignment = HorizontalAlignment.Center));
        else (box.BorderBrush, box.BorderThickness) = (Worn.Brush(Use.SideInk2), new Thickness(1.3));
        var showText = dt.Parsed.Show.Length > 0 ? dt.Parsed.Show : todo.Text;
        var words = Make.Words(showText, Voice.Ui, SideRow.Size, use: isDone ? Use.SideInk2 : Use.SideInk, leading: 1.45, lines: 3);
        (words.Margin, words.TextDecorations) = (new Thickness(4, 4, 6, 1), isDone ? TextDecorations.Strikethrough : TextDecorations.None);
        var metaText = dt.Parsed.Day is { } d
            ? $"{todo.Card.Name} · {d.Formatted}{(dt.Parsed.At is { } a ? " " + a : "")}"
            : todo.Card.Name;
        var meta = Make.Words(metaText, Voice.Ui, 11.5, use: dt.Bucket == TaskDates.Bucket.Over && !isDone ? Use.Bad : Use.SideInk2)
            .With(m => m.Margin = new Thickness(4, 0, 6, 4));

        var openBtn = new Flat(Make.Column(0, words, meta), todo.Text, () => model.Glance(todo.Card.Id, Span.At(todo.Mark)))
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (canDo)
        {
            Menus.Context(openBtn, () => Menus.Of(
                Menus.Item("设成今天", Glyph.Today, () => _ = chores.SetDate(todo, AppModel.TodayCalendarDay(), dt.Parsed.At)),
                Menus.Item("设成明天", Glyph.Today, () => _ = chores.SetDate(todo, AppModel.TodayCalendarDay().AddingDays(1), dt.Parsed.At)),
                Menus.Item("设日子与时间…", Glyph.Bell, () => _ = AskTodoDateTime(todo, dt.Parsed)),
                dt.Parsed.Day is not null ? Menus.Item("去掉日子", Glyph.Close, () => _ = chores.SetDate(todo, null)) : null));
        }

        var line = Make.Line("26,*", 0,
            new Flat(box, isDone ? $"还没做完：{todo.Text}" : $"做完了：{todo.Text}", () => _ = model.Attempt(() => chores.Tick(todo))) { IsEnabled = canDo, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, AllowFocusOnInteraction = false },
            openBtn);
        line.Margin = new Thickness(11, 0, 8, 0);
        return line;
    }

    private async Task AskTodoDateTime(Todo todo, TaskDates.ParsedTask current)
    {
        if (XamlRoot is not { } root) return;
        var initText = current.Day is { } d ? (current.At is { } a ? $"{d.Formatted} {a}" : d.Formatted) : "明天 09:00";
        if (await Menus.AskName(root, "日子与时间（如 明天 09:00 或 2026-12-26 14:30）", initText) is not { } raw) return;
        if (TaskDates.Complete(raw, AppModel.CurrentMoment()) is not { } token)
        {
            model.Say("没认出这个日子写法");
            return;
        }
        var parsed = TaskDates.Parse("- [ ] 事 " + token);
        await chores.SetDate(todo, parsed.Day, parsed.At);
        if (parsed.At is not null)
        {
            await CheckFirstTimedNotificationConsent();
            if (model.Memory.TodoNotificationsEnabled && chores.All is { } all) Platform.SyncTodoNotifications(all, true);
        }
    }
}
