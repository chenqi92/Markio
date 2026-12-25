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
    private readonly Flat? syncSettings;
    private readonly Flat add;
    private DocId? on;

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public DocList(AppModel model, Section section, AddPlace? adder = null)
    {
        (this.model, this.section) = (model, section);
        syncSettings = adder is not null && section is Section.OfPlace
            ? Flat.Icon(Glyph.Filter, "同步设置", () =>
            {
                if (section is Section.OfPlace p && model.PlaceOf(p.Id) is { Origin.IsRemote: true } place && pane.XamlRoot is { } root)
                {
                    _ = adder.Settings(place, root);
                }
            })
            : null;
        add = Flat.Icon(Glyph.Add, Acts.One(Does.NewDoc).Tip, () => _ = model.Attempt(model.NewDoc));
        pane = new ListPane(syncSettings is not null ? new Bar("", syncSettings, add) : new Bar("", add));
        model.Changed += Build;
        model.Moved += Choose;
        Build();
    }

    public void Leave()
    {
        model.Changed -= Build;
        model.Moved -= Choose;
    }

    private void Choose()
    {
        if (on != model.Doc) Build();
    }

    private void Build()
    {
        Bar.Title = section switch
        {
            Section.OfBook book => model.BookOf(book.Id)?.Name ?? "",
            Section.OfPlace place => model.PlaceOf(place.Id)?.Name ?? "",
            Section.OfTag tag => "#" + tag.Name,
            _ => "文档",
        };
        Bar.Badge = section is Section.OfBook b && model.BookOf(b.Id) is { } volume ? new CoverView(volume, 20) : null;
        if (syncSettings is not null)
        {
            syncSettings.Visibility = section is Section.OfPlace p && model.PlaceOf(p.Id) is { Origin.IsRemote: true }
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        add.Visibility = model.CanCreate(section) ? Visibility.Visible : Visibility.Collapsed;
        on = model.Doc;
        // 标签里有哪几篇要现问，问到之前先空着。
        if (!model.IsReady(section)) return;
        var cards = model.DocsOf(section);
        if (cards.Count == 0) pane.Show(Make.Empty(Glyph.Doc, "还没有文档"));
        else pane.Show([.. cards.Select((card, at) => DocRows.Item(model, card, card.Id == on, isFirst: at == 0))]);
    }
}

/// <summary>列表那一页的样子，能滚。</summary>
internal sealed partial class ListPane : Grid
{
    private readonly Rows rows = new();
    private readonly ScrollViewer scroll;

    public Bar Bar { get; }

    /// <param name="bar">窗口最上面那一条里放什么。</param>
    public ListPane(Bar bar)
    {
        (Bar, Background) = (bar, Worn.Brush(Use.List));
        rows.View.Margin = new Thickness(8, 6, 8, 24);
        scroll = Rows.Scroll(rows.View);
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
