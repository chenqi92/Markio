using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace Markio.Ui;

/// <summary>一篇在列表里长什么样。</summary>
internal static class DocRows
{
    /// <summary>一行：题目、颜色圆点、置顶、开头、什么时候、在哪里。</summary>
    public static Flat Line(AppModel model, DocCard card, bool showsExcerpt)
    {
        var titleRow = Make.Row(6,
            DocColorVisuals.Dot(card.Color),
            card.IsPinned ? Make.Icon(Glyph.Pin, 13, Use.Accent) : null,
            Make.Words(card.Name, Voice.Text, Worn.Skin.Type.RowSize, 600));
        var excerpt = showsExcerpt && card.Excerpt.Length > 0 ? Make.Words(card.Excerpt, Voice.Ui, 13, use: Use.Ink3) : null;
        var place = PlaceViews.Differ(model) && model.PlaceOf(card.Place) is { } own ? Make.Icon(PlaceViews.Glyph(own), 16, Use.Ink3) : null;
        var line = Make.Line("*,Auto,Auto,Auto", 12, Make.Column(4, titleRow, excerpt), card.Original is null ? null : Copy(), place, Make.Digits(card.Modified.Short(), 13).With(it => (it.MinWidth, it.TextAlignment) = (68, TextAlignment.Right)));
        line.Padding = new Thickness(8, showsExcerpt ? 11 : 13, 8, showsExcerpt ? 11 : 13);
        return Open(model, card, line).With(it => it.Margin = new Thickness(-8, 0, -8, 0));
    }

    /// <summary>文档那一栏里的一篇。看得见的几样没变，这一行就不用重搭。</summary>
    public static Rows.Item Item(AppModel model, DocCard card, bool isOn, bool isFirst) =>
        new((card with { Opened = null, Words = 0 }, card.Modified.Short(), isOn, isFirst), () => ListPane.Row(Cell(model, card, isOn), isFirst));

    /// <summary>题目下面有两行开头。</summary>
    public static Flat Cell(AppModel model, DocCard card, bool isOn)
    {
        var titleRow = Make.Row(6,
            DocColorVisuals.Dot(card.Color),
            card.IsPinned ? Make.Icon(Glyph.Pin, 13, isOn ? Use.WashInk : Use.Accent) : null,
            Make.Words(card.Name, Voice.Text, Worn.Skin.Type.RowSize, 600, isOn ? Use.WashInk : Use.Ink));
        var top = Make.Line("*,Auto,Auto", 10, titleRow, card.Original is null ? null : Copy(), Make.Digits(card.Modified.Short(), 12.5, isOn ? Use.WashInk : Use.Ink3));
        var excerpt = card.Excerpt.Length > 0 ? Make.Words(card.Excerpt, Voice.Ui, 13, use: isOn ? Use.WashInk : Use.Ink2, leading: 1.5, lines: 2) : null;
        var cell = Open(model, card, Make.Column(5, top, excerpt).With(it => it.Padding = new Thickness(12, 11, 12, 11)));
        if (isOn) cell.Background = Worn.Brush(Use.Wash);
        return cell;
    }

    private static Border Copy() => new()
    {
        Child = Make.Words("另一份", Voice.Ui, 12, use: Use.Need), BorderBrush = Worn.Brush(Use.Need), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 1, 5, 2), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Flat Open(AppModel model, DocCard card, UIElement content)
    {
        var row = new Flat(content, $"{card.Name}，{card.Modified.Short()}", () => model.Show(card.Id)) { HorizontalAlignment = HorizontalAlignment.Stretch };
        Menus.Context(row, () => Menu(model, card, row));
        return row;
    }

