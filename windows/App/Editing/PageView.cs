using Markio.Design;
using Markio.Text;
using Markio.Ui.Code;
using Markio.Writing;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Markio.Ui.Editing;

/// <summary>一张纸。文字、光标、输入法、选区都是系统文本框的，这里只把它接到编辑器上；底色、图、方框画在它的下面和上面。</summary>
internal sealed partial class PageView : Grid, ISurface
{
    private const string Bare = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RichEditBox">
          <ScrollViewer x:Name="ContentElement" HorizontalScrollMode="Disabled" HorizontalScrollBarVisibility="Disabled" VerticalScrollMode="Auto" VerticalScrollBarVisibility="Auto"
            IsTabStop="False" ZoomMode="Disabled" AutomationProperties.AccessibilityView="Raw" />
        </ControlTemplate>
        """;

    /// <summary>条子自己不滚，有多高铺多高，滚的是外面那一层。</summary>
    private static string Still => Bare.Replace("VerticalScrollMode=\"Auto\" VerticalScrollBarVisibility=\"Auto\"", "VerticalScrollMode=\"Disabled\" VerticalScrollBarVisibility=\"Hidden\"");

    private readonly Editor editor;
    private readonly RichEditBox box;
    private readonly Canvas under = new() { IsHitTestVisible = false }, over = new(), lit = new() { IsHitTestVisible = false }, glow = new() { IsHitTestVisible = false };
    private readonly Batch<Microsoft.UI.Xaml.Shapes.Rectangle> lights;
    private readonly Dresser dresser;
    private readonly Places places;
    private readonly LineArt art;
    private ScrollViewer? scroll;

    /// <summary>文本框里上一次是什么字。它可能把少见的符号换掉，不能拿它当原文，只看它变了哪里。</summary>
    private string shown = "";
    private (double From, double To) drawn;
    private bool isDue, isPressed, isStale;

    /// <summary>长短和原文对不上，位置就全错了，宁可不让改。</summary>
    private bool isOdd;

    /// <summary>撤走了，后来的动静都不算数。</summary>
    private bool isGone;

    /// <summary>点了链接。</summary>
    public Action<Goal> Follow { get; init; } = _ => { };

    /// <summary>点了一张手写，要接着写。</summary>
    public Action<string> OpenInk { get; init; } = _ => { };

    /// <summary>点了正文里的图，放大看。</summary>
    public Action<string> OpenPhoto { get; init; } = _ => { };

    /// <summary>粘贴了别的东西，不是字。返回假就是不认识。</summary>
    public Func<DataPackageView, Task<bool>> Take { get; init; } = _ => Task.FromResult(false);

    /// <summary>先问一声的按键，返回真就是有人接了。</summary>
    public Func<VirtualKey, bool> Peek { get; init; } = _ => false;

    /// <summary>拷贝出去的字，走之前再换一下。</summary>
    public Func<string, string> Give { get; init; } = words => words;

    /// <summary>滚动过、重画过。</summary>
    public event Action? Drawn;

    /// <summary>光标挪了。</summary>
    public event Action? Moved;

    /// <summary>键盘到了这张纸上、走了。</summary>
    public event Action<bool>? Focused;

    /// <summary>按着 Ctrl 滚，字变大变小。</summary>
    public Action<int> Zoomed { get; init; } = _ => { };

    public PageView(Editor editor)
    {
        this.editor = editor;
        box = new Platform.Box
        {
            Secrets = () => Cloak.In(editor.Sheet),
            Template = (ControlTemplate)XamlReader.Load(editor.IsSlip ? Still : Bare), Background = Worn.Brush(Tone.White.Faded(0)), BorderThickness = default, Padding = default, MinWidth = 0, MinHeight = 0, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false, DisabledFormattingAccelerators = DisabledFormattingAccelerators.All, SelectionFlyout = null, ContextFlyout = null,
            IsTextScaleFactorEnabled = false, SelectionHighlightColor = Worn.Brush(Use.Sel), SelectionHighlightColorWhenNotFocused = Worn.Brush(Worn.Look[Use.Sel].Faded(0.6)), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, UseSystemFocusVisuals = false,
            FontFamily = Worn.Family(Voice.Text), Foreground = Worn.Brush(Use.Ink), Language = "zh-CN",
        }.Named(editor.Card.Name);
        dresser = new Dresser(box.Document);
        places = new Places(box.Document, () => editor.Sheet);
        art = new LineArt(editor, under, over, places) { Check = editor.Check, OpenInk = target => OpenInk(target), OpenPhoto = target => OpenPhoto(target) };
        lights = Boxes.On(lit);
        foreach (var layer in (UIElement[])[under, lit, glow, box, over]) Children.Add(layer);
        SizeChanged += (_, args) => Clip = new RectangleGeometry { Rect = new(default, args.NewSize) };
        box.Loaded += (_, _) => Begin();
        Listen();
    }

    private void Begin()
    {
        if (scroll is not null || isGone) return;
        // 撤销由编辑器记：它连着按键一起记，一步是一步。
        box.Document.UndoLimit = 0;
        box.ApplyTemplate();
        if (Find(box) is not { } found)
        {
            // 新开的窗口里，模板可能晚一步才搭好。
            box.LayoutUpdated += Again;
            return;
        }
        scroll = found;
        Platform.Track(scroll, under, lit, glow, over);
        scroll.ViewChanged += (_, _) =>
        {
            if (isGone) return;
            var (from, to) = Window(0.2);
            if (from < drawn.From || to > drawn.To) Paint();
            Drawn?.Invoke();
        };
        editor.Attach(this);
    }

    private void Again(object? sender, object args)
    {
        if (!isGone && Find(box) is null) return;
        box.LayoutUpdated -= Again;
        Begin();
    }

    private static ScrollViewer? Find(DependencyObject at)
    {
        for (var one = 0; one < VisualTreeHelper.GetChildrenCount(at); one++)
        {
            var child = VisualTreeHelper.GetChild(at, one);
            if ((child as ScrollViewer ?? Find(child)) is { } found) return found;
        }
        return null;
    }

    /// <summary>撤走。编辑器还开着，新的一张已经在用它了，旧的这张不许再碰。</summary>
    public void Leave()
    {
        isGone = true;
        ClearFlash();
    }

    /// <summary>光标在不在这张纸上。窗口切到后面去的时候也算。</summary>
    public bool IsWriting => box.XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), box);

    /// <summary>锁上、打开了。选字、复制照常。</summary>
    public void Lock()
    {
        if (box.IsReadOnly == (isOdd || editor.IsLocked)) return;
        box.IsReadOnly = !box.IsReadOnly;
        // 方框点得动点不动也要换。还没摆上去的，摆的时候自然是对的。
        if (scroll is not null) Later();
    }

    /// <summary>字是程序自己换的，半路上听见的不算人打的：<c>\r</c> 在屏幕上是空格，会当成打了一个空格。</summary>
    private bool isOwn;

    /// <summary>锁着的文本框程序自己也改不了，改的时候先松开。</summary>
    private void Loosen(Action act)
    {
        var (was, before) = (box.IsReadOnly, isOwn);
        isOwn = true;
        if (was) box.IsReadOnly = false;
        try
        {
            act();
        }
        finally
        {
            if (was) box.IsReadOnly = true;
            isOwn = before;
        }
    }

    /// <summary>光标放进来。还没摆上去的时候，摆好了再放。</summary>
    public void Write()
    {
        if (box.IsLoaded) box.Focus(FocusState.Programmatic);
        else box.Loaded += Now;

        void Now(object sender, RoutedEventArgs args)
        {
            box.Loaded -= Now;
            if (!Menus.IsAsking) box.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>光标在哪里，从这一栏的左上角算起。</summary>
    public Windows.Foundation.Point Caret(out double height)
    {
        height = editor.Page.LineHeight;
        var at = Selection.Start;
        return new Windows.Foundation.Point(places.Box(at).Left, places.Baseline(at) - editor.Page.Size - (scroll?.VerticalOffset ?? 0));
    }

    /// <summary>这一段在屏幕上从多高到多高。</summary>
    public (double Left, double Top, double Bottom) Spot(Text.Span range)
    {
        if (scroll is null) return (0, 0, 0);
        var (most, over) = (editor.Draft.Length, scroll.VerticalOffset);
        var (from, to) = (Math.Min(range.Start, most), Math.Min(Math.Max(range.Start, range.End - 1), most));
        return (places.Box(from).Left, places.Baseline(from) - editor.Page.Size * 1.2 - over, places.Baseline(to) + editor.Page.Size * 0.5 - over);
    }

    /// <summary>鼠标、笔最后落在哪里，右键菜单照这里来。</summary>
    public Windows.Foundation.Point LastPoint { get; private set; }

    /// <summary>选着的字。</summary>
    public string Chosen => editor.Draft.Text[Selection.Start..Selection.End];

    /// <summary>光标、鼠标那里的链接。</summary>
    public Goal? GoalAt(Windows.Foundation.Point point) => art.GoalAt(new Windows.Foundation.Point(point.X, point.Y + (scroll?.VerticalOffset ?? 0)));

    /// <summary>视口坐标落在哪一行，以及它在视口里的上下位置。</summary>
    public (int RowIndex, double Top, double Bottom)? HitRowAt(Windows.Foundation.Point viewPoint)
    {
        if (scroll is null || editor.Sheet.Rows.Count == 0) return null;
        var docY = viewPoint.Y + scroll.VerticalOffset;
        var idx = art.First(docY);
        var (top, bottom) = art.Bounds(idx);
        return (idx, top - scroll.VerticalOffset, bottom - scroll.VerticalOffset);
    }

    public (int RowIndex, double Top, double Bottom) RowBounds(int rowIndex)
    {
        var overY = scroll?.VerticalOffset ?? 0;
        var (top, bottom) = art.Bounds(rowIndex);
        return (rowIndex, top - overY, bottom - overY);
    }

    /// <summary>视口坐标落在一张独立图片上时返回该图片与所在行起点。</summary>
    public (Picture Picture, int RowStart)? PictureAt(Windows.Foundation.Point viewPoint)
    {
        if (HitRowAt(viewPoint) is not var (idx, _, _)) return null;
        var row = editor.Sheet.Rows[idx];
        return row.Look.Picture is { Height: > 0 } pic ? (pic, row.Start) : null;
    }

    /// <summary>东西拖到这里放下，光标先过来。</summary>
    public void Aim(DragEventArgs drop)
    {
        if (isGone || editor.IsLocked) return;
        var at = Math.Clamp(box.Document.GetRangeFromPoint(drop.GetPosition(box), PointOptions.ClientCoordinates).StartPosition, 0, editor.Draft.Length);
        box.Document.Selection.SetRange(at, at);
        editor.SelectionChanged(this);
    }

    // 编辑器要的

    public Span Selection
    {
        get
        {
            var (chosen, most) = (box.Document.Selection, editor.Draft.Text.Length);
            var (from, to) = (Math.Clamp(chosen.StartPosition, 0, most), Math.Clamp(chosen.EndPosition, 0, most));
            return new Span(Math.Min(from, to), Math.Max(from, to));
        }
    }

    public void Renew(string text, Sheet sheet, PageStyle page, Span select)
    {
        (dresser.Margin, dresser.Top, dresser.Bottom) = (page.Margin, Lead(page), Tail);
        var isSame = shown.Length > 0 && Plain(text) == shown;
        // 只是换了宽窄，看着的那一行还在原来的地方。
        var keep = isSame && drawn != default ? art.First(scroll!.VerticalOffset) : 0;
        double? steady = isSame && drawn != default && editor.IsWriting && places.Baseline(Selection.Start) - scroll!.VerticalOffset is var at && at > 0 && at < scroll.ViewportHeight ? at : null;
        Loosen(() =>
        {
            if (!isSame)
            {
                box.Document.SetText(TextSetOptions.None, Plain(text));
                shown = Read();
                isOdd = shown.Length != text.Length;
            }
            dresser.Dress(sheet, Enumerable.Range(0, sheet.Rows.Count).ToList());
        });
        if (!isSame) box.Document.Selection.SetRange(select.Start, select.End);
        Lock();
        Later();
        // 正在写的时候，光标那一行停在原来那么高，别的都绕着它重排。
        if (isSame && kept is { } goal) After(() => Go(goal));
        else if (isSame && editor.Focus is not null) Center(select.Start);
        else if (isSame && steady is { } high) After(() => scroll!.ChangeView(null, Math.Max(0, places.Baseline(Selection.Start) - high), null, true));
        else if (isSame && keep > 0) After(() => scroll!.ChangeView(null, art.Top(sheet.Rows[Math.Min(keep, sheet.Rows.Count - 1)]), null, true));
    }

    /// <summary>末一行下面空多少。专注的时候末一行也要能摆到那么高。</summary>
    private double Tail => editor.IsSlip ? 0 : Math.Max(96, ActualHeight * (editor.IsDim ? 1 - Editor.Steady : 0.45));

    /// <summary>纸顶上空多少。大标题是一条色带的，一直顶到上面。</summary>
    private double Lead(PageStyle page) => editor.IsSlip ? 0 : editor.Sheet.Rows[0].Look.IsBand ? 26 : page.IsCompact ? 14 : 30;

    public void Rewrite(IReadOnlyList<TextEdit> edits, Span select)
    {
        Loosen(() =>
        {
            foreach (var edit in edits) box.Document.GetRange(edit.Range.Start, edit.Range.End).SetText(TextSetOptions.None, Plain(edit.Text));
        });
        if (edits.Count > 0) shown = Read();
        if (edits.Count > 0 || select != Selection) box.Document.Selection.SetRange(select.Start, select.End);
    }

    public void Dress(IReadOnlyCollection<int> rows)
    {
        // 头一行变成了色带，或者不再是了，上面空的不一样。
        dresser.Top = Lead(editor.Page);
        Loosen(() => dresser.Dress(editor.Sheet, rows));
        Later();
    }

    /// <summary>最上面整行露着的那一行，头一个字在原文哪里。在顶上就是零。</summary>
    public int Top
    {
        get
        {
            if (scroll is not { VerticalOffset: > 1 } || editor.Sheet.Rows.Count == 0) return 0;
            var (from, rows) = (scroll.VerticalOffset - 1, editor.Sheet.Rows);
            var at = art.First(from);
            if (art.Top(rows[at]) >= from) return rows[at].Start;
            // 一段折成好几行，上面几行滚出去了：找这一段里头一行还露着的。
            var (low, high) = (rows[at].Start, rows[at].End);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (LineTop(middle, rows[at]) >= from) high = middle;
                else low = middle + 1;
            }
            // 滚过去半截的大图、末一行，后面的离得远，还是停在它自己这里。
            return low < rows[at].End ? low : at + 1 < rows.Count && art.Top(rows[at + 1]) - from < editor.Page.LineHeight * 2 ? rows[at + 1].Start : rows[at].Start;
        }
    }

    private double LineTop(int at, Sheet.Row row) => places.Baseline(at) - row.Look.Baseline;

    /// <summary>说好了停在哪里。人还没动过之前，宽窄变了、重新排了，还回这里。</summary>
    private int? kept;

    public bool IsPut => kept is not null;

    public void Turn(int top)
    {
        kept = top;
        After(() => Go(top));
    }

    private void Go(int top)
    {
        var row = editor.Sheet.Rows[editor.Sheet.At(Math.Min(top, editor.Draft.Text.Length))];
        var to = top <= 0 ? 0 : top <= row.Start ? art.Top(row) : LineTop(top, row);
        scroll!.ChangeView(null, Math.Max(0, to), null, true);
    }

    public void Show(Span range) => After(() =>
    {
        kept = null;
        if (scroll is null || range.End > editor.Draft.Text.Length) return;
        var (top, bottom) = (places.Baseline(range.Start) - editor.Page.LineHeight, places.Baseline(range.End) + editor.Page.LineHeight);
        var (from, to) = (scroll.VerticalOffset, scroll.VerticalOffset + scroll.ViewportHeight);
        if (top < from || bottom > to) Motion.ChangeView(scroll, null, Math.Max(0, top - scroll.ViewportHeight * 0.25));
    });

    public void Jump(Span range, bool isSection, Action? landed = null)
    {
        StopJump();
        kept = isSection ? range.Start : null;
        After(() =>
        {
            if (scroll is null || range.End > editor.Draft.Text.Length) return;
            double goal;
            if (isSection)
            {
                var row = editor.Sheet.Rows[editor.Sheet.At(Math.Min(range.Start, editor.Draft.Text.Length))];
                goal = range.Start <= 0 ? 0 : range.Start <= row.Start ? art.Top(row) : LineTop(range.Start, row);
            }
            else
            {
                var (top, bottom) = (places.Baseline(range.Start) - editor.Page.LineHeight, places.Baseline(range.End) + editor.Page.LineHeight);
                var (from, to) = (scroll.VerticalOffset, scroll.VerticalOffset + scroll.ViewportHeight);
                goal = top < from || bottom > to ? Math.Max(0, top - scroll.ViewportHeight * 0.25) : scroll.VerticalOffset;
            }
            goal = Math.Clamp(goal, 0, Math.Max(0, scroll.ScrollableHeight));
            cancelJump = Motion.SmoothScroll(
                scroll.VerticalOffset,
                goal,
                scroll.ViewportHeight,
                y => scroll.ChangeView(null, Math.Max(0, y), null, true),
                () =>
                {
                    cancelJump = null;
                    landed?.Invoke();
                });
        });
    }

    public void Center(int place) => After(() =>
    {
        if (place > editor.Draft.Text.Length) return;
        kept = null;
        var to = Math.Max(0, places.Baseline(place) - editor.Page.LineHeight / 2 - scroll!.ViewportHeight * Editor.Steady);
        if (Math.Abs(to - scroll.VerticalOffset) > 1) Motion.ChangeView(scroll, null, to);
    });

    public void Dim(Span? focus)
    {
        if (dresser.Bottom != Tail && editor.Sheet.Rows.Count > 0)
        {
            dresser.Bottom = Tail;
            Loosen(() => dresser.Dress(editor.Sheet, [editor.Sheet.Rows.Count - 1]));
        }
        Later();
    }

    /// <summary>别的几段上面蒙一层纸的颜色。字本身不动，打字不会慢，图、代码块也一起淡。</summary>
    private void Veil()
    {
        if (editor.Focus is not { } focus) return;
        var rows = editor.Sheet.Rows;
        var (first, last) = (rows[editor.Sheet.At(focus.Start)], rows[editor.Sheet.At(Math.Max(focus.Start, focus.End - 1))]);
        art.Veil(first, last);
    }

    // 文本框里的字

    /// <summary>文本框一段一个回车，别的分行、分页的符号它会自己另起一段，先换成一样长的空格。</summary>
    private static string Plain(string text) => string.Create(text.Length, text, (to, from) =>
    {
        for (var at = 0; at < from.Length; at++) to[at] = from[at] switch { '\n' => '\r', '\v' or '\f' or '\0' or '\x07' or '\uFFFC' or '\u2028' or '\u2029' or '\r' => ' ', var one => one };
    });

    private string Read()
    {
        box.Document.GetText(TextGetOptions.None, out var text);
        // 篇末那个换行符是文本框自己的。
        var whole = box.Document.GetRange(0, int.MaxValue / 2).EndPosition;
        return text.Length == whole && text.EndsWith('\r') ? text[..^1] : text;
    }

    private void Hear()
    {
        if (isGone) return;
        var (now, old, text) = (Read(), shown, editor.Draft.Text);
        if (now == old) return;
        ClearFlash();
        (shown, kept) = (now, null);
        if (old.Length != text.Length) return;
        var head = old.AsSpan().CommonPrefixLength(now);
        // 行尾的空格和画成空格的 \r 一个样，删掉的是哪一个看光标。
        if (now.Length < old.Length) head = Math.Min(head, Selection.Start);
        var (tail, most) = (0, Math.Min(old.Length, now.Length) - head);
        while (tail < most && old[^(tail + 1)] == now[^(tail + 1)]) tail++;
        var fresh = now[head..^tail].Replace('\r', '\n').Replace('\v', '\n');
        editor.Heard(string.Concat(text.AsSpan(0, head), fresh, text.AsSpan(text.Length - tail)), this);
        Later();
    }

    // 画

    /// <summary>这会儿看得见的一段，上下各多 <paramref name="spare"/> 屏。</summary>
    private (double From, double To) Window(double spare)
    {
        if (editor.IsSlip) return (seen.From - 200, seen.To + 200);
        var (top, high) = (scroll?.VerticalOffset ?? 0, Math.Max(200, ActualHeight));
        return (top - high * spare, top + high * (1 + spare));
    }

    private void Later()
    {
        if (isDue) return;
        isDue = true;
        After(() =>
        {
            isDue = false;
            Paint();
            Drawn?.Invoke();
        });
    }

    /// <summary>等文本框把字排好。</summary>
    private void After(Action act) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
    {
        if (isGone || scroll is null || editor.Sheet.Rows.Count == 0) return;
        box.UpdateLayout();
        act();
    });

    private void Paint()
    {
        places.Settle(dresser.Top);
        var (from, to) = Window(0.8);
        drawn = art.Paint(from, to);
        Veil();
        Light(from, to);
        if (!editor.IsSlip || Math.Ceiling(art.Bottom) is not (> 0 and var high) || Math.Abs(high - Height) < 1) return;
        Height = high;
        Grown?.Invoke();
    }

    // 条子

    private (double From, double To) seen = (0, 1200);

    /// <summary>变高、变矮了。</summary>
    public event Action? Grown;

    /// <summary>外面滚到了哪里：从这张条子的顶上算起，露着的是哪一段。</summary>
    public void See(double from, double to)
    {
        seen = (from, to);
        if (scroll is not null && (from < drawn.From || to > drawn.To)) Paint();
    }

    // 从别处跳过来的，亮一下

    private Span? lamp;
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
        lamp = null;
        var cancel = cancelFlash;
        cancelFlash = null;
        cancel?.Invoke();
        glow.Children.Clear();
    }

    public void Flash(Span range)
    {
        cancelFlash?.Invoke();
        cancelFlash = null;
        lamp = range;
        After(() =>
        {
            if (lamp != range || range.End > editor.Draft.Text.Length) return;
            glow.Children.Clear();
            var lineIndex = editor.Draft.Lines.LineAt(Math.Clamp(range.Start, 0, editor.Draft.Text.Length));
            var lineRange = editor.Draft.Lines.Range(lineIndex);
            var trimmedEnd = lineRange.Start + editor.Draft.Words(lineRange).TrimEnd('\r', '\n').Length;
            var isWholeLine = range.Start <= lineRange.Start && range.End >= trimmedEnd && trimmedEnd > lineRange.Start;
            if (isWholeLine)
            {
                var row = editor.Sheet.Rows[editor.Sheet.At(Math.Min(range.Start, editor.Draft.Text.Length))];
                var topY = art.Top(row) + row.Look.SpaceAbove;
                var lastY = row.Length > 1 ? places.Baseline(row.End - 1) : places.Baseline(row.Start);
                var bottomY = lastY + row.Look.Height - row.Look.Baseline;
                var leftX = editor.Page.Margin + row.Look.Edge - 4;
                var width = Math.Max(24, editor.Page.Width - row.Look.Edge + 8);
                Boxes.Glow(glow, leftX, topY, width, Math.Max(editor.Page.Size * 1.4, bottomY - topY));
            }
            else
            {
                // 一行一行来，空行、行尾的换行符不亮。
                for (var (at, text) = (range.Start, editor.Draft.Text); at < range.End && glow.Children.Count < 60;)
                {
                    var stop = text.IndexOf('\n', at, range.End - at) is >= 0 and var found ? found : range.End;
                    if (!text.AsSpan(at, stop - at).IsWhiteSpace())
                    {
                        foreach (var (left, right, baseline) in places.Pieces(new Text.Span(at, stop)))
                        {
                            Boxes.Glow(glow, left - 3, baseline - editor.Page.Size * 1.12, right - left + 6, editor.Page.Size * 1.5);
                        }
                    }
                    at = stop + 1;
                }
            }
            cancelFlash = Boxes.Flash(glow, () =>
            {
                if (lamp != range) return;
                lamp = null;
                cancelFlash = null;
                glow.Children.Clear();
            });
        });
    }

    // 找到的几处

    private IReadOnlyList<Span> marks = [];
    private int? markAt;

    public void Mark(IReadOnlyList<Span> ranges, int? now)
    {
        (marks, markAt) = (ranges, now);
        if (scroll is not null) Later();
    }

    /// <summary>找到的垫着荧光，停着的那一处深一点。只画看得见的一段。</summary>
    private void Light(double from, double to)
    {
        if (marks.Count > 0)
        {
            var rows = editor.Sheet.Rows;
            var (first, last) = (rows[art.First(from)].Start, rows[Math.Min(rows.Count - 1, art.First(to))].End);
            var (size, calm, now) = (editor.Page.Size, Worn.Brush(Worn.Look[Use.Mark].Faded(0.7)), Worn.Brush(Use.Mark));
            for (var at = 0; at < marks.Count; at++)
            {
                if (marks[at].End < first) continue;
                if (marks[at].Start > last) break;
                foreach (var (left, right, baseline) in places.Pieces(marks[at]))
                {
                    lights.Put(left - 1, baseline - size * 1.08, right - left + 2, size * 1.42, at == markAt ? now : calm, 3);
                    if (at == markAt) lights.Put(left - 1, baseline + size * 0.3, right - left + 2, 2, Worn.Brush(Use.Accent));
                }
            }
        }
        lights.Done();
    }

    // 和源码那一面对齐

    private double Most => scroll?.ScrollableHeight ?? 0;

    /// <summary>停在哪一行、过去了几成。</summary>
    public Perch Perch => scroll is null || editor.Sheet.Rows.Count == 0 ? default : Perch.Of(scroll.VerticalOffset, Most, y =>
    {
        var row = editor.Sheet.Rows[art.First(y)];
        var (top, high) = Spot(row);
        return (row.Start, top, high);
    });

    public void Align(Perch perch)
    {
        if (scroll is null || editor.Sheet.Rows.Count == 0) return;
        var to = perch.Offset(Most, place => Spot(editor.Sheet.Rows[editor.Sheet.At(Math.Min(place, editor.Draft.Length))]));
        if (Math.Abs(to - scroll.VerticalOffset) > 0.5) scroll.ChangeView(null, to, null, true);
    }

    /// <summary>这一行的顶在多远，到下一行有多高。</summary>
    private (double Top, double High) Spot(Sheet.Row row)
    {
        var (rows, top) = (editor.Sheet.Rows, art.Top(row));
        var next = editor.Sheet.At(Math.Min(row.End, editor.Draft.Length));
        return (top, Math.Max(1, next < rows.Count && rows[next].Start > row.Start ? art.Top(rows[next]) - top : row.Look.Height));
    }

    // 打字

    private void Listen()
    {
        box.TextChanging += (_, args) =>
        {
            if (args.IsContentChanging && !isOwn) Hear();
        };
        box.TextCompositionStarted += (_, _) =>
        {
            if (!isGone) editor.IsComposing = true;
        };
        box.TextCompositionEnded += (_, _) =>
        {
            if (isGone) return;
            editor.IsComposing = false;
            Hear();
            editor.SelectionChanged(this);
        };
        box.SelectionChanged += (_, _) =>
        {
            // 按着鼠标选字的时候，不许一边选一边露出记号，字会跑。
            if (isPressed) isStale = true;
            else editor.SelectionChanged(this);
            Moved?.Invoke();
        };
        box.GotFocus += (_, _) =>
        {
            Focused?.Invoke(true);
            editor.Write(true, this);
        };
        box.LostFocus += (_, _) =>
        {
            editor.Write(false, this);
            Focused?.Invoke(false);
        };
        box.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
        {
            kept = null;
            ClearFlash();
            if (!args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) return;
            args.Handled = true;
            Zoomed(Math.Sign(args.GetCurrentPoint(this).Properties.MouseWheelDelta));
        }), true);
        box.PreviewKeyDown += (_, args) => args.Handled = !isGone && Key(args.Key);
        box.CharacterReceived += (_, args) =>
        {
            if (isGone || editor.IsComposing || editor.IsLocked || char.IsControl(args.Character)) return;
            var ch = args.Character.ToString();
            if ("([{\"''`$（《「『【〈）]｝》」』】〉“”‘’*_=~".Contains(args.Character) && editor.TypePairedChar(ch))
            {
                args.Handled = true;
            }
        };
        box.Paste += (_, args) =>
        {
            args.Handled = true;
            Paste();
        };
        box.CopyingToClipboard += (_, args) =>
        {
            args.Handled = true;
            Copy();
        };
        box.CuttingToClipboard += (_, args) =>
        {
            args.Handled = true;
            Cut();
        };
        box.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) => Down(args)), true);
        foreach (var gone in (RoutedEvent[])[PointerReleasedEvent, PointerCaptureLostEvent, PointerCanceledEvent]) box.AddHandler(gone, new PointerEventHandler((_, _) => Up()), true);
    }

    private static bool IsHeld(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>这一下按键输入法已经拿走了。</summary>
    private const VirtualKey Taken = (VirtualKey)0xE5;

    private bool Key(VirtualKey key)
    {
        // 正打着拼音，回车、退格、上下都是输入法的。
        if (editor.IsComposing || key == Taken) return false;
        kept = null;
        ClearFlash();
        var with = (IsHeld(VirtualKey.Control) ? VirtualKeyModifiers.Control : 0) | (IsHeld(VirtualKey.Shift) ? VirtualKeyModifiers.Shift : 0) | (IsHeld(VirtualKey.Menu) ? VirtualKeyModifiers.Menu : 0);
        if (with == 0 && Peek(key)) return true;
        switch (key)
        {
            case VirtualKey.Enter when with == VirtualKeyModifiers.Shift:
                // 文本框会在这里放一个不成段的换行，原文里没有这种东西。
                editor.Insert("\n");
                return true;
            case VirtualKey.Enter when with == 0:
                return editor.Press(TextKey.Enter);
            case VirtualKey.Back when with == 0:
                return editor.BackspacePaired() || editor.Press(TextKey.Backspace);
            case VirtualKey.Tab when with is 0 or VirtualKeyModifiers.Shift && !editor.IsLocked:
                if (editor.StepTableCell(backwards: with == VirtualKeyModifiers.Shift)) return true;
                if (!editor.Press(with == 0 ? TextKey.Tab : TextKey.BackTab) && with == 0) editor.Insert("\t");
                return true;
            case VirtualKey.C when with == VirtualKeyModifiers.Control:
                Copy();
                return true;
            case VirtualKey.X when with == VirtualKeyModifiers.Control:
                Cut();
                return true;
            case VirtualKey.V when with == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift):
                PastePlain();
                return true;
            case VirtualKey.V when with.HasFlag(VirtualKeyModifiers.Control) && !with.HasFlag(VirtualKeyModifiers.Menu):
                Paste();
                return true;
            default:
                return false;
        }
    }

    // 剪贴板：本应用内拷的原样贴回；表格网格按格展开；带 HTML 的转成 Markdown；Ctrl+Shift+V 只贴纯文字

    public void Copy()
    {
        if (Chosen is not { Length: > 0 } words) return;
        Copier.PutIntraApp(Give(words));
    }

    public void Cut()
    {
        if (Selection.IsEmpty || editor.IsLocked) return;
        Copy();
        editor.Insert("");
    }

    public void PastePlain() => _ = editor.Model.Attempt(async () =>
    {
        if (editor.IsLocked || isGone) return;
        var found = Clipboard.GetContent();
        if (found is not null && found.Contains(StandardDataFormats.Text))
        {
            editor.Insert(await found.GetTextAsync());
        }
    });

    public void Paste() => _ = editor.Model.Attempt(async () =>
    {
        if (editor.IsLocked || isGone) return;
        var found = Clipboard.GetContent();
        if (found is null) return;
        if (found.Contains(Editor.IntraAppRawFormat) && await found.GetDataAsync(Editor.IntraAppRawFormat) is string rawMd && rawMd.Length > 0)
        {
            editor.Insert(rawMd);
            return;
        }
        if (await Take(found)) return;
        string? plain = found.Contains(StandardDataFormats.Text) ? await found.GetTextAsync() : null;
        if (plain is not null && editor.TryPasteTableGrid(plain)) return;
        if (editor.Card.IsDoc && found.Contains(StandardDataFormats.Html))
        {
            var cfHtml = await found.GetHtmlFormatAsync();
            var fragment = Copier.ExtractHtmlFragment(cfHtml);
            var converted = HtmlPaste.ToMarkdown(fragment);
            if (converted.Length > 0)
            {
                editor.Insert(converted);
                return;
            }
        }
        if (plain is not null) editor.Insert(plain);
    });

    public void ChooseAll() => box.Document.Selection.SetRange(0, editor.Draft.Text.Length);

    // 点

    private void Down(PointerRoutedEventArgs args)
    {
        (isPressed, LastPoint, kept) = (true, args.GetCurrentPoint(this).Position, null);
        ClearFlash();
        if (!editor.IsSlip && args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) && GoalAt(LastPoint) is { } goal) After(() => Follow(goal));
    }

    private void Up()
    {
        if (!isPressed) return;
        isPressed = false;
        // 条子不是用来写的，点一下就是要去那里；拖着选字的不算。
        if (editor.IsSlip && Selection.IsEmpty && GoalAt(LastPoint) is { } goal) After(() => Follow(goal));
        if (!isStale) return;
        isStale = false;
        editor.SelectionChanged(this);
    }
}
