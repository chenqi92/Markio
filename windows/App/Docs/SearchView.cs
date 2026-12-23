using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>搜全部来源。还没写字的时候，列最近打开过的。</summary>
internal sealed partial class SearchView : IPane
{
    private readonly AppModel model;
    private readonly ListPane pane;
    private readonly TextBox field = new() { PlaceholderText = "搜索全部来源", Margin = new Thickness(16, 2, 16, 12) };
    private int ticket;

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public SearchView(AppModel model)
    {
        this.model = model;
        pane = new ListPane(new Bar("搜索"), field.Named("搜索全部来源"));
        field.Loaded += (_, _) => field.Focus(FocusState.Programmatic);
        field.TextChanged += (_, _) => _ = model.Attempt(() => Look(120));
        model.Changed += Again;
        Again();
    }

    public void Leave() => model.Changed -= Again;

    private void Again() => _ = model.Attempt(() => Look(0));

    private async Task Look(int wait)
    {
        var mine = ++ticket;
        var words = field.Text.Trim();
        if (words.Length == 0)
        {
            var cards = model.Docs.Where(it => it.Opened is not null).OrderByDescending(it => it.Opened).Take(12).ToList();
            pane.Show([.. cards.Select((card, at) => DocRows.Item(model, card, isOn: false, isFirst: at == 0))]);
            return;
        }
        if (wait > 0) await Task.Delay(wait);
        if (mine != ticket) return;
        var found = await model.Library.Search(words);
        if (mine != ticket) return;
        if (found.Count == 0) pane.Show(Make.Empty(Glyph.Search, $"没有找到“{words}”"));
        else pane.Show([.. found.Select((hit, at) => new Rows.Item((hit, at == 0), () => ListPane.Row(DocRows.Hit(hit, () => model.Show(hit.Card.Id, hit.Range)), at == 0)))]);
    }
}
