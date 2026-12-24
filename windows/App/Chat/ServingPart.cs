using Markio.Chat;
using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Chat;

/// <summary>设置里给别的 AI 工具开的那个口子：开关、能直接贴走的配置、换令牌。</summary>
internal sealed partial class ServingPart : StackPanel
{
    private readonly AppModel model;
    private readonly Serving serving;
    private readonly Part more = new();
    private readonly TextBlock said = Make.Words("", Voice.Ui, 13, use: Use.Ok);

    public ServingPart(AppModel model, Assistant assistant)
    {
        (this.model, serving) = (model, assistant.Serving);
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        Children.Add(SettingsDialog.Picks("给别的 AI 工具用", [(false, "关"), (true, "开")], () => assistant.Setup.Serves, isOn => _ = model.Attempt(() => serving.Turn(isOn))));
        Children.Add(more);
        Loaded += (_, _) =>
        {
            serving.Changed += Build;
            Build();
        };
        Unloaded += (_, _) => serving.Changed -= Build;
    }

    private void Build() => more.Show((serving.IsOpen, serving.Fault, serving.Address), () =>
    {
        FrameworkElement? what = serving.Fault is { } fault
            ? Make.Column(8, Make.Words(fault, Voice.Ui, 13.5, use: Use.Bad, leading: 1.4, lines: 3), Press.Of("换一个端口", () => _ = model.Attempt(serving.Elsewhere)).With(it => it.HorizontalAlignment = HorizontalAlignment.Left))
            : !serving.IsOpen ? null
            : Make.Column(8, Make.Words(serving.Address, Voice.Mono, 13, use: Use.Ink2).With(it => it.IsTextSelectionEnabled = true),
                Make.Line("Auto,Auto,*", 8, Press.Of("拷贝配置", () => _ = model.Attempt(Copy)), Press.Of("换令牌", () => _ = model.Attempt(Renew)), said));
        return what is null ? null : Make.Line("*,340", 12, null, what).With(it => it.Margin = new Thickness(0, 10, 0, 0));
    });

    private async Task Copy()
    {
        Copier.Put(await serving.Config(), isSecret: true);
        said.Text = "拷贝好了";
    }

    private async Task Renew()
    {
        if (!await Menus.Ask(XamlRoot, "换令牌？", "用着旧令牌的工具会连不上，要重新贴一次配置", "换")) return;
        await serving.Renew();
        said.Text = "换好了";
    }
}
