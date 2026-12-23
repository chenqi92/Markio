using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;
using Span = Markio.Text.Span;

namespace Markio.Ui.Editing;

/// <summary>用系统的排版量字。同样的字量过一次就记着。</summary>
internal sealed class Ruler : IRuler
{
    private const int Most = 4000;
    private static readonly Dictionary<string, FontFamily> faces = [];
    private readonly Dictionary<(string, Values<Dressed>, double, double), double> known = [];

    public double Width(string words, Values<Dressed> runs) => Keep((words, runs, 0, 0), () =>
    {
        if (words.Length == 0 || !char.IsWhiteSpace(words[^1])) return Measure(Words(words, runs), double.PositiveInfinity).Width;
        // 末尾的空格系统不算宽，后面垫一个看得见的，再把它减掉。
        var look = runs.Count > 0 ? runs[^1].Look with { IsHidden = false, Spacing = 0 } : default;
        if (look.Face is null) return 0;
        var (end, post) = (words.Length, "|");
        Values<Dressed> padded = [.. runs, new Dressed(new Span(end, end + 1), look)];
        return Measure(Words(words + post, padded), double.PositiveInfinity).Width - Width(post, [new Dressed(new Span(0, 1), look)]);
    });

    public double Height(string words, Values<Dressed> runs, double width, double line) => Keep((words, runs, width, line), () =>
    {
        var block = Words(words, runs);
        (block.TextWrapping, block.LineHeight, block.LineStackingStrategy) = (TextWrapping.Wrap, line, LineStackingStrategy.BlockLineHeight);
        return Measure(block, width).Height;
    });

    private double Keep((string, Values<Dressed>, double, double) key, Func<double> measure)
    {
        if (known.TryGetValue(key, out var old)) return old;
        if (known.Count > Most) known.Clear();
        return known[key] = measure();
    }

    private static Windows.Foundation.Size Measure(TextBlock block, double width)
    {
        block.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        return block.DesiredSize;
    }

    public static FontFamily Face(string name) => faces.TryGetValue(name, out var known) ? known : faces[name] = new FontFamily(name);

    /// <summary>照样子排好的几个字，收着的不算。</summary>
    public static TextBlock Words(string words, Values<Dressed> runs)
    {
        var block = new TextBlock { UseLayoutRounding = false, IsTextScaleFactorEnabled = false, Language = "zh-CN" };
        foreach (var (range, look) in runs)
        {
            var end = Math.Min(range.End, words.Length);
            if (look.IsHidden || range.Start >= end) continue;
            block.Inlines.Add(new Run
            {
                Text = words[range.Start..end], FontFamily = Face(look.Face), FontSize = look.Size, FontWeight = new FontWeight((ushort)look.Weight), Foreground = Worn.Brush(look.Ink),
                CharacterSpacing = (int)Math.Round(look.Spacing / look.Size * 1000), FontStyle = look.IsLeaning ? FontStyle.Italic : FontStyle.Normal,
                TextDecorations = look.IsStruck ? TextDecorations.Strikethrough : TextDecorations.None,
            });
        }
        return block;
    }
}
