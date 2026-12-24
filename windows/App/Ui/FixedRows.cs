using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui;

/// <summary>很长的一列，每行一样高，只搭看得见的几行。几万个文件的树、几千处结果都用它。</summary>
internal sealed partial class FixedRows : UserControl
{
    private readonly Canvas canvas = new() { Background = Worn.Brush(Design.Tone.White.Faded(0)), VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer scroll;
    private readonly Grid all = new();
    private Dictionary<object, FrameworkElement> live = [];
    private Func<int, object> keyOf = at => at;
    private Func<int, FrameworkElement> make = _ => new Grid();
    private FrameworkElement? empty;

    /// <summary>一行多高。</summary>
    public double High { get; }
    public int Count { get; private set; }

    /// <summary>行画在它上面，鼠标在第几行照它算。</summary>
    public UIElement Floor => canvas;

    public FixedRows(double high)
    {
        High = high;
        scroll = Rows.Scroll(canvas);
        all.Children.Add(scroll);
        Content = all;
        (HorizontalContentAlignment, VerticalContentAlignment, IsTabStop) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch, false);
        scroll.ViewChanged += (_, _) => Fill();
        SizeChanged += (_, args) =>
        {
            foreach (var one in live.Values) one.Width = WideOf(one);
            canvas.Height = Math.Max(Count * High + 16, args.NewSize.Height);
            Fill();
        };
    }

    /// <summary>换成这么多行。</summary>
    /// <param name="key">看得见的样子都要在里面：和上次一样，那一行就留着不动。</param>
    public void Show(int count, Func<int, object> key, Func<int, FrameworkElement> make)
    {
        (Count, keyOf, this.make) = (count, key, make);
        // 不满一屏的也铺满，空着的地方照样能点右键、能放。
        canvas.Height = Math.Max(count * High + 16, ActualHeight);
        Fill();
    }

    /// <summary>一行都没有的时候，中间放一句话。</summary>
    public void Say(FrameworkElement? words)
    {
        if (empty is not null) all.Children.Remove(empty);
        empty = words;
        if (words is not null) all.Children.Add(words);
    }

    private void Fill()
    {
        if (ActualHeight <= 0) return;
        var from = Math.Clamp((int)(scroll.VerticalOffset / High) - 3, 0, Math.Max(0, Count));
        var to = Math.Min(Count, from + (int)(ActualHeight / High) + 8);
        var now = new Dictionary<object, FrameworkElement>();
        for (var at = from; at < to; at++)
        {
            var key = keyOf(at);
            if (now.ContainsKey(key)) continue;
            if (!live.Remove(key, out var row))
            {
                row = make(at);
                (row.Height, row.Width) = (High, WideOf(row));
                canvas.Children.Add(row);
            }
            Canvas.SetTop(row, at * High);
            now[key] = row;
        }
        foreach (var gone in live.Values) canvas.Children.Remove(gone);
        live = now;
    }

    private double WideOf(FrameworkElement row) => Math.Max(0, ActualWidth - row.Margin.Left - row.Margin.Right);

    /// <summary>翻到这一行，看得见。</summary>
    public void Reveal(int at)
    {
        if (at < 0 || ActualHeight <= 0) return;
        var (top, from) = (at * High, scroll.VerticalOffset);
        if (top < from) scroll.ChangeView(null, Math.Max(0, top - High), null, true);
        else if (top + High > from + ActualHeight) scroll.ChangeView(null, top + High * 2 - ActualHeight, null, true);
    }

    /// <summary>离顶上这么远的是第几行，空着的地方是负一。</summary>
    public int At(double y) => y >= 0 && (int)(y / High) is var at && at < Count ? at : -1;

    /// <summary>一屏几行。</summary>
    public int Page => Math.Max(1, (int)(ActualHeight / High) - 1);
}
