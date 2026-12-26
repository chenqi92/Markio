using System.Globalization;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui;

/// <summary>最底下一条：存得、同步得怎么样，光标在哪里，多少字，什么编码、换行，字多大。</summary>
internal sealed partial class StatusBar : Grid
{
    public const double Tall = 25;

    private readonly AppModel model;
    private readonly Hands hands;
    private readonly Border left = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel right = new() { Orientation = Orientation.Horizontal };
    private Editor? editor;
    private Flat? wordCountButton;
    private object? shownLeft, shownRight;

    /// <summary>在忙的那一下过了零点三秒才说。</summary>
    private bool isLong;

    public StatusBar(AppModel model, Hands hands)
    {
        (this.model, this.hands) = (model, hands);
        (Height, Background, Padding) = (Tall, Worn.Brush(Use.Bar), new Thickness(6, 0, 6, 0));
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var line = Make.Hairline(margin: new Thickness(-6, 0, -6, 0));
        line.VerticalAlignment = VerticalAlignment.Top;
        SetColumnSpan(line, 2);
        SetColumn(right, 1);
        foreach (var one in (UIElement[])[line, left, right]) Children.Add(one);
        model.StatusChanged += Look;
        model.Changed += Look;
        model.Moved += Turned;
        Turned();
    }

    public void Leave()
    {
        model.StatusChanged -= Look;
        model.Changed -= Look;
        model.Moved -= Turned;
        if (editor is not null) editor.Changed -= Look;
        editor = null;
    }

    /// <summary>换了一篇，或者这一篇刚读出来。</summary>
    public void Turned()
    {
        var now = model.EditorOf(model.Doc);
        if (now != editor)
        {
            if (editor is not null) editor.Changed -= Look;
            editor = now;
            if (editor is not null) editor.Changed += Look;
        }
        Look();
    }

    /// <summary>光标挪了、字变了：左下角摆源码/专注快捷开关，常规写作时收起行号编码与换行。</summary>
    public void Look()
    {
        var status = StatusLine.Of(model);
        var modeTuple = (status, editor?.Mode, editor?.Modes.Count, editor?.IsDim, editor?.Card.IsDoc);
        if (!Equals(modeTuple, shownLeft))
        {
            shownLeft = modeTuple;
            var leftRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            if (editor is { } leftEd)
            {
                if (leftEd.Modes.Count > 1)
                {
                    var isSource = leftEd.Mode != ViewMode.Page;
                    var modeBtn = new Flat(
                        Make.Icon(isSource ? Glyph.Lines : Glyph.Code, 14, isSource ? Use.Accent : Use.BarInk2),
                        isSource ? "切回排版视图" : "查看 Markdown 源码",
                        () => hands.Run(isSource ? Does.Page : Does.Source),
                        hasTip: true)
                    {
                        Width = 24, Height = Tall - 1, CornerRadius = new CornerRadius(4), AllowFocusOnInteraction = false,
                    };
                    leftRow.Children.Add(modeBtn);
                }
                if (leftEd.Card.IsDoc && leftEd.Mode != ViewMode.Source)
                {
                    var isFocus = leftEd.IsDim;
                    var focusBtn = new Flat(
                        Make.Icon(Glyph.Focus, 14, isFocus ? Use.Accent : Use.BarInk2),
                        isFocus ? "退出专注模式" : "开启专注模式",
                        () => hands.Run(Does.Focus),
                        hasTip: true)
                    {
                        Width = 24, Height = Tall - 1, CornerRadius = new CornerRadius(4), AllowFocusOnInteraction = false,
                    };
                    leftRow.Children.Add(focusBtn);
                }
            }
            if (status is not null)
            {
                UIElement statusEl = status.Mend is { } place
                    ? Button(status.Words, "去修", () => _ = hands.Adder.Mend(place, XamlRoot), Use.Need)
                    : Word(status.Words, status.Mood switch { StatusLine.Tone.Bad => Use.Bad, StatusLine.Tone.Need => Use.Need, _ => Use.BarInk2 }).With(it => ToolTipService.SetToolTip(it, status.Words));
                leftRow.Children.Add(statusEl);
            }
            left.Child = leftRow.Children.Count > 0 ? leftRow : null;
        }
        if (editor is { IsBusy: true } && !isLong) _ = Wait(editor);
        var caret = editor?.Caret;
        var facts = (caret, editor?.Count, editor?.Coding, editor?.Mode, editor?.Card.IsDoc, editor?.IsLocked, isBusy: isLong && editor is { IsBusy: true }, hands.Memory.Zoom);
        if (facts.Equals(shownRight)) return;
        shownRight = facts;
        right.Children.Clear();
        if (editor is { } own && caret is { } at)
        {
            var isCodeLike = own.Mode != ViewMode.Page || !own.Card.IsDoc;
            if (facts.isBusy)
            {
                right.Children.Add(new ProgressRing { Width = 12, Height = 12, MinWidth = 0, MinHeight = 0, Foreground = Worn.Brush(Use.BarInk2), VerticalAlignment = VerticalAlignment.Center });
                right.Children.Add(Button("停", "停下来", own.StopWork));
            }
            if (isCodeLike || at.Count > 1)
            {
                right.Children.Add(Button($"{at.Line}:{at.Column}", $"第 {at.Line} 行，第 {at.Column} 个字", () => hands.Run(Does.GoLine)));
            }
            if (at.Count > 1) right.Children.Add(Word($"{at.Count} 个光标"));

            var countLabel = at.Picked > 0
                ? $"选中 {Number(at.Picked)} / {Number(own.Count)} 字"
                : own.Card.IsDoc && own.Count >= 300
                    ? $"{Number(own.Count)} 字 · 约 {Math.Max(1, (own.Count + 399) / 400)} 分钟"
                    : $"{Number(own.Count)} 字";
            wordCountButton = Button(countLabel, "字数统计", ShowStats);
            right.Children.Add(wordCountButton);

            if (isCodeLike || own.Coding.Encoding != TextEncoding.Utf8)
            {
                right.Children.Add(Menu(Coding.Name(own.Coding.Encoding), $"编码 {Coding.Name(own.Coding.Encoding)}", () => Encodings(own)));
            }
            if (isCodeLike || own.Coding.Newline != Newline.Lf)
            {
                right.Children.Add(Menu(Coding.Name(own.Coding.Newline), $"换行 {Coding.Name(own.Coding.Newline)}", () => Newlines(own)));
            }
        }
        right.Children.Add(Menu(Zoom.Name(hands.Memory.Zoom), $"字的大小 {Zoom.Name(hands.Memory.Zoom)}", Sizes));
    }

