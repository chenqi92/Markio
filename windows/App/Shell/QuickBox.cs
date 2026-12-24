using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;
using Span = Markio.Text.Span;

namespace Markio.Ui;

/// <summary>快速打开：窗口中间偏上一个框，打几个字，回车打开。<c>&gt;</c> 做一件事，<c>:</c> 第几行，<c>#</c> 哪一节，<c>@</c> 标签。</summary>
internal sealed partial class QuickBox : Grid
{
    private const double Row = 34;
    private const int Most = 11;

    private readonly AppModel model;
    private readonly Hands hands;
    private readonly QuickOpen open;
    private readonly IReadOnlyList<Act> acts;
    private readonly LineField words;
    private readonly FixedRows rows = new(Row);
    private readonly Border panel;
    private readonly Action close;
    private IReadOnlyList<QuickItem> found = [];
    private int on;

    public QuickBox(AppModel model, Hands hands, string first, Action close)
    {
        (this.model, this.hands, this.close) = (model, hands, close);
        // 现在做不了的不列出来。
        acts = [.. Acts.All.Where(act => act.Can(model))];
        open = new QuickOpen(model, [.. acts.Select(act => act.Name)]);
        words = new LineField("打开一篇", null, 17, 48, hasEdge: false) { Press = (key, _) => Press(key), Text = first };
        words.Padding = new Thickness(17, 0, 12, 0);
        words.Typed += now => _ = Look(now);
        var line = Make.Hairline();
        Grid.SetRow(line, 1);
        Grid.SetRow(rows, 2);
        var inside = new Grid { Children = { words, line, rows } };
        foreach (var high in (GridLength[])[GridLength.Auto, GridLength.Auto, GridLength.Auto]) inside.RowDefinitions.Add(new RowDefinition { Height = high });
        rows.Margin = new Thickness(0, 6, 0, 6);
        panel = new Border
        {
            Child = inside, Background = Worn.Brush(Use.Raised), BorderBrush = Worn.Brush(Use.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12)), VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center, Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 36),
        };
        Background = Worn.Brush(Tone.Black.Faded(0));
        Children.Add(panel);
        this.Named("快速打开");
        SizeChanged += (_, args) => (panel.Width, panel.Margin) = (Math.Min(600, args.NewSize.Width - 32), new Thickness(0, Math.Min(110, args.NewSize.Height * 0.12), 0, 0));
        Tapped += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, this)) close();
        };
        words.Loaded += (_, _) =>
        {
            words.Enter();
            // 带着记号进来的，接着打。
            words.Box.Select(words.Text.Length, 0);
        };
        _ = Look(first);
    }

    private async Task Look(string now)
    {
        if (await open.Look(now) is not { } next) return;
        (found, on) = (next, 0);
        Build();
    }

    private void Build()
    {
        rows.Height = Math.Min(found.Count, Most) * Row;
        rows.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        rows.Show(found.Count, at => (found[at], at == on), at => Line(found[at], at));
    }

    private Flat Line(QuickItem item, int at)
    {
        var isOn = at == on;
        var (soft, ink) = isOn ? (Use.WashInk, Use.WashInk) : (Use.Ink2, Use.Ink);
        (Glyph? glyph, string name, Values<Span> marks, string end) = item switch
        {
            QuickItem.File it => (SideRow.GlyphOf(FileNode.KindOf(it.Where?.Path ?? it.Note)), it.Name, it.Marks, it.Note),
            QuickItem.Create it => (Glyph.Add, $"新建“{it.Name}”", default, model.PlaceOf(it.Place)?.Name ?? ""),
            QuickItem.Act it => (acts[it.At].Glyph, it.Name, it.Marks, acts[it.At].Label ?? ""),
            QuickItem.Line it => (Glyph.Next, it.Column > 1 ? $"第 {it.Row} 行第 {it.Column} 个字" : $"第 {it.Row} 行", default, ""),
            QuickItem.Section it => (Glyph.Heading, it.Heading.Text, it.Marks, ""),
            QuickItem.Tag it => (Glyph.Tag, it.Name, it.Marks, $"{it.Count} 篇"),
            _ => (Glyph.Doc, "", default, ""),
        };
        var title = Make.Words(name, Voice.Ui, 14.5, isOn ? 600 : 400, ink);
        if (marks.Count > 0)
        {
            var light = new TextHighlighter { Background = Worn.Brush(Tone.White.Faded(0)), Foreground = Worn.Brush(isOn ? Use.WashInk : Use.Accent) };
            foreach (var mark in marks) light.Ranges.Add(new TextRange { StartIndex = mark.Start, Length = mark.Length });
            title.TextHighlighters.Add(light);
        }
        var note = Make.Words(end, Voice.Ui, 12.5, use: soft);
        note.TextAlignment = TextAlignment.Right;
        var line = Make.Line("20,Auto,*", 10, glyph is null ? null : Make.Icon(glyph, 18, soft), title, note);
        line.ColumnDefinitions[1].MaxWidth = Math.Max(120, panel.Width * 0.62);
        line.Padding = new Thickness(11, 0, 12, 0);
        if (item is QuickItem.Section { Heading.Level: var level }) line.Padding = new Thickness(11 + 14 * (level - 1), 0, 12, 0);
        var row = new Flat(line, $"{name} {end}", () =>
        {
            on = at;
            Pick(IsHeld);
        }) { Margin = new Thickness(6, 0, 6, 0), IsTabStop = false, AllowFocusOnInteraction = false };
        if (isOn) row.Background = Worn.Brush(Use.Wash);
        // 外面那一层定宽，里面缩进去一点。
        return row;
    }

    private bool Press(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Down or VirtualKey.Up:
                if (found.Count > 0) on = (on + (key == VirtualKey.Down ? 1 : found.Count - 1)) % found.Count;
                break;
            case VirtualKey.PageDown or VirtualKey.PageUp:
                on = Math.Clamp(on + (key == VirtualKey.PageDown ? Most - 1 : 1 - Most), 0, Math.Max(0, found.Count - 1));
                break;
            case VirtualKey.Enter: Pick(IsHeld); return true;
            case VirtualKey.Escape: return this.After(close);
            default: return false;
        }
        Build();
        rows.Reveal(on);
        return true;
    }

    private static bool IsHeld => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <param name="isApart">按着 Ctrl：文件在新窗口里打开。</param>
    private void Pick(bool isApart)
    {
        if (on >= found.Count) return;
        var item = found[on];
        // 连按两下回车的，第二下不再做一遍。
        found = [];
        close();
        if (isApart && item is QuickItem.File file)
        {
            if (file.Where is { } goal) hands.Apart(goal);
            else if (file.Doc is { } id) hands.Apart(id);
            return;
        }
        _ = model.Attempt(async () =>
        {
            switch (item)
            {
                case QuickItem.Act it: hands.Run(acts[it.At]); break;
                case QuickItem.File { Where: { } own }: await hands.Open(own); break;
                default: await open.Pick(item); break;
            }
        });
    }
}
