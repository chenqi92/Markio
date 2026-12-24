using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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

    /// <summary>亮一会儿再暗下去，暗完了叫 <paramref name="done"/>。系统里关了动画的，到时候直接没有。</summary>
    public static void Fade(Canvas floor, Action done)
    {
        var isMoving = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        var fade = new DoubleAnimation { From = 1, To = isMoving ? 0 : 1, BeginTime = TimeSpan.FromMilliseconds(1100), Duration = new Duration(TimeSpan.FromMilliseconds(isMoving ? 500 : 10)) };
        Storyboard.SetTarget(fade, floor);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard { Children = { fade } };
        floor.Opacity = 1;
        story.Completed += (_, _) =>
        {
            floor.Opacity = 1;
            done();
        };
        story.Begin();
    }
}
