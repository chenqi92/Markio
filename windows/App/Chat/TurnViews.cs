using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Chat;

/// <summary>人问的一句，和一起带去的。</summary>
internal sealed partial class AskedView : StackPanel
{
    private const double Side = PageStyle.SlipMargin;
    private object? shown;

    public void Show(Turn.Asked asked, double zoom)
    {
        if (ReferenceEquals(asked, shown)) return;
        shown = asked;
        Children.Clear();
        (Padding, Spacing) = (new Thickness(Side, 14, Side, 4), 5);
        // 特别长的，前面一截就看得出问的是什么。
        var text = asked.Text.Length > 4000 ? asked.Text[..4000] + "…" : asked.Text;
        var words = Make.Words(text, Voice.Ui, 14.5 * zoom, use: Use.WashInk, leading: 1.55, lines: 0);
        (words.IsTextSelectionEnabled, words.TextTrimming, words.SelectionHighlightColor) = (true, TextTrimming.None, Worn.Brush(Use.Sel));
        Children.Add(new Border { Child = words, Background = Worn.Brush(Use.Wash), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12)), Padding = new Thickness(12, 7, 12, 8), Margin = new Thickness(28, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right });
        List<string> about = [.. asked.With is { Count: > 0 } with ? [string.Join("、", with.Select(one => one.Name))] : Array.Empty<string>(), .. Ending.Notes(asked.Hidden, asked.Left)];
        if (about.Count == 0) return;
        Children.Add(Make.Words(string.Join("　", about), Voice.Ui, 12.5, use: Use.Ink2, leading: 1.4, lines: 3).With(it => (it.TextAlignment, it.HorizontalAlignment, it.Margin) = (TextAlignment.Right, HorizontalAlignment.Right, new Thickness(28, 0, 2, 0))));
    }
}

/// <summary>模型答的一条：想了什么、翻了哪几篇、说了什么、提议改哪里、能拿它做什么。</summary>
internal sealed partial class SaidView : StackPanel
{
    private const double Side = PageStyle.SlipMargin;

    private readonly ChatPane pane;
    private readonly ChatState chat;
    private readonly Part mind = new() { Stays = true }, steps = new() { Stays = true }, changes, end, acts;
    private readonly StackPanel paper = new() { Spacing = 4 };
    private readonly List<Sheet> sheets = [];
    private TextBlock? thoughts;
    private bool isRunning, isMindOpen, areStepsOpen;

    public Turn.Said Said { get; private set; } = null!;

    /// <summary>变高了多少。上面的长高了，正看着的不能跟着跳。</summary>
    public event Action<SaidView, double>? Grown;

    public SaidView(ChatPane pane, ChatState chat)
    {
        (this.pane, this.chat, Padding, Spacing) = (pane, chat, new Thickness(0, 8, 0, 6), 4);
        // 点了就没有了的按钮，键盘回到写字的那一格。
        (changes, end, acts) = (new Part { Lost = pane.Enter }, new Part { Lost = pane.Enter }, new Part { Lost = pane.Enter });
        foreach (var one in (UIElement[])[mind, steps, paper, changes, end, acts]) Children.Add(one);
    }

    public void Show(Turn.Said said, bool isLast, bool isRunning)
    {
        if (ReferenceEquals(said, Said) && this.isRunning == isRunning && isLastOne == isLast)
        {
            // 字没变，提议的几处可能正写着。
            Changes();
            return;
        }
        (Said, this.isRunning, isLastOne) = (said, isRunning, isLast);
        Mind();
        Steps();
        Paper();
        Changes();
        End();
        Acts();
    }

    private bool isLastOne;

    public void Leave()
    {
        foreach (var sheet in sheets) sheet.Slip?.Leave();
        sheets.Clear();
        paper.Children.Clear();
    }

    // 想了什么、翻了什么

