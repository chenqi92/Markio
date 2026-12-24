using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Side;

/// <summary>全部标签，照 <c>/</c> 分层。点一个，在下面列出带它的文档。</summary>
internal sealed partial class TagsPane : Grid, IPart
{
    private readonly AppModel model;
    private readonly TreeMenu menu;
    private readonly TagList tags;
    private readonly FixedRows rows = new(SideRow.High);
    private readonly Border told = new();

    public TagsPane(AppModel model, Hands hands)
    {
        (this.model, menu, tags) = (model, new TreeMenu(model, hands), new TagList(model));
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        SetRow(rows, 1);
        Children.Add(told);
        Children.Add(rows);
        this.Named("标签");
        tags.Changed += Build;
        model.Changed += Refresh;
        model.Moved += Build;
        model.Side.Sweep.Changed += Build;
        model.Side.Changed += Called;
        Called();
        Build();
    }

    public void Leave()
    {
        model.Changed -= Refresh;
        model.Moved -= Build;
        model.Side.Sweep.Changed -= Build;
        model.Side.Changed -= Called;
    }

    public void Enter()
    {
    }

    private void Refresh() => _ = tags.Refresh();

    /// <summary>从快速打开里挑来的，展开到它。</summary>
    private void Called()
    {
        if (model.Side.Tag is not { } name) return;
        model.Side.Tag = null;
        _ = tags.Expose(name);
    }

    private void Build()
    {
        told.Child = model.Side.Sweep.Report is { } report ? ReportBox.Of(model.Side.Sweep, report).With(it => it.Margin = new Thickness(0, 4, 0, 0)) : null;
        var all = tags.Rows;
        rows.Show(all.Count, at => (all[at], all[at] is TagRow.OfDoc one && one.Card.Id == model.Doc), at => Row(all[at]));
        rows.Say(all.Count == 0 && model.IsLoaded ? Note("还没有标签") : null);
    }

    internal static TextBlock Note(string words) => Make.Words(words, Voice.Ui, 13.5, use: Use.SideInk2).With(it => (it.HorizontalAlignment, it.Margin) = (HorizontalAlignment.Center, new Thickness(0, 0, 0, 80)));

    /// <summary>键盘也走得到、按得下。</summary>
    private static Flat Button(Grid face, string name, Action act) => new(face, name, act) { HorizontalAlignment = HorizontalAlignment.Stretch, AllowFocusOnInteraction = false, CornerRadius = default };

    private FrameworkElement Row(TagRow row)
    {
        if (row is TagRow.OfDoc { Card: var card })
        {
            var isOn = model.Doc == card.Id;
            var line = Button(SideRow.Of(SideRow.Mark(Glyph.Doc, isOn), SideRow.Name(card.Name, isOn), row.Depth, isOn), card.Name, () => model.Glance(card.Id));
            line.DoubleTapped += (_, _) => model.Tabs.Keep(card.Id);
            Menus.Context(line, () => menu.Of([new Where(card.Place, card.Path)]));
            return line.Told(card.Name, isOn ? "正在看" : "");
        }
        var tag = (TagRow.OfTag)row;
        var one = Button(SideRow.Of(SideRow.Mark(Glyph.Tag), SideRow.Name(tag.Short), row.Depth, end: tag.Count is { } count ? Make.Digits($"{count}", 12, Use.SideInk2) : null, arrow: SideRow.Arrow(tag.IsOpen)), tag.Name, () => _ = tags.Toggle(tag.Name));
        Menus.Context(one, () => Menus.Of(
            model.Writable.Any() ? Menus.Item("改名", Glyph.Edit, () => _ = model.Attempt(async () =>
            {
                if (await Menus.AskName(XamlRoot, "标签改名", tag.Name) is { } name) await model.Side.Sweep.RenameTag(tag.Name, name);
            })) : null,
            Menus.Item("复制", null, () => Copier.Put("#" + tag.Name))));
        return one.Told($"标签 {tag.Name}，{tag.Count ?? 0} 篇", tag.IsOpen ? "展开着" : "收着");
    }
}