    /// <summary>统一的文档上下文操作菜单（书架最近、时间线与文集列表共用，只读来源同样可收藏、复制链接、看关系图与导出）。</summary>
    private static MenuFlyout? Menu(AppModel model, DocCard card, UIElement at)
    {
        var own = new Where(card.Place, card.Path);
        var isWritable = model.CanWrite(card);
        var isStarred = model.IsStarred(own);
        var books = isWritable ? model.Neighbors(card) : [];
        var hasOtherWritablePlaces = isWritable && !card.IsLoose && model.Writable.Any(p => p.Id != card.Place);
        var stem = Path.GetFileNameWithoutExtension(card.File);
        return Menus.Of(
            Menus.Item("打开", Glyph.Doc, () => model.Show(card.Id)),
            Menus.Split(),
            !card.IsLoose ? Menus.Item(isStarred ? "不再收藏" : "收藏", Glyph.Star, () => _ = model.Star(own, !isStarred)) : null,
            isWritable && card.IsDoc ? Menus.Item(card.IsPinned ? "取消置顶" : "钉在最前", Glyph.Pin, () => _ = model.ToggleDocPin(card)) : null,
            isWritable && card.IsDoc ? DocColorVisuals.ColorSubMenu(model, card) : null,
            Menus.Split(),
            card.IsDoc ? Menus.Item("复制双链", Glyph.Link, () => Copier.Put($"[[{stem}]]")) : null,
            card.IsDoc && at.XamlRoot is { } gRoot ? Menus.Item("这一篇附近的关系图…", Glyph.Diagram, () => _ = model.Attempt(() => NoteGraphDialog.Show(gRoot, model, card.Id))) : null,
            Menus.Item("复制路径", null, () => Copier.Put(card.Path)),
            !card.IsLoose ? Menus.Item("再来一份", Glyph.Clash, () => _ = model.Duplicate(own)) : null,
            isWritable ? Menus.Split() : null,
            isWritable ? Menus.Item("改名", Glyph.Edit, () => Rename(model, card, at.XamlRoot)) : null,
            books.Count == 0 ? null : Menus.Sub("移到文集", Glyph.Move, books.Select(book =>
                Menus.Item(book.Name, Glyph.Folder, () => model.Move(card, book.Folder.Length == 0 ? card.File : $"{book.Folder}/{card.File}")))),
            hasOtherWritablePlaces ? Menus.Item("挪到别的来源…", Glyph.Share, () => _ = model.Attempt(() => PlaceExtraDialogs.MoveDocAcrossPlaces(at.XamlRoot, model, card))) : null,
            isWritable ? Menus.Split() : null,
            isWritable ? Menus.Item("删除", Glyph.Bin, () => model.Trash(card), Use.Bad) : null);
    }

    public static void Rename(AppModel model, DocCard card, XamlRoot root) => _ = model.Attempt(async () =>
    {
        if (await Menus.AskName(root, "改名", Path.GetFileNameWithoutExtension(card.File)) is { } name) model.Rename(card, name);
    });

    /// <summary>找到的一处，命中的字垫着荧光。</summary>
    public static Flat Hit(Found found, Action act)
    {
        // 命中的就是标题时，标在标题上，底下换成开头几句。
        var isTitle = found.Snippet == found.Card.Name;
        var name = Make.Words(found.Card.Name, Voice.Text, Worn.Skin.Type.RowSize, 600);
        var below = isTitle ? found.Card.Excerpt : found.Snippet;
        var words = below.Length > 0 ? Make.Words(below, Voice.Ui, 13.5, use: Use.Ink2, leading: 1.55, lines: isTitle ? 2 : 3) : null;
        (isTitle ? name : words)?.TextHighlighters.Add(Marked(found.Marks.Where(it => it.End <= found.Snippet.Length)));
        var row = Make.Column(5, name, words);
        row.Padding = new Thickness(12, 11, 12, 11);
        return new Flat(row, $"{found.Card.Name}：{found.Snippet}", act) { HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    public static TextHighlighter Marked(IEnumerable<Text.Span> marks)
    {
        var light = new TextHighlighter { Background = Worn.Brush(Use.Mark), Foreground = Worn.Brush(Use.Ink) };
        foreach (var mark in marks) light.Ranges.Add(new TextRange { StartIndex = mark.Start, Length = mark.Length });
        return light;
    }
}
