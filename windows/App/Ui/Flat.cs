using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Markio.Ui;

/// <summary>没有边框的按钮：平时看不出来，指上去、按下去垫一层淡淡的颜色。整行、图标、封面都用它，键盘和读屏也认得。</summary>
internal sealed partial class Flat : Button
{
    private const string Shape = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Grid Background="{TemplateBinding Background}" CornerRadius="{TemplateBinding CornerRadius}">
            <VisualStateManager.VisualStateGroups>
              <VisualStateGroup x:Name="CommonStates">
                <VisualState x:Name="Normal" />
                <VisualState x:Name="PointerOver"><VisualState.Setters><Setter Target="Shade.Opacity" Value="0.06" /></VisualState.Setters></VisualState>
                <VisualState x:Name="Pressed"><VisualState.Setters><Setter Target="Shade.Opacity" Value="0.11" /></VisualState.Setters></VisualState>
                <VisualState x:Name="Disabled"><VisualState.Setters><Setter Target="Body.Opacity" Value="0.35" /></VisualState.Setters></VisualState>
              </VisualStateGroup>
            </VisualStateManager.VisualStateGroups>
            <Border x:Name="Shade" Background="{TemplateBinding Foreground}" CornerRadius="{TemplateBinding CornerRadius}" Opacity="0" />
            <ContentPresenter x:Name="Body" Content="{TemplateBinding Content}" Padding="{TemplateBinding Padding}"
              HorizontalContentAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalContentAlignment="{TemplateBinding VerticalContentAlignment}" />
          </Grid>
        </ControlTemplate>
        """;

    private static ControlTemplate? template;

    /// <param name="name">读屏念的，图标按钮还当提示用。</param>
    public Flat(UIElement content, string name, Action act, bool hasTip = false)
    {
        Template = template ??= (ControlTemplate)XamlReader.Load(Shape);
        (Content, Background, Foreground) = (content, Worn.Brush(Tone.White.Faded(0)), Worn.Brush(Use.Ink));
        (HorizontalContentAlignment, VerticalContentAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        (Padding, MinWidth, MinHeight) = (default, 0, 0);
        CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 10));
        UseSystemFocusVisuals = true;
        this.Named(name);
        if (hasTip) ToolTipService.SetToolTip(this, name);
        Click += (_, _) => act();
    }

    /// <summary>图标和按下去的底色一起换。</summary>
    public void Ink(Use use)
    {
        Foreground = Worn.Brush(use);
        if (Content is Microsoft.UI.Xaml.Shapes.Path icon) icon.Fill = Foreground;
    }

    /// <summary>一个图标的按钮。</summary>
    public static Flat Icon(Glyph glyph, string name, Action act, double size = 19, Use use = Use.Ink2) => new(
        Make.Icon(glyph, size, use).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), name, act, hasTip: true)
    { Width = 36, Height = 32, AllowFocusOnInteraction = false };
}
