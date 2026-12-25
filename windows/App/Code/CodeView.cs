using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui.Code;

/// <summary>
/// 源码那一面。只画看得见的几十行，每一行是系统的文本块；打字和输入法靠光标那里一个看不见的系统输入框。
/// </summary>
/// <remarks>
/// 不用系统的富文本框，它做不到这里要的几样：几十 MB 的文字要在里面再存一份、整篇排完才能写；只有一个选区、一个光标；改一个字要把整篇拿出来比。
/// 这里文字只有 <see cref="Editor.Draft"/> 一份，哪一行在哪里由 <see cref="CodeLayout"/> 算，所以几个光标、选一列、折叠都是真的。
/// </remarks>
internal sealed partial class CodeView : Pointed, ICodeSurface
{
    private readonly Editor editor;
    private readonly Pointed paper = new() { Background = Worn.Brush(Tone.White.Faded(0)) };
    private readonly Canvas under = new() { IsHitTestVisible = false }, text = new() { IsHitTestVisible = false }, over = new() { IsHitTestVisible = false }, strip = new() { IsHitTestVisible = false };
    private readonly Pointed gutter = new();
    private readonly ScrollBar down = new() { Orientation = Orientation.Vertical, IndicatorMode = ScrollingIndicatorMode.TouchIndicator, HorizontalAlignment = HorizontalAlignment.Right, Width = 8, IsTabStop = false };
    private readonly ScrollBar across = new() { Orientation = Orientation.Horizontal, IndicatorMode = ScrollingIndicatorMode.TouchIndicator, VerticalAlignment = VerticalAlignment.Bottom, Height = 8, IsTabStop = false };

    private CodeStyle style;
    private CodeRuler ruler;
    private CodeLayout layout;

    /// <summary>顶上翻过去多少，左边翻过去多少。</summary>
    private double top, left;
    private bool isDue, isGone, isAttached;

    /// <summary>字离左边多远。</summary>
    private const double Lead = 10;

    /// <summary>翻过了、挪了光标。</summary>
    public event Action? Scrolled, Moved;

    public CodeView(Editor editor, CodeStyle style)
    {
        (this.editor, this.style, input) = (editor, style, new CodeInput(editor));
        ruler = new CodeRuler(style);
        layout = new CodeLayout(editor.Draft, ruler);
        Background = Worn.Brush(Use.Page);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(paper, 1);
        foreach (var layer in (UIElement[])[under, text, over]) paper.Children.Add(layer);
        Draws();
        Children.Add(paper);
        Children.Add(gutter);
        foreach (var bar in (FrameworkElement[])[strip, down, across])
        {
            SetColumn(bar, 1);
            Children.Add(bar);
        }
        (strip.Width, strip.HorizontalAlignment) = (6, HorizontalAlignment.Right);
        down.PointerEntered += (_, _) => down.IndicatorMode = ScrollingIndicatorMode.MouseIndicator;
        down.PointerExited += (_, _) => down.IndicatorMode = ScrollingIndicatorMode.TouchIndicator;
        across.PointerEntered += (_, _) => across.IndicatorMode = ScrollingIndicatorMode.MouseIndicator;
        across.PointerExited += (_, _) => across.IndicatorMode = ScrollingIndicatorMode.TouchIndicator;
        paper.Point(Microsoft.UI.Input.InputSystemCursorShape.IBeam);
        gutter.Point(Microsoft.UI.Input.InputSystemCursorShape.Arrow);
        paper.SizeChanged += (_, args) =>
        {
            paper.Clip = new RectangleGeometry { Rect = new(default, args.NewSize) };
            Fit();
        };
        gutter.SizeChanged += (_, args) => gutter.Clip = new RectangleGeometry { Rect = new(default, args.NewSize) };
        down.Scroll += (_, args) => Roll(args.NewValue);
        across.Scroll += (_, args) => Slide(args.NewValue);
        Listen();
        Loaded += (_, _) => Fit();
        Unloaded += (_, _) => blink.Stop();
    }

