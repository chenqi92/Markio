using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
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
    private readonly Part top, told = new(), foot;
    private readonly Border paper = new();
    private readonly ScrollViewer scroll;
    private readonly Nook rest = new();
    private readonly LineField? words;
    private SlipPage? slip;
    private object? shown;

    /// <summary>刚说的话还没读给读屏听。</summary>
    private bool wasRunning;
    private string heard = "";

    /// <summary>说的是哪一段，摆的时候挨着它。</summary>
    public Errand Errand => errand;

    /// <param name="copy">拷贝。</param>
    /// <param name="close">收起来，光标回到正文。</param>
    public ErrandCard(Errand errand, double zoom, Action<string> copy, Action close)
    {
        (this.errand, this.zoom, this.copy, this.close) = (errand, zoom, copy, close);
        // 按了就换掉的按钮，键盘留在这张卡片上。
        (top, foot) = (new Part { Lost = Rest }, new Part { Lost = Rest });
        scroll = Rows.Scroll(paper);
        if (errand.Job.NeedsWords)
        {
            words = new LineField("要怎么改", null, 14, 34)
            {
                Text = errand.Typed ?? errand.Words, Margin = new Thickness(14, 0, 14, 8),
                Press = (key, _) =>
                {
                    if (key != VirtualKey.Enter) return false;
                    Say();
                    return true;
                },
            };
            words.Typed += now => errand.Typed = now;
        }
        var column = new Grid();
        foreach (var high in (GridLength[])[GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto]) column.RowDefinitions.Add(new RowDefinition { Height = high });
        // 键盘停着的那一格排在最前面，再按 Tab 就是卡片里的头一个。
        foreach (var (one, row) in (IEnumerable<(FrameworkElement?, int)>)[(rest, 0), (top, 0), (words, 1), (scroll, 2), (told, 3), (foot, 4)])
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
        rest.Named(errand.Job.Name);
        errand.Changed += Look;
        errand.Editor.Changed += Settle;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter || !rest.FocusState.HasFlag(FocusState.Programmatic) && !ReferenceEquals(args.OriginalSource, rest)) return;
            // 按住不放的，不是答应换上。
            args.Handled = args.KeyStatus.WasKeyDown || errand.CanMain && this.After(() => Did(errand.Main()));
        };
        Look();
    }

    /// <summary>键盘放进来：要先说怎么改的停在那个框里，别的回车就是换上。</summary>
    public void Enter()
    {
        if (words is not null && errand.Text.Length == 0) words.Enter(isGoingOn: true);
        else if (rest.IsLoaded) rest.Focus(FocusState.Programmatic);
        else rest.Loaded += (_, _) => rest.Focus(FocusState.Programmatic);
    }

    /// <summary>收起来，不要了。</summary>
    public void Close() => close();

    /// <summary>写好了还没用上的，关掉就没了，先问一句。没有这样的直接是真。</summary>
    public static async Task<bool> CanLose(XamlRoot root, IReadOnlyList<Errand> all) => all.Count == 0 || await Menus.Ask(root,
        all.Count == 1 ? $"“{all[0].Editor.Card.Name}”里写好的“{all[0].Job.Name}”还没用上" : $"有 {all.Count} 份写好的还没用上", "关掉就没了。", "关掉");

    /// <summary>撤走。换样子的时候事情还接着做，<see cref="Errand"/> 由新的一张接过去。</summary>
    public void Leave()
    {
        errand.Changed -= Look;
        errand.Editor.Changed -= Settle;
        slip?.Leave();
        slip = null;
    }

    private void Did(bool isDone)
    {
        if (isDone) close();
    }

    /// <summary>重来、接着说：按钮马上要换掉，键盘先回到卡片上。</summary>
    private void Rest() => rest.Focus(FocusState.Programmatic);

    private void Again(Func<Task> act)
    {
        Rest();
        _ = act();
    }

    private void Say()
    {
        // 正说着的不算，写好的字留着，等它说完、停了再回车。
        if (errand.IsRunning) return;
        if (words!.Text.Trim().Length > 0) _ = errand.Start(words.Text);
        Rest();
    }

    /// <summary>原文改过了，还换不换得了要重新看。字还在来的时候不用。</summary>
    private void Settle()
    {
        if (!errand.IsRunning) Foot();
    }

    private void Look()
    {
        if (errand.IsMoot || errand.IsDropped)
        {
            close();
            return;
        }
        Head();
        Paper();
        Foot();
        if (wasRunning && !errand.IsRunning)
        {
            Aloud.Say(rest, $"{errand.Job.Name}，{(heard.Length > 0 ? heard : errand.End == EndKind.Stopped ? "停下了" : "说完了")}");
            // 没让发的，写好的要求还在，接着改。
            if (words is not null && errand.End == EndKind.Stopped && errand.Text.Length == 0) words.Enter(isGoingOn: true);
        }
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
            var button = new Flat(line, $"翻译成{language}", () => { }) { Height = 26, AllowFocusOnInteraction = false, IsEnabled = !errand.IsRunning };
            button.Click += (_, _) => Menus.Of([.. Shared.Languages.Select(one => Menus.Toggle(one, one == language, () => Again(() => errand.Start(language: one))))]).Then(Rest).ShowAt(button);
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
        var (words, next) = one.End is { } end ? Ending.Of(end, one.Why, one.CanGoOn) : default;
        var (isSame, missed) = (one.IsSame, one.IsRunning ? null : one.Missed);
        // 停在半路的，看得出为什么不能换。
        words ??= text && one.End is not EndKind.Done ? "停下了，没说完" : null;
        List<string> notes = [.. Ending.Notes(one.IsRunning || isBare ? 0 : one.Hidden, one.IsRunning || isBare ? 0 : one.Left, one.IsLeftAhead)];
        if (isSame) notes.Insert(0, "没有要改的");
        else if (one.IsMarked || one.IsOdd) notes.Add("没发送的那几处对不上了，只能拷贝" + (canPut ? "或放在后面" : ""));
        else if (isLost) notes.Add("原来的字已经改过了，只能拷贝");
        else if (one.Left > 0 && canPut && one.Job.Put == TaskPut.Replace) notes[^1] += "，只能拷贝或放在后面";
        else if (text && one.Editor.IsLocked) notes.Add("这一篇只看不改，只能拷贝");
        if (words is not null) notes.Insert(0, words);
        if (missed is { } miss) notes.Insert(0, $"没重来成：{miss.Why}");
        heard = string.Join("，", notes);
        // 自己按停的、没让发的，不算出错。
        var isBad = missed is not null ? missed is { End: not EndKind.Stopped } : words is not null && next != Ending.Next.GoOn && one.End != EndKind.Stopped;
        told.Show(((Values<string>)[.. notes], isBad), () =>
        {
            if (notes.Count == 0) return null;
            var line = Make.Words(string.Join('\n', notes), Voice.Ui, 13, use: isBad ? Use.Bad : Use.Ink2, leading: 1.45, lines: 6);
            return new Border { Child = line, Padding = new Thickness(PageMargin, 2, PageMargin, 6) };
        });
        foot.Show((one.IsRunning, isBare, canReplace, canPut, text, next, isSame, one.CanGoBack), () =>
        {
            if (one.IsRunning || isBare) return null;
            var row = new Flow { Gap = 7, Margin = new Thickness(PageMargin - 4, 2, PageMargin - 4, 12) };
            void PutMainOrSecondary(bool isOn, string name, Action act, bool isFirst = false)
            {
                if (isOn) row.Children.Add(Press.Of(name, act, isFirst));
            }
            void PutChip(bool isOn, string name, Action act)
            {
                if (isOn) row.Children.Add(Press.Chip(name, act));
            }
            void PutQuiet(bool isOn, string name, Action act)
            {
                if (isOn) row.Children.Add(Press.Quiet(name, act));
            }
            PutMainOrSecondary(canReplace && !isSame, "换上", () => Did(one.Replace()), true);
            PutMainOrSecondary(canPut && !isSame, "放在后面", () => Did(one.PutAfter()), one.Job.Put == TaskPut.After);
            PutMainOrSecondary(next == Ending.Next.GoOn, "接着说", () => Again(one.GoOn));
            PutChip(one.CanGoBack, "用原来那份", () =>
            {
                Rest();
                one.GoBack();
            });
            PutChip(text, "拷贝", () => copy(one.Text));
            PutQuiet(true, next == Ending.Next.Again ? "再试" : "重来", () => Again(() => one.Start(this.words?.Text.Trim() is { Length: > 0 } now ? now : null)));
            PutQuiet(true, "不要", close);
            return row;
        });
    }
}
