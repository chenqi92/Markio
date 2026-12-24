using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui.Chat;

/// <summary>挨着选中的字的一张卡片：字一边来一边看，换上、放在后面、重来、不要。</summary>
internal sealed partial class ErrandCard : Grid
{
    private readonly Errand errand;
    private readonly Action<string> copy;
    private readonly Action close;
    private readonly double zoom;
    private readonly Part top = new(), told = new(), foot = new();
    private readonly Border paper = new();
    private readonly ScrollViewer scroll;
    private readonly ContentControl rest = new() { Width = 0, Height = 0, IsTabStop = true, UseSystemFocusVisuals = false };
    private readonly LineField? words;
    private SlipPage? slip;
    private object? shown;

    /// <summary>刚说的话还没读给读屏听。</summary>
    private bool wasRunning;

    /// <summary>说的是哪一段，摆的时候挨着它。</summary>
    public Errand Errand => errand;

    /// <param name="copy">拷贝。</param>
    /// <param name="close">收起来，光标回到正文。</param>
    public ErrandCard(Errand errand, double zoom, Action<string> copy, Action close)
    {
        (this.errand, this.zoom, this.copy, this.close) = (errand, zoom, copy, close);
        scroll = Rows.Scroll(paper);
        if (errand.Job.NeedsWords)
        {
            words = new LineField("要怎么改", null, 14, 34)
            {
                Text = errand.Words, Margin = new Thickness(14, 0, 14, 8),
                Press = (key, _) =>
                {
                    if (key != VirtualKey.Enter) return false;
                    Say();
                    return true;
                },
            };
        }
        var column = new Grid();
        foreach (var high in (GridLength[])[GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto]) column.RowDefinitions.Add(new RowDefinition { Height = high });
        foreach (var (one, row) in (IEnumerable<(FrameworkElement?, int)>)[(top, 0), (words, 1), (scroll, 2), (told, 3), (foot, 4), (rest, 0)])
        {
            if (one is null) continue;
            SetRow(one, row);
            column.Children.Add(one);
        }
        Children.Add(column);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
        (Background, BorderBrush, BorderThickness, CornerRadius) = (Worn.Brush(Use.Raised), Worn.Brush(Use.Line), new Thickness(1), new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12)));
        (Shadow, Translation) = (new Microsoft.UI.Xaml.Media.ThemeShadow(), new System.Numerics.Vector3(0, 0, 32));
        this.Named(errand.Job.Name);
        errand.Changed += Look;
        errand.Editor.Changed += Settle;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter || !rest.FocusState.HasFlag(FocusState.Programmatic) && !ReferenceEquals(args.OriginalSource, rest)) return;
            args.Handled = CanMain && this.After(() => Main());
        };
        Look();
    }

    /// <summary>键盘放进来：要先说怎么改的停在那个框里，别的回车就是换上。</summary>
    public void Enter()
    {
        if (words is not null && errand.Text.Length == 0) words.Enter();
        else if (rest.IsLoaded) rest.Focus(FocusState.Programmatic);
        else rest.Loaded += (_, _) => rest.Focus(FocusState.Programmatic);
    }

    /// <summary>撤走。换样子的时候事情还接着做，<see cref="Errand"/> 由新的一张接过去。</summary>
    public void Leave()
    {
        errand.Changed -= Look;
        errand.Editor.Changed -= Settle;
        slip?.Leave();
        slip = null;
    }

    private bool CanMain => !errand.IsRunning && (errand.CanReplace || errand.CanPut && errand.Job.Put != TaskPut.Show);

    private bool Main() => CanMain && Did(errand.CanReplace ? errand.Replace() : errand.PutAfter());

    private bool Did(bool isDone)
    {
        if (isDone) close();
        return isDone;
    }

    private void Say()
    {
        if (words!.Text.Trim().Length > 0) _ = errand.Start(words.Text);
        rest.Focus(FocusState.Programmatic);
    }

    /// <summary>原文改过了，还换不换得了要重新看。字还在来的时候不用。</summary>
    private void Settle()
    {
        if (!errand.IsRunning) Foot();
    }

    private void Look()
    {
        // 没让发，也没有字，这张卡片没有用了。
        if (errand is { IsRunning: false, End: EndKind.Stopped, Text.Length: 0 })
        {
            close();
            return;
        }
        Head();
        Paper();
        Foot();
        if (wasRunning && !errand.IsRunning) FrameworkElementAutomationPeer.FromElement(told)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        wasRunning = errand.IsRunning;
    }

    // 摆

    private void Head() => top.Show((errand.IsRunning, errand.Language), () =>
    {
        var name = Make.Words(errand.Job.Name, Voice.Ui, 14, 600);
        UIElement? speaks = null;
        if (errand.Language is { } language)
        {
            var line = Make.Line("Auto,Auto", 3, Make.Words(language, Voice.Ui, 13, use: Use.Ink2), SideRow.Arrow(true, Use.Ink2, 13));
            line.Margin = new Thickness(7, 0, 5, 0);
            var button = new Flat(line, $"翻译成{language}", () => { }) { Height = 26, AllowFocusOnInteraction = false };
            button.Click += (_, _) => Menus.Of([.. Shared.Languages.Select(one => Menus.Toggle(one, one == language, () => _ = errand.Start(language: one)))]).ShowAt(button);
            speaks = button;
        }
        UIElement? ring = errand.IsRunning ? new ProgressRing { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, Foreground = Worn.Brush(Use.Accent) } : null;
        var stop = errand.IsRunning ? Flat.Icon(Glyph.Stop, "停", errand.Stop, 18).With(Small) : Flat.Icon(Glyph.Close, "不要", close, 17).With(Small);
        return Make.Line("Auto,Auto,*,Auto,Auto", 8, name, speaks, null, ring, stop).With(it => (it.Padding, it.MinHeight) = (new Thickness(14, 0, 8, 0), 40));
    });

    private static void Small(Flat button) => (button.Width, button.Height) = (30, 28);

    private void Paper()
    {
        var now = errand is { IsRunning: false, End: not null, Pieces.Count: > 0 } ? (object)errand.Pieces : errand.Text;
        if (Equals(now, shown) && (slip is null || slip.Editor.IsGrowing == errand.IsRunning)) return;
        shown = now;
        scroll.Visibility = errand.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (now is IReadOnlyList<Contrast.Piece> pieces)
        {
            slip?.Leave();
            slip = null;
            paper.Child = new Border { Child = Differing.Of(pieces, 14.5 * zoom), Padding = new Thickness(PageMargin, 2, PageMargin, 8) };
            scroll.ChangeView(null, 0, null, true);
            return;
        }
        if (errand.Text.Length == 0)
        {
            slip?.Leave();
            (slip, paper.Child) = (null, null);
            return;
        }
        if (slip is null)
        {
            paper.Child = slip = new SlipPage(errand.Editor.Model, errand.Text, errand.IsRunning, Math.Max(200, Width - 2), zoom, _ => { }) { Margin = new Thickness(0, 0, 0, 8) };
            slip.Grown += () =>
            {
                // 一边来一边跟着往下看，说完了从头看。
                if (errand.IsRunning) scroll.ChangeView(null, 1e6, null, true);
                See();
            };
            scroll.ViewChanged += (_, _) => See();
            scroll.SizeChanged += (_, _) => See();
        }
        else slip.Editor.Tell(errand.Text, errand.IsRunning);
        if (!errand.IsRunning) scroll.ChangeView(null, 0, null, true);
    }

    private const double PageMargin = Writing.PageStyle.SlipMargin;

    private void See() => slip?.See(scroll.VerticalOffset, scroll.VerticalOffset + Math.Max(200, scroll.ActualHeight));

    private void Foot()
    {
        var one = errand;
        var isBare = !one.IsRunning && one.End is null;
        var (canReplace, canPut, isLost, text) = one.IsRunning || isBare ? default : (one.CanReplace, one.CanPut, one.IsLost, one.Text.Trim().Length > 0);
        var (words, next) = one.End is { } end ? Ending.Of(end, one.Why) : default;
        var isSame = !one.IsRunning && one.Pieces.Count > 0 && one.Pieces.All(it => it.Kind == ContrastKind.Same);
        List<string> notes = [.. Ending.Notes(one.IsRunning || isBare ? 0 : one.Hidden, one.IsRunning || isBare ? 0 : one.Left, one.IsLeftAhead)];
        if (isSame) notes.Insert(0, "没有要改的");
        else if (one.IsOdd) notes.Add("没发送的那几处对不上了，只能拷贝或放在后面");
        else if (isLost) notes.Add("原来的字已经改过了，只能拷贝");
        else if (text && one.Editor.IsLocked) notes.Add("这一篇只看不改，只能拷贝");
        told.Show((Values<string>)[.. notes, words ?? ""], () =>
        {
            if (words is not null) notes.Insert(0, words);
            if (notes.Count == 0) return null;
            var line = Make.Words(string.Join('\n', notes), Voice.Ui, 13, use: words is null || next == Ending.Next.GoOn ? Use.Ink2 : Use.Bad, leading: 1.45, lines: 6);
            AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
            return new Border { Child = line, Padding = new Thickness(PageMargin, 2, PageMargin, 6) };
        });
        foot.Show((one.IsRunning, isBare, canReplace, canPut, text, next, isSame), () =>
        {
            if (one.IsRunning || isBare) return null;
            var isMain = canReplace && !isSame;
            var row = new Flow { Gap = 8, Margin = new Thickness(PageMargin - 4, 2, PageMargin - 4, 12) };
            void Put(bool isOn, string name, Action act, bool isFirst = false)
            {
                if (isOn) row.Children.Add(Press.Of(name, act, isFirst));
            }
            Put(isMain, "换上", () => Did(one.Replace()), true);
            Put(canPut && !isSame, "放在后面", () => Did(one.PutAfter()), !isMain && one.Job.Put == TaskPut.After);
            Put(next == Ending.Next.GoOn, "接着说", () => _ = one.GoOn());
            Put(true, next == Ending.Next.Again ? "再试" : "重来", () => _ = one.Start());
            Put(text, "拷贝", () => copy(one.Text));
            Put(true, "不要", close);
            return row;
        });
    }
}
