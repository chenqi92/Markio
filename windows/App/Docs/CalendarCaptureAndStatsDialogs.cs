using System.Globalization;
using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.Text;

namespace Markio.Ui;

/// <summary>文档六种标记颜色（无紫色）与圆点。</summary>
internal static class DocColorVisuals
{
    public static Tone ToneOf(DocColor color) => color switch
    {
        DocColor.Red => new Tone(255, 0xD9, 0x48, 0x3B),
        DocColor.Orange => new Tone(255, 0xE0, 0x7A, 0x2B),
        DocColor.Yellow => new Tone(255, 0xC9, 0x9A, 0x1E),
        DocColor.Green => new Tone(255, 0x2F, 0x8F, 0x5B),
        DocColor.Blue => new Tone(255, 0x2D, 0x72, 0xB8),
        _ => new Tone(255, 0x7A, 0x82, 0x8E),
    };

    public static string LabelOf(DocColor color) => color switch
    {
        DocColor.Red => "红",
        DocColor.Orange => "橙",
        DocColor.Yellow => "黄",
        DocColor.Green => "绿",
        DocColor.Blue => "蓝",
        _ => "灰",
    };

    public static Ellipse? Dot(DocColor? color, double size = 7) => color is not { } c ? null : new Ellipse
    {
        Width = size,
        Height = size,
        Fill = Worn.Brush(ToneOf(c)),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static MenuFlyoutSubItem ColorSubMenu(AppModel model, DocCard card) =>
        Menus.Sub("颜色", Glyph.Palette,
        [
            .. Enum.GetValues<DocColor>().Select(c => Menus.Toggle(LabelOf(c), card.Color == c, () => _ = model.SetDocColor(card, c))),
            Menus.Split(),
            Menus.Toggle("无颜色", card.Color is null, () => _ = model.SetDocColor(card, null)),
        ]);
}

/// <summary>侧栏“今天”旁边的日记月历：写过的日子带小圆点，左右翻月，点哪天开哪天。</summary>
internal static class DailyCalendarFlyout
{
    public static void Show(FrameworkElement anchor, AppModel model)
    {
        var flyout = new Flyout { FlyoutPresenterStyle = Panels.Of(new Thickness(12, 10, 12, 12), 290) };
        var today = AppModel.TodayCalendarDay();
        var (year, month) = (today.Year, today.Month);
        var host = new Border();

        void Rebuild()
        {
            var written = model.WrittenDailyDays();
            var title = Make.Words($"{year}年{month}月", Voice.Heading, 14.5, 600, Use.Heading);
            var prevBtn = Flat.Icon(Glyph.Back, "上个月", () =>
            {
                var prev = new CalendarDay(year, month, 1).AddingMonths(-1);
                (year, month) = (prev.Year, prev.Month);
                Rebuild();
            }, 15);
            var todayBtn = new Flat(Make.Words("今天", Voice.Ui, 12, 500, Use.Accent).With(t => t.Margin = new Thickness(6, 2, 6, 2)), "今天", () =>
            {
                flyout.Hide();
                _ = model.Attempt(() => model.OpenDaily(today));
            }) { AllowFocusOnInteraction = false };
            var nextBtn = Flat.Icon(Glyph.Next, "下个月", () =>
            {
                var next = new CalendarDay(year, month, 1).AddingMonths(1);
                (year, month) = (next.Year, next.Month);
                Rebuild();
            }, 15);

            var header = Make.Line("Auto,*,Auto,Auto", 4, prevBtn, title.With(t => t.HorizontalAlignment = HorizontalAlignment.Center), todayBtn, nextBtn);

            var weekHead = new Grid { ColumnSpacing = 2 };
            string[] weekNames = ["一", "二", "三", "四", "五", "六", "日"];
            for (var c = 0; c < 7; c++)
            {
                weekHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                var w = Make.Words(weekNames[c], Voice.Ui, 11.5, use: Use.Ink3).With(t => t.HorizontalAlignment = HorizontalAlignment.Center);
                Grid.SetColumn(w, c);
                weekHead.Children.Add(w);
            }

            var grid = new Grid { RowSpacing = 2, ColumnSpacing = 2 };
            for (var c = 0; c < 7; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            for (var r = 0; r < 6; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });

            var firstDay = new CalendarDay(year, month, 1);
            var startOffset = firstDay.IsoWeekday - 1;
            var totalDays = CalendarDay.DaysInMonth(year, month);

            for (var d = 1; d <= totalDays; d++)
            {
                var day = new CalendarDay(year, month, d);
                var idx = startOffset + (d - 1);
                var isToday = day == today;
                var hasNote = written.Contains(day);

                var num = Make.Digits(d.ToString(CultureInfo.InvariantCulture), 12.5, isToday ? Use.OnAccent : Use.Ink)
                    .With(t => t.HorizontalAlignment = HorizontalAlignment.Center);
                var dot = new Ellipse
                {
                    Width = 4, Height = 4,
                    Fill = Worn.Brush(isToday ? Use.OnAccent : Use.Accent),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = hasNote ? 1 : 0,
                };
                var cell = new Flat(
                    Make.Column(1, num, dot).With(s => (s.HorizontalAlignment, s.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center)),
                    day.Formatted,
                    () =>
                    {
                        flyout.Hide();
                        _ = model.Attempt(() => model.OpenDaily(day));
                    })
                {
                    Width = 34, Height = 34, CornerRadius = new CornerRadius(17), AllowFocusOnInteraction = false,
                };
                if (isToday) cell.Background = Worn.Brush(Use.Accent);
                Grid.SetRow(cell, idx / 7);
                Grid.SetColumn(cell, idx % 7);
                grid.Children.Add(cell);
            }

            host.Child = Make.Column(8, header, weekHead, grid);
        }

        Rebuild();
        flyout.Content = host;
        flyout.ShowAt(anchor, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }
}

/// <summary>新建时挑“模板”文件夹里的模板。</summary>
internal static class TemplatePickerDialog
{
    public static async Task Show(XamlRoot root, AppModel model)
    {
        var templates = model.ListTemplates();
        if (templates.Count == 0)
        {
            model.Say("来源里还没有“模板”文件夹");
            return;
        }
        var titleBox = new TextBox { Header = "题目", Text = "未命名", MinWidth = Menus.Wide(root, 340) };
        DocCard? picked = null;
        ContentDialog dialog = null!;
        var list = Make.Column(3);
        foreach (var card in templates)
        {
            list.Children.Add(new Flat(
                Make.Line("18,*,Auto", 8, Make.Icon(Glyph.Doc, 16, Use.Ink2), Make.Words(card.Name, Voice.Ui, 14, 500), Make.Words(card.Folder, Voice.Ui, 12, use: Use.Ink3))
                    .With(g => g.Padding = new Thickness(8, 8, 8, 8)),
                card.Name,
                () =>
                {
                    picked = card;
                    Menus.Close(dialog);
                })
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });
        }
        dialog = Menus.Dialog(root, "从模板新建", Make.Column(10, titleBox, Rows.Scroll(list).With(s => s.MaxHeight = 260)));
        dialog.CloseButtonText = "取消";
        await Menus.Show(dialog);
        if (picked is not null) await model.NewDocWithTemplate(picked, titleBox.Text);
    }
}

/// <summary>随手记小窗：写了就走，关掉也留着草稿。</summary>
internal sealed class QuickNoteWindow : Window
{
    private static QuickNoteWindow? current;

