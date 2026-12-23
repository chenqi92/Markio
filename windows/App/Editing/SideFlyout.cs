using System.Globalization;
using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Editing;

/// <summary>这一篇有哪些小节，谁提到了它。</summary>
internal static class SideFlyout
{
    public static Flyout Of(Editor editor)
    {
        var column = new StackPanel { Width = 300, Margin = new Thickness(0, 0, 10, 0) };
        var flyout = new Flyout { Content = Rows.Scroll(column), FlyoutPresenterStyle = FormatFlyout.Panel(new Thickness(16, 14, 6, 10), 340) };
        void Then(Action act)
        {
            flyout.Hide();
            act();
        }
        if (editor.Headings.Count > 0) column.Children.Add(Make.Section("大纲").With(it => it.Margin = new Thickness(0, 0, 0, 4)));
        foreach (var heading in editor.Headings)
        {
            var words = Make.Words(heading.Text, Voice.Ui, 14.5, heading.Level == 1 ? 600 : 400, leading: 1.4, lines: 2);
            words.Margin = new Thickness(8 + 14 * (heading.Level - 1), 7, 8, 7);
            column.Children.Add(new Flat(words, heading.Text, () => Then(() => editor.Reveal(Span.At(heading.Range.Start), isSection: true))) { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(-8, 0, 0, 0) });
        }
        var links = new StackPanel();
        column.Children.Add(links);
        column.Children.Add(Make.Hairline(margin: new Thickness(0, 10, 0, 10)));
        column.Children.Add(Make.Line("*,Auto", 8, Make.Words("字数", Voice.Ui, 14, use: Use.Ink2), Make.Digits(editor.Count.ToString("N0", CultureInfo.InvariantCulture), 14, Use.Ink)));
        _ = editor.Model.Attempt(() => Backlinks(editor, links, Then));
        return flyout;
    }

    private static async Task Backlinks(Editor editor, StackPanel links, Action<Action> then)
    {
        var found = await editor.Model.Library.Backlinks(editor.Doc);
        if (found.Count == 0) return;
        links.Children.Add(Make.Section("谁链接到这里").With(it => it.Margin = new Thickness(0, 18, 0, 4)));
        foreach (var link in found) links.Children.Add(DocRows.Hit(link, () => then(() => editor.Model.Show(link.Card.Id, link.Range))).With(it => it.Margin = new Thickness(-12, 0, -4, 0)));
    }
}
