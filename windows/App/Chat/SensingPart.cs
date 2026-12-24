using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui.Chat;

/// <summary>设置里“意思相近的也找”：开关、哪个模型算、算到哪里了。</summary>
internal sealed partial class SensingPart : StackPanel
{
    private readonly AppModel model;
    private readonly Assistant assistant;
    private readonly Sensing sensing;
    private readonly Part choice = new();
    private readonly Pair state;
    private readonly TextBlock said = Make.Words("", Voice.Ui, 13.5, leading: 1.4, lines: 3);
    private readonly Button act;
    private Flat? drop;
    /// <summary>没关成、没开成，开关要弹回去。</summary>
    private readonly Action look;

    private Provider provider;

    /// <summary>点了开，模型还没挑好。</summary>
    private bool isChoosing;

    /// <summary>上次摆的时候开着没有，停在半路是为什么。</summary>
    private bool wasOn;
    private string? fault;

    public SensingPart(AppModel model, Assistant assistant)
    {
        (this.model, this.assistant, sensing) = (model, assistant, assistant.Sensing);
        provider = All.FirstOrDefault(one => one.Id == assistant.Setup.Senses?.Provider) ?? All.FirstOrDefault(one => one.Id == assistant.Now?.Provider) ?? All.First(one => one.Local);
        Children.Add(SettingsDialog.Picks("意思相近的也找", [(false, "关"), (true, "开")], () => sensing.IsOn || isChoosing, isOn => _ = model.Attempt(() => Turn(isOn)), out look));
        Children.Add(choice);
        act = Press.Of("停", Act);
        state = ModelsPart.Row("", Make.Line("*,Auto", 8, said, act).With(it => it.MinHeight = ModelsPart.High));
        Children.Add(state);
        Loaded += (_, _) =>
        {
            sensing.Changed += Follow;
            Choice();
            State();
        };
        Unloaded += (_, _) => sensing.Changed -= Follow;
    }

    /// <summary>上面选了“不用模型”，这里也跟着关。</summary>
    private void Follow()
    {
        if (wasOn != sensing.IsOn)
        {
            look();
            Choice();
        }
        State();
    }

    /// <summary>另一种说法的那一家没有这一样。</summary>
    private static IEnumerable<Provider> All => Shared.Providers.Where(one => one.Wire == Wire.Completions);

    private async Task Turn(bool isOn)
    {
        if (!isOn && sensing.IsOn)
        {
            var (done, _) = sensing.Progress;
            if (done > 0 && !await Menus.Ask(XamlRoot, "关掉？", $"算好的 {done:N0} 段会删掉，再开要重新算", "关"))
            {
                look();
                return;
            }
            await sensing.Clear();
        }
        isChoosing = isOn && !sensing.IsOn;
        look();
        Choice();
        State();
    }

    private void Choice() => choice.Show((sensing.IsOn || isChoosing, provider, assistant.Setup.Senses), () =>
    {
        if (!sensing.IsOn && !isChoosing) return null;
        var home = ModelsPart.Opens(provider.Name, "用哪一家算", true);
        home.Click += (_, _) => Menus.Of([.. All.Select(one => Menus.Toggle(one.Name, one == provider, () =>
        {
            provider = one;
            Choice();
        }))]).ShowAt(home, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        var now = assistant.Setup.Senses is { } pick && pick.Provider == provider.Id ? pick : null;
        drop = ModelsPart.Opens(now is null ? "挑一个" : now.Name.Length > 0 ? now.Name : now.Id, "算意思的模型", now is not null);
        drop.Click += (at, args) => NameList.Show((Flat)at, now?.Id, _ => assistant.Senses(provider), one => _ = model.Attempt(() => Start(new Pick(provider.Id, one.Id, one.Name, one.Context))));
        return ModelsPart.Row("", Make.Line("2*,3*", 8, home, drop));
    });

    private async Task Start(Pick pick)
    {
        var route = await assistant.Route(pick);
        // 这一次发的是整个库，和问一句不一样，换一次问一次。
        if (!await Menus.Ask(XamlRoot, $"整个库的字会发到 {route.Host}", null, "开")) return;
        isChoosing = false;
        _ = sensing.Use(pick, route);
        look();
        Choice();
        State();
    }

    /// <summary>一秒变几次，只换字：整行重搭的话，停在“停”上的键盘会跑到对话框底下去。</summary>
    private void State()
    {
        wasOn = sensing.IsOn;
        state.Visibility = sensing.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (!sensing.IsOn) return;
        var (done, total) = sensing.Progress;
        // 有几段对面没肯算的，不能说都算好了。
        var isDone = !sensing.IsRunning && sensing.Fault is null && !sensing.IsPaused && done >= total;
        said.Text = sensing.Fault ?? (isDone ? $"{total:N0} 段都算好了" : total == 0 ? "正在看有哪些段落" : $"{(sensing.IsPaused ? "停在" : "算了")} {done:N0} / {total:N0} 段");
        said.Foreground = Worn.Brush(sensing.Fault is not null ? Use.Bad : isDone ? Use.Ok : Use.Ink2);
        // 数字一直在变，不一声声念；停在半路才念。
        AutomationProperties.SetLiveSetting(said, sensing.Fault is null ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite);
        if (sensing.Fault is not null && sensing.Fault != fault) Aloud.Tell(said);
        fault = sensing.Fault;
        act.Content = sensing.IsRunning ? "停" : sensing.Fault is null ? "接着算" : "再试";
        if (isDone && act.FocusState != FocusState.Unfocused) drop?.Focus(FocusState.Programmatic);
        act.Visibility = isDone ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Act()
    {
        if (sensing.IsRunning) sensing.Pause();
        else _ = sensing.Restart();
    }
}
