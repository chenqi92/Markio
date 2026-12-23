using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Markio.Ui;

/// <summary>侧栏：几个去处，每个文集、来源、标签一行。</summary>
internal sealed partial class Sidebar : Grid
{
    public const double Wide = 236;

    private readonly AppModel model;
    private readonly Action<Section> go;
    private readonly Action openSettings;
    private readonly AddPlace adder;
    private readonly StackPanel rows = new() { Padding = new Thickness(8, 4, 8, 20) };
    private readonly Dictionary<PlaceId, ContentControl> marks = [];
    private object? shown;

    public Sidebar(AppModel model, AddPlace adder, Action<Section> go, Action openSettings)
    {
        (this.model, this.adder, this.go, this.openSettings) = (model, adder, go, openSettings);
        Background = Worn.Brush(Use.Side);
        Children.Add(Rows.Scroll(rows).With(it => it.Margin = new Thickness(0, Bar.Tall, 0, 0)));
        Children.Add(Make.Upright(Use.SideLine).With(it => it.HorizontalAlignment = HorizontalAlignment.Right));
        model.Changed += Build;
        model.Moved += Build;
        model.StatusChanged += Mark;
        Build();
    }

    public void Leave()
    {
        model.Changed -= Build;
        model.Moved -= Build;
        model.StatusChanged -= Mark;
    }

    private void Build()
    {
        var now = (model.Section, (Values<Book>)[.. model.Books], (Values<Place>)[.. model.Places], (Values<TagCount>)[.. model.Tags]);
        if (now.Equals(shown)) return;
        shown = now;
        rows.Children.Clear();
        marks.Clear();
        Go("搜索", Glyph.Search, Section.Search.It);
        Put("今日笔记", Icon(Glyph.Today), false, () => _ = model.Today());
        Go("书架", Glyph.Shelf, Section.Shelf.It);
        Go("文档", Glyph.Doc, Section.All.It);
        Go("待办", Glyph.Todo, Section.Todos.It);
        Go("回收站", Glyph.Bin, Section.Bin.It);
        Put("设置", Icon(Glyph.Settings), false, openSettings);
        if (model.Books.Count > 0) Title("文集");
        foreach (var book in model.Books) Open(book.Name, _ => Spine(book), new Section.OfBook(book.Id), book.Count);
        Title("来源");
        foreach (var place in model.Places)
        {
            var mark = marks[place.Id] = new ContentControl { VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
            var row = Open(place.Name, Icon(PlaceViews.Glyph(place)), new Section.OfPlace(place.Id), end: mark);
            Menus.Context(row, () => PlaceViews.Menu(model, place, XamlRoot));
        }
        Mark();
        Put("添加来源", Icon(Glyph.Add), false, () => { }).With(it => adder.Attach(it));
        if (model.Tags.Count > 0) Title("标签");
        foreach (var tag in model.Tags.Take(30)) Open(tag.Name, Icon(Glyph.Tag), new Section.OfTag(tag.Name), tag.Count);
    }

    private void Mark()
    {
        foreach (var (id, mark) in marks) mark.Content = PlaceViews.Mark(model.Status.GetValueOrDefault(id));
    }

    private void Title(string name)
    {
        var words = Make.Words(name, Voice.Ui, 12.5, 550, Use.SideInk2);
        words.Margin = new Thickness(10, 18, 0, 6);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level2);
        rows.Children.Add(words);
    }

    private static Func<Use, UIElement> Icon(Glyph glyph) => use => Make.Icon(glyph, 18, use);

    private void Go(string name, Glyph glyph, Section section) => Open(name, Icon(glyph), section);

    private Flat Open(string name, Func<Use, UIElement> icon, Section section, int? count = null, UIElement? end = null) =>
        Put(name, icon, model.Section == section, () => go(section), count, end);

    private Flat Put(string name, Func<Use, UIElement> icon, bool isOn, Action act, int? count = null, UIElement? end = null)
    {
        var (ink, soft) = isOn ? (Use.SideWashInk, Use.SideWashInk) : (Use.SideInk, Use.SideInk2);
        if (count is { } number) end = Make.Digits($"{number}", 12.5, soft);
        var line = Make.Line("18,*,Auto", 11, icon(soft), Make.Words(name, Voice.Ui, 14, isOn ? 600 : 400, ink), end);
        line.Padding = new Thickness(10, 0, 10, 0);
        var row = new Flat(line, count is null ? name : $"{name}，{count} 篇", act) { Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch, Foreground = Worn.Brush(ink) };
        if (isOn) row.Background = Worn.Brush(Use.SideWash);
        AutomationProperties.SetItemStatus(row, isOn ? "正在看" : "");
        rows.Children.Add(row);
        return row;
    }

    /// <summary>侧栏里的一小本，只看得到书脊和封皮的颜色。</summary>
    private static Border Spine(Book book) => new()
    {
        Width = 13, Height = 18, Background = Worn.Brush(Worn.Look.Cover(book.Color)), CornerRadius = new CornerRadius(1, 2.5, 2.5, 1), VerticalAlignment = VerticalAlignment.Center,
        BorderBrush = Worn.Brush(Worn.Look[Use.SideInk].Faded(0.25)), BorderThickness = new Thickness(0.5),
        Child = new Rectangle { Width = 1, Fill = Worn.Brush(Worn.Look[Use.CoverPaper].Faded(0.45)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 0, 0) },
    };
}
