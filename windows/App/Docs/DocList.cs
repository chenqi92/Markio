using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>一列文档：全部的，或者某个文集、来源、标签里的。</summary>
internal sealed partial class DocList : IPane
{
    private readonly AppModel model;
    private readonly Section section;
    private readonly ListPane pane;
    private IReadOnlyList<DocCard>? cards;
    private DocId? on;

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public DocList(AppModel model, Section section)
    {
        (this.model, this.section) = (model, section);
        pane = new ListPane(new Bar("", Flat.Icon(Glyph.Add, "新建（Ctrl+N）", () => _ = model.NewDoc())));
        model.Changed += Fetch;
        model.Moved += Choose;
        Fetch();
    }

    public void Leave()
    {
        model.Changed -= Fetch;
        model.Moved -= Choose;
    }

    private async void Fetch()
    {
        Bar.Title = section switch
        {
            Section.OfBook book => model.BookOf(book.Id)?.Name ?? "",
            Section.OfPlace place => model.PlaceOf(place.Id)?.Name ?? "",
            Section.OfTag tag => "#" + tag.Name,
            _ => "文档",
        };
        cards = section is Section.OfTag own ? await model.Attempt(() => model.Library.Docs(own.Name)) : model.DocsOf(section);
        Build();
    }

    private void Choose()
    {
        if (on != model.Doc) Build();
    }

    private void Build()
    {
        if (!model.IsLoaded || cards is null) return;
        on = model.Doc;
        if (cards.Count == 0) pane.Show(Make.Empty(Glyph.Doc, "还没有文档"));
        else pane.Show([.. cards.Select((card, at) => DocRows.Item(model, card, card.Id == on, isFirst: at == 0))]);
    }
}

/// <summary>列表那一栏的样子：顶上一条，底下能滚。</summary>
internal sealed partial class ListPane : Grid
{
    private readonly Rows rows = new();
    private readonly ScrollViewer scroll;

    public Bar Bar { get; }

    /// <param name="head">题目下面不跟着滚的一块，搜索框放在这里。</param>
    public ListPane(Bar bar, FrameworkElement? head = null)
    {
        (Bar, Background) = (bar, Worn.Brush(Use.List));
        rows.View.Margin = new Thickness(8, 0, 8, 24);
        scroll = Rows.Scroll(rows.View);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Children.Add(bar);
        if (head is not null)
        {
            SetRow(head, 1);
            Children.Add(head);
        }
        SetRow(scroll, 2);
        Children.Add(scroll);
    }

    /// <summary>换掉列表，滚到的地方不变。</summary>
    public void Show(IReadOnlyList<Rows.Item> items)
    {
        rows.Show(items);
        if (ReferenceEquals(scroll.Content, rows.View)) return;
        scroll.VerticalContentAlignment = VerticalAlignment.Top;
        scroll.Content = rows.View;
    }

    /// <summary>一篇都没有的时候，中间放一句话。</summary>
    public void Show(UIElement empty)
    {
        rows.Show([]);
        scroll.VerticalContentAlignment = VerticalAlignment.Center;
        scroll.Content = empty;
    }

    /// <summary>行和行之间画线的主题，线画在两行中间。</summary>
    public static UIElement Row(UIElement row, bool isFirst) => isFirst ? row : Make.Column(0, Make.Hairline(margin: new Thickness(12, 0, 12, 0)), row);
}