    public static void ToggleOrShow(AppModel model)
    {
        if (current is not null)
        {
            current.Activate();
            Platform.Front(current);
            return;
        }
        current = new QuickNoteWindow(model);
        current.Activate();
        Platform.Front(current);
    }

    private QuickNoteWindow(AppModel model)
    {
        Title = "随手记";
        var box = new TextBox
        {
            Text = model.QuickNoteDraft,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "随手记几句…",
            BorderThickness = new Thickness(0),
            Background = Worn.Brush(Use.Page),
            FontFamily = Worn.Family(Voice.Text),
            FontSize = 14.5,
            Padding = new Thickness(14, 10, 14, 10),
        };
        box.TextChanged += (_, _) => model.QuickNoteDraft = box.Text;

        var saveBtn = new Button { Content = "存成一篇", Padding = new Thickness(12, 4, 12, 4) };
        saveBtn.Click += async (_, _) =>
        {
            if (await model.SaveQuickNoteAsDoc() is { } card)
            {
                box.Text = "";
                model.Show(card.Id);
                Close();
            }
        };
        var clearBtn = new Flat(Make.Words("清空", Voice.Ui, 12.5, use: Use.Ink2).With(t => t.Margin = new Thickness(8, 4, 8, 4)), "清空", () =>
        {
            box.Text = "";
            model.QuickNoteDraft = "";
        });

        var grip = new Border { Height = 36, Background = Worn.Brush(Use.Bar), Child = Make.Words("随手记", Voice.Heading, 13.5, 600, Use.Heading).With(t => t.Margin = new Thickness(14, 0, 0, 0)) };
        var foot = Make.Line("Auto,*,Auto", 8, clearBtn, null, saveBtn);
        foot.Padding = new Thickness(10, 6, 10, 8);
        var root = new Grid
        {
            Background = Worn.Brush(Use.Page),
            RequestedTheme = Worn.Look.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetRow(box, 1);
        var bottom = Make.Column(0, Make.Hairline(), foot);
        Grid.SetRow(bottom, 2);
        root.Children.Add(grip);
        root.Children.Add(box);
        root.Children.Add(bottom);
        Content = root;

        Platform.Extend(this, grip, root);
        Platform.Tint(this, Worn.Look);
        Platform.SetAlwaysOnTop(this, true, 360, 280);
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectionStart = box.Text.Length;
        };
        Closed += (_, _) => current = null;
    }
}

/// <summary>钉在角上的待办小窗：总在最前，能直接打勾。</summary>
internal sealed class PinnedTodoWindow : Window
{
    private static PinnedTodoWindow? current;

