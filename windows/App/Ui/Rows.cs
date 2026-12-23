using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Markio.Ui;

/// <summary>界面上的一块。钥匙没变就不重搭，指着的、按着的样子都还在，也不会闪。</summary>
internal sealed partial class Part : Grid
{
    private object? key;

    public void Show(object now, Func<UIElement?> make)
    {
        if (now.Equals(key)) return;
        key = now;
        Children.Clear();
        var one = make();
        if (one is not null) Children.Add(one);
        Visibility = one is null ? Visibility.Collapsed : Visibility.Visible;
    }
}

/// <summary>很长的一列，只搭看得见的几行。放在能滚的地方里面。</summary>
internal sealed class Rows
{
    /// <param name="Key">和上一次一样就是没变，这一行留着不动。</param>
    public sealed record Item(object Key, Func<UIElement> Make);

    private ObservableCollection<Item> items = [];

    public ItemsRepeater View { get; } = new()
    {
        ItemTemplate = new RowFactory(it => ((Item)it).Make()), HorizontalAlignment = HorizontalAlignment.Stretch,
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled, TabFocusNavigation = KeyboardNavigationMode.Local,
    };

    /// <summary>换成这些行，没变的留着，滚到的地方也不动。</summary>
    public void Show(IReadOnlyList<Item> now)
    {
        var (fresh, old) = (now.Select(it => it.Key).ToHashSet(), items.Select(it => it.Key).ToHashSet());
        if (fresh.Count(it => !old.Contains(it)) + old.Count(it => !fresh.Contains(it)) > 200 || items.Count == 0)
        {
            View.ItemsSource = items = [.. now];
            return;
        }
        for (var at = items.Count - 1; at >= 0; at--)
        {
            if (!fresh.Contains(items[at].Key)) items.RemoveAt(at);
        }
        for (var at = 0; at < now.Count; at++)
        {
            if (at < items.Count && items[at].Key.Equals(now[at].Key)) continue;
            for (var from = at + 1; from < items.Count; from++)
            {
                if (!items[from].Key.Equals(now[at].Key)) continue;
                items.RemoveAt(from);
                break;
            }
            items.Insert(at, now[at]);
        }
        while (items.Count > now.Count) items.RemoveAt(items.Count - 1);
    }

    /// <summary>整块能滚的地方。</summary>
    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
}
