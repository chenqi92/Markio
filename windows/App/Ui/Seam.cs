using Markio.Design;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Markio.Ui;

/// <summary>鼠标放上去换一种指针的一块。系统只许从里面换。</summary>
internal partial class Pointed : Grid
{
    public void Point(InputSystemCursorShape shape) => ProtectedCursor = InputSystemCursor.Create(shape);
}

/// <summary>两栏中间那条线，能拖。线只有一点点宽，抓得住的地方宽一些。</summary>
internal sealed partial class Seam : Pointed
{
    public const double Wide = 9;

    /// <param name="moved">拖到了哪里，从 <paramref name="within"/> 的左边算起。</param>
    public Seam(UIElement within, Action<double> moved, Action? reset = null, Use use = Use.Line)
    {
        (Width, Background) = (Wide, Worn.Brush(Tone.White.Faded(0)));
        Children.Add(Make.Upright(use).With(it => it.HorizontalAlignment = HorizontalAlignment.Center));
        Point(InputSystemCursorShape.SizeWestEast);
        var isHeld = false;
        PointerPressed += (_, args) =>
        {
            isHeld = CapturePointer(args.Pointer);
            args.Handled = true;
        };
        PointerMoved += (_, args) =>
        {
            if (isHeld) moved(args.GetCurrentPoint(within).Position.X);
        };
        PointerReleased += (_, args) => ReleasePointerCapture(args.Pointer);
        PointerCaptureLost += (_, _) => isHeld = false;
        DoubleTapped += (_, _) => reset?.Invoke();
    }
}