    public static void Toggle(AppModel model)
    {
        if (current is not null)
        {
            current.Close();
            current = null;
            return;
        }
        current = new PinnedTodoWindow(model);
        current.Activate();
        Platform.Front(current);
    }

    private readonly AppModel model;
    private readonly Chores chores;
    private readonly StackPanel list = new() { Spacing = 2, Padding = new Thickness(10, 6, 10, 14) };

    private PinnedTodoWindow(AppModel model)
    {
        (this.model, chores) = (model, new Chores(model));
        Title = "待办";
        var grip = new Border
        {
            Height = 36,
            Background = Worn.Brush(Use.Bar),
            Child = Make.Line("Auto,*", 6, Make.Icon(Glyph.Pin, 14, Use.Accent), Make.Words("待办", Voice.Heading, 13.5, 600, Use.Heading))
                .With(g => g.Margin = new Thickness(12, 0, 0, 0)),
        };
        var root = new Grid
        {
            Background = Worn.Brush(Use.Page),
            RequestedTheme = Worn.Look.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        var scroll = Rows.Scroll(list);
        Grid.SetRow(scroll, 1);
        root.Children.Add(grip);
        root.Children.Add(scroll);
        Content = root;

        Platform.Extend(this, grip, root);
        Platform.Tint(this, Worn.Look);
        Platform.SetAlwaysOnTop(this, true, 320, 420);

        chores.Changed += Rebuild;
        model.Changed += Reload;
        Reload();
        Closed += (_, _) =>
        {
            chores.Changed -= Rebuild;
            model.Changed -= Reload;
            model.Finish(chores.Finish);
            current = null;
        };
    }

    private void Reload() => _ = chores.Load();

    private void Rebuild()
    {
        list.Children.Clear();
        var groups = chores.Grouped();
        if (groups.Count == 0)
        {
            list.Children.Add(Make.Words("没有没做完的事", Voice.Ui, 13, use: Use.Ink3).With(t => t.Margin = new Thickness(8, 20, 8, 8)));
            return;
        }
        foreach (var (bucket, title, items) in groups)
        {
            var headTone = bucket == TaskDates.Bucket.Over ? Use.Bad : Use.Ink2;
            list.Children.Add(Make.Words($"{title}（{items.Count}）", Voice.Ui, 11.5, 600, headTone).With(t => t.Margin = new Thickness(4, 8, 4, 2)));
            foreach (var dt in items)
            {
                var todo = dt.Todo;
                var isDone = chores.IsDone(todo);
                var canDo = model.CanWrite(todo.Card);
                var box = new Border
                {
                    Width = 15, Height = 15, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0),
                };
                if (isDone) (box.Background, box.Child) = (Worn.Brush(Use.Accent), Make.Icon(Glyph.Check, 12, Use.OnAccent));
                else (box.BorderBrush, box.BorderThickness) = (Worn.Brush(Use.Edge), new Thickness(1.3));
                var showText = dt.Parsed.Show.Length > 0 ? dt.Parsed.Show : todo.Text;
                var words = Make.Words(showText, Voice.Ui, 13, use: isDone ? Use.Ink3 : Use.Ink, leading: 1.4, lines: 2);
                words.TextDecorations = isDone ? TextDecorations.Strikethrough : TextDecorations.None;
                list.Children.Add(Make.Line("24,*", 4,
                    new Flat(box, showText, () => _ = model.Attempt(() => chores.Tick(todo))) { IsEnabled = canDo, AllowFocusOnInteraction = false },
                    new Flat(words.With(w => w.Margin = new Thickness(2, 3, 4, 3)), showText, () => model.Show(todo.Card.Id, Span.At(todo.Mark)))
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch, AllowFocusOnInteraction = false,
                    }));
            }
        }
    }
}

