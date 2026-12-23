using Markio.Design;
using Markio.Text;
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

    private readonly Editor editor;
    private readonly RichEditBox box;
    private readonly Canvas under = new() { IsHitTestVisible = false }, over = new();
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

    /// <summary>粘贴了别的东西，不是字。返回假就是不认识。</summary>
    public Func<DataPackageView, Task<bool>> Take { get; init; } = _ => Task.FromResult(false);

    /// <summary>先问一声的按键，返回真就是有人接了。</summary>
    public Func<VirtualKey, bool> Peek { get; init; } = _ => false;

    /// <summary>滚动过、重画过。</summary>
    public event Action? Drawn;

    public PageView(Editor editor)
    {
        this.editor = editor;
        box = new Platform.Box
        {
            Template = (ControlTemplate)XamlReader.Load(Bare), Background = Worn.Brush(Tone.White.Faded(0)), BorderThickness = default, Padding = default, MinWidth = 0, MinHeight = 0, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false, DisabledFormattingAccelerators = DisabledFormattingAccelerators.All, SelectionFlyout = null, ContextFlyout = null,
            IsTextScaleFactorEnabled = false, SelectionHighlightColor = Worn.Brush(Use.Sel), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, UseSystemFocusVisuals = false,
            FontFamily = Worn.Family(Voice.Text), Foreground = Worn.Brush(Use.Ink), Language = "zh-CN",
        }.Named(editor.Card.Name);
        dresser = new Dresser(box.Document);
        places = new Places(box.Document, () => editor.Sheet);
        art = new LineArt(editor, under, over, places) { Check = editor.Check, OpenInk = target => OpenInk(target) };
        foreach (var layer in (UIElement[])[under, box, over]) Children.Add(layer);
        SizeChanged += (_, args) => Clip = new RectangleGeometry { Rect = new(default, args.NewSize) };
        box.Loaded += (_, _) => Begin();
        Listen();
    }

    private void Begin()
    {
        if (scroll is not null || isGone) return;
        // 撤销由编辑器记：它连着按键一起记，一步是一步。
        box.Document.UndoLimit = 0;
        scroll = Find(box) ?? throw new InvalidOperationException("文本框里没有能滚的地方");
        Platform.Track(scroll, under, over);
        scroll.ViewChanged += (_, _) =>
        {
            if (isGone) return;
            var (from, to) = Window(0.2);
            if (from < drawn.From || to > drawn.To) Paint();
            Drawn?.Invoke();
        };
        editor.Attach(this);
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
    public void Leave() => isGone = true;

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

    /// <summary>锁着的文本框程序自己也改不了，改的时候先松开。</summary>
    private void Loosen(Action act)
    {
        var was = box.IsReadOnly;
        if (was) box.IsReadOnly = false;
        try
        {
            act();
        }
        finally
        {
            if (was) box.IsReadOnly = true;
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
            box.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>光标在哪里，从这一栏的左上角算起。</summary>
    public Windows.Foundation.Point Caret(out double height)
    {
        height = editor.Page.LineHeight;
        var at = Selection.Start;
        return new Windows.Foundation.Point(places.Box(at).Left, places.Baseline(at) - editor.Page.Size - (scroll?.VerticalOffset ?? 0));
    }

    /// <summary>鼠标、笔最后落在哪里，右键菜单照这里来。</summary>
    public Windows.Foundation.Point LastPoint { get; private set; }

    /// <summary>选着的字。</summary>
    public string Chosen => editor.Draft.Text[Selection.Start..Selection.End];

    /// <summary>光标、鼠标那里的链接。</summary>
    public Goal? GoalAt(Windows.Foundation.Point point) => art.GoalAt(new Windows.Foundation.Point(point.X, point.Y + (scroll?.VerticalOffset ?? 0)));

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
        (dresser.Margin, dresser.Top, dresser.Bottom) = (page.Margin, Lead(page), Math.Max(96, ActualHeight * 0.45));
        var isSame = shown.Length > 0 && Plain(text) == shown;
        // 只是换了宽窄，看着的那一行还在原来的地方。
        var keep = isSame && drawn != default ? art.First(scroll!.VerticalOffset) : 0;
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
        if (isSame && keep > 0) After(() => scroll!.ChangeView(null, art.Top(sheet.Rows[Math.Min(keep, sheet.Rows.Count - 1)]), null, true));
    }

    /// <summary>纸顶上空多少。大标题是一条色带的，一直顶到上面。</summary>
    private double Lead(PageStyle page) => editor.Sheet.Rows[0].Look.IsBand ? 26 : page.IsCompact ? 14 : 30;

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

    public void Turn(int top) => After(() =>
    {
        var row = editor.Sheet.Rows[editor.Sheet.At(Math.Min(top, editor.Draft.Text.Length))];
        var to = top <= 0 ? 0 : top <= row.Start ? art.Top(row) : LineTop(top, row);
        scroll!.ChangeView(null, Math.Max(0, to), null, true);
    });

    public void Show(Span range) => After(() =>
    {
        if (scroll is null || range.End > editor.Draft.Text.Length) return;
        var (top, bottom) = (places.Baseline(range.Start) - editor.Page.LineHeight, places.Baseline(range.End) + editor.Page.LineHeight);
        var (from, to) = (scroll.VerticalOffset, scroll.VerticalOffset + scroll.ViewportHeight);
        if (top < from || bottom > to) scroll.ChangeView(null, Math.Max(0, top - scroll.ViewportHeight * 0.25), null, false);
    });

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
        shown = now;
        if (old.Length != text.Length) return;
        var head = old.AsSpan().CommonPrefixLength(now);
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
    }

    /// <summary>顶上是不是一条色带，看着的时候上面的栏跟着换颜色。</summary>
    public bool IsOnBand => editor.Sheet.Rows is [var first, ..] && first.Look.IsBand && (scroll?.VerticalOffset ?? 0) < 24;

    // 打字

    private void Listen()
    {
        box.TextChanging += (_, args) =>
        {
            if (args.IsContentChanging) Hear();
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
        };
        box.GotFocus += (_, _) => editor.Write(true, this);
        box.LostFocus += (_, _) => editor.Write(false, this);
        box.PreviewKeyDown += (_, args) => args.Handled = !isGone && Key(args.Key);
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
                return editor.Press(TextKey.Backspace);
            case VirtualKey.Tab when with is 0 or VirtualKeyModifiers.Shift && !editor.IsLocked:
                if (!editor.Press(with == 0 ? TextKey.Tab : TextKey.BackTab) && with == 0) editor.Insert("\t");
                return true;
            case VirtualKey.Z when with == VirtualKeyModifiers.Control:
                editor.Undo();
                return true;
            case VirtualKey.Y when with == VirtualKeyModifiers.Control:
            case VirtualKey.Z when with == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift):
                editor.RedoStep();
                return true;
            case VirtualKey.C when with == VirtualKeyModifiers.Control:
                Copy();
                return true;
            case VirtualKey.X when with == VirtualKeyModifiers.Control:
                Cut();
                return true;
            case VirtualKey.V when with.HasFlag(VirtualKeyModifiers.Control) && !with.HasFlag(VirtualKeyModifiers.Menu):
                Paste();
                return true;
        }
        if (FormatItem.Of(key, with) is not { } item) return false;
        editor.Press(item.Does);
        return true;
    }

    // 剪贴板：给出去、拿进来的都是原文，字体颜色不要

    public void Copy()
    {
        if (Chosen is not { Length: > 0 } words) return;
        var parcel = new DataPackage();
        parcel.SetText(words.Replace("\n", "\r\n"));
        Clipboard.SetContent(parcel);
    }

    public void Cut()
    {
        if (Selection.IsEmpty || editor.IsLocked) return;
        Copy();
        editor.Insert("");
    }

    public void Paste() => _ = editor.Model.Attempt(async () =>
    {
        if (editor.IsLocked || isGone) return;
        var found = Clipboard.GetContent();
        if (found is null || await Take(found)) return;
        if (found.Contains(StandardDataFormats.Text)) editor.Insert(await found.GetTextAsync());
    });

    public void ChooseAll() => box.Document.Selection.SetRange(0, editor.Draft.Text.Length);

    // 点

    private void Down(PointerRoutedEventArgs args)
    {
        (isPressed, LastPoint) = (true, args.GetCurrentPoint(this).Position);
        if (args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) && GoalAt(LastPoint) is { } goal) After(() => Follow(goal));
    }

    private void Up()
    {
        if (!isPressed) return;
        isPressed = false;
        if (!isStale) return;
        isStale = false;
        editor.SelectionChanged(this);
    }
}
