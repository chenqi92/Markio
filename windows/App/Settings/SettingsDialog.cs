using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>挑主题、管来源。</summary>
internal static class SettingsDialog
{
    /// <param name="isAboutModels">直接看“模型”那一节。</param>
    public static async Task Show(XamlRoot root, AppModel model, Wardrobe wardrobe, AddPlace adder, bool isAboutModels = false)
    {
        var column = new StackPanel { Width = 560, Margin = new Thickness(0, 0, 18, 0) };
        var dialog = Menus.Dialog(root, "设置", Rows.Scroll(column));
        dialog.Resources["ContentDialogMaxWidth"] = 680.0;
        dialog.CloseButtonText = "好";
        dialog.DefaultButton = ContentDialogButton.Close;
        // 换主题要把界面重搭一遍，对话框也得换新的，先关上再开。
        var isAgain = false;
        void Then(Action act)
        {
            isAgain = true;
            Menus.Close(dialog);
            act();
        }
        var sources = new Part();
        column.Children.Add(Make.Section("主题"));
        column.Children.Add(Skins(wardrobe, skin => Then(() => wardrobe.Wear(skin))));
        column.Children.Add(Shades(wardrobe, shade => Then(() => wardrobe.Light(shade))));
        column.Children.Add(Make.Section("写").With(it => it.Margin = new Thickness(0, 28, 0, 0)));
        column.Children.Add(Picks("打开时先看", [(ViewMode.Source, "源码"), (ViewMode.Both, "对照"), (ViewMode.Page, "排版")], () => model.OpensIn, view => model.OpensIn = view));
        column.Children.Add(Picks("存进文件", [(true, "自动"), (false, "按 Ctrl+S 才存")], () => model.SavesItself, isOn => model.SavesItself = isOn));
        if (model.Assistant is { } assistant)
        {
            var name = Make.Section("模型").With(it => it.Margin = new Thickness(0, 28, 0, 0));
            column.Children.Add(name);
            column.Children.Add(new Chat.ModelsPart(model, assistant));
            column.Children.Add(new Chat.SensingPart(model, assistant));
            column.Children.Add(new Chat.ServingPart(model, assistant));
            if (isAboutModels) name.Loaded += (_, _) => name.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
        }
        column.Children.Add(Make.Section("来源").With(it => it.Margin = new Thickness(0, 28, 0, 6)));
        column.Children.Add(sources);
        var add = Make.Line("21,*", 11, Make.Icon(Glyph.Add, 20, Use.Accent), Make.Words("添加来源", Voice.Ui, 14.5, 550, Use.Accent));
        add.Padding = new Thickness(8, 12, 8, 12);
        column.Children.Add(new Flat(add, "添加来源", () => { }) { Margin = new Thickness(-8, 0, -8, 0), HorizontalAlignment = HorizontalAlignment.Stretch }.With(adder.Attach));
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
        model.Changed += Build;
        try
        {
            await Menus.Show(dialog);
        }
        finally
        {
            model.Changed -= Build;
        }
        if (isAgain) await Show(root, model, wardrobe, adder);
    }

    private static Grid Skins(Wardrobe wardrobe, Action<Skin> wear)
    {
        const int across = 4;
        var grid = new Grid { ColumnSpacing = 14, RowSpacing = 16, Margin = new Thickness(0, 14, 0, 22) };
        for (var at = 0; at < across; at++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var at = 0; at < wardrobe.All.Count; at++)
        {
            if (at % across == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var skin = wardrobe.All[at];
            var card = Card(skin, skin == wardrobe.Skin, () => wear(skin));
            Grid.SetColumn(card, at % across);
            Grid.SetRow(card, at / across);
            grid.Children.Add(card);
        }
        return grid;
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
    private static Border Shades(Wardrobe wardrobe, Action<Shade> pick)
    {
        Flat One(Shade shade, string name) => Choice(name, shade == wardrobe.Shade, () => pick(shade));
        var line = Make.Line("*,*,*", 3, One(Shade.Auto, "跟随系统"), One(Shade.Light, "白天"), One(Shade.Dark, "夜里"));
        return new Border { Child = line, Background = Worn.Brush(Use.Sunk), Padding = new Thickness(3), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 10) + 3) };
    }

    /// <summary>左边说的是什么，右边几选一，点了马上算。</summary>
    internal static Grid Picks<T>(string name, IReadOnlyList<(T Value, string Name)> all, Func<T> now, Action<T> pick) => Picks(name, all, now, pick, out _);

    /// <param name="look">点了以后过一会儿才算数、又可能反悔的，算完了叫一声，照实换样子。</param>
    internal static Grid Picks<T>(string name, IReadOnlyList<(T Value, string Name)> all, Func<T> now, Action<T> pick, out Action look)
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
        return Make.Line("*,340", 12, Make.Words(name, Voice.Ui, 14.5), ground).With(it => it.Margin = new Thickness(0, 12, 0, 0));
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
