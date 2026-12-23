using Markio.Design;
using Markio.Text;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>一个排版按钮，和配着 Ctrl 按的键。</summary>
internal sealed record FormatItem(string Name, Glyph Glyph, TextKey Does, VirtualKey Key, VirtualKeyModifiers With, string Keys)
{
    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control, Shift = Ctrl | VirtualKeyModifiers.Shift, Alt = Ctrl | VirtualKeyModifiers.Menu;

    public static readonly IReadOnlyList<FormatItem> Headings =
    [
        new("正文", Glyph.Menu, TextKey.Body, VirtualKey.Number0, Alt, "Ctrl+Alt+0"),
        new("大标题", Glyph.Heading, TextKey.Heading(1), VirtualKey.Number1, Alt, "Ctrl+Alt+1"),
        new("标题", Glyph.Heading, TextKey.Heading(2), VirtualKey.Number2, Alt, "Ctrl+Alt+2"),
        new("小标题", Glyph.Heading, TextKey.Heading(3), VirtualKey.Number3, Alt, "Ctrl+Alt+3"),
    ];

    public static readonly IReadOnlyList<FormatItem> Marks =
    [
        new("加粗", Glyph.Bold, TextKey.Strong, VirtualKey.B, Ctrl, "Ctrl+B"),
        new("强调", Glyph.Italic, TextKey.Emphasis, VirtualKey.I, Ctrl, "Ctrl+I"),
        new("划重点", Glyph.Mark, TextKey.Highlight, VirtualKey.H, Shift, "Ctrl+Shift+H"),
        new("删除线", Glyph.Strike, TextKey.Strike, VirtualKey.X, Shift, "Ctrl+Shift+X"),
        new("代码", Glyph.Code, TextKey.Code, VirtualKey.E, Ctrl, "Ctrl+E"),
        new("链接", Glyph.Link, TextKey.Link, VirtualKey.K, Ctrl, "Ctrl+K"),
    ];

    public static readonly IReadOnlyList<FormatItem> Blocks =
    [
        new("列表", Glyph.Bullets, TextKey.Dots, VirtualKey.Number8, Shift, "Ctrl+Shift+8"),
        new("编号", Glyph.Numbers, TextKey.Numbers, VirtualKey.Number7, Shift, "Ctrl+Shift+7"),
        new("待办", Glyph.Todo, TextKey.Tasks, VirtualKey.Number9, Shift, "Ctrl+Shift+9"),
        new("引用", Glyph.Quote, TextKey.Quote, (VirtualKey)0xDE, Shift, "Ctrl+Shift+'"),
    ];

    public static readonly TextKey Table = TextKey.Insert("| 　 | 　 |\n| --- | --- |\n| 　 | 　 |");

    public static FormatItem? Of(VirtualKey key, VirtualKeyModifiers with) => Headings.Concat(Marks).Concat(Blocks).FirstOrDefault(it => it.Key == key && it.With == with);
}