/// <summary>状态栏字数浮窗（全文与选区另算）以及整个资料库统计页（自绘月度柱状图，无紫色）。</summary>
internal static class StatsViews
{
    public static void ShowDocStats(FrameworkElement anchor, Editor editor)
    {
        var full = TextStats.Of(editor.Draft.Text);
        var sel = editor.Selected;
        var selectedStats = !sel.IsEmpty ? TextStats.Of(editor.Draft.Text[sel.Start..sel.End]) : null;

        Grid Metric(string label, string value, string? sub = null) =>
            Make.Line("*,Auto", 12,
                Make.Words(label, Voice.Ui, 12.5, use: Use.Ink2),
                Make.Digits(sub is null ? value : $"{value}（选中 {sub}）", 12.5, Use.Ink));

        var col = Make.Column(6,
            Metric("字数", $"{full.Characters:N0}", selectedStats is { } s1 ? $"{s1.Characters:N0}" : null),
            Metric("词数", $"{full.Words:N0}", selectedStats is { } s2 ? $"{s2.Words:N0}" : null),
            Metric("段落", $"{full.Paragraphs:N0}", selectedStats is { } s3 ? $"{s3.Paragraphs:N0}" : null),
            Metric("标点", $"{full.Punctuation:N0}", selectedStats is { } s4 ? $"{s4.Punctuation:N0}" : null),
            Make.Hairline(),
            Metric("预计读完", full.ReadingMinutes == 0 ? "不到 1 分钟" : $"{full.ReadingMinutes} 分钟",
                selectedStats is { } s5 ? $"{Math.Max(1, s5.ReadingMinutes)} 分钟" : null));

        var flyout = new Flyout
        {
            FlyoutPresenterStyle = Panels.Of(new Thickness(14, 12, 14, 12), 280),
            Content = col,
        };
        flyout.ShowAt(anchor, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedRight });
    }

    public static async Task ShowLibraryStats(XamlRoot root, AppModel model)
    {
        var monthly = await model.Attempt(model.Library.MonthlyWritingStats) ?? [];
        var totalDocs = model.Docs.Count;
        var totalWords = model.Docs.Sum(d => (long)d.Words);

        var summary = Make.Line("*,*", 16,
            SummaryBox("篇数", $"{totalDocs:N0} 篇"),
            SummaryBox("总字数", $"{totalWords:N0} 字"));

        var recentMonths = monthly.TakeLast(12).ToList();
        var maxWords = Math.Max(1, recentMonths.Select(m => m.Words).DefaultIfEmpty(1).Max());
        var barsGrid = new Grid { Height = 160, ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        for (var i = 0; i < Math.Max(1, recentMonths.Count); i++)
        {
            barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        if (recentMonths.Count == 0)
        {
            barsGrid.Children.Add(Make.Words("还没有写作记录", Voice.Ui, 13, use: Use.Ink3).With(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        }
        else
        {
            for (var i = 0; i < recentMonths.Count; i++)
            {
                var item = recentMonths[i];
                var barHeight = Math.Max(4, Math.Round(108.0 * item.Words / maxWords));
                var shortMonth = item.Month.Length >= 7 ? item.Month[5..] + "月" : item.Month;
                var barCol = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4 };
                barCol.Children.Add(Make.Digits(item.Words >= 1000 ? $"{item.Words / 1000.0:0.#}k" : $"{item.Words}", 10.5, Use.Ink3)
                    .With(t => t.HorizontalAlignment = HorizontalAlignment.Center));
                barCol.Children.Add(new Border
                {
                    Height = barHeight,
                    Background = Worn.Brush(Use.Accent),
                    CornerRadius = new CornerRadius(4, 4, 2, 2),
                }.With(b => ToolTipService.SetToolTip(b, $"{item.Month}：{item.Words:N0} 字，{item.Docs} 篇")));
                barCol.Children.Add(Make.Digits(shortMonth, 11, Use.Ink2).With(t => t.HorizontalAlignment = HorizontalAlignment.Center));
                Grid.SetColumn(barCol, i);
                barsGrid.Children.Add(barCol);
            }
        }

        var content = Make.Column(16,
            summary,
            Make.Words("每月字数", Voice.Heading, 14.5, 600, Use.Heading),
            new Border
            {
                Child = barsGrid,
                Background = Worn.Brush(Use.Sunk),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 12, 12, 10),
            });
        content.MinWidth = Menus.Wide(root, 480);

        var dialog = Menus.Dialog(root, "资料库统计", content);
        dialog.CloseButtonText = "好";
        await Menus.Show(dialog);
    }

    private static Border SummaryBox(string label, string value) => new()
    {
        Child = Make.Column(4, Make.Words(label, Voice.Ui, 12.5, use: Use.Ink2), Make.Digits(value, 20, Use.Ink)),
        Background = Worn.Brush(Use.Sunk),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 10, 14, 10),
    };
}

