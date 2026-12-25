using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Markio.Ui.Code;

/// <summary>每画一遍都要用一批的小零件：上一遍的拿来改一改再用，多的藏起来，不重新建。</summary>
internal sealed class Batch<T>(Canvas floor, Func<T> make) where T : FrameworkElement
{
    private readonly List<T> all = [];
    private int used;

    public T Next(double x, double y)
    {
        if (used == all.Count)
        {
            all.Add(make());
            floor.Children.Add(all[^1]);
        }
        var one = all[used++];
        one.Visibility = Visibility.Visible;
        Canvas.SetLeft(one, x);
        Canvas.SetTop(one, y);
        return one;
    }

    /// <summary>这一遍画完了。</summary>
    public void Done()
    {
        for (var at = used; at < all.Count; at++) all[at].Visibility = Visibility.Collapsed;
        used = 0;
    }
}

internal static class Boxes
{
    public static Batch<Rectangle> On(Canvas floor) => new(floor, () => new Rectangle { IsHitTestVisible = false });

    public static void Put(this Batch<Rectangle> boxes, double x, double y, double width, double height, Brush brush, double radius = 0)
    {
        if (width <= 0 || height <= 0) return;
        var box = boxes.Next(x, y);
        (box.Width, box.Height, box.Fill, box.RadiusX, box.RadiusY) = (width, height, brush, radius, radius);
    }

    /// <summary>从别处跳过来的那一段，底下亮着的一块。</summary>
    public static void Glow(Canvas floor, double x, double y, double width, double height)
    {
        var box = new Rectangle { Width = Math.Max(1, width), Height = height, Fill = Worn.Brush(Use.Mark), RadiusX = 4, RadiusY = 4, IsHitTestVisible = false };
        Canvas.SetLeft(box, x);
        Canvas.SetTop(box, y);
        floor.Children.Add(box);
    }

    /// <summary>0.12 秒亮起、停 0.9 秒、0.4 秒退掉，退完叫 <paramref name="done"/>。返回的动作可随时打断。</summary>
    public static Action Flash(Canvas floor, Action done) => Motion.RunFlash(
        alpha => floor.Opacity = alpha,
        () =>
        {
            floor.Opacity = 1;
            done();
        });
}
