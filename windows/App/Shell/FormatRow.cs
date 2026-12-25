using Markio.Design;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui;

/// <summary>排版的一排图标。放不下的收进末尾的“更多格式”。</summary>
internal sealed partial class FormatRow : StackPanel
{
    private const double Each = 34;

    private readonly Hands hands;
    private readonly Action back;
    private readonly List<(Act Act, FrameworkElement Button)> all = [];
    private readonly Flat more;
    private int shown = -1;

    /// <param name="back">点完了，光标放回正文。</param>
    public FormatRow(Hands hands, Action back)
    {
        (this.hands, this.back, Orientation, HorizontalAlignment, VerticalAlignment) = (hands, back, Orientation.Horizontal, HorizontalAlignment.Right, VerticalAlignment.Center);
        var headingCapsule = new Border
        {
            Child = Make.Line("Auto,Auto", 2, Make.Icon(Glyph.Heading, 15.5, Use.Ink), SideRow.Arrow(true, Use.Ink2, 11)),
            Padding = new Thickness(8, 0, 6, 0),
            Height = 25,
            CornerRadius = new CornerRadius(999),
            Background = Worn.Brush(Use.Sunk),
        };
        var headings = new Flat(headingCapsule, "标题", () => { }, hasTip: true) { Width = 44, Height = 28, Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(999), AllowFocusOnInteraction = false };
        headings.Click += (_, _) => Menus.Of([.. Acts.Headings.Select(Item)]).ShowAt(headings, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        all.Add((Acts.Headings[0], headings));
        foreach (var act in Acts.Inks.Concat(Acts.Blocks).Concat(Acts.Extras).Concat(Acts.Inserts))
        {
            if (act.Name == "表格")
            {
                var tableBtn = Button(act.Glyph!, act.Tip, () => { });
                tableBtn.Click += (_, _) => Editing.TableGridFlyout.Show(tableBtn, (r, c) =>
                {
                    hands.InsertTable(r, c);
                    back();
                });
                all.Add((act, tableBtn));
            }
            else
            {
                all.Add((act, Button(act.Glyph!, act.Tip, () => Do(act))));
            }
        }
        more = Button(Glyph.More, "更多格式", () => { });
        more.Click += (_, _) => Menus.Of([.. all.Skip(shown).SelectMany(one => one.Act == Acts.Headings[0] ? Acts.Headings.Select(Item) : [Item(one.Act)])]).ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        foreach (var (_, button) in all) Children.Add(button);
        Children.Add(more);
    }

    private MenuFlyoutItemBase Item(Act act) => Menus.Item(act.Name, act.Glyph, () => Do(act), keys: act.Label);

    private void Do(Act act)
    {
        hands.Run(act);
        back();
    }

    private static Flat Button(Glyph glyph, string name, Action act) => Flat.SmallIcon(glyph, name, act, 17).With(it => it.Width = Each);

    /// <summary>有多宽就摆几个，左边留一块空的好拖窗口。</summary>
    public void Fit(double room)
    {
        var fits = (int)((room - 40) / Each);
        var now = fits >= all.Count ? all.Count : Math.Max(0, fits - 1);
        if (now == shown) return;
        shown = now;
        for (var at = 0; at < all.Count; at++) all[at].Button.Visibility = at < now ? Visibility.Visible : Visibility.Collapsed;
        more.Visibility = now < all.Count ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>源码、对照、排版，三选一。</summary>
internal sealed partial class ViewSwitch : Grid
{
    private readonly Hands hands;
    private object? shown;

    public ViewSwitch(Hands hands)
    {
        this.hands = hands;
        (Background, CornerRadius, Padding, Margin, VerticalAlignment) = (Worn.Brush(Use.Sunk), new CornerRadius(Math.Min(Worn.Skin.Radius, 8) + 2), new Thickness(2), new Thickness(2, 0, 6, 0), VerticalAlignment.Center);
        this.Named("看法");
    }

    public void Look(ViewMode mode, IReadOnlyList<ViewMode> modes)
    {
        var now = (mode, modes.Count);
        if (now.Equals(shown)) return;
        shown = now;
        Flat One(ViewMode own, Does does, Glyph glyph)
        {
            var isOn = own == mode;
            var button = SideRow.Lit(Make.Icon(glyph, 18, isOn ? Use.Ink : Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), Acts.One(does).Tip, isOn, () => hands.Run(does), 34, Use.Raised);
            (button.IsEnabled, button.Height) = (modes.Contains(own), 26);
            return button;
        }
        Children.Clear();
        Children.Add(Make.Row(1, One(ViewMode.Source, Does.Source, Glyph.Code), One(ViewMode.Both, Does.Both, Glyph.Split), One(ViewMode.Page, Does.Page, Glyph.Lines)));
    }
}
