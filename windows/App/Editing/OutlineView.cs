using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Editing;

/// <summary>正文右边一栏：这一篇有哪些小节，谁提到了它。窗口窄的时候浮出来。</summary>
internal sealed partial class OutlineView : Grid
{
    public const double Wide = 240;

    private readonly Editor editor;
    private readonly Hands hands;
    private readonly Action done;
    private readonly StackPanel headings = new(), links = new(), mentions = new() { Margin = new Thickness(0, 16, 0, 0) };
    private object? shown;

    /// <param name="done">点过一样了，浮着的收起来。</param>
    public OutlineView(Editor editor, Hands hands, Action done)
    {
        (this.editor, this.hands, this.done) = (editor, hands, done);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var header = BuildHeader();
        var scroll = Rows.Scroll(Make.Column(0, headings, links, mentions).With(it => it.Padding = new Thickness(8, 12, 8, 24)));
        SetRow(scroll, 1);
        Children.Add(header);
        Children.Add(scroll);
        this.Named("大纲和链接");
        editor.Changed += Look;
        editor.Model.Changed += Fetch;
        Look();
        Fetch();
    }

    private StackPanel BuildHeader()
    {
        var activeTab = new Border
        {
            Child = Make.Words("大纲", Voice.Ui, 12, 600, Use.WashInk),
            Padding = new Thickness(9, 3, 9, 3.5),
            CornerRadius = new CornerRadius(6),
            Background = Worn.Brush(Use.Wash),
        };
        UIElement tabs = activeTab;
        if (editor.Model.Assistant is not null)
        {
            var chatTab = new Flat(
                Make.Words("助手", Voice.Ui, 12, 500, Use.Ink2).With(t => t.Margin = new Thickness(9, 3, 9, 3.5)),
                "切到助手",
                () =>
                {
                    done();
                    hands.ShowChat(true);
                })
            {
                CornerRadius = new CornerRadius(6), AllowFocusOnInteraction = false,
            };
            tabs = new Border
            {
                Child = Make.Row(2, activeTab, chatTab),
                Padding = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = Worn.Brush(Use.Sunk),
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        var closeBtn = Flat.SmallIcon(Glyph.Close, "收起大纲", () =>
        {
            done();
            if (hands.Memory.ShowsOutline) hands.Run(Does.Outline);
        }, 15);
        var row = Make.Line("*,Auto", 4, tabs, closeBtn);
        (row.Padding, row.Height) = (new Thickness(10, 0, 6, 0), 38);
        return Make.Column(0, row, Make.Hairline());
    }

    public void Leave()
    {
        editor.Changed -= Look;
        editor.Model.Changed -= Fetch;
    }

    private static TextBlock Title(string name) => Make.Words(name, Voice.Ui, 12, 600, Use.Ink2).With(it => it.Margin = new Thickness(8, 0, 8, 6));

    /// <summary>光标在哪一节，那一节垫着底色。</summary>
    public void Look()
    {
        var (all, at) = (editor.Headings, editor.Selected.Start);
        var own = all.ToList().FindLastIndex(one => one.Range.Start <= at);
        var now = ((Values<(string, int)>)[.. all.Select(one => (one.Text, one.Level))], own);
        if (now.Equals(shown)) return;
        shown = now;
        headings.Children.Clear();
        links.Margin = new Thickness(0, 16, 0, 0);
        headings.Children.Add(Title("大纲"));
        if (all.Count == 0)
        {
            headings.Children.Add(Make.Words("还没有标题", Voice.Ui, 13, use: Use.Ink3).With(it => it.Margin = new Thickness(8, 2, 8, 4)));
            return;
        }
        var least = all.Min(one => one.Level);
        for (var index = 0; index < all.Count; index++)
        {
            var row = Row(all[index], index, index == own, least);
            headings.Children.Add(row);
            // 正写着的那一节滚到看得见，摆好了才知道在哪里。
            if (index == own) row.Loaded += (_, _) => row.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
    }

    private Flat Row(Heading heading, int index, bool isOn, int least)
    {
        var words = Make.Words(heading.Text.Length == 0 ? "（空的）" : heading.Text, Voice.Ui, 13.5, isOn ? 600 : 400, isOn ? Use.WashInk : Use.Ink, 1.35, lines: 2);
        words.Margin = new Thickness(8 + 14 * (heading.Level - least), 4, 8, 4);
        var row = new Flat(words, heading.Text, () =>
        {
            // 大纲要过一会儿才跟上，照现在的位置去。
            if (index < editor.Headings.Count) editor.Jump(Span.At(editor.Headings[index].Range.Start), isSection: true);
            done();
        }) { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 7)), AllowFocusOnInteraction = false };
        if (isOn) row.Background = Worn.Brush(Use.Wash);
        Menus.Context(row, () => Menus.Of(
            editor.IsLocked ? null : Menus.Item("改标题…", Glyph.Edit, () =>
            {
                done();
                hands.Retitle(index);
            }),
            Menus.Item("复制到这一节的链接", Glyph.Link, () => Copier.Put($"[[{Path.GetFileNameWithoutExtension(editor.Card.File)}#{heading.Text}]]"))));
        return row;
    }

    private void Fetch() => _ = editor.Model.Attempt(async () =>
    {
        if (editor.IsClosed || !editor.Card.IsDoc) return;
        var found = await editor.Model.Library.Backlinks(editor.Doc);
        links.Children.Clear();
        if (found.Count > 0)
        {
            links.Children.Add(Title("谁链接到这里"));
            foreach (var link in found)
            {
                var name = Make.Words(link.Card.Name, Voice.Ui, 13.5, 600);
                var words = Make.Words(link.Snippet, Voice.Ui, 12.5, use: Use.Ink2, leading: 1.45, lines: 3);
                words.TextHighlighters.Add(DocRows.Marked(link.Marks.Where(it => it.End <= link.Snippet.Length)));
                links.Children.Add(new Flat(Make.Column(2, name, words).With(it => it.Margin = new Thickness(8, 5, 8, 6)), $"{link.Card.Name}：{link.Snippet}", () =>
                {
                    editor.Model.Show(link.Card.Id, link.JumpRange);
                    done();
                }) { HorizontalAlignment = HorizontalAlignment.Stretch, AllowFocusOnInteraction = false });
            }
        }

        var unlinked = await editor.Model.FindUnlinkedMentions(editor.Doc);
        if (editor.IsClosed) return;
        mentions.Children.Clear();
        if (unlinked.Count == 0) return;

        var targetStem = editor.Card.Stem;
        var writableHits = unlinked.Where(u => editor.Model.CanWrite(u.Card)).ToList();
        Flat? linkAllBtn = writableHits.Count > 1
            ? new Flat(Make.Words("全部连上", Voice.Ui, 11.5, 600, Use.Accent).With(t => t.Margin = new Thickness(6, 2, 6, 2)), "全部连上", () => _ = editor.Model.Attempt(async () =>
            {
                var fileCount = writableHits.Select(u => u.Card.Id).Distinct().Count();
                if (!await Menus.Ask(hands.Root, $"改 {fileCount} 篇 {writableHits.Count} 处？", null, "全部连上")) return;
                var report = await editor.Model.LinkAllMentions(writableHits, targetStem);
                hands.NotifyReport(report);
                Fetch();
            })) { AllowFocusOnInteraction = false }
            : null;

        mentions.Children.Add(Make.Line("*,Auto", 4, Title($"没连上的提及（{unlinked.Count}）"), linkAllBtn));
        foreach (var item in unlinked)
        {
            var openBtn = new Flat(
                Make.Column(2,
                    Make.Words(item.Card.Name, Voice.Ui, 13, 600),
                    Make.Words(item.Hit.MarkedLine, Voice.Ui, 12, use: Use.Ink2, leading: 1.4, lines: 2)).With(c => c.Margin = new Thickness(8, 4, 4, 5)),
                $"{item.Card.Name}：{item.Hit.MarkedLine}",
                () =>
                {
                    editor.Model.Show(item.Card.Id, item.Hit.Range);
                    done();
                })
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, AllowFocusOnInteraction = false,
            };
            Flat? linkOneBtn = editor.Model.CanWrite(item.Card)
                ? new Flat(Make.Words("连上", Voice.Ui, 11.5, 600, Use.Accent).With(t => t.Margin = new Thickness(6, 3, 6, 3)), "连上", () => _ = editor.Model.Attempt(async () =>
                {
                    var report = await editor.Model.LinkSingleMention(item, targetStem);
                    hands.NotifyReport(report);
                    Fetch();
                })) { VerticalAlignment = VerticalAlignment.Center, AllowFocusOnInteraction = false }
                : null;
            mentions.Children.Add(Make.Line("*,Auto", 2, openBtn, linkOneBtn));
        }
    });
}
