using Markio.Design;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Markio.Ui.Find;

/// <summary>正文上面那一条：在这一篇里找和换。三种看法共用。</summary>
internal sealed partial class FindBar : Grid
{
    private readonly Editor editor;
    private readonly Finding finding;
    private readonly LineField words, filler;
    private readonly ContentControl options = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center }, tools = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center }, second = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock summary;
    private readonly Grid below;

    /// <summary>关上以后，光标回正文。</summary>
    public Action Closed { get; init; } = () => { };

    public FindBar(Editor editor)
    {
        (this.editor, finding) = (editor, editor.Finding);
        (Background, RowSpacing, Padding) = (Worn.Brush(Use.Bar), 6, new Thickness(12, 7, 10, 7));
        words = new LineField("查找", options) { MinWidth = 180, Press = (key, isShift) => key switch
        {
            VirtualKey.Enter => Go(isShift),
            VirtualKey.Down => Go(isBackward: false),
            VirtualKey.Up => Go(isBackward: true),
            VirtualKey.Escape => Shut(),
            _ => false,
        } };
        filler = new LineField("换成") { MinWidth = 180, Press = (key, _) => key switch { VirtualKey.Enter => Replace(), VirtualKey.Escape => Shut(), _ => false } };
        words.Typed += now => finding.Query = finding.Query with { Words = now };
        filler.Typed += now => finding.Filler = now;
        summary = Make.Digits("", 12.5, Use.Ink2);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = Make.Line("*,Auto,Auto", 10, words, summary, tools);
        below = Make.Line("*,Auto", 10, filler, second);
        SetRow(below, 1);
        Children.Add(top);
        Children.Add(below);
        var line = Make.Hairline(margin: new Thickness(-12, 0, -10, -7));
        (line.VerticalAlignment, Visibility) = (VerticalAlignment.Bottom, Visibility.Collapsed);
        SetRowSpan(line, 2);
        Children.Add(line);
        this.Named("在这一篇里查找");
        finding.Changed += Look;
        editor.Changed += Look;
        Look();
    }

    public void Leave()
    {
        finding.Changed -= Look;
        editor.Changed -= Look;
    }

    public void Open(bool isReplacing)
    {
        finding.Open(isReplacing);
        (words.Text, filler.Text) = (finding.Query.Words, finding.Filler);
        Look();
        // 要找的已经有了，直接写换成什么。
        if (isReplacing && finding.IsReplacing && words.Text.Length > 0) filler.Enter();
        else words.Enter();
    }

    private bool Go(bool isBackward)
    {
        finding.Go(isBackward);
        return true;
    }

    private bool Replace()
    {
        _ = editor.Model.Attempt(finding.Replace);
        return true;
    }

    private bool Shut()
    {
        finding.Close();
        Closed();
        return true;
    }

    private object? shown;

    private void Look()
    {
        Visibility = finding.IsShown ? Visibility.Visible : Visibility.Collapsed;
        if (!finding.IsShown) return;
        summary.Text = finding.Summary;
        summary.Foreground = Worn.Brush(finding.Failure is null ? Use.Ink2 : Use.Bad);
        ToolTipService.SetToolTip(summary, finding.Failure);
        summary.MaxWidth = 260;
        var isReplacing = finding.IsReplacing && !editor.IsLocked;
        var now = (finding.Query with { Words = "" }, finding.Scope is not null, finding.Hits.Count > 0, finding.At is not null, isReplacing, editor.IsLocked, editor.Mode, finding.Failure is null);
        if (now.Equals(shown)) return;
        shown = now;
        var hasHits = finding.Hits.Count > 0;
        options.Content = Make.Row(1, QueryOptions.Of(finding.Query, next => finding.Query = next with { Words = words.Text }),
            Lit(Glyph.Within, "只在选中的里面找", finding.Scope is not null, () => _ = editor.Model.Attempt(finding.ToggleScope)));
        tools.Content = Make.Row(2,
            Turned(Glyph.Next, -90, Acts.One(Does.FindBefore).Tip, () => finding.Go(isBackward: true)).With(it => it.IsEnabled = hasHits),
            Turned(Glyph.Next, 90, Acts.One(Does.FindNext).Tip, () => finding.Go(isBackward: false)).With(it => it.IsEnabled = hasHits),
            editor.Mode == ViewMode.Page ? null : Lit(Glyph.Todo, "找到的都选上", false, () =>
            {
                finding.PickAll();
                Closed();
            }).With(it => it.IsEnabled = hasHits),
            editor.IsLocked ? null : Lit(Glyph.Swap, Acts.One(Does.Replace).Tip, isReplacing, () =>
            {
                finding.IsReplacing = !finding.IsReplacing;
                Look();
                if (finding.IsReplacing) filler.Enter();
            }),
            Lit(Glyph.Close, "关上（Esc）", false, () => Shut()));
        below.Visibility = isReplacing ? Visibility.Visible : Visibility.Collapsed;
        second.Content = Make.Row(6,
            SearchPane.Small("替换", () => Replace()).With(it => it.IsEnabled = finding.At is not null),
            SearchPane.Small("全部替换", () => _ = editor.Model.Attempt(finding.ReplaceAll)).With(it => it.IsEnabled = hasHits));
    }

    private static Flat Lit(Glyph glyph, string name, bool isOn, Action act) =>
        SideRow.Lit(Make.Icon(glyph, 16, isOn ? Use.WashInk : Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), name, isOn, act, 28, Use.Wash);

    private static Flat Turned(Glyph glyph, double angle, string name, Action act)
    {
        var icon = Make.Icon(glyph, 19);
        (icon.HorizontalAlignment, icon.RenderTransformOrigin, icon.RenderTransform) = (HorizontalAlignment.Center, new Windows.Foundation.Point(0.5, 0.5), new RotateTransform { Angle = angle });
        return SideRow.Lit(icon, name, false, act, 28);
    }
}
