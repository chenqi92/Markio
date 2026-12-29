using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>正文里的图点一下放大看：能双指捏合、滚轮缩放、拖拽平移，左右方向键切换这一篇里的上一张、下一张。</summary>
internal sealed partial class LightboxView : Grid
{
    public sealed record Item(string Target, string Label, Pictures.Sight Sight);

    private readonly IReadOnlyList<Item> items;
    private readonly Action close;
    private readonly Image image = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32) };
    private readonly ScaleTransform zoom = new() { ScaleX = 1, ScaleY = 1 };
    private readonly TranslateTransform pan = new();
    private readonly TextBlock counter;
    private int index;
    private Action? cancelZoom;

    public LightboxView(IReadOnlyList<Item> items, int startIndex, Action close)
    {
        (this.items, index, this.close) = (items, Math.Clamp(startIndex, 0, Math.Max(0, items.Count - 1)), close);
        Background = Worn.Brush(Tone.Black.Faded(0.86));
        (IsTabStop, UseSystemFocusVisuals) = (true, false);
        this.Named("看大图");

        image.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        image.RenderTransform = new TransformGroup { Children = { zoom, pan } };

        var stage = new Grid
        {
            Background = Worn.Brush(Tone.Black.Faded(0)),
            ManipulationMode = ManipulationModes.Scale | ManipulationModes.TranslateX | ManipulationModes.TranslateY,
            Children = { image },
        };
        stage.Tapped += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, stage)) Dismiss();
        };
        stage.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            var target = zoom.ScaleX > 1.05 ? 1.0 : 2.0;
            AnimateZoom(target);
        };
        stage.ManipulationDelta += (_, args) =>
        {
            cancelZoom?.Invoke();
            if (Math.Abs(args.Delta.Scale - 1) > 0.001) SetZoom(zoom.ScaleX * args.Delta.Scale);
            if (zoom.ScaleX > 1.01)
            {
                pan.X += args.Delta.Translation.X;
                pan.Y += args.Delta.Translation.Y;
                ClampPan();
            }
        };
        PointerWheelChanged += (_, args) =>
        {
            args.Handled = true;
            cancelZoom?.Invoke();
            var delta = args.GetCurrentPoint(this).Properties.MouseWheelDelta;
            if (delta == 0) return;
            var factor = delta > 0 ? 1.16 : 1 / 1.16;
            SetZoom(zoom.ScaleX * factor);
        };

        Children.Add(stage);

        if (items.Count > 1)
        {
            Children.Add(NavButton(Glyph.Back, "上一张", () => Step(-1), HorizontalAlignment.Left));
            Children.Add(NavButton(Glyph.Next, "下一张", () => Step(1), HorizontalAlignment.Right));
        }

        counter = Make.Digits("", 12.5, Use.OnAccent).With(it =>
        {
            it.Foreground = Worn.Brush(Tone.White.Faded(0.82));
            (it.HorizontalAlignment, it.VerticalAlignment, it.Margin) = (HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, 18));
            it.IsHitTestVisible = false;
        });
        if (items.Count > 1) Children.Add(counter);

        var exit = Flat.Icon(Glyph.Close, "关闭大图", Dismiss, 18)
            .With(it =>
            {
                it.Foreground = Worn.Brush(Tone.White);
                it.Background = Worn.Brush(Tone.Black.Faded(0.35));
                (it.Width, it.Height, it.CornerRadius) = (36, 36, new CornerRadius(18));
                (it.HorizontalAlignment, it.VerticalAlignment, it.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, 16, 16, 0));
            });
        if (exit.Content is Microsoft.UI.Xaml.Shapes.Path cross) cross.Fill = Worn.Brush(Tone.White);
        Children.Add(exit);

        ShowCurrent();
        KeyDown += OnKeyDown;
        Motion.ToOpacity(this, 1, Motion.ImageFadeMs, from: 0);
        Loaded += (_, _) => Focus(FocusState.Programmatic);
    }

    private static Flat NavButton(Glyph glyph, string name, Action act, HorizontalAlignment align)
    {
        var icon = Make.Icon(glyph, 20, Tone.White).With(it => it.HorizontalAlignment = HorizontalAlignment.Center);
        return new Flat(icon, name, act, hasTip: true)
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(20),
            Background = Worn.Brush(Tone.Black.Faded(0.35)),
            Foreground = Worn.Brush(Tone.White),
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 16, 0),
            AllowFocusOnInteraction = false,
        };
    }

    public void Dismiss()
    {
        cancelZoom?.Invoke();
        close();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled) return;
        switch (args.Key)
        {
            case VirtualKey.Escape:
                args.Handled = true;
                Dismiss();
                break;
            case VirtualKey.Left when items.Count > 1:
                args.Handled = true;
                Step(-1);
                break;
            case VirtualKey.Right when items.Count > 1:
                args.Handled = true;
                Step(1);
                break;
            case VirtualKey.Add or (VirtualKey)187:
                args.Handled = true;
                AnimateZoom(Math.Min(5, zoom.ScaleX * 1.25));
                break;
            case VirtualKey.Subtract or (VirtualKey)189:
                args.Handled = true;
                AnimateZoom(Math.Max(1, zoom.ScaleX / 1.25));
                break;
            case VirtualKey.Number0 or VirtualKey.NumberPad0:
                args.Handled = true;
                AnimateZoom(1);
                break;
        }
    }

    private void Step(int delta)
    {
        if (items.Count <= 1) return;
        index = (index + delta + items.Count) % items.Count;
        ResetTransform();
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (items.Count == 0) return;
        var current = items[index];
        image.Source = Images.Of(current.Sight);
        image.Named(current.Label.Length > 0 ? current.Label : "图片");
        if (items.Count > 1) counter.Text = $"{index + 1} / {items.Count}";
    }

    private void AnimateZoom(double target)
    {
        cancelZoom?.Invoke();
        var start = zoom.ScaleX;
        cancelZoom = Motion.AnimateScalar(start, Math.Clamp(target, 1, 5), Motion.ImageFadeMs, SetZoom);
    }

    private void SetZoom(double next)
    {
        var clamped = Math.Clamp(next, 1, 5);
        zoom.ScaleX = zoom.ScaleY = clamped;
        if (clamped <= 1.01) (pan.X, pan.Y) = (0, 0);
        else ClampPan();
    }

    private void ResetTransform()
    {
        cancelZoom?.Invoke();
        (zoom.ScaleX, zoom.ScaleY, pan.X, pan.Y) = (1, 1, 0, 0);
    }

    private void ClampPan()
    {
        var maxX = Math.Max(0, ActualWidth * (zoom.ScaleX - 1) / 2);
        var maxY = Math.Max(0, ActualHeight * (zoom.ScaleY - 1) / 2);
        pan.X = Math.Clamp(pan.X, -maxX, maxX);
        pan.Y = Math.Clamp(pan.Y, -maxY, maxY);
    }
}
