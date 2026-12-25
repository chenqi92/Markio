using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>窗口最上面的一条：题目和按钮同一行。空着的地方能拖动窗口。</summary>
internal sealed partial class Bar : Grid
{
    public const double Tall = 52;

    private readonly TextBlock title;
    private readonly Border badge = new() { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 10, 0) };
    private readonly StackPanel lead = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
    private readonly Grid middle = new() { Margin = new Thickness(0, 0, 8, 0) };

    public Bar(string name, params UIElement[] buttons)
    {
        (Height, VerticalAlignment, Padding) = (Tall, VerticalAlignment.Top, new Thickness(20, 0, 10, 0));
        title = Make.Words(name, Voice.Heading, 17, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var heading = Make.Line("Auto,*", 0, badge, title);
        foreach (var button in buttons) actions.Children.Add(button);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(heading, 1);
        SetColumn(middle, 1);
        SetColumn(actions, 2);
        foreach (var one in (UIElement[])[lead, heading, middle, actions]) Children.Add(one);
    }

    public string Title
    {
        get => title.Text;
        set => title.Text = value;
    }

    /// <summary>标题左边的小配图（如文集目录页的小封面）。</summary>
    public UIElement? Badge
    {
        set
        {
            badge.Child = value;
            badge.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>题目和右边按钮中间的一排，照剩下多宽摆几个。</summary>
    public FormatRow? Row
    {
        init
        {
            if (value is null) return;
            middle.Children.Add(value);
            middle.SizeChanged += (_, args) => value.Fit(args.NewSize.Width);
        }
    }

    /// <summary>左边让给开侧栏、返回的按钮，右边让开窗口按钮。</summary>
    public void Fit(IEnumerable<UIElement> before, bool isAtEdge = true)
    {
        lead.Children.Clear();
        foreach (var one in before) lead.Children.Add(one);
        var hasLead = lead.Children.Count > 0;
        lead.Margin = new Thickness(0, 0, hasLead ? 10 : 0, 0);
        Padding = new Thickness(hasLead ? 12 : 20, 0, isAtEdge ? Platform.Caption : 10, 0);
    }
}

/// <summary>主区里的一页：最上面那条里放什么，底下是什么。</summary>
internal interface IPane
{
    UIElement Body { get; }

    Bar Bar { get; }

    /// <summary>不看了，别再听着外面的动静。</summary>
    void Leave();
}