/// <summary>一处来源的附件盘点（缩略图、多大、哪几篇用到、没用到的一组删进回收站），以及文档跨来源搬移。</summary>
internal static class PlaceExtraDialogs
{
    public static async Task ShowAttachments(XamlRoot root, AppModel model, Place place)
    {
        var onlyUnused = false;
        var host = new StackPanel { Spacing = 10, MinWidth = Menus.Wide(root, 500) };

        async Task Reload()
        {
            host.Children.Clear();
            var items = await model.Attempt(() => model.Library.Attachments(place.Id, model.OpenDraftTexts())) ?? [];
            var unusedList = items.Where(i => i.IsUnused).ToList();
            var shown = onlyUnused ? unusedList : items;

            var filterBtn = new Flat(
                Make.Words(onlyUnused ? $"没用到的（{unusedList.Count}）" : $"全部（{items.Count}）", Voice.Ui, 12.5, 600, Use.Accent).With(t => t.Margin = new Thickness(8, 4, 8, 4)),
                "切换筛选",
                () =>
                {
                    onlyUnused = !onlyUnused;
                    _ = Reload();
                })
            {
                Background = Worn.Brush(Use.Sunk), CornerRadius = new CornerRadius(6),
            };

            Button? cleanBtn = model.CanWrite(place.Id) && unusedList.Count > 0 ? new Button { Content = $"清理没用到的（{unusedList.Count}）", Padding = new Thickness(10, 4, 10, 4) } : null;
            if (cleanBtn is not null)
            {
                cleanBtn.Click += async (_, _) =>
                {
                    var totalBytes = unusedList.Sum(u => u.Size);
                    if (!await Menus.Ask(root, $"把 {unusedList.Count} 个没用到的附件放进回收站？", $"共 {Parcel.Weigh(totalBytes)}，可从回收站还原。", "放进回收站")) return;
                    foreach (var u in unusedList) await model.Attempt(() => model.Library.Trash(u.Path, place.Id));
                    await model.Refresh();
                    await Reload();
                };
            }

            host.Children.Add(Make.Line("Auto,*,Auto", 8, filterBtn, null, cleanBtn));

            if (shown.Count == 0)
            {
                host.Children.Add(Make.Words(onlyUnused ? "没有没用到的附件" : "这一处还没有附件", Voice.Ui, 13.5, use: Use.Ink3).With(t => t.Margin = new Thickness(4, 24, 4, 24)));
                return;
            }

            var listCol = Make.Column(4);
            foreach (var att in shown)
            {
                var thumb = new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(5), Background = Worn.Brush(Use.Sunk),
                    Child = Make.Icon(att.IsPicture ? Glyph.Image : Glyph.Paperclip, 18, Use.Ink3).With(ic => ic.HorizontalAlignment = HorizontalAlignment.Center),
                };
                if (att.IsPicture && att.Size is > 0 and < 8_000_000) _ = LoadThumbAsync(model, place.Id, att.Path, thumb);

                var usedWords = att.IsUnused ? "没用到" : $"用到：{string.Join("、", att.UsedBy.Take(3).Select(Paths.Stem))}{(att.UsedBy.Count > 3 ? $" 等 {att.UsedBy.Count} 篇" : "")}";
                var info = Make.Column(2,
                    Make.Words(Paths.Name(att.Path), Voice.Ui, 13.5, 500),
                    Make.Words($"{Parcel.Weigh(att.Size)} · {usedWords}", Voice.Ui, 12, use: att.IsUnused ? Use.Need : Use.Ink2));

                Flat? trashOne = model.CanWrite(place.Id)
                    ? Flat.Icon(Glyph.Bin, $"删除 {att.Path}", () => _ = model.Attempt(async () =>
                    {
                        await model.Library.Trash(att.Path, place.Id);
                        await model.Refresh();
                        await Reload();
                    }), 16, Use.Ink2)
                    : null;

                listCol.Children.Add(Make.Line("36,*,Auto", 10, thumb, info, trashOne).With(g => g.Padding = new Thickness(4, 5, 4, 5)));
                listCol.Children.Add(Make.Hairline());
            }
            host.Children.Add(Rows.Scroll(listCol).With(s => s.MaxHeight = 360));
        }

