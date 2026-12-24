using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Markio.Ui.Side;

/// <summary>
/// 点一下、点两下。点第一下以后这一行多半换了样子、重新搭过，“最近”里多出一个还会把底下的都往下挤，第二下落在的已经是另一行了。
/// 所以自己记着上次点的是哪一行：鼠标没挪、隔得又近，就还是它。
/// </summary>
internal sealed class Taps
{
    private const int Near = 500;

    private (Point Where, long At, Action Twice)? last;

    /// <summary>第二下在按下去的时候已经算过了，随后跟着来的“点了一下”不再算。</summary>
    private long done;

    /// <summary>第二下由整块来听：原来那一行没了，系统不会再告诉谁点了两下。</summary>
    public Taps(UIElement pane) => pane.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
    {
        if (args.GetCurrentPoint(null).Properties.IsLeftButtonPressed && IsAgain(args.GetCurrentPoint(null).Position)) Finish();
    }), true);

    private bool IsAgain(Point at) => last is { } before && Environment.TickCount64 - before.At < Near && Math.Abs(before.Where.X - at.X) < 5 && Math.Abs(before.Where.Y - at.Y) < 5;

    private void Finish()
    {
        var act = last!.Value.Twice;
        (last, done) = (null, Environment.TickCount64);
        act();
    }

    public void Wire(UIElement row, Action once, Action twice)
    {
        row.Tapped += (_, args) =>
        {
            args.Handled = true;
            Hit(args.GetPosition(null));
        };
        row.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            Hit(args.GetPosition(null));
        };

        void Hit(Point at)
        {
            if (Environment.TickCount64 - done < Near) return;
            if (IsAgain(at))
            {
                Finish();
                return;
            }
            last = (at, Environment.TickCount64, twice);
            once();
        }
    }
}
