using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Windows.System;

namespace Markio.Ui;

/// <summary>菜单和小对话框。</summary>
internal static class Menus
{
    /// <summary>空的不要；前后没有东西隔的线也不要。</summary>
    public static MenuFlyout Of(params MenuFlyoutItemBase?[] items)
    {
        var menu = new MenuFlyout();
        foreach (var item in items)
        {
            if (item is null || item is MenuFlyoutSeparator && menu.Items.LastOrDefault() is null or MenuFlyoutSeparator) continue;
            menu.Items.Add(item);
        }
        if (menu.Items.LastOrDefault() is MenuFlyoutSeparator) menu.Items.RemoveAt(menu.Items.Count - 1);
        return menu;
    }

    private const string Plain = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="MenuFlyoutItem">
          <TextBlock Text="{TemplateBinding Text}" Foreground="{TemplateBinding Foreground}" FontSize="13" LineHeight="19" TextWrapping="Wrap" MaxWidth="250" Margin="12,7,12,7" HorizontalAlignment="Left" />
        </ControlTemplate>
        """;

    /// <summary>菜单里的一句话，点不了。</summary>
    public static MenuFlyoutItem Note(string text) => new() { Text = text, IsEnabled = false, Foreground = Worn.Brush(Use.Ink2), Template = (ControlTemplate)XamlReader.Load(Plain) };

    public static MenuFlyoutItem Item(string name, Glyph? glyph, Action act, Use use = Use.Ink, string? keys = null)
    {
        var item = new MenuFlyoutItem { Text = name, Foreground = Worn.Brush(use) };
        if (glyph is not null) item.Icon = Icon(glyph, use == Use.Ink ? Use.Ink2 : use);
        if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
        item.Click += (_, _) => act();
        return item;
    }

    /// <summary>前面打着勾的。</summary>
    public static MenuFlyoutItem Toggle(string name, bool isOn, Action act)
    {
        var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = isOn };
        item.Click += (_, _) => act();
        return item;
    }

    public static MenuFlyoutSubItem Sub(string name, Glyph? glyph, IEnumerable<MenuFlyoutItemBase> items)
    {
        var sub = new MenuFlyoutSubItem { Text = name };
        if (glyph is not null) sub.Icon = Icon(glyph, Use.Ink2);
        foreach (var item in items) sub.Items.Add(item);
        return sub;
    }

    public static MenuFlyoutSeparator Split() => new();

    private static PathIcon Icon(Glyph glyph, Use use) => new() { Data = Shapes.Icon(glyph, 16), Foreground = Worn.Brush(use) };

    /// <summary>键盘上的菜单键、右键、长按都算。没有能做的就不出来。</summary>
    public static void Context(UIElement element, Func<MenuFlyout?> menu) => element.ContextRequested += (sender, args) =>
    {
        args.Handled = true;
        if (menu() is not { } flyout) return;
        if (args.TryGetPosition(sender, out var at)) flyout.ShowAt(sender, at);
        else flyout.ShowAt((FrameworkElement)sender);
    };

    public static KeyboardAccelerator Key(VirtualKey key, VirtualKeyModifiers with, Action act)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = with };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            act();
        };
        return accelerator;
    }

    /// <summary>对话框的样子跟着主题。</summary>
    public static ContentDialog Dialog(XamlRoot root, string title, UIElement? content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = Make.Words(title, Voice.Heading, 19, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading, lines: 3), Content = content,
            RequestedTheme = Worn.Look.IsDark ? ElementTheme.Dark : ElementTheme.Light, DefaultButton = ContentDialogButton.Primary,
        };
        // 打开它的那一下回车还按着，不能接着就替人答了。
        dialog.PreviewKeyDown += (_, args) => args.Handled |= args.Key == VirtualKey.Enter && args.KeyStatus.WasKeyDown;
        return dialog;
    }

    /// <summary>对话框里的东西最多这么宽。窗口窄的时候跟着窄，两边不会切掉。</summary>
    /// <param name="edge">对话框自己的边以外，还让出多少。</param>
    public static double Wide(XamlRoot root, double most, double edge = 0) => Math.Clamp(root.Size.Width - 66 - edge, 200, most);

    private static readonly Layers layers = new();

    /// <summary>对话框都从这里开。系统同时只许开一个，再开就抛错：后开的先请前一个收起来，自己关了再把它摆回去。</summary>
    public static async Task<ContentDialogResult> Show(ContentDialog dialog)
    {
        try
        {
            return await layers.Show(dialog, () => dialog.ShowAsync().AsTask(), dialog.Hide);
        }
        finally
        {
            // 下面还压着一个，它马上摆回来，键盘不能跑到它底下去。
            if (layers.IsEmpty) Closed?.Invoke();
        }
    }

    /// <summary>有对话框开着：迟到的“光标放回正文”不算，键盘归对话框。</summary>
    public static bool IsAsking => !layers.IsEmpty;

    /// <summary>对话框关上了，键盘该回原来的地方。</summary>
    public static event Action? Closed;

    /// <summary>菜单收起来以后，打开它的按钮多半已经换成新的了，键盘去哪里。从菜单里开了对话框的，键盘归对话框。</summary>
    public static T Then<T>(this T flyout, Action act) where T : Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase
    {
        flyout.Closed += (_, _) =>
        {
            if (layers.IsEmpty) act();
        };
        return flyout;
    }

    /// <summary>不等人点，自己关上。被别的盖着的，也不再摆回来。</summary>
    public static void Close(ContentDialog dialog) => layers.Close(dialog);

    /// <summary>做了就找不回来的，先问一句。回车是不做。</summary>
    public static async Task<bool> Ask(XamlRoot root, string title, string? words, string yes)
    {
        var dialog = Dialog(root, title, words is null ? null : Make.Words(words, Voice.Ui, 14, use: Use.Ink2, leading: 1.5, lines: 4));
        (dialog.PrimaryButtonText, dialog.CloseButtonText, dialog.DefaultButton) = (yes, "取消", ContentDialogButton.Close);
        return await Show(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>问一个名字。没改、空着都不算。</summary>
    public static async Task<string?> AskName(XamlRoot root, string title, string old)
    {
        var field = new TextBox { Text = old, MinWidth = Wide(root, 340) }.Named(title);
        var dialog = Dialog(root, title, field);
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("好", "取消");
        field.Loaded += (_, _) =>
        {
            field.Focus(FocusState.Programmatic);
            field.SelectAll();
        };
        field.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = field.Text.Trim().Length > 0;
        return await Show(dialog) == ContentDialogResult.Primary && field.Text.Trim() is { Length: > 0 } name && name != old ? name : null;
    }
}
