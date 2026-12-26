using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>挑主题、管来源。</summary>
internal static class SettingsDialog
{
    /// <summary>开出来以后键盘停在哪里。</summary>
    private enum Stop { Top, Skin, Shade, Models }

    /// <param name="isAboutModels">直接看“模型”那一节。</param>
    public static Task Show(XamlRoot root, AppModel model, Wardrobe wardrobe, AddPlace adder, bool isAboutModels = false, Action? onSystemChanged = null) =>
        Show(root, model, wardrobe, adder, isAboutModels ? Stop.Models : Stop.Top, onSystemChanged);

    private enum Category { All, Appearance, Writing, Places, Ai }

    private static async Task Show(XamlRoot root, AppModel model, Wardrobe wardrobe, AddPlace adder, Stop stop, Action? onSystemChanged = null)
    {
        var column = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        // 开着的时候窗口也会变窄。
        void Fit(XamlRoot now, XamlRootChangedEventArgs? args) => column.Width = Menus.Wide(now, 560, 18);
        Fit(root, null);

        var activeCategory = stop == Stop.Models ? Category.Ai : Category.All;
        var appearanceGroup = new StackPanel();
        var writingGroup = new StackPanel();
        var placesGroup = new StackPanel();
        var aiGroup = new StackPanel();
        var pillButtons = new List<(Category Cat, Flat Btn)>();

        void RefreshCategories()
        {
            appearanceGroup.Visibility = activeCategory is Category.All or Category.Appearance ? Visibility.Visible : Visibility.Collapsed;
            writingGroup.Visibility = activeCategory is Category.All or Category.Writing ? Visibility.Visible : Visibility.Collapsed;
            placesGroup.Visibility = activeCategory is Category.All or Category.Places ? Visibility.Visible : Visibility.Collapsed;
            aiGroup.Visibility = activeCategory is Category.All or Category.Ai ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (cat, btn) in pillButtons)
            {
                var isOn = cat == activeCategory;
                btn.Background = Worn.Brush(isOn ? Use.Wash : Use.Sunk);
                if (btn.Content is TextBlock tb)
                {
                    tb.Foreground = Worn.Brush(isOn ? Use.WashInk : Use.Ink2);
                    tb.FontWeight = new Windows.UI.Text.FontWeight((ushort)(isOn ? 620 : 480));
                }
            }
        }

        var catRow = Make.Row(6);
        foreach (var (cat, label) in (IEnumerable<(Category, string)>)[
            (Category.All, "全部"), (Category.Appearance, "外观"), (Category.Writing, "写作"), (Category.Places, "来源与同步"), (Category.Ai, "AI 与连接")])
        {
            var words = Make.Words(label, Voice.Ui, 12.5, 500, Use.Ink2).With(t => t.Margin = new Thickness(11, 4, 11, 4.5));
            var btn = new Flat(words, label, () =>
            {
                activeCategory = cat;
                RefreshCategories();
            }) { CornerRadius = new CornerRadius(999), AllowFocusOnInteraction = false };
            pillButtons.Add((cat, btn));
            catRow.Children.Add(btn);
        }
        catRow.Margin = new Thickness(0, 0, 0, 14);
        column.Children.Add(catRow);

        var dialog = Menus.Dialog(root, "设置", Rows.Scroll(column));
        dialog.Resources["ContentDialogMaxWidth"] = 680.0;
        dialog.CloseButtonText = "好";
        dialog.DefaultButton = ContentDialogButton.Close;
        // 换主题要把界面重搭一遍，对话框也得换新的，先关上再开。
        Stop? again = null;
        Func<Task>? pendingChange = null;
        void Then(Stop from, FrameworkElement? source, Func<Windows.Foundation.Point?, Task> act)
        {
            var origin = CenterOf(source);
            again = from;
            pendingChange = () => act(origin);
            Menus.Close(dialog);
        }
        var sources = new Part();
        appearanceGroup.Children.Add(Make.Section("主题"));
        appearanceGroup.Children.Add(Skins(wardrobe, (picked, button) => Then(Stop.Skin, button, origin => wardrobe.WearAsync(picked, origin)), out var skin));
        appearanceGroup.Children.Add(Shades(wardrobe, (picked, button) => Then(Stop.Shade, button, origin => wardrobe.LightAsync(picked, origin)), out var shade));
        // 换了主题再开的，停在刚挑的那一个上，键盘接着走。
        Action first = stop switch { Stop.Skin => () => skin?.Focus(FocusState.Programmatic), Stop.Shade => () => shade.Focus(FocusState.Programmatic), _ => () => { } };