    /// <summary>撤走，编辑器那边不再找它。</summary>
    public void Leave()
    {
        isGone = true;
        ClearFlash();
        blink.Stop();
        editor.Detach(this);
    }

    private double Wide => Math.Max(0, paper.ActualWidth);
    private double Tall => Math.Max(0, paper.ActualHeight);
    private double High => style.High;

    /// <summary>字能占多宽，右边让开滚动条。</summary>
    private double Room => Math.Max(60, Wide - Lead - 10);

    private double Most => Math.Max(0, layout.Count * High - Tall + Math.Min(Tall * 0.5, High * 12));
    private double MostLeft => layout.IsWrapped ? 0 : Math.Max(0, layout.Widest + Lead + ruler.Cell * 4 + 10 - Wide);

    /// <summary>宽窄变了、头一回摆上来。正看着的那一行还在顶上。</summary>
    private void Fit()
    {
        if (isGone || Wide < 1 || Tall < 1) return;
        var at = isAttached ? Top : 0;
        layout.Use(style.IsWrapped ? Room : double.PositiveInfinity);
        if (!isAttached)
        {
            isAttached = true;
            editor.Attach(this);
            return;
        }
        if (at > 0) top = layout.At(at) * High;
        Later();
    }

    /// <summary>字号、折不折行、看不看得见空格变了。</summary>
    public void Dress(CodeStyle now)
    {
        if (now == style) return;
        var (at, isSame) = (isAttached ? Top : 0, now.Size == style.Size && now.Look == style.Look);
        style = now;
        if (!isSame)
        {
            ruler = new CodeRuler(style);
            layout = new CodeLayout(editor.Draft, ruler);
            layout.Hide(editor.HiddenLines);
        }
        layout.Use(style.IsWrapped ? Room : double.PositiveInfinity);
        Forget();
        (left, top) = (0, at > 0 ? layout.At(at) * High : 0);
        Seat();
        Later();
    }

    // 滚

    public void Roll(double now) => Roll(now, isGlide: false);

    private void Roll(double now, bool isGlide)
    {
        if (!isGlide) ClearFlash();
        now = Math.Clamp(now, 0, Most);
        if (Math.Abs(now - top) < 0.01) return;
        top = now;
        Later();
    }

    private void Slide(double now)
    {
        now = Math.Clamp(now, 0, MostLeft);
        if (Math.Abs(now - left) < 0.01) return;
        left = now;
        Later();
    }

    /// <summary>停在哪一行、过去了几成，另一面照它对齐。</summary>
    public Perch Perch => Perch.Of(top, Most, y =>
    {
        var line = layout.Row((int)(y / High)).Line;
        var from = layout.Top(line);
        return (editor.Draft.Lines.Start(line), from * High, Math.Max(1, layout.Top(line + 1) - from) * High);
    });

    public void Align(Perch perch) => Roll(perch.Offset(Most, place =>
    {
        var line = editor.Draft.Lines.LineAt(Math.Min(place, editor.Draft.Length));
        var from = layout.Top(line);
        return (from * High, Math.Max(1, layout.Top(line + 1) - from) * High);
    }));

    // 编辑器要的

    public int Top => top < 1 ? 0 : layout.Row((int)Math.Ceiling(top / High - 0.01)).Range.Start;

    public void Turn(int place)
    {
        put = top = Math.Clamp(place <= 0 ? 0 : layout.At(place) * High, 0, Most);
        Later();
    }

    /// <summary>说好停在多高的地方。</summary>
    private double? put;

    /// <summary>没有翻过，也没有写过。</summary>
    public bool IsPut => put is { } own && Math.Abs(own - top) < 0.01;

    public void Renew()
    {
        layout.Renew();
        layout.Hide(editor.HiddenLines);
        Forget();
        (top, left) = (Math.Clamp(top, 0, Most), 0);
        Later();
    }

    public void Rewrite(IReadOnlyList<TextEdit> edits, Carets carets)
    {
        put = null;
        var more = layout.Edited(edits, (int)(top / High));
        // 上面多了几行，正看着的不跳。
        if (more != 0) top = Math.Max(0, top + more * High);
        layout.Forget();
        Forget();
        marks = [];
        Seat();
        Later();
    }

