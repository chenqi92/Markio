using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>光标下面竖着的一列：打了 <c>[[</c> 是能连哪几篇，行首打了 <c>/</c> 是能变成什么。上下挑，回车放进去，鼠标点也行。</summary>
internal sealed partial class ChoiceList : Grid
{
    private const double Wide = 248, Row = 34, Tall = 300, Side = 5;

    private readonly Editor editor;
    private readonly PageView page;
    private readonly StackPanel rows = new();
    private readonly ScrollViewer scroll;
    private IReadOnlyList<Choice> shown = [];
    private int on;

    public ChoiceList(Editor editor, PageView page)
    {
        (this.editor, this.page) = (editor, page);
        Children.Add(scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false });
        (Width, Padding, HorizontalAlignment, VerticalAlignment, Visibility) = (Wide, new Thickness(Side), HorizontalAlignment.Left, VerticalAlignment.Top, Visibility.Collapsed);
        (Background, BorderBrush, BorderThickness, CornerRadius) = (Worn.Brush(Use.Raised), Worn.Brush(Use.Line), new Thickness(1), new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 10)));
        (Shadow, Translation) = (new Microsoft.UI.Xaml.Media.ThemeShadow(), new System.Numerics.Vector3(0, 0, 24));
        this.Named("挑一样");
    }

    public bool IsOpen => shown.Count > 0;

    /// <summary>列的东西、停在第几样变了没有。</summary>
    public void Look()
    {
        if (ReferenceEquals(editor.Choices, shown) && editor.Chosen == on) return;
        var isSame = ReferenceEquals(editor.Choices, shown);
        (shown, on) = (editor.Choices, editor.Chosen);
        Visibility = IsOpen ? Visibility.Visible : Visibility.Collapsed;
        rows.Children.Clear();
        for (var at = 0; at < shown.Count; at++) rows.Children.Add(Line(shown[at], at == on));
        if (!IsOpen) return;
        scroll.Height = Math.Min(shown.Count * Row, Tall - 2 * Side - 2);
        // 停着的那一样看得见，刚列出来的从头开始。
        scroll.UpdateLayout();
        var (top, now) = (on * Row, isSame ? scroll.VerticalOffset : 0);
        scroll.ChangeView(null, Math.Clamp(now, top + Row - scroll.Height, top), null, true);
        Follow();
    }

    private Flat Line(Choice choice, bool isOn)
    {
        var name = Make.Words(choice.Name, Voice.Ui, 14.5, isOn ? 600 : 400, isOn ? Use.WashInk : Use.Ink);
        var note = Make.Words(choice.Note, Voice.Ui, 12.5, use: isOn ? Use.WashInk : Use.Ink2);
        note.TextAlignment = TextAlignment.Right;
        var line = Make.Line("20,Auto,*", 9, Make.Icon(choice.Glyph, 17, isOn ? Use.WashInk : Use.Ink2), name, note);
        line.ColumnDefinitions[1].MaxWidth = Wide - 60;
        line.Padding = new Thickness(9, 0, 9, 0);
        var row = new Flat(line, choice.Note.Length > 0 ? $"{choice.Name}，{choice.Note}" : choice.Name, () => editor.Choose(choice)) { Height = Row, HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = false, AllowFocusOnInteraction = false };
        if (isOn) row.Background = Worn.Brush(Use.Wash);
        return row;
    }

    /// <summary>跟着光标，底下放不下就翻到上面。</summary>
    public void Follow()
    {
        if (!IsOpen) return;
        var at = page.Caret(out var line);
        var tall = scroll.Height + 2 * Side + 2;
        var top = at.Y + line + 4;
        if (top + tall > page.ActualHeight) top = Math.Max(4, at.Y - tall - 8);
        Margin = new Thickness(Math.Clamp(at.X - 14, 8, Math.Max(8, page.ActualWidth - Wide - 8)), top, 0, 0);
    }

    public bool Peek(VirtualKey key) => key switch
    {
        VirtualKey.Down => editor.Choose(ChoiceStep.Down),
        VirtualKey.Up => editor.Choose(ChoiceStep.Up),
        VirtualKey.Enter or VirtualKey.Tab => editor.Choose(ChoiceStep.Accept),
        VirtualKey.Escape => editor.Choose(ChoiceStep.Cancel),
        _ => false,
    };
}