        writingGroup.Children.Add(Make.Section("写").With(it => it.Margin = new Thickness(0, 12, 0, 0)));
        writingGroup.Children.Add(Picks("打开时先看", [(ViewMode.Source, "源码"), (ViewMode.Both, "对照"), (ViewMode.Page, "排版")], () => model.OpensIn, view => model.OpensIn = view));
        writingGroup.Children.Add(Picks("存进文件", [(true, "自动"), (false, "按 Ctrl+S 才存")], () => model.SavesItself, isOn => model.SavesItself = isOn));
        writingGroup.Children.Add(Picks("弯引号", [(false, "关"), (true, "开")], () => model.SmartQuotes, isOn => model.SmartQuotes = isOn));
        writingGroup.Children.Add(Picks("选中浮出格式条", [(true, "开"), (false, "关")], () => model.ShowsSelectionBar, isOn => model.ShowsSelectionBar = isOn));
        writingGroup.Children.Add(Picks("顶部格式工具栏", [(false, "关"), (true, "开")], () => model.ShowsTopFormatBar, isOn => model.ShowsTopFormatBar = isOn));

        var domainsCount = Make.Words(AllowedDomainsLabel(model), Voice.Ui, 13, use: Use.Ink2);
        var clearDomainsBtn = new Button { Content = "清掉名单", Padding = new Thickness(10, 4, 10, 4), IsEnabled = model.Memory.AllowedImageDomains.Count > 0 };
        clearDomainsBtn.Click += (_, _) =>
        {
            model.ClearAllowedImageDomains();
            domainsCount.Text = AllowedDomainsLabel(model);
            clearDomainsBtn.IsEnabled = false;
        };
        writingGroup.Children.Add(new Pair("外链图片名单", Make.Row(8, domainsCount, clearDomainsBtn)));

        writingGroup.Children.Add(Make.Section("日记与桌面").With(it => it.Margin = new Thickness(0, 24, 0, 0)));
        writingGroup.Children.Add(new Pair("日记文件夹", InlineField(model.Memory.DailyFolder, "日记", v => model.Memory.DailyFolder = v)));
        writingGroup.Children.Add(new Pair("日记文件名", InlineField(model.Memory.DailyFormat, "YYYY-MM-DD", v => model.Memory.DailyFormat = v)));
        writingGroup.Children.Add(new Pair("日记模板", InlineField(model.Memory.DailyTemplate, "日记.md", v => model.Memory.DailyTemplate = v)));
        writingGroup.Children.Add(Picks("托盘常驻", [(false, "关"), (true, "开")], () => model.TrayEnabled, isOn =>
        {
            model.TrayEnabled = isOn;
            onSystemChanged?.Invoke();
        }));
        writingGroup.Children.Add(new Pair("全局随手记快捷键", InlineField(model.GlobalHotkey, "留空不设，如 Win+Shift+N", v =>
        {
            model.GlobalHotkey = v;
            onSystemChanged?.Invoke();
        })));
        writingGroup.Children.Add(Picks("待办到点通知", [(false, "关"), (true, "开")], () => model.Memory.TodoNotificationsEnabled, isOn =>
        {
            model.Memory.TodoNotificationsAsked = true;
            model.Memory.TodoNotificationsEnabled = isOn;
            Platform.SyncTodoNotifications([], false);
        }));