    public void Hold(Carets carets)
    {
        if (!isStepping) layout.Forget();
        Seat();
        Later();
        Moved?.Invoke();
    }

    public void Refold()
    {
        var at = Top;
        layout.Hide(editor.HiddenLines);
        if (at > 0) top = Math.Clamp(layout.At(at) * High, 0, Most);
        arrows = null;
        Seat();
        Later();
    }

    public void Mark(IReadOnlyList<Span> ranges, int? now)
    {
        (marks, markAt) = (ranges, now);
        isMarked = false;
        Later();
    }

    /// <summary>从别处跳过来的一段。画的时候照现在滚到的地方来，所以只记着是哪一段、有多亮。</summary>
    private Span? lamp;
    private double lampAlpha;
    private Action? cancelJump, cancelFlash;

    private void StopJump()
    {
        var cancel = cancelJump;
        cancelJump = null;
        cancel?.Invoke();
    }

    public void ClearFlash()
    {
        StopJump();
        var hadLamp = lamp is not null;
        lamp = null;
        lampAlpha = 0;
        var cancel = cancelFlash;
        cancelFlash = null;
        cancel?.Invoke();
        if (hadLamp) Later();
    }

    public void Flash(Span range)
    {
        cancelFlash?.Invoke();
        lamp = range;
        cancelFlash = Motion.RunFlash(
            alpha =>
            {
                lampAlpha = alpha;
                Later();
            },
            () =>
            {
                if (lamp != range) return;
                lamp = null;
                lampAlpha = 0;
                cancelFlash = null;
                Later();
            });
    }

    /// <summary>这一段在屏幕上从多高到多高。</summary>
    public (double Left, double Top, double Bottom) Spot(Span range)
    {
        var row = layout.At(Math.Min(range.Start, editor.Draft.Length));
        return (GutterWide + Lead + Math.Max(0, layout.X(layout.Row(row), Math.Min(range.Start, editor.Draft.Length)) - left), row * High - top, (layout.At(Math.Min(range.End, editor.Draft.Length)) + 1) * High - top);
    }

    public void Jump(Span range, bool isSection, Action? landed = null)
    {
        StopJump();
        var goal = GoalTop(range, isSection);
        if (isSection) put = goal;
        FitHorizontal(range);
        cancelJump = Motion.SmoothScroll(
            top,
            goal,
            Tall,
            y =>
            {
                Roll(y, isGlide: true);
                if (isSection) put = top;
            },
            () =>
            {
                cancelJump = null;
                landed?.Invoke();
            });
    }

    public void Show(Span range)
    {
        top = GoalTop(range, isSection: false);
        FitHorizontal(range);
        Later();
    }

    private double GoalTop(Span range, bool isSection)
    {
        if (isSection) return Math.Clamp(range.Start <= 0 ? 0 : layout.At(range.Start) * High, 0, Most);
        var (from, to) = (layout.At(range.Start) * High, (layout.At(range.End) + 1) * High);
        if (to - from > Tall) to = from + High;
        var next = top;
        if (from < top - Tall || to > top + Tall * 2) next = from - Tall * 0.3;
        else if (from < top + High) next = from - High;
        else if (to > top + Tall - High * 1.5) next = to - Tall + High * 1.5;
        return Math.Clamp(next, 0, Most);
    }

    private void FitHorizontal(Span range)
    {
        if (layout.IsWrapped) return;
        var x = Lead + layout.X(layout.Row(layout.At(range.End)), range.End);
        if (x < left + ruler.Cell * 4) left = Math.Max(0, x - ruler.Cell * 12);
        else if (x > left + Wide - 40) left = x - Wide + 40 + ruler.Cell * 12;
    }

    /// <summary>几件事连着来的，等都说完了画一遍。</summary>
    private void Later()
    {
        if (isDue || isGone) return;
        isDue = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            isDue = false;
            if (!isGone && isAttached) Draw();
        });
    }
}