    private void Mind()
    {
        var thinking = Said.Thinking;
        var isBusy = isRunning && Said.Text.Length == 0 && !Said.Steps.Any();
        var name = thinking.Length > 0 ? isBusy ? $"正在想　{Math.Floor(Said.Seconds):0} 秒" : $"想了 {Math.Max(1, Math.Round(Said.Seconds)):0} 秒" : isBusy ? "" : null;
        mind.Show((name ?? "没有", isMindOpen, isBusy), () =>
        {
            thoughts = null;
            if (name is null) return null;
            UIElement? ring = isBusy ? new ProgressRing { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, Foreground = Worn.Brush(Use.Ink2) } : null;
            if (name.Length == 0) return new Border { Child = ring, Padding = new Thickness(Side, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Left }.Named("正在等它回答");
            var head = Line(name, isMindOpen, ring, () =>
            {
                isMindOpen = !isMindOpen;
                Mind();
            });
            if (!isMindOpen) return head;
            thoughts = Make.Words("", Voice.Ui, 13, use: Use.Ink2, leading: 1.6, lines: 0).With(it => (it.TextTrimming, it.IsTextSelectionEnabled, it.VerticalAlignment, it.SelectionHighlightColor) = (TextTrimming.None, true, VerticalAlignment.Top, Worn.Brush(Use.Sel)));
            return Make.Column(2, head, new Border { Child = Rows.Scroll(thoughts).With(it => it.MaxHeight = 260), BorderBrush = Worn.Brush(Use.Edge), BorderThickness = new Thickness(2, 0, 0, 0), Margin = new Thickness(Side + 5, 0, Side, 4), Padding = new Thickness(12, 0, 0, 0) });
        });
        if (thoughts is null) return;
        // 还在想的时候只跟着看最后一截，几万字每次重排会卡。
        var now = isBusy && thinking.Length > 1500 ? "…" + thinking[^1500..] : thinking;
        if (thoughts.Text.Length != now.Length || thoughts.Text != now) thoughts.Text = now;
    }

    /// <summary>一行小字，点了展开、收起。</summary>
    private static Flat Line(string name, bool isOpen, UIElement? mark, Action act)
    {
        var line = Make.Line("Auto,Auto,Auto", 6, SideRow.Arrow(isOpen, Use.Ink2, 14), Make.Words(name, Voice.Ui, 13, use: Use.Ink2), mark);
        line.Margin = new Thickness(4, 3, 8, 3);
        return new Flat(line, name, act) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Side - 6, 0, 0, 0) }.With(it => AutomationProperties.SetItemStatus(it, isOpen ? "展开着" : "收着"));
    }

    private void Steps()
    {
        var all = Said.Steps.ToList();
        var isBusy = isRunning && Said.Rounds.Count > 0 && (Said.Rounds[^1].Calls.Count > 0 || Said.Rounds[^1].Text.Length == 0);
        steps.Show((all.Count, areStepsOpen, isBusy, isRunning), () =>
        {
            if (all.Count == 0) return null;
            UIElement? ring = isBusy ? new ProgressRing { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, Foreground = Worn.Brush(Use.Ink2) } : null;
            // 正翻着的时候写着做到哪一步，翻完了收成一行。
            var head = Line(isRunning ? $"第 {all.Count} 步　{all[^1]}" : $"翻了 {all.Count} 次笔记", areStepsOpen, ring, () =>
            {
                areStepsOpen = !areStepsOpen;
                Steps();
            });
            if (!areStepsOpen) return head;
            var list = Make.Column(3, [.. all.Select(step => Make.Words(step, Voice.Ui, 13, use: Use.Ink2, leading: 1.4, lines: 2))]);
            list.Margin = new Thickness(Side + 19, 0, Side, 4);
            return Make.Column(2, head, list);
        });
    }

    // 说了什么

    /// <summary>回答的一张。没露出来的只占着地方，不真的排。</summary>
    private sealed class Sheet
    {
        public readonly Border Paper = new();
        public SlipPage? Slip;
        public string Text = "", Drawn = "";
        public double Tall;
    }

    private void Paper()
    {
        var text = Citing.Shown(Said.Text.Trim('\n'), chat.Now.Numbers, isRunning);
        paper.Visibility = text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var leaves = Leaves.Of(text);
        while (sheets.Count > leaves.Count)
        {
            sheets[^1].Slip?.Leave();
            paper.Children.RemoveAt(sheets.Count - 1);
            sheets.RemoveAt(sheets.Count - 1);
        }
        for (var at = 0; at < leaves.Count; at++)
        {
            if (at == sheets.Count)
            {
                sheets.Add(new Sheet());
                paper.Children.Add(sheets[at].Paper);
            }
            // 只有最后一张还会接着长。
            var (sheet, isGrowing) = (sheets[at], isRunning && at == leaves.Count - 1);
            sheet.Text = leaves[at];
            if (sheet.Slip is null) sheet.Paper.MinHeight = Math.Max(sheet.Paper.MinHeight, Guess(sheet.Text));
            else if (sheet.Text != sheet.Drawn || sheet.Slip.Editor.IsGrowing != isGrowing)
            {
                sheet.Drawn = sheet.Text;
                sheet.Slip.Editor.Tell(sheet.Text, isGrowing);
            }
        }
        pane.Later();
    }

    /// <summary>还没排的先猜它有多高，滚动条才不会跳得太厉害。</summary>
    private double Guess(string text)
    {
        var wide = Math.Max(200, ActualWidth - 2 * Side) / (15 * pane.Zoom);
        var (lines, from) = (0.0, 0);
        while (from <= text.Length)
        {
            var stop = text.IndexOf('\n', from);
            var length = (stop < 0 ? text.Length : stop) - from;
            lines += Math.Max(0.6, Math.Ceiling(length / wide));
            if (stop < 0) break;
            from = stop + 1;
        }
        return lines * 15 * pane.Zoom * 1.7;
    }

    /// <summary>露着的是这一条的哪一段。快滚到的先排好，滚远了的拆掉：一个文本框占不少地方。</summary>
    public void See(double from, double to)
    {
        if (paper.Visibility == Visibility.Collapsed || ActualWidth <= 1) return;
        var high = to - from;
        for (var at = 0; at < sheets.Count; at++)
        {
            var sheet = sheets[at];
            var top = paper.ActualOffset.Y + sheet.Paper.ActualOffset.Y;
            var (start, end, tall) = (from - top, to - top, sheet.Paper.ActualHeight);
            var isGrowing = isRunning && at == sheets.Count - 1;
            if (sheet.Slip is null && end > -high && start < tall + high) Draw(sheet, isGrowing);
            else if (sheet.Slip is not null && !isGrowing && (end < -4 * high || start > tall + 4 * high))
            {
                sheet.Paper.MinHeight = tall;
                sheet.Slip.Leave();
                (sheet.Slip, sheet.Paper.Child) = (null, null);
            }
            sheet.Slip?.See(start, end);
        }
    }

    private void Draw(Sheet sheet, bool isGrowing)
    {
        sheet.Drawn = sheet.Text;
        var made = sheet.Slip = new SlipPage(pane.Model, sheet.Text, isGrowing, ActualWidth, pane.Zoom, pane.Follow, chat.Now.Plain);
        var isFirst = true;
        made.Grown += () =>
        {
            var old = isFirst ? sheet.Paper.MinHeight : sheet.Tall;
            (sheet.Paper.MinHeight, isFirst) = (0, false);
            sheet.Tall = made.Tall;
            Grown?.Invoke(this, sheet.Tall - old);
        };
        sheet.Paper.Child = made;
    }

    // 提议改哪里

    private void Changes()
    {
        var all = Said.Changes;
        if (all.Count == 0)
        {
            changes.Show("没有", () => null);
            return;
        }
        var canUndo = chat.CanUndo(Said);
        changes.Show(((Values<Guid>)[.. all.Select(one => one.Id)], (Values<Guid>)[.. Said.Writing], (Values<Guid>)[.. all.Select(one => one.Id).Where(chat.Now.IsTaken)], (Values<(Guid, bool)>)[.. Said.Settled.Select(one => (one.Key, one.Value)).OrderBy(one => one.Key)], isRunning, canUndo), () =>
        {
            var waiting = Said.Waiting.Where(one => !chat.Now.IsTaken(one.Id)).ToList();
            var column = Make.Column(8, [.. all.Select(One)]);
            column.Margin = new Thickness(Side, 6, Side, 4);
            var row = new Flow { Gap = 8 };
            if (waiting.Count > 1 && !isRunning)
            {
                row.Children.Add(Press.Of($"全部改（{waiting.Count} 处）", () => Settle(waiting, isDone: true), isMain: true));
                row.Children.Add(Press.Of("都不要", () => Settle(waiting, isDone: false)));
            }
            if (canUndo && !isRunning) row.Children.Add(Press.Of("撤销改过的", () => _ = pane.Model.Attempt(() => chat.Undo(Said))));
            if (row.Children.Count > 0) column.Children.Add(row);
            return column;
        });
    }

    private void Settle(IReadOnlyList<Proposal> some, bool isDone)
    {
        if (isDone) _ = pane.Model.Attempt(() => chat.Apply(Said, some));
        else chat.Refuse(Said, some);
    }

    /// <summary>提议的一处：哪一篇，旧的新的，改还是不要。</summary>
    private Border One(Proposal one)
    {
        var (verb, yes) = one.Kind switch { ProposalKind.Create => ("新建", "新建"), ProposalKind.Append => ("加在末尾", "加上"), _ => ("改", "改") };
        var name = Make.Words($"{verb}　{one.Path}", Voice.Ui, 13, 600);
        ToolTipService.SetToolTip(name, one.Path);
        UIElement? state = chat.Now.IsTaken(one.Id)
            ? new ProgressRing { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, Foreground = Worn.Brush(Use.Accent) }.Named("正在写")
            : Said.Settled.TryGetValue(one.Id, out var isDone) ? Make.Row(4, isDone ? Make.Icon(Glyph.Check, 16, Use.Ok) : null, Make.Words(isDone ? "改好了" : "没改", Voice.Ui, 12.5, use: Use.Ink2)) : null;
        var words = new Border { MinHeight = 20 };
        _ = Fill();
        FrameworkElement? row = state is not null || isRunning ? null
            // 写到一半应用没了的，说不准写进去没有，让人自己看，不能再点一遍。
            : Said.Writing.Contains(one.Id) ? Make.Line("Auto,*", 10, Press.Of("打开", () => pane.Look(one)), Make.Words("上次写到一半，先看看那一篇", Voice.Ui, 13, use: Use.Bad, leading: 1.4, lines: 3))
            : Make.Row(8, Press.Of(yes, () => Settle([one], isDone: true)), Press.Of("不要", () => Settle([one], isDone: false)));
        return new Border
        {
            Child = Make.Column(7, Make.Line("*,Auto", 8, name, state), Rows.Scroll(words).With(it => it.MaxHeight = 260), row), Background = Worn.Brush(Use.Raised), BorderBrush = Worn.Brush(Use.Line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 10)), Padding = new Thickness(12, 9, 12, 11),
        }.Named($"{verb} {one.Path}");

        // 长的比起来要一会儿，不占着界面。
        async Task Fill() => words.Child = Differing.Of(await chat.Pieces(one), 13.5);
    }

    // 说完了没有，能拿它做什么

    private void End()
    {
        var next = isRunning ? Ending.Next.Nothing : Ending.Of(Said.End, Said.Why, Said.CanGoOn).Next;
        List<string> notes = isRunning ? [] : [.. Ending.Notes(Said)];
        end.Show((string.Join('\n', notes), next, isLastOne), () =>
        {
            if (notes.Count == 0) return null;
            var say = Make.Words(string.Join('\n', notes), Voice.Ui, 13, use: next == Ending.Next.Again ? Use.Bad : Use.Ink2, leading: 1.45, lines: 6);
            var press = !isLastOne ? null : next switch
            {
                Ending.Next.GoOn => Press.Of("接着说", () => _ = pane.Model.Attempt(chat.GoOn)),
                Ending.Next.Again or Ending.Next.Redo => Press.Of(next == Ending.Next.Again ? "再试" : "重来", () => _ = pane.Model.Attempt(() => chat.Again(Said))),
                _ => null,
            };
            return Make.Line("*,Auto", 10, say, press).With(it => it.Margin = new Thickness(Side, 2, Side, 2));
        });
    }

    private void Acts()
    {
        var hasWords = Said.Text.Trim().Length > 0;
        acts.Show((isRunning, hasWords, Said.From is null, Said.In, Said.Out), () =>
        {
            if (isRunning) return null;
            // 没找到，没有问过模型的，给一条路：不带笔记再问。
            if (Said.From is null) return Press.Of("不看笔记，直接问", () => _ = pane.Model.Attempt(() => chat.Bare(Said))).With(it => (it.Margin, it.HorizontalAlignment) = (new Thickness(Side, 2, 0, 4), HorizontalAlignment.Left));
            Flat? Small(bool isOn, Glyph glyph, string name, Action act) => isOn ? Flat.Icon(glyph, name, act, 17).With(it => (it.Width, it.Height) = (32, 28)) : null;
            var used = Said.In + Said.Out;
            var digits = used > 0 ? Make.Digits($"用量 {used:N0}", 12.5) : null;
            if (digits is not null) ToolTipService.SetToolTip(digits, $"进 {Said.In:N0}，出 {Said.Out:N0}");
            var row = Make.Line("Auto,Auto,Auto,Auto,*,Auto", 1,
                Small(hasWords, Glyph.Copy, "拷贝", () => pane.Copy(chat.Now.Plain(Said).Trim())), Small(hasWords, Glyph.PutDown, "放到光标处", () => pane.Insert(Said)),
                Small(hasWords, Glyph.Doc, "存成新的一篇", () => pane.Keep(Said)), Small(true, Glyph.Sync, "重来", () => _ = pane.Model.Attempt(() => chat.Again(Said))), null, digits);
            row.Margin = new Thickness(Side - 8, 0, Side, 0);
            return row;
        });
    }
}
