using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Markio.Ui;

/// <summary>菜单和小对话框。</summary>
internal static class Menus
{
    public static MenuFlyout Of(params MenuFlyoutItemBase?[] items)
    {
        var menu = new MenuFlyout();
        foreach (var item in items) if (item is not null) menu.Items.Add(item);
        return menu;
    }

    public static MenuFlyoutItem Item(string name, Glyph? glyph, Action act, Use use = Use.Ink, string? keys = null)
    {
        var item = new MenuFlyoutItem { Text = name, Foreground = Worn.Brush(use) };
        if (glyph is not null) item.Icon = Icon(glyph, use == Use.Ink ? Use.Ink2 : use);
        if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
        item.Click += (_, _) => act();
        return item;
    }

    /// <summary>前面打着勾的。</summary>
    public static ToggleMenuFlyoutItem Toggle(string name, bool isOn, Action act)
    {
        var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = isOn };
        item.Click += (_, _) => act();
        return item;
    }

    public static MenuFlyoutSubItem Sub(string name, Glyph glyph, IEnumerable<MenuFlyoutItemBase> items)
    {
        var sub = new MenuFlyoutSubItem { Text = name, Icon = Icon(glyph, Use.Ink2) };
        foreach (var item in items) sub.Items.Add(item);
        return sub;
    }

    public static MenuFlyoutSeparator Split() => new();

    private static PathIcon Icon(Glyph glyph, Use use) => new() { Data = Shapes.Icon(glyph, 16), Foreground = Worn.Brush(use) };

    /// <summary>键盘上的菜单键、右键、长按都算。</summary>
    public static void Context(UIElement element, Func<MenuFlyout> menu) => element.ContextRequested += (sender, args) =>
    {
        args.Handled = true;
        var flyout = menu();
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
    public static ContentDialog Dialog(XamlRoot root, string title, UIElement? content) => new()
    {
        XamlRoot = root, Title = Make.Words(title, Voice.Heading, 19, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading, lines: 3), Content = content,
        RequestedTheme = Worn.Look.IsDark ? ElementTheme.Dark : ElementTheme.Light, DefaultButton = ContentDialogButton.Primary,
    };

    /// <summary>问一个名字。没改、空着都不算。</summary>
    public static async Task<string?> AskName(XamlRoot root, string title, string old)
    {
        var field = new TextBox { Text = old, MinWidth = 340 }.Named(title);
        var dialog = Dialog(root, title, field);
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("好", "取消");
        field.Loaded += (_, _) =>
        {
            field.Focus(FocusState.Programmatic);
            field.SelectAll();
        };
        field.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = field.Text.Trim().Length > 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary && field.Text.Trim() is { Length: > 0 } name && name != old ? name : null;
    }
}