        await Reload();
        var dialog = Menus.Dialog(root, $"{place.Name} · 附件", host);
        dialog.CloseButtonText = "好";
        await Menus.Show(dialog);
    }

    private static async Task LoadThumbAsync(AppModel model, PlaceId place, string path, Border target)
    {
        try
        {
            var bytes = await model.Library.Read(path, place);
            var src = await Editing.Images.Load(bytes, path);
            target.Child = new Image { Source = src, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        }
        catch
        {
        }
    }

    public static async Task MoveDocAcrossPlaces(XamlRoot root, AppModel model, DocCard card)
    {
        var targets = model.Writable.Where(p => p.Id != card.Place).ToList();
        if (targets.Count == 0)
        {
            model.Say("没有别的能写的来源");
            return;
        }
        var placeCombo = new ComboBox
        {
            Header = "目标来源",
            ItemsSource = targets.Select(p => p.Name).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var folderBox = new TextBox { Header = "目标文件夹", Text = card.Folder, MinWidth = Menus.Wide(root, 340) };
        var dialog = Menus.Dialog(root, $"挪到别的来源：{card.Name}", Make.Column(10, placeCombo, folderBox));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("挪过去", "取消");
        if (await Menus.Show(dialog) != ContentDialogResult.Primary || placeCombo.SelectedIndex < 0) return;
        var chosenPlace = targets[placeCombo.SelectedIndex];
        await model.SaveAll(TimeSpan.FromSeconds(5));
        await model.CloseTabs([card.Id], isForgetting: true);
        if (await model.Attempt(() => model.Library.MoveAcrossPlaces(card.Id, chosenPlace.Id, folderBox.Text.Trim())) is { } moved)
        {
            await model.Refresh();
            model.Show(moved.Id);
        }
    }
}
