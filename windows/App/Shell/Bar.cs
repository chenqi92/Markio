using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>每一栏顶上的一条：题目和按钮同一行。空着的地方能拖动窗口。</summary>
internal sealed partial class Bar : Grid
{
    public const double Tall = 52;

    private readonly TextBlock title;
    private readonly StackPanel lead = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };

    public Bar(string name, params UIElement[] buttons)
    {
        (Height, VerticalAlignment, Padding) = (Tall, VerticalAlignment.Top, new Thickness(20, 0, 10, 0));
        title = Make.Words(name, Voice.Heading, 17, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        foreach (var button in buttons) actions.Children.Add(button);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(title, 1);
        SetColumn(actions, 2);
        foreach (var one in (UIElement[])[lead, title, actions]) Children.Add(one);
    }

    public string Title
    {
        get => title.Text;
        set => title.Text = value;
    }

    /// <summary>底色变了，图标跟着换颜色。</summary>
    public void Ink(Use use)
    {
        foreach (var button in lead.Children.Concat(actions.Children).OfType<Flat>()) button.Ink(use);
    }

    /// <summary>左边让给开侧栏、返回的按钮，右边让开窗口按钮。</summary>
    public void Fit(IEnumerable<UIElement> before, bool isAtEdge)
    {
        lead.Children.Clear();
        foreach (var one in before) lead.Children.Add(one);
        var hasLead = lead.Children.Count > 0;
        lead.Margin = new Thickness(0, 0, hasLead ? 10 : 0, 0);
        Padding = new Thickness(hasLead ? 12 : 20, 0, isAtEdge ? Platform.Caption : 10, 0);
    }
}

/// <summary>一栏：顶上一条，底下是内容。</summary>
internal interface IPane
{
    UIElement Body { get; }

    /// <summary>空的就没有顶上那一条。</summary>
    Bar Bar { get; }

    /// <summary>不看了，别再听着外面的动静。</summary>
    void Leave();
}