        placesGroup.Children.Add(Make.Section("来源").With(it => it.Margin = new Thickness(0, 12, 0, 6)));
        placesGroup.Children.Add(sources);
        var add = Make.Line("21,*", 11, Make.Icon(Glyph.Add, 20, Use.Accent), Make.Words("添加来源", Voice.Ui, 14.5, 550, Use.Accent));
        add.Padding = new Thickness(8, 12, 8, 12);
        placesGroup.Children.Add(new Flat(add, "添加来源", () => { }) { Margin = new Thickness(-8, 0, -8, 0), HorizontalAlignment = HorizontalAlignment.Stretch }.With(adder.Attach));

        aiGroup.Children.Add(ClipLoopbackSettingsPart.Create(model));
        if (model.Assistant is { } assistant)
        {
            var name = Make.Section("模型").With(it => it.Margin = new Thickness(0, 18, 0, 0));
            aiGroup.Children.Add(name);
            var models = new Chat.ModelsPart(model, assistant);
            aiGroup.Children.Add(models);
            aiGroup.Children.Add(new Chat.SensingPart(model, assistant));
            aiGroup.Children.Add(new Chat.ServingPart(model, assistant));
            if (stop == Stop.Models) first = () => models.Enter();
        }

        column.Children.Add(appearanceGroup);
        column.Children.Add(writingGroup);
        column.Children.Add(placesGroup);
        column.Children.Add(aiGroup);
        RefreshCategories();
        // 只重搭来源，没变就不搭：焦点在的那一行要是没了，它会跑到对话框底下去。
        void Build() => sources.Show((Values<(Place, int)>)[.. model.Places.Select(it => (it, model.DocsOf(new Section.OfPlace(it.Id)).Count))], () =>
        {
            var rows = new StackPanel();
            foreach (var place in model.Places)
            {
                var row = new Flat(PlaceViews.Row(model, place), place.Name, () => { }) { Margin = new Thickness(-8, 0, -8, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
                row.Click += (_, _) => PlaceViews.Menu(model, adder, place, root).ShowAt(row);
                rows.Children.Add(row);
                rows.Children.Add(Make.Hairline());
            }
            return rows;
        });
        Build();
        // 被别的对话框盖过再回来的，还停在原来那一格上。
        Control? now = null, left = null;
        column.GotFocus += (_, args) => now = args.OriginalSource as Control ?? now;
        dialog.Closing += (_, _) => left = now;
        dialog.Opened += (_, _) =>
        {
            if (left is { IsLoaded: true }) left.Focus(FocusState.Programmatic);
            else first();
        };
        model.Changed += Build;
        root.Changed += Fit;
        try
        {
            await Menus.Show(dialog);
        }
        finally
        {
            model.Changed -= Build;
            root.Changed -= Fit;
        }
        if (pendingChange is not null) await pendingChange();
        if (again is { } next) await Show(root, model, wardrobe, adder, next, onSystemChanged);
    }

    private static string AllowedDomainsLabel(AppModel model) =>
        model.Memory.AllowedImageDomains.Count == 0 ? "未放行任何网站" : $"{model.Memory.AllowedImageDomains.Count} 个网站";

    private static TextBox InlineField(string initial, string placeholder, Action<string> save)
    {
        var box = new TextBox { Text = initial, PlaceholderText = placeholder, Width = 200 };
        box.LostFocus += (_, _) => save(box.Text.Trim());
        return box;
    }

    private static Windows.Foundation.Point? CenterOf(FrameworkElement? element)
    {
        if (element is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }) return null;
        try
        {
            return element.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(element.ActualWidth / 2, element.ActualHeight / 2));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Tiles Skins(Wardrobe wardrobe, Action<Skin, Flat> wear, out Flat? now)
    {
        var all = new Tiles { Margin = new Thickness(0, 14, 0, 22) };
        foreach (var skin in wardrobe.All)
        {
            Flat card = null!;
            card = Card(skin, skin == wardrobe.Skin, () => wear(skin, card));
            all.Children.Add(card);
        }
        now = all.Children.ElementAtOrDefault(wardrobe.All.ToList().IndexOf(wardrobe.Skin)) as Flat;
        return all;
    }

    /// <summary>一套主题的小样：它自己的纸、字和封面。</summary>
    private static Flat Card(Skin skin, bool isOn, Action wear)
    {
        var own = Worn.Look with { Skin = skin };
        var lines = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(Make.Words("茶", Voice.Heading, 19, skin.Type.HeadingWeight, skin: skin).With(it => it.Foreground = Worn.Brush(own[Use.Heading])));
        foreach (var share in (double[])[34, 29, 20])
        {
            lines.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Width = share, Height = 2, Fill = Worn.Brush(own[Use.Ink3].Faded(0.55)), HorizontalAlignment = HorizontalAlignment.Left });
        }
        var paper = new Border
        {
            Child = Make.Line("Auto,*", 11, new CoverView(new Book("样", default, "", "茶与水", 28, 0), 44, own), lines), Background = Worn.Brush(own[Use.Page]), CornerRadius = new CornerRadius(8),
            BorderBrush = Worn.Brush(isOn ? Use.Accent : Use.Line), BorderThickness = new Thickness(isOn ? 2 : 1), Padding = new Thickness(isOn ? 10 : 11),
        };
        var name = Make.Words(skin.Name, Voice.Ui, 13.5, isOn ? 650 : 400);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var card = new Flat(Make.Column(8, paper, name), skin.Name, wear) { CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetItemStatus(card, isOn ? "正在用" : "");
        return card;
    }

