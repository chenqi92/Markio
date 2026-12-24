using Markio.Design;
using Markio.Formulas;
using Markio.Text;

namespace Markio.Writing;

/// <summary>排过的公式记着，翻页、打字的时候不重排。换了字体就换一份。</summary>
public sealed class Maths(IRuler ruler, string text, string mono)
{
    private const int MostKept = 600;

    private readonly Dictionary<(string Source, double Size, bool IsDisplay), (MathPicture Picture, string? Tag)> done = [];
    private readonly Dictionary<double, MathLayout> layouts = [];

    public bool Fits(PageStyle page) => text == page.Font(Voice.Text) && mono == page.Font(Voice.Mono);

    /// <summary>夹在公式里的几个字长什么样。</summary>
    public TextLook Look(MathVoice voice, double size, Tone ink) => new(voice == MathVoice.Mono ? mono : text, size, voice == MathVoice.Bold ? 650 : 400, ink, IsLeaning: voice == MathVoice.Italic);

    /// <summary>认不出来的公式就是空的。</summary>
    public (MathPicture Picture, string? Tag)? Of(string source, double size, bool isDisplay)
    {
        if (done.TryGetValue((source, size, isDisplay), out var ready)) return ready;
        if (Formula.Of(source) is not { } formula) return null;
        // 边打字边排，旧的样子用不上了。
        if (done.Count >= MostKept) done.Clear();
        if (layouts.Count > 40) layouts.Clear();
        if (!layouts.TryGetValue(size, out var layout)) layouts[size] = layout = new MathLayout(size, Measure);
        return done[(source, size, isDisplay)] = (layout.Picture(formula, isDisplay), formula.Tag);
    }

    private double Measure(string words, MathVoice voice, double size) => words.Length == 0 ? 0 : ruler.Width(words, [new Dressed(new Span(0, words.Length), Look(voice, size, default))]);
}
