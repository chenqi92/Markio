using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace Markio.Ui.Chat;

/// <summary>问一问：正文右边一栏，窗口窄的时候是一整页。说过的在 <see cref="Conversation"/> 里，这里只管摆。</summary>
internal sealed partial class ChatPane : Grid
{
    private readonly Hands hands;
    private readonly ChatState chat;
    private readonly Action close;
    private readonly Part head, empty = new() { VerticalAlignment = VerticalAlignment.Center }, lost;
    private readonly StackPanel turns = new() { Padding = new Thickness(0, 0, 0, 18) };
    private readonly ScrollViewer scroll;
    private readonly AskBox ask;
    private readonly List<(Guid Id, FrameworkElement View)> live = [];
    private readonly Reporting reporting = new();
    private Conversation shown;

    /// <summary>看着最底下，字多了跟着往下。往上翻了就不跟。</summary>
    private bool isAtEnd = true;
    private double last;
    private bool isDue;

    public AppModel Model { get; }
    public double Zoom => hands.Memory.Zoom;

    public ChatPane(AppModel model, Hands hands, ChatState chat, Action close)
    {
        (Model, this.hands, this.chat, this.close, shown) = (model, hands, chat, close, chat.Now);
        Background = Worn.Brush(Use.Page);
        ask = new AskBox(model, hands, chat);
        (head, lost) = (new Part { Lost = ask.Enter }, new Part { Lost = ask.Enter });
        ask.Sent += () => isAtEnd = true;
        scroll = Rows.Scroll(turns);
        foreach (var high in (GridLength[])[GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto]) RowDefinitions.Add(new RowDefinition { Height = high });
        foreach (var (one, row) in (IEnumerable<(FrameworkElement, int)>)[(head, 0), (scroll, 1), (empty, 1), (lost, 2), (ask, 3)])
        {
            SetRow(one, row);
            Children.Add(one);
        }
        this.Named("问一问");
        scroll.ViewChanged += (_, _) =>
        {
            // 自己跟到底的时候，后面可能又长出来一截，只有真往回翻了才算不跟。
            if (scroll.VerticalOffset < last - 1) isAtEnd = false;
            if (scroll.VerticalOffset >= scroll.ScrollableHeight - 12) isAtEnd = true;
            last = scroll.VerticalOffset;
            See();
        };
        scroll.SizeChanged += (_, _) => Later();
        turns.SizeChanged += (_, _) => Later();
        chat.Changed += Look;
        chat.Assistant.Changed += Look;
        shown.Changed += Look;
        Look();
    }

    public void Leave()
    {
        chat.Changed -= Look;
        chat.Assistant.Changed -= Look;
        shown.Changed -= Look;
        foreach (var said in live.Select(one => one.View).OfType<SaidView>()) said.Leave();
    }

    public void Enter() => ask.Enter();

    /// <summary>退出键：正说着的先停。</summary>
    public bool Escape()
    {
        if (!chat.Now.IsRunning) return false;
        chat.Now.Stop();
        return true;
    }

    /// <summary>摆错了是界面的事，不能把正说着的那一句带断。</summary>
    private void Look() => _ = Model.Attempt(() =>
    {
        Build();
        return Task.CompletedTask;
    });

    private void Build()
    {
        if (shown != chat.Now)
        {
            shown.Changed -= Look;
            shown = chat.Now;
            shown.Changed += Look;
            foreach (var said in live.Select(one => one.View).OfType<SaidView>()) said.Leave();
            live.Clear();
            turns.Children.Clear();
            (isAtEnd, last) = (true, 0);
        }
        Head();
        Turns();
        if (reporting.Of(shown) is { } words) ask.Tell(words);
        Empty();
        Lost();
        ask.Look();
        Later();
    }

    // 最上面一排

