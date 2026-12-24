using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Windows.System;

namespace Markio.Ui;

/// <summary>一行的输入框，右边能放几个小开关。查找、替换、快速打开用同一个。</summary>
internal sealed partial class LineField : Grid
{
    private const string Shape = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
          <Grid Background="Transparent">
            <ScrollViewer x:Name="ContentElement" HorizontalScrollMode="Auto" HorizontalScrollBarVisibility="Hidden" VerticalScrollMode="Disabled" VerticalScrollBarVisibility="Hidden"
              IsTabStop="False" ZoomMode="Disabled" AutomationProperties.AccessibilityView="Raw" VerticalAlignment="Center" />
            <TextBlock x:Name="PlaceholderTextContentPresenter" Text="{TemplateBinding PlaceholderText}" Foreground="{TemplateBinding PlaceholderForeground}" FontSize="{TemplateBinding FontSize}"
              FontFamily="{TemplateBinding FontFamily}" VerticalAlignment="Center" IsHitTestVisible="False" TextTrimming="CharacterEllipsis" />
          </Grid>
        </ControlTemplate>
        """;

    /// <summary>只有字，边框底色都是外面的。</summary>
    public static ControlTemplate Bare => (ControlTemplate)XamlReader.Load(Shape);

    public TextBox Box { get; }

    /// <summary>字变了。程序自己填的不算。</summary>
    public event Action<string>? Typed;

    /// <summary>先问一声的按键，返回真就是接了。回车不管接没接，都不再往外传。</summary>
    public Func<VirtualKey, bool, bool> Press { get; init; } = (_, _) => false;

    private bool isFilling, isComposing;

    /// <param name="end">右边的小开关。</param>
    public LineField(string name, UIElement? end = null, double size = 13.5, double high = 28, bool hasEdge = true, Use edge = Use.Line)
    {
        Box = new Platform.Field
        {
            Template = Bare, PlaceholderText = name, PlaceholderForeground = Worn.Brush(Use.Ink3), FontSize = size, FontFamily = Worn.Family(Voice.Ui), Foreground = Worn.Brush(Use.Ink), IsSpellCheckEnabled = false, MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Stretch, UseSystemFocusVisuals = false, SelectionHighlightColor = Worn.Brush(Use.Sel), Padding = default, BorderThickness = default, Language = "zh-CN",
        }.Named(name);
        (Height, Padding, CornerRadius) = (high, new Thickness(9, 0, 3, 0), new CornerRadius(Math.Min(Worn.Skin.Radius, 7)));
        Children.Add(Make.Line("*,Auto", 4, Box, end));
        if (hasEdge) (Background, BorderBrush, BorderThickness) = (Worn.Brush(Use.Page), Worn.Brush(edge), new Thickness(1));
        Box.GotFocus += (_, _) =>
        {
            if (hasEdge) BorderBrush = Worn.Brush(Use.Accent);
        };
        Box.LostFocus += (_, _) =>
        {
            if (hasEdge) BorderBrush = Worn.Brush(edge);
        };
        Box.TextCompositionStarted += (_, _) => isComposing = true;
        Box.TextCompositionEnded += (_, _) =>
        {
            isComposing = false;
            Tell();
        };
        Box.TextChanged += (_, _) => Tell();
        Box.PreviewKeyDown += (_, args) =>
        {
            if (isComposing) return;
            var isShift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = this.After(() => Press(VirtualKey.Enter, isShift));
                return;
            }
            args.Handled = Press(args.Key, isShift);
        };
    }

    private string told = "";

    private void Tell()
    {
        // 拼音没打完的不拿去找。
        if (isFilling || isComposing || Box.Text == told) return;
        told = Box.Text;
        Typed?.Invoke(told);
    }

    public string Text
    {
        get => Box.Text;
        set
        {
            if (Box.Text == value) return;
            isFilling = true;
            (Box.Text, told) = (value, value);
            isFilling = false;
        }
    }

    /// <summary>光标放进来，原来的字都选上，直接打就换掉。</summary>
    /// <param name="isGoingOn">接着写的，光标放在末尾，不选。</param>
    public void Enter(bool isGoingOn = false)
    {
        if (!Box.IsLoaded)
        {
            Box.Loaded += Later;
            return;
        }
        Box.Focus(FocusState.Programmatic);
        if (isGoingOn) Box.Select(Box.Text.Length, 0);
        else Box.SelectAll();

        void Later(object sender, RoutedEventArgs args)
        {
            Box.Loaded -= Later;
            Enter(isGoingOn);
        }
    }
}
