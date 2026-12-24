using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Windows.System;

namespace Markio.Ui.Chat;

/// <summary>面板最底下：带着什么、写什么、发还是停。</summary>
internal sealed partial class AskBox : Grid
{
    private const string Shape = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
          <Grid Background="Transparent">
            <ScrollViewer x:Name="ContentElement" HorizontalScrollMode="Disabled" HorizontalScrollBarVisibility="Disabled" VerticalScrollMode="Auto" VerticalScrollBarVisibility="Auto"
              IsTabStop="False" ZoomMode="Disabled" AutomationProperties.AccessibilityView="Raw" />
            <TextBlock x:Name="PlaceholderTextContentPresenter" Text="{TemplateBinding PlaceholderText}" Foreground="{TemplateBinding PlaceholderForeground}" FontSize="{TemplateBinding FontSize}"
              FontFamily="{TemplateBinding FontFamily}" IsHitTestVisible="False" TextTrimming="CharacterEllipsis" />
          </Grid>
        </ControlTemplate>
        """;

    private readonly AppModel model;
    private readonly Hands hands;
    private readonly ChatState chat;
    private readonly Part with, foot;
    private readonly TextBox box;
    private bool isComposing;

    /// <summary>发出去了，看着最底下。</summary>
    public event Action? Sent;

    public AskBox(AppModel model, Hands hands, ChatState chat)
    {
        (this.model, this.hands, this.chat) = (model, hands, chat);
        (with, foot) = (new Part { Lost = Enter }, new Part { Lost = Enter });
        box = new Platform.Field
        {
            Template = (ControlTemplate)XamlReader.Load(Shape), PlaceholderText = "问点什么", PlaceholderForeground = Worn.Brush(Use.Ink3), FontSize = 14.5, FontFamily = Worn.Family(Voice.Ui), Foreground = Worn.Brush(Use.Ink),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false, MinHeight = 24, MaxHeight = 170, Padding = default, BorderThickness = default, UseSystemFocusVisuals = false,
            SelectionHighlightColor = Worn.Brush(Use.Sel), Language = "zh-CN", Text = chat.Words, Margin = new Thickness(12, 2, 12, 4),
        }.Named("问点什么");
        box.TextCompositionStarted += (_, _) => isComposing = true;
        box.TextCompositionEnded += (_, _) => isComposing = false;
        box.TextChanged += (_, _) =>
        {
            chat.Words = box.Text;
            Look();
        };
        box.PreviewKeyDown += (_, args) =>
        {
            // 正拼着字的回车是输入法的；按着 Shift 是换行。
            if (args.Key != VirtualKey.Enter || isComposing || IsHeld(VirtualKey.Shift)) return;
            args.Handled = true;
            Send();
        };
        var ground = new Border
        {
            Child = Make.Column(0, with, box, foot), Background = Worn.Brush(Use.Raised), BorderBrush = Worn.Brush(Use.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12)),
            Margin = new Thickness(12, 4, 12, 12), Padding = new Thickness(0, 9, 0, 6),
        };
        box.GotFocus += (_, _) => ground.BorderBrush = Worn.Brush(Use.Accent);
        box.LostFocus += (_, _) => ground.BorderBrush = Worn.Brush(Use.Line);
        Children.Add(ground);
        Look();
    }

    private static bool IsHeld(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>念一句。上面答的字一直在换，这个框一直在。</summary>
    public void Tell(string words) => Aloud.Say(box, words);

    public void Enter()
    {
        if (box.IsLoaded) Now(null, null);
        else box.Loaded += Now;

        void Now(object? sender, RoutedEventArgs? args)
        {
            box.Loaded -= Now;
            box.Focus(FocusState.Programmatic);
            box.Select(box.Text.Length, 0);
        }
    }

    private void Send() => _ = model.Attempt(async () =>
    {
        var words = box.Text.ReplaceLineEndings("\n");
        if (words.Trim().Length == 0 || chat.Now.IsRunning) return;
        if (chat.Assistant.Now is null)
        {
            hands.PickModel();
            return;
        }
        box.Text = "";
        Sent?.Invoke();
        var isSent = false;
        try
        {
            isSent = await chat.Send(words);
        }
        finally
        {
            // 没让发的、没问成的、出了错的，写好的话放回来。等的时候又写了的，接在它后面。
            if (!isSent) box.Text = chat.Words = chat.Words.Length == 0 ? words : $"{words}\n{chat.Words}";
        }
    });

    // 摆

    public void Look()
    {
        var carried = chat.With;
        with.Show((Values<Carry>)[.. carried], () =>
        {
            if (carried.Count == 0) return null;
            var row = new Flow { Gap = 5, Margin = new Thickness(9, 0, 9, 8) };
            foreach (var one in carried) row.Children.Add(Chip(one));
            return row;
        });
        var (isRunning, isEmpty, used) = (chat.Now.IsRunning, box.Text.Trim().Length == 0, chat.Now.Used);
        var hasDoc = hands.HasJobs;
        foot.Show((isRunning, isEmpty, used, chat.Now.Reads, hasDoc), () =>
        {
            var add = Flat.Icon(Glyph.Add, "带上什么", () => { }, 19);
            // 挑了一样，这一排就换成新的了，键盘回到写字的那一格。
            add.Click += (_, _) => Menu().Then(Enter).ShowAt(add);
            var jobs = hasDoc ? Flat.Icon(Glyph.Edit, "在这一篇里做", () => { }, 18) : null;
            if (jobs is not null) jobs.Click += (_, _) => Menus.Of([.. hands.JobItems]).ShowAt(jobs);
            var reads = chat.Now.Reads ? SideRow.Lit(Make.Icon(Glyph.Search, 17, Use.WashInk).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), "正让它自己翻笔记，点了关掉", true, () => chat.Now.Reads = false, 36, Use.Wash).With(it => it.Height = 30) : null;
            var all = used.In + used.Out;
            var total = all > 0 ? Make.Digits($"一共 {all:N0}", 12.5) : null;
            if (total is not null) ToolTipService.SetToolTip(total, $"这次对话的用量：进 {used.In:N0}，出 {used.Out:N0}");
            var send = isRunning ? Flat.Icon(Glyph.Stop, "停", chat.Now.Stop, 22, Use.Accent) : Flat.Icon(Glyph.Send, "发", Send, 21, isEmpty ? Use.Ink3 : Use.Accent);
            send.IsEnabled = isRunning || !isEmpty;
            return Make.Line("Auto,Auto,Auto,*,Auto,Auto", 2, add, jobs, reads, null, total, send).With(it => it.Margin = new Thickness(6, 0, 6, 0));
        });
    }

    private static Glyph GlyphOf(Carry one) => one.Kind switch
    {
        CarryKind.Chosen => Glyph.Marker, CarryKind.Folder => Glyph.Folder, CarryKind.Tag => Glyph.Tag, CarryKind.All => Glyph.Layers, CarryKind.Tabs => Glyph.Window, _ => Glyph.Doc,
    };

    /// <summary>带着的一样，点叉不带。</summary>
    private Border Chip(Carry one)
    {
        var name = Make.Words(one.Name, Voice.Ui, 12.5, use: Use.WashInk).With(it => it.MaxWidth = 170);
        var drop = Flat.Icon(Glyph.Close, $"不带“{one.Name}”", () => chat.Drop(one), 13, Use.WashInk).With(it => (it.Width, it.Height) = (20, 20));
        var chip = new Border { Child = Make.Line("Auto,Auto,Auto", 4, Make.Icon(GlyphOf(one), 14, Use.WashInk), name, drop), Background = Worn.Brush(Use.Wash), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 8)), Padding = new Thickness(7, 1, 2, 1) };
        if (one.Path is { Length: > 0 } path) ToolTipService.SetToolTip(chip, path);
        return chip;
    }

    private MenuFlyout Menu()
    {
        var here = model.Doc is { } id && model.Known(id) is { } card ? card : null;
        var isHere = chat.With.Any(one => one.Kind == CarryKind.Here);
        var chosen = chat.Chosen;
        var tabs = model.Tabs.List.Count;
        MenuFlyoutItemBase Pick(string name, Glyph glyph, CarryKind kind, string title) => Menus.Item(name, glyph, () => _ = model.Attempt(async () =>
        {
            foreach (var one in await CarryDialog.Show(XamlRoot, chat, kind, title)) chat.Add(one);
        }));
        return Menus.Of(
            here is null || isHere ? null : Menus.Item("这一篇", Glyph.Doc, () => chat.Add(new Carry(CarryKind.Here, here.Name))),
            chosen is null ? null : Menus.Item(chosen.Name, Glyph.Marker, () => chat.Add(chosen)),
            tabs < 2 ? null : Menus.Item($"开着的 {tabs} 篇", Glyph.Window, () => chat.Add(new Carry(CarryKind.Tabs, $"开着的 {tabs} 篇"))),
            Pick("加几篇…", Glyph.Add, CarryKind.Doc, "带上哪几篇"), Menus.Split(),
            Pick("一个文件夹…", Glyph.Folder, CarryKind.Folder, "带上哪个文件夹"),
            model.Tags.Count == 0 ? null : Pick("一个标签…", Glyph.Tag, CarryKind.Tag, "带上哪个标签"),
            Menus.Item("整个库", Glyph.Layers, () => chat.Add(new Carry(CarryKind.All, "整个库"))), Menus.Split(),
            Menus.Toggle("让它自己翻笔记", chat.Now.Reads, () => chat.Now.Reads = !chat.Now.Reads));
    }
}