    /// <summary>三选一：跟随系统、白天、夜里。</summary>
    private static Border Shades(Wardrobe wardrobe, Action<Shade, Flat> pick, out Flat now)
    {
        Flat One(Shade shade, string name)
        {
            Flat button = null!;
            button = Choice(name, shade == wardrobe.Shade, () => pick(shade, button));
            return button;
        }
        Flat[] all = [One(Shade.Auto, "跟随系统"), One(Shade.Light, "白天"), One(Shade.Dark, "夜里")];
        now = all[(int)wardrobe.Shade];
        var line = Make.Line("*,*,*", 3, all);
        return new Border { Child = line, Background = Worn.Brush(Use.Sunk), Padding = new Thickness(3), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 10) + 3) };
    }

    /// <summary>左边说的是什么，右边几选一，点了马上算。</summary>
    internal static Pair Picks<T>(string name, IReadOnlyList<(T Value, string Name)> all, Func<T> now, Action<T> pick) => Picks(name, all, now, pick, out _);

    /// <param name="look">点了以后过一会儿才算数、又可能反悔的，算完了叫一声，照实换样子。</param>
    internal static Pair Picks<T>(string name, IReadOnlyList<(T Value, string Name)> all, Func<T> now, Action<T> pick, out Action look)
    {
        List<Flat> buttons = [];
        // 按钮留着只换样子：焦点在的那一个要是没了，键盘会跑到对话框底下去。
        void Look()
        {
            for (var at = 0; at < all.Count; at++) Light(buttons[at], Equals(all[at].Value, now()));
        }
        foreach (var one in all) buttons.Add(Choice(one.Name, false, () =>
        {
            pick(one.Value);
            Look();
        }));
        Look();
        look = Look;
        var ground = new Border { Child = Make.Line(string.Join(',', all.Select(_ => "*")), 3, [.. buttons]), Background = Worn.Brush(Use.Sunk), Padding = new Thickness(3), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 10) + 3) };
        return new Pair(name, ground);
    }

    private static Flat Choice(string name, bool isOn, Action act)
    {
        var words = Make.Words(name, Voice.Ui, 13.5);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        var choice = new Flat(words, name, act) { Height = 32, HorizontalAlignment = HorizontalAlignment.Stretch };
        Light(choice, isOn);
        return choice;
    }

    private static void Light(Flat choice, bool isOn)
    {
        if (choice.Content is TextBlock words) (words.FontWeight, words.Foreground) = (new Windows.UI.Text.FontWeight((ushort)(isOn ? 600 : 400)), Worn.Brush(isOn ? Use.Ink : Use.Ink2));
        choice.Background = Worn.Brush(isOn ? Worn.Look[Use.Raised] : Tone.White.Faded(0));
        AutomationProperties.SetItemStatus(choice, isOn ? "正在用" : "");
    }
}