    public void ShowStats()
    {
        if (editor is { } own && (wordCountButton ?? (FrameworkElement)this) is { } anchor)
        {
            StatsViews.ShowDocStats(anchor, own);
        }
    }

    private static string Number(int count) => count.ToString("N0", CultureInfo.InvariantCulture);

    private async Task Wait(Editor own)
    {
        await Task.Delay(300);
        isLong = own.IsBusy;
        if (isLong) Look();
        while (own.IsBusy) await Task.Delay(100);
        isLong = false;
        Look();
    }

    private static MenuFlyout Encodings(Editor own)
    {
        var all = Enum.GetValues<TextEncoding>();
        return Menus.Of([
            Menus.Sub("照别的编码重新读", null, all.Select(one => Menus.Item(Coding.Name(one), null, () => _ = own.Reread(one)))),
            Menus.Split(),
            .. own.IsLocked ? [] : all.Select(one => Menus.Toggle($"改存成 {Coding.Name(one)}", one == own.Coding.Encoding, () => _ = own.Recode(own.Coding with { Encoding = one })))]);
    }

    private static MenuFlyout Newlines(Editor own) => Menus.Of([.. ((Newline[])[Newline.Lf, Newline.CrLf]).Select(one =>
        Menus.Toggle($"改存成 {Coding.Name(one)}", one == own.Coding.Newline, () => _ = own.Recode(own.Coding with { Newline = one })).With(it => it.IsEnabled = !own.IsLocked))]);

    private MenuFlyout Sizes() => Menus.Of([.. Zoom.Steps.Select(step => Menus.Toggle(Zoom.Name(step), Math.Abs(step - hands.Memory.Zoom) < 0.001, () => hands.Scale(step)))]);

    private static TextBlock Word(string text, Use use = Use.BarInk2)
    {
        var words = Make.Words(text, Voice.Ui, 11.5, use: use);
        Typography.SetNumeralAlignment(words, FontNumeralAlignment.Tabular);
        words.Margin = new Thickness(8, 0, 8, 0);
        return words;
    }

    private static Flat Button(string text, string name, Action act, Use use = Use.BarInk2) =>
        new(Word(text, use), name, act) { Height = Tall - 1, Margin = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(3), AllowFocusOnInteraction = false, VerticalAlignment = VerticalAlignment.Bottom };

    private static Flat Menu(string text, string name, Func<MenuFlyout> menu)
    {
        var button = Button(text, name, () => { });
        button.Click += (_, _) => menu().ShowAt(button);
        return button;
    }
}
