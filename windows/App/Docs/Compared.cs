using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>一份原文，和另一份不一样的字垫着荧光。</summary>
internal static class Compared
{
    public static ScrollViewer Of(AppModel model, string text, string other)
    {
        var words = Make.Words(text, Voice.Text, 15, leading: 1.7, lines: 0);
        (words.IsTextSelectionEnabled, words.TextTrimming, words.VerticalAlignment) = (true, TextTrimming.None, VerticalAlignment.Top);
        _ = model.Attempt(() => Light(words, text, other));
        return Rows.Scroll(new Border { Child = words, Padding = new Thickness(0, 0, 16, 0) });
    }

    private static async Task Light(TextBlock words, string text, string other)
    {
        var marks = await Task.Run(() => Compare.Marks(other, text));
        if (marks.Count > 0) words.TextHighlighters.Add(DocRows.Marked(marks));
    }
}
