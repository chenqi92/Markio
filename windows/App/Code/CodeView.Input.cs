using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Span = Markio.Text.Span;

namespace Markio.Ui.Code;

/// <summary>键盘、输入法、鼠标、剪贴板。</summary>
internal sealed partial class CodeView
{
    private readonly CodeInput input;

    /// <summary>真正收字的系统输入框，跟着光标走，自己看不见。输入法的候选窗照它的位置摆。</summary>
    private readonly TextBox box = new Platform.Field
    {
        Template = LineField.Bare, Opacity = 0, IsHitTestVisible = false, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, AcceptsReturn = false, MinHeight = 0, MinWidth = 0, Padding = default, BorderThickness = default,
        UseSystemFocusVisuals = false, Language = "zh-CN", TextWrapping = TextWrapping.NoWrap, VerticalContentAlignment = VerticalAlignment.Center,
    };

    private readonly DispatcherTimer blink = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private bool isStepping;

    /// <summary>粘贴了别的东西，不是字。返回假就是不认识。</summary>
    public Func<DataPackageView, Task<bool>> Take { get; init; } = _ => Task.FromResult(false);

    /// <summary>右键里有什么。</summary>
    public Func<MenuFlyout?> Menu { get; init; } = () => null;

    /// <summary>按着 Ctrl 滚，字变大变小。</summary>
    public Action<int> Zoomed { get; init; } = _ => { };

    /// <summary>键盘到了这一面、走了。</summary>
    public event Action<bool>? Focused;

