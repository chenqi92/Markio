using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>打了 <c>[[</c>，接着写的字像哪几篇。上下挑，回车连过去，鼠标点也行。</summary>
internal sealed partial class LinkSuggest : Grid
{
    private const double Wide = 260, Row = 36;
    private const int Most = 7;

    private readonly Editor editor;
    private readonly PageView page;
    private readonly StackPanel rows = new();
    private List<DocCard> cards = [];
    private string? words;
    private int on;

    /// <summary>按过退出键，换了字再出来。</summary>
    private bool isShut;

    public LinkSuggest(Editor editor, PageView page)
    {
        (this.editor, this.page) = (editor, page);
        Children.Add(rows);
        (Width, Padding, HorizontalAlignment, VerticalAlignment, Visibility) = (Wide, new Thickness(5), HorizontalAlignment.Left, VerticalAlignment.Top, Visibility.Collapsed);
        (Background, BorderBrush, BorderThickness, CornerRadius) = (Worn.Brush(Use.Raised), Worn.Brush(Use.Line), new Thickness(1), new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 10)));
    }

    private bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>正打着的字变了没有。</summary>
    public void Look()
    {
        if (editor.Linking == words) return;
        (words, on, isShut) = (editor.Linking, 0, false);
        cards = words is null ? [] : [.. editor.Model.Docs.Where(it => it.Id != editor.Doc && it.Original is null && it.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)).Take(Most)];
        Build();
    }

    private void Build()
    {
        Visibility = cards.Count > 0 && !isShut ? Visibility.Visible : Visibility.Collapsed;
        rows.Children.Clear();
        for (var at = 0; at < cards.Count; at++)
        {
            var card = cards[at];
            var name = Make.Words(card.Name, Voice.Ui, 14.5, at == on ? 600 : 400, at == on ? Use.WashInk : Use.Ink);
            name.Margin = new Thickness(10, 0, 10, 0);
            var row = new Flat(name, card.Name, () => editor.Link(card)) { Height = Row, HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = false, AllowFocusOnInteraction = false };
            if (at == on) row.Background = Worn.Brush(Use.Wash);
            rows.Children.Add(row);
        }
        Follow();
    }

    /// <summary>跟着光标，底下放不下就翻到上面。</summary>
    public void Follow()
    {
        if (!IsOpen) return;
        var at = page.Caret(out var line);
        var tall = cards.Count * Row + 12;
        var top = at.Y + line + 4;
        if (top + tall > page.ActualHeight) top = Math.Max(4, at.Y - tall - 8);
        Margin = new Thickness(Math.Clamp(at.X - 14, 8, Math.Max(8, page.ActualWidth - Wide - 8)), top, 0, 0);
    }

    public bool Peek(VirtualKey key)
    {
        if (!IsOpen) return false;
        switch (key)
        {
            case VirtualKey.Down:
            case VirtualKey.Up:
                on = (on + (key == VirtualKey.Down ? 1 : cards.Count - 1)) % cards.Count;
                break;
            case VirtualKey.Enter or VirtualKey.Tab:
                editor.Link(cards[on]);
                return true;
            case VirtualKey.Escape:
                isShut = true;
                break;
            default:
                return false;
        }
        Build();
        return true;
    }
}
