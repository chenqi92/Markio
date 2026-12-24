using Markio.Chat;
using Markio.Design;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Markio.Ui.Chat;

/// <summary>设置里“模型”那一节：哪一家、地址、密钥、哪个模型、试一下。</summary>
internal sealed partial class ModelsPart : StackPanel
{
    internal const double High = 34;

    private readonly AppModel model;
    private readonly Assistant assistant;
    private readonly Part key = new() { Stays = true }, pick = new() { Stays = true }, trying = new(), outcome = new();
    private Provider? provider;
    private bool hasKey, isChanging;
    private (bool IsRunning, string? Words, bool IsGood) tried;
    private LineField? address;
    private Flat? list;

    public ModelsPart(AppModel model, Assistant assistant)
    {
        (this.model, this.assistant, Spacing) = (model, assistant, 0);
        provider = assistant.Now is { } now ? Shared.Provider(now.Provider) : null;
        Build();
        Learn();
    }

    /// <summary>键盘停在头一格上。</summary>
    public void Enter() => (FocusManager.FindFirstFocusableElement(this) as Control)?.Focus(FocusState.Programmatic);

    // 摆

    internal static Pair Row(string name, FrameworkElement what) => new(name, what, isTop: true);

    /// <summary>点了往下列的一格。</summary>
    internal static Flat Opens(string words, string name, bool isSet)
    {
        var line = Make.Line("*,Auto", 6, Make.Words(words, Voice.Ui, 14, use: isSet ? Use.Ink : Use.Ink2), SideRow.Arrow(true, Use.Ink2, 15));
        line.Padding = new Thickness(12, 0, 9, 0);
        return new Flat(line, $"{name}：{words}", () => { }) { Height = High, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Worn.Brush(Use.Sunk), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 9)) };
    }

    /// <param name="isTurning">换了一家：格子是新的，光标还给它，键盘接着走。</param>
    private void Build(bool isTurning = false)
    {
        Children.Clear();
        address = null;
        var home = Opens(provider?.Name ?? "不用模型", "用哪一家", provider is not null);
        home.Click += (_, _) => Menus.Of([
            Menus.Toggle("不用模型", provider is null, () => Turn(null)), Menus.Split(),
            .. Shared.Providers.Select(one => Menus.Toggle(one.Name, one == provider, () => Turn(one)))]).ShowAt(home, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        if (isTurning) home.Loaded += (_, _) => home.Focus(FocusState.Programmatic);
        Children.Add(Row("用哪一家", home));
        if (provider is not { } own) return;
        if (own.Local)
        {
            address = new LineField("http://192.168.1.10:8080/v1", null, 14, High) { Text = assistant.BaseOf(own), Press = (key, _) => key == VirtualKey.Enter && Settle() };
            address.Box.Named("地址");
            address.Box.LostFocus += (_, _) => Settle();
            Children.Add(Row("地址", address));
        }
        foreach (var one in (UIElement[])[key, pick, trying]) Children.Add(one);
        Key();
        Pick();
        Trying();
    }

    /// <summary>换一家。填过的密钥、地址都还记着。</summary>
    private void Turn(Provider? next)
    {
        if (next == provider) return;
        (provider, isChanging, hasKey, tried) = (next, false, false, default);
        if (next is null) assistant.Rest();
        // 换回用过的那一家，接着用上次那个模型。
        else if (assistant.Setup.Used.FirstOrDefault(one => one.Provider == next.Id) is { } last) assistant.Use(last);
        Build(isTurning: true);
        Learn();
    }

    private void Learn() => _ = model.Attempt(async () =>
    {
        if (provider is not { } own) return;
        var has = await assistant.HasKey(own.Id);
        if (own != provider) return;
        hasKey = has;
        Key();
        Pick();
        Trying();
    });

    /// <summary>地址写好了。</summary>
    private bool Settle()
    {
        if (provider is not { } own || address is null || address.Text.Trim() == assistant.BaseOf(own)) return true;
        assistant.SetBase(own, address.Text.Trim());
        (tried, isChanging) = (default, false);
        Pick();
        Trying();
        // 密钥跟着地址走，新地址填过没有要再看一眼。
        Learn();
        return true;
    }

    // 密钥

    private void Key()
    {
        if (provider is not { } own) return;
        key.Show((own.Id, hasKey, isChanging), () =>
        {
            if (hasKey && !isChanging)
            {
                var change = Press.Of("换一个", () =>
                {
                    isChanging = true;
                    Key();
                });
                var drop = Press.Of("删掉", () => _ = model.Attempt(async () =>
                {
                    await assistant.DropKey(own);
                    tried = default;
                    Learn();
                }));
                return Row("密钥", Make.Line("*,Auto,Auto", 8, Make.Row(6, Make.Icon(Glyph.Check, 17, Use.Ok), Make.Words("填好了", Voice.Ui, 14, use: Use.Ink2)), change, drop).With(it => it.MinHeight = High));
            }
            var secret = new PasswordBox { Height = High, PlaceholderText = own.Keyless ? "可以不填" : "" }.Named("密钥");
            var keep = Press.Of("存", Keep).With(it => (it.IsEnabled, it.Height) = (false, High - 2));
            secret.PasswordChanged += (_, _) => keep.IsEnabled = secret.Password.Trim().Length > 0;
            secret.KeyDown += (_, args) =>
            {
                if (args.Key != VirtualKey.Enter || !keep.IsEnabled) return;
                args.Handled = true;
                Keep();
            };
            if (isChanging) secret.Loaded += (_, _) => secret.Focus(FocusState.Programmatic);
            var get = own.Keys is { } link ? new Flat(Make.Words($"去 {new Uri(link).Host} 拿一个", Voice.Ui, 13, use: Use.Accent).With(it => it.Margin = new Thickness(4, 3, 4, 3)), "去拿密钥", () => _ = Launcher.LaunchUriAsync(new Uri(link))) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 4, 0, 0) } : null;
            return Row("密钥", Make.Column(0, Make.Line("*,Auto", 8, secret, keep), get));

            void Keep() => _ = model.Attempt(async () =>
            {
                await assistant.SetKey(own.Id, secret.Password);
                (isChanging, tried, hasKey) = (false, default, true);
                Key();
                Pick();
                Trying();
                // 下一步就是挑模型。
                list?.Focus(FocusState.Programmatic);
            });
        });
    }

    // 哪个模型

    private void Pick()
    {
        if (provider is not { } own) return;
        var now = assistant.Now is { } one && one.Provider == own.Id ? one : null;
        var isReady = hasKey || own.Keyless;
        // 照能不能点来记：正点着它的时候换了地址，格子不能换成新的。
        pick.Show((own.Id, now, isReady), () =>
        {
            var drop = Opens(now is null ? "挑一个" : now.Name.Length > 0 ? now.Name : now.Id, "模型", now is not null);
            drop.IsEnabled = isReady;
            list = drop;
            drop.Click += (_, _) =>
            {
                Settle();
                Names(drop, own, now?.Id);
            };
            return Row("模型", drop);
        });
    }

    private void Names(Flat at, Provider own, string? now) => NameList.Show(at, now, isAgain => assistant.Names(own, isAgain), one =>
    {
        assistant.Use(new Pick(own.Id, one.Id, one.Name, one.Context));
        tried = default;
        Pick();
        Trying();
    });

    // 试一下

    private void Trying()
    {
        if (provider is not { } own) return;
        var isReady = assistant.Now?.Provider == own.Id && (hasKey || own.Keyless);
        // 家里的机器多半没有加密，要知道；本机自己和自己说话不算。
        var isOpen = Uri.TryCreate(assistant.BaseOf(own), UriKind.Absolute, out var link) && link.Scheme == "http" && !link.IsLoopback;
        // 按钮留着，只换后面那几个字：刚按过它，键盘还停在上面。
        trying.Show((own.Id, isReady, isOpen), () =>
        {
            var note = isOpen ? Make.Line("19,*", 8, Make.Icon(Glyph.Unlocked, 17, Use.Need).With(it => it.VerticalAlignment = VerticalAlignment.Top), Make.Words("这个地址没有加密，密钥和笔记会被同一网络里的人看到", Voice.Ui, 13, use: Use.Need, leading: 1.4, lines: 3)) : null;
            if (!isReady) return note is null ? null : Row("", note);
            (outcome.Parent as Panel)?.Children.Remove(outcome);
            return Row("", Make.Column(8, Make.Line("Auto,*", 12, Press.Of("试一下", Try), outcome), note));
        });
        outcome.Show(tried, () =>
        {
            if (tried.IsRunning) return new ProgressRing { Width = 16, Height = 16, MinWidth = 0, MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Left, Foreground = Worn.Brush(Use.Accent) };
            if (tried.Words is not { } said) return null;
            var words = Make.Words(said, Voice.Ui, 13.5, use: tried.IsGood ? Use.Ok : Use.Bad, leading: 1.4, lines: 4);
            Aloud.Follow(words);
            return words;
        });
    }

    private void Try() => _ = model.Attempt(async () =>
    {
        if (tried.IsRunning) return;
        // 试的时候也是往那里发，头一次照样先问。
        var route = await assistant.Route();
        if (assistant.NeedsAsking(route))
        {
            if (model.Chat is null || !await model.Chat.Consent(route)) return;
            assistant.Allow(route);
        }
        tried = (true, null, false);
        Trying();
        var why = await assistant.Try();
        tried = (false, why ?? "通了", why is null);
        Trying();
    });
}
