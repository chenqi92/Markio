using Markio.Chat;
using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace Markio.Ui.Chat;

/// <summary>旧字新字对着标：去掉的划掉，换上的垫着荧光。离得远的没变的字省略掉。</summary>
internal static class Differing
{
    /// <summary>没变的一大段，两头各留这么多字。</summary>
    private const int Near = 60;

    /// <summary>最多标这么多截，再多系统的文本块就慢了。</summary>
    private const int Most = 1200;

    public static FrameworkElement Of(IReadOnlyList<Contrast.Piece> pieces, double size = 14)
    {
        var words = Make.Words("", Voice.Ui, size, leading: 1.6, lines: 0);
        (words.TextTrimming, words.IsTextSelectionEnabled, words.VerticalAlignment, words.SelectionHighlightColor) = (TextTrimming.None, true, VerticalAlignment.Top, Worn.Brush(Use.Sel));
        var light = new TextHighlighter { Background = Worn.Brush(Use.Mark), Foreground = Worn.Brush(Use.Ink) };
        var at = 0;
        for (var one = 0; one < Math.Min(pieces.Count, Most); one++)
        {
            var piece = pieces[one];
            var text = piece.Kind == ContrastKind.Same ? Short(piece.Text, one > 0, one < pieces.Count - 1) : piece.Text;
            // 系统的文本块里一个换行算一个字，回车也算，多出来的就标歪了。
            text = text.Replace("\r\n", "\n");
            var run = new Run { Text = text };
            if (piece.Kind == ContrastKind.Gone) (run.TextDecorations, run.Foreground) = (Windows.UI.Text.TextDecorations.Strikethrough, Worn.Brush(Use.Bad));
            if (piece.Kind == ContrastKind.Fresh) light.Ranges.Add(new TextRange { StartIndex = at, Length = text.Length });
            words.Inlines.Add(run);
            at += text.Length;
        }
        if (light.Ranges.Count > 0) words.TextHighlighters.Add(light);
        if (pieces.Count <= Most) return words;
        return Make.Column(6, words, Make.Words($"后面还有 {pieces.Skip(Most).Count(it => it.Kind != ContrastKind.Same)} 处没列", Voice.Ui, 13, use: Use.Ink2));
    }

    private static string Short(string text, bool hasBefore, bool hasAfter)
    {
        var keep = (hasBefore ? Near : 0) + (hasAfter ? Near : 0);
        if (text.Length <= keep + 40) return text;
        // 不从一个字的中间断开。
        var (head, tail) = (hasBefore ? Near : 0, text.Length - (hasAfter ? Near : 0));
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--;
        if (tail < text.Length && char.IsLowSurrogate(text[tail])) tail++;
        return $"{text[..head]}{(hasBefore ? "…" : "")}{(hasBefore && hasAfter ? "\n" : "")}{(hasAfter ? "…" : "")}{text[tail..]}";
    }
}