    public bool IsWriting => XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), box);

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

    /// <summary>选着的字，几个光标的一段一行。</summary>
    public string Chosen => string.Join('\n', editor.Carets.Ranges.Where(it => !it.IsEmpty).Select(editor.Draft.Words));

    private void Listen()
    {
        over.Children.Add(box);
        box.Named(editor.Card.Name);
        box.TextCompositionStarted += (_, _) => input.Begin();
        box.TextChanging += (_, _) => Hear();
        box.TextChanged += (_, _) => Hear();
        box.TextCompositionEnded += (_, _) =>
        {
            Hear();
            input.End();
            Settle();
        };
        box.GotFocus += (_, _) => Focus(true);
        box.LostFocus += (_, _) => Focus(false);
        box.PreviewKeyDown += (_, args) => args.Handled = !isGone && Key(args.Key);
        blink.Tick += (_, _) => sticksFloor.Opacity = sticksFloor.Opacity > 0 ? 0 : 1;
        sticksFloor.Opacity = 0;
        paper.PointerPressed += Down;
        paper.PointerMoved += Drag;
        paper.PointerReleased += (_, args) =>
        {
            Settled();
            paper.ReleasePointerCapture(args.Pointer);
        };
        paper.PointerCaptureLost += (_, _) => Settled();
        PointerWheelChanged += Wheel;
        // 手指拖着滚。鼠标、笔是选字，不归它管。
        paper.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY | ManipulationModes.TranslateInertia;
        paper.ManipulationDelta += (_, args) =>
        {
            if (args.PointerDeviceType != PointerDeviceType.Touch) return;
            Roll(top - args.Delta.Translation.Y);
            Slide(left - args.Delta.Translation.X);
        };
        gutter.PointerEntered += (_, _) => Over(true);
        gutter.PointerExited += (_, _) => Over(false);
        gutter.PointerPressed += Beside;
        gutter.PointerMoved += Sweep;
        gutter.PointerReleased += (_, args) => gutter.ReleasePointerCapture(args.Pointer);
        gutter.PointerCaptureLost += (_, _) => swept = null;
        Menus.Context(paper, () => Menu());
    }

    private void Focus(bool isIn)
    {
        sticksFloor.Opacity = isIn ? 1 : 0;
        if (isIn) blink.Start();
        else
        {
            blink.Stop();
            _ = editor.Save();
        }
        Focused?.Invoke(isIn);
    }

    // 收字

    private bool isClearing;

    private void Hear()
    {
        if (isGone || isClearing) return;
        ClearFlash();
        input.Heard(box.Text);
        if (!editor.IsComposing) Settle();
        else Later();
    }

    /// <summary>这一阵打完了，框清空。等事件都走完再清，不在输入法说话的半路上动它的字。</summary>
    private void Settle() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (isGone || !input.Settle(box.Text)) return;
        isClearing = true;
        box.Text = "";
        isClearing = false;
        Seat();
        Later();
    });

    /// <summary>光标刚动过，从亮着开始数。</summary>
    private void Seat()
    {
        if (!IsWriting) return;
        sticksFloor.Opacity = 1;
        blink.Stop();
        blink.Start();
    }

    private string told = "";

    /// <summary>输入框放到光标那里。几个光标时没打完的字就显示在这个框里。</summary>
    private void Place()
    {
        var carets = editor.Carets;
        var head = input.Composing?.Start ?? carets.All[carets.Main].Head;
        var row = layout.At(head);
        var (x, y) = (Lead + layout.X(layout.Row(row), head) - left, row * High - top);
        (box.FontFamily, box.FontSize, box.Height, box.Width) = (style.Face, style.Size, High, Math.Max(120, Wide - Math.Max(0, x) - 4));
        Canvas.SetLeft(box, Math.Clamp(x, 0, Math.Max(0, Wide - 20)));
        Canvas.SetTop(box, Math.Clamp(y, 0, Math.Max(0, Tall - High)));
        var isFloating = input.Floating is { Length: > 0 };
        (box.Opacity, box.Background, box.Foreground) = (isFloating ? 1 : 0, Worn.Brush(Use.Raised), Worn.Brush(Use.Ink));
        if (isFloating) box.Width = Math.Max(24, box.Text.Length * style.Size + 12);
        // 读屏看不到画出来的字，停在哪一行就把那一行说给它。
        var line = editor.Draft.Lines.LineAt(head);
        var words = $"第 {line + 1} 行：{(editor.IsSecret(line) ? Cloak.Mask : editor.Draft.Words(layout.Content(line) is var own && own.Length > 300 ? new Span(own.Start, own.Start + 300) : own))}";
        if (words == told) return;
        told = words;
        AutomationProperties.SetHelpText(box, words);
    }

    // 按键

    private static bool IsHeld(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>这一下按键输入法已经拿走了。</summary>
    private const VirtualKey Taken = (VirtualKey)0xE5;

    private bool Key(VirtualKey key)
    {
        if (editor.IsComposing || key == Taken) return false;
        ClearFlash();
        var (isCtrl, isShift, isAlt) = (IsHeld(VirtualKey.Control), IsHeld(VirtualKey.Shift), IsHeld(VirtualKey.Menu));
        if (isAlt) return false;
        CaretStep? step = key switch
        {
            VirtualKey.Left => isCtrl ? CaretStep.WordLeft : CaretStep.Left,
            VirtualKey.Right => isCtrl ? CaretStep.WordRight : CaretStep.Right,
            VirtualKey.Home => isCtrl ? CaretStep.Top : CaretStep.LineStart,
            VirtualKey.End => isCtrl ? CaretStep.Bottom : CaretStep.LineEnd,
            _ => null,
        };
        if (step is { } way) return editor.Act(isShift ? new CaretAction.Select(way) : new CaretAction.Move(way));
        switch (key)
        {
            case VirtualKey.Up or VirtualKey.Down when isCtrl: Roll(top + (key == VirtualKey.Up ? -High : High)); return true;
            case VirtualKey.Up: Step(-1, isShift); return true;
            case VirtualKey.Down: Step(1, isShift); return true;
            case VirtualKey.PageUp when !isCtrl: Step(-Screenful, isShift); return true;
            case VirtualKey.PageDown when !isCtrl: Step(Screenful, isShift); return true;
            case VirtualKey.Back: editor.Act(new CaretAction.Delete(isCtrl ? CaretStep.WordLeft : CaretStep.Left)); return true;
            case VirtualKey.Delete when isShift && !isCtrl: Cut(); return true;
            case VirtualKey.Delete: editor.Act(new CaretAction.Delete(isCtrl ? CaretStep.WordRight : CaretStep.Right)); return true;
            case VirtualKey.Insert when isCtrl: Copy(); return true;
            case VirtualKey.Insert when isShift: Paste(); return true;
            case VirtualKey.Enter: editor.Act(CaretAction.Enter); return true;
            case VirtualKey.Tab when !isCtrl: editor.Act(isShift ? CaretAction.BackTab : CaretAction.Tab); return true;
            case VirtualKey.Escape when editor.Carets.All.Count > 1 || !editor.Carets.Ranges[0].IsEmpty: editor.Act(CaretAction.Single); return true;
            case VirtualKey.A when isCtrl: editor.Act(CaretAction.Everything); return true;
            case VirtualKey.C when isCtrl: Copy(); return true;
            case VirtualKey.X when isCtrl && !isShift: Cut(); return true;
            case VirtualKey.V when isCtrl: Paste(); return true;
            default: return false;
        }
    }

    private int Screenful => Math.Max(1, (int)(Tall / High) - 2);

    /// <summary>上下走照屏幕上的行，不是照文字的行：折着的长行里，也是一截一截走。</summary>
    private void Step(int rows, bool isSelecting)
    {
        isStepping = true;
        editor.Hold(layout.Step(editor.Carets, rows, isSelecting));
        isStepping = false;
        Show(Span.At(editor.Carets.All[editor.Carets.Main].Head));
    }

    // 剪贴板

    public void Copy() => Copier.Put(Chosen);

    public void Cut()
    {
        if (editor.IsLocked || Chosen.Length == 0) return;
        Copy();
        editor.Act(new CaretAction.Delete(CaretStep.Left));
    }

    public void Paste() => _ = editor.Model.Attempt(async () =>
    {
        if (editor.IsLocked || isGone) return;
        var found = Clipboard.GetContent();
        if (found is null || await Take(found)) return;
        if (found.Contains(StandardDataFormats.Text)) editor.Act(new CaretAction.Paste(await found.GetTextAsync()));
    });

    // 鼠标

    private enum Sweeping { None, Words, Word, Line, Box }

    private Sweeping sweeping;
    private (int Place, int Line, int Column) from;

    /// <summary>按下去之前就有的几个光标，加一个的时候留着它们。</summary>
    private IReadOnlyList<Carets.Caret> kept = [];
    private (long At, Point Where, int Count) clicks;
    private DispatcherTimer? pull;
    private Point pointer;

    /// <summary>这一点在屏幕上第几行、离行首多远。</summary>
    private (CodeRow Row, double X) Spot(Point at) => (layout.Row((int)Math.Floor((at.Y + top) / High)), at.X + left - Lead);

    /// <summary>东西拖到这里放下，光标先过来。</summary>
    public void Aim(DragEventArgs drop)
    {
        var (row, x) = Spot(drop.GetPosition(paper));
        editor.Hold(Carets.At(layout.Place(row, x)));
    }

    private void Down(object sender, PointerRoutedEventArgs args)
    {
        ClearFlash();
        var point = args.GetCurrentPoint(paper);
        var (row, x) = Spot(point.Position);
        var place = layout.Place(row, x);
        args.Handled = true;
        Write();
        input.Forget();
        if (point.Properties.IsRightButtonPressed)
        {
            // 点在选着的外面，光标先过来。
            if (!editor.Carets.Ranges.Any(it => !it.IsEmpty && it.Start <= place && place <= it.End)) editor.Hold(Carets.At(place));
            return;
        }
        if (!point.Properties.IsLeftButtonPressed && point.PointerDeviceType == PointerDeviceType.Mouse) return;
        if (point.PointerDeviceType == PointerDeviceType.Touch)
        {
            editor.Hold(Carets.At(place));
            return;
        }
        var now = Environment.TickCount64;
        var isAgain = now - clicks.At < 450 && Math.Abs(point.Position.X - clicks.Where.X) < 5 && Math.Abs(point.Position.Y - clicks.Where.Y) < 5;
        clicks = (now, point.Position, isAgain ? clicks.Count % 3 + 1 : 1);
        pointer = point.Position;
        // 点在折着的那几个点上，就是打开。
        if (row.IsLast && Arrows.TryGetValue(row.Line, out var fold) && editor.IsShut(fold) && x > layout.X(row, row.Range.End) + 6 && x < layout.X(row, row.Range.End) + 46)
        {
            editor.Fold(fold, false);
            return;
        }
        paper.CapturePointer(args.Pointer);
        from = (place, row.Line, layout.Column(row, x));
        var with = args.KeyModifiers;
        kept = with.HasFlag(VirtualKeyModifiers.Control) ? [.. editor.Carets.All] : [];
        if (with.HasFlag(VirtualKeyModifiers.Menu)) sweeping = Sweeping.Box;
        else if (with.HasFlag(VirtualKeyModifiers.Shift)) (sweeping, from.Place) = (Sweeping.Words, editor.Carets.All[editor.Carets.Main].Anchor);
        else sweeping = clicks.Count switch { 1 => Sweeping.Words, 2 => Sweeping.Word, _ => Sweeping.Line };
        // 已经有光标的地方再点一下，是去掉那一个。
        if (kept.Count > 1 && kept.FirstOrDefault(it => it.Range.IsEmpty ? it.Head == place : it.Range.Start <= place && place <= it.Range.End) is var twin && kept.Contains(twin) && clicks.Count == 1)
        {
            sweeping = Sweeping.None;
            editor.Hold(new Carets(kept.Where(it => it != twin)));
            return;
        }
        Reach(place, row, x);
    }

    private void Drag(object sender, PointerRoutedEventArgs args)
    {
        if (sweeping == Sweeping.None) return;
        pointer = args.GetCurrentPoint(paper).Position;
        Reach();
        var isOut = pointer.Y < 0 || pointer.Y > Tall || !layout.IsWrapped && (pointer.X < 0 || pointer.X > Wide);
        if (isOut && pull is null)
        {
            pull = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            pull.Tick += (_, _) => Pull();
            pull.Start();
        }
        else if (!isOut) StopPull();
    }

    private void StopPull()
    {
        pull?.Stop();
        pull = null;
    }

    /// <summary>拖到了外面，越远滚得越快。</summary>
    private void Pull()
    {
        var y = pointer.Y < 0 ? pointer.Y : pointer.Y > Tall ? pointer.Y - Tall : 0;
        var x = pointer.X < 0 ? pointer.X : pointer.X > Wide ? pointer.X - Wide : 0;
        Roll(top + Math.Clamp(y, -120, 120) * 0.5);
        Slide(left + Math.Clamp(x, -120, 120) * 0.5);
        Reach();
    }

    private void Settled()
    {
        sweeping = Sweeping.None;
        StopPull();
    }

    private void Reach()
    {
        var (row, x) = Spot(new Point(pointer.X, Math.Clamp(pointer.Y, 0, Math.Max(0, Tall - 1))));
        Reach(layout.Place(row, x), row, x);
    }

    /// <summary>从按下去的地方一直选到这里。</summary>
    private void Reach(int place, CodeRow row, double x)
    {
        if (sweeping == Sweeping.Box)
        {
            editor.Act(new CaretAction.Box(from.Line, from.Column, row.Line, layout.Column(row, x)));
            return;
        }
        var own = sweeping switch
        {
            Sweeping.Word => Joined(layout.Word(from.Place), layout.Word(place)),
            Sweeping.Line => Joined(layout.Whole(from.Line, from.Line), layout.Whole(row.Line, row.Line)),
            _ => new Carets.Caret(from.Place, place),
        };
        var all = kept.Where(it => !(it.Range.Start < own.Range.End && own.Range.Start < it.Range.End) && it.Range != own.Range).Append(own).ToList();
        var now = new Carets(all, all.Count - 1);
        if (!now.Equals(editor.Carets)) editor.Hold(now);

        static Carets.Caret Joined(Span first, Span last) => last.Start < first.Start ? new Carets.Caret(first.End, last.Start) : new Carets.Caret(first.Start, last.End);
    }

    private void Wheel(object sender, PointerRoutedEventArgs args)
    {
        var turned = args.GetCurrentPoint(this).Properties;
        args.Handled = true;
        if (args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            Zoomed(Math.Sign(turned.MouseWheelDelta));
            return;
        }
        var far = turned.MouseWheelDelta / 120.0 * High * 3;
        if (turned.IsHorizontalMouseWheel) Slide(left + far);
        else if (args.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) Slide(left - far);
        else Roll(top - far);
    }

    // 行号那一边：小三角折叠，最左边加书签，点行号选一整行，拖着选几行

    private int? swept;

    private void Over(bool isIn)
    {
        isOverGutter = isIn;
        Later();
    }

    private void Beside(object sender, PointerRoutedEventArgs args)
    {
        var at = args.GetCurrentPoint(gutter);
        if (!at.Properties.IsLeftButtonPressed) return;
        args.Handled = true;
        Write();
        var row = Spot(at.Position).Row;
        if (at.Position.X > gutter.ActualWidth - 24 && row.Part == 0 && Arrows.TryGetValue(row.Line, out var fold))
        {
            editor.Fold(fold, !editor.IsShut(fold));
            return;
        }
        if (at.Position.X < 18)
        {
            editor.Bookmark(row.Line);
            return;
        }
        gutter.CapturePointer(args.Pointer);
        swept = args.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ? editor.Draft.Lines.LineAt(editor.Carets.All[editor.Carets.Main].Anchor) : row.Line;
        Reach(row.Line);
    }

    private void Sweep(object sender, PointerRoutedEventArgs args)
    {
        if (swept is not null) Reach(Spot(args.GetCurrentPoint(gutter).Position).Row.Line);
    }

    private void Reach(int line)
    {
        var (whole, isUp) = (layout.Whole(swept!.Value, line), line < swept);
        editor.Hold(new Carets([isUp ? new Carets.Caret(whole.End, whole.Start) : new Carets.Caret(whole.Start, whole.End)]));
    }
}
