using Markio.Design;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui;

/// <summary>眼下穿着哪套主题。整个应用同一时刻只穿一套，换了就把界面重搭一遍。</summary>
internal static class Worn
{
    private static readonly Dictionary<Tone, SolidColorBrush> brushes = [];
    private static readonly Dictionary<string, FontFamily> families = [];

    public static Look Look { get; private set; } = null!;
    public static CoverArt Covers { get; set; } = null!;
    public static Skin Skin => Look.Skin;

    public static void Wear(Look look)
    {
        Look = look;
        SystemColors.Dress(look);
    }

    public static SolidColorBrush Brush(Use use) => Brush(Look[use]);

    public static SolidColorBrush Brush(Tone tone) => brushes.TryGetValue(tone, out var known) ? known : brushes[tone] = new SolidColorBrush(tone.Color());

    public static Windows.UI.Color Color(this Tone tone) => Windows.UI.Color.FromArgb(tone.A, tone.R, tone.G, tone.B);

    /// <summary>这一串候选里，机器上装着的头一个。</summary>
    /// <remarks>等宽的那一串里，后面跟着给汉字备用的雅黑：前面几个都没装的时候不能拿它顶，西文宽窄不一，源码、表格全对不齐。</remarks>
    public static string Face(IReadOnlyList<string> names) => Platform.Fonts.Find(names, names[^1] == "monospace" ? IsEven : null);

    /// <summary>窄的字和宽的字是不是一样宽。</summary>
    private static bool IsEven(string name)
    {
        double Wide(string words)
        {
            var block = new Microsoft.UI.Xaml.Controls.TextBlock { Text = words, FontFamily = new FontFamily(name), FontSize = 20 };
            block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return block.DesiredSize.Width;
        }
        return Math.Abs(Wide(new string('i', 20)) - Wide(new string('W', 20))) < 2;
    }

    public static FontFamily Family(Voice voice, Skin? skin = null)
    {
        var name = Face((skin ?? Skin).Fonts(voice));
        return families.TryGetValue(name, out var known) ? known : families[name] = new FontFamily(name);
    }
}