    private void Head() => head.Show((shown.Name, chat.Assistant.Now, shown.Turns.Count == 0, Model.Doc), () =>
    {
        var pick = chat.Assistant.Now;
        Flat? outlineBtn = Model.Doc is not null
            ? Flat.Icon(Glyph.Outline, "切到大纲和链接", () =>
            {
                close();
                if (!hands.Memory.ShowsOutline) hands.Run(Does.Outline);
            }, 16).With(Small)
            : null;
        var name = Named(shown.Name, "以前的对话", 14, 600, Use.Ink);
        name.Click += (_, _) => ChatList.Show(name, Model, chat, Kept, ask.Enter);
        var speaks = pick is null ? null : Named(pick.Name.Length > 0 ? pick.Name : pick.Id, "换模型", 12.5, 400, Use.Ink2).With(it => (it.MaxWidth, it.HorizontalAlignment) = (150, HorizontalAlignment.Right));
        if (speaks is not null) speaks.Click += (_, _) => Models().Then(ask.Enter).ShowAt(speaks, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        var line = Make.Line("Auto,*,Auto,Auto,Auto", 2, outlineBtn, name, speaks, Flat.Icon(Glyph.NewChat, "新的对话", chat.Start, 18).With(Small), Flat.Icon(Glyph.Close, "收起", close, 18).With(Small));
        (line.Padding, line.Height) = (new Thickness(outlineBtn is null ? 10 : 6, 0, 8, 0), 42);
        return Make.Column(0, line, Make.Hairline());
    });

    private static void Small(Flat button) => (button.Width, button.Height) = (32, 30);

    /// <summary>一个名字，后面跟着小箭头。太长的让它缩，箭头一直看得见。</summary>
    private static Flat Named(string name, string tip, double size, int weight, Use use)
    {
        var words = Make.Words(name, Voice.Ui, size, weight, use);
        var line = Make.Line("Auto,Auto", 4, words, SideRow.Arrow(true, Use.Ink2, 14));
        line.Margin = new Thickness(8, 0, 6, 0);
        var button = new Flat(line, $"{tip}：{name}", () => { }) { Height = 30, HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false };
        ToolTipService.SetToolTip(button, tip);
        // 按钮照字宽，字最多这么宽。
        void Fit(double room) => words.MaxWidth = Math.Max(24, room - 34);
        button.Loaded += (_, _) => Fit(button.MaxWidth < 1000 ? button.MaxWidth : (button.Parent as Grid)?.ColumnDefinitions[0].ActualWidth ?? 200);
        if (button.Parent is null) button.EffectiveViewportChanged += (_, args) =>
        {
            if (button.MaxWidth > 1000 && button.Parent is Grid grid && grid.ColumnDefinitions[0].ActualWidth is > 1 and var wide) Fit(wide);
        };
        return button;
    }

    /// <summary>用过的先列出来，别的去设置里挑。</summary>
    private MenuFlyout Models()
    {
        var (own, now) = (chat.Assistant, chat.Assistant.Now);
        return Menus.Of([
            .. own.Setup.Used.Select(pick => Menus.Toggle($"{(pick.Name.Length > 0 ? pick.Name : pick.Id)}　{Shared.Provider(pick.Provider)?.Name}", (pick.Provider, pick.Id) == (now?.Provider, now?.Id), () => Turn(pick))),
            Menus.Split(), Menus.Item("别的模型…", Glyph.Settings, () => hands.PickModel())]);
    }

    private void Turn(Pick pick)
    {
        var wasOn = chat.Assistant.Sensing.IsOn;
        chat.Assistant.Use(pick);
        // 不是同一家就关了，这里看不见设置，要说一声。
        if (wasOn && !chat.Assistant.Sensing.IsOn) Model.Say("“意思相近的也找”跟着关了");
    }

    // 说过的

    private void Turns()
    {
        var all = shown.Turns;
        // 多半只是最后一条变了；重来的、合并来的，从不一样的地方起重摆。
        var same = 0;
        while (same < live.Count && same < all.Count && live[same].Id == all[same].Id) same++;
        for (var at = live.Count - 1; at >= same; at--)
        {
            (live[at].View as SaidView)?.Leave();
            turns.Children.RemoveAt(at);
            live.RemoveAt(at);
        }
        for (var at = 0; at < all.Count; at++)
        {
            if (at == live.Count)
            {
                FrameworkElement made = all[at] is Turn.Asked ? new AskedView() : new SaidView(this, chat);
                if (made is SaidView said) said.Grown += Grew;
                live.Add((all[at].Id, made));
                turns.Children.Add(made);
            }
            if (live[at].View is AskedView question) question.Show((Turn.Asked)all[at], Zoom);
            else ((SaidView)live[at].View).Show((Turn.Said)all[at], at == all.Count - 1, shown.IsRunning && at == all.Count - 1);
        }
    }

    /// <summary>上面的变高了，正看着的那几行停在原来的地方。</summary>
    private void Grew(SaidView view, double more)
    {
        if (!isAtEnd && view.ActualOffset.Y + 1 < scroll.VerticalOffset && Math.Abs(more) > 1) scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset + more), null, true);
        Later();
    }

    /// <summary>高矮都定下来了再看滚到哪里、露着哪几条。一起来的几件只做一次。</summary>
    public void Later()
    {
        if (isDue) return;
        isDue = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            isDue = false;
            if (isAtEnd && scroll.ScrollableHeight - scroll.VerticalOffset > 0.5) scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            See();
        });
    }

    private void See()
    {
        if (scroll.ActualHeight < 1) return;
        var (from, high) = (scroll.VerticalOffset, scroll.ActualHeight);
        foreach (var (_, view) in live)
        {
            if (view is SaidView said) said.See(from - said.ActualOffset.Y, from - said.ActualOffset.Y + high);
        }
    }

    // 没存进去

    private void Lost() => lost.Show(shown.Unsaved ?? "", () =>
    {
        if (shown.Unsaved is not { } why) return null;
        var words = Make.Words(why, Voice.Ui, 13, use: Use.Bad, leading: 1.45, lines: 4);
        Aloud.Follow(words, AutomationLiveSetting.Assertive);
        return Make.Line("*,Auto", 10, words, Press.Of("再试", () => _ = shown.Save())).With(it => it.Margin = new Thickness(18, 8, 14, 6));
    });

    // 还没说过话

    private void Empty()
    {
        var hasModel = chat.Assistant.Now is not null;
        var hasDoc = hands.HasJobs;
        empty.Show((hasModel, hasDoc, shown.Turns.Count == 0), () =>
        {
            if (shown.Turns.Count > 0) return null;
            if (!hasModel) return new Flat(Make.Words("先选一个模型", Voice.Ui, 15, 550, Use.Accent).With(it => it.Margin = new Thickness(16, 9, 16, 9)), "先选一个模型", () => hands.PickModel()) { HorizontalAlignment = HorizontalAlignment.Center };
            if (!hasDoc) return Make.Icon(Glyph.Chat, 40, Use.Ink3).With(it => it.HorizontalAlignment = HorizontalAlignment.Center);
            var rows = new Flow { Gap = 8, MaxWidth = 320, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var act in Acts.Jobs) rows.Children.Add(new Flat(Make.Words(act.Name, Voice.Ui, 13.5).With(it => it.Margin = new Thickness(12, 6, 12, 7)), act.Name, () => hands.Run(act)) { Background = Worn.Brush(Use.Sunk), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 9)), AllowFocusOnInteraction = false });
            return new Border { Child = rows, Padding = new Thickness(18) };
        });
    }

    // 回答里能点的

    /// <summary>编号跳到那一段；双链打开那一篇；站外的先问一句，那是模型写的，不是人写的。</summary>
    public void Follow(Goal goal) => _ = Model.Attempt(async () =>
    {
        if (goal.Target.StartsWith(Citing.Scheme, StringComparison.Ordinal))
        {
            if (int.TryParse(goal.Target.AsSpan(Citing.Scheme.Length), out var number)) chat.Go(number);
            return;
        }
        if (goal.IsExternal)
        {
            if (!Uri.TryCreate(goal.Target, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https" or "mailto")) throw new Trouble(TroubleCode.Other, $"打不开“{goal.Target}”");
            if (await Menus.Ask(XamlRoot, $"打开 {(link.Host.Length > 0 ? link.Host : link.OriginalString)}？", link.OriginalString, "打开")) await Launcher.LaunchUriAsync(link);
            return;
        }
        if (goal.Target.Length == 0) return;
        var cards = await chat.Follow(goal.Target);
        if (cards.Count == 0) throw new Trouble(TroubleCode.NotFound, $"找不到“{goal.Target}”");
        Model.Show(cards[0].Id, goal.Anchor);
    });

    public void Copy(string words)
    {
        Copier.Put(words);
        hands.Good("拷贝好了");
    }

    /// <summary>一条回答存成新的一篇，打开它。</summary>
    public async void Keep(Turn.Said said)
    {
        if (await chat.Keep(said)) Kept();
    }

    private void Kept() => hands.Good("存好了");

    /// <summary>去看提议改的那一篇。</summary>
    public void Look(Proposal one) => _ = Model.Attempt(() => Model.Open(new Where(one.Place, one.Path)));

    public void Insert(Turn.Said said)
    {
        if (chat.Insert(said)) hands.Good("放好了");
        else Model.Say(chat.CanInsert ? "正拼着字，打完再放" : "没有开着能写的一篇");
    }
}
