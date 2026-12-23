using System.Globalization;

namespace Markio.Design;

/// <summary>一条路径，写法和 SVG 的 <c>d</c> 一样，解开以后都是绝对坐标。</summary>
public sealed class Outline
{
    public enum Kind : byte { Move, Line, Quad, Cubic, Close }

    /// <summary>最后一个点是终点，前面的是控制点。</summary>
    public readonly record struct Step(Kind Kind, Dot One = default, Dot Two = default, Dot Three = default)
    {
        public Dot End => Kind switch { Kind.Cubic => Three, Kind.Quad => Two, _ => One };
    }

    public readonly record struct Dot(double X, double Y);

    public IReadOnlyList<Step> Steps { get; }

    public Outline(IReadOnlyList<Step> steps) => Steps = steps;

    /// <summary>圆弧用不着，不认；写坏了的从坏的地方断开，前面的照画。</summary>
    public static Outline Parse(string text) => new(new Reader(text).Read());

    private ref struct Reader(string text)
    {
        private readonly string text = text;
        private int at;

        public List<Step> Read()
        {
            var steps = new List<Step>();
            var (now, start, control) = (new Dot(), new Dot(), new Dot());
            var (command, before) = ('\0', '\0');
            while (Next(ref command))
            {
                var isNear = char.IsLower(command);
                var kind = char.ToUpperInvariant(command);
                if (kind == 'Z')
                {
                    steps.Add(new Step(Kind.Close, start));
                    (now, before) = (start, 'Z');
                    // 收了口还接着写数字是写坏了。
                    command = '\0';
                    continue;
                }
                var origin = isNear ? now : default;
                switch (kind)
                {
                    case 'M':
                        if (!Point(origin, out var to)) return steps;
                        steps.Add(new Step(Kind.Move, to));
                        start = to;
                        now = to;
                        // 后面不写字母的，接着当成直线。
                        command = isNear ? 'l' : 'L';
                        break;
                    case 'L':
                        if (!Point(origin, out to)) return steps;
                        steps.Add(new Step(Kind.Line, to));
                        now = to;
                        break;
                    case 'H' or 'V':
                        if (!Number(out var value)) return steps;
                        to = kind == 'H' ? now with { X = origin.X + value } : now with { Y = origin.Y + value };
                        steps.Add(new Step(Kind.Line, to));
                        now = to;
                        break;
                    case 'Q':
                        if (!Point(origin, out control) || !Point(origin, out to)) return steps;
                        steps.Add(new Step(Kind.Quad, control, to));
                        now = to;
                        break;
                    case 'T':
                        control = before is 'Q' or 'T' ? Mirror(control, now) : now;
                        if (!Point(origin, out to)) return steps;
                        steps.Add(new Step(Kind.Quad, control, to));
                        now = to;
                        break;
                    case 'C':
                        if (!Point(origin, out var one) || !Point(origin, out control) || !Point(origin, out to)) return steps;
                        steps.Add(new Step(Kind.Cubic, one, control, to));
                        now = to;
                        break;
                    case 'S':
                        one = before is 'C' or 'S' ? Mirror(control, now) : now;
                        if (!Point(origin, out control) || !Point(origin, out to)) return steps;
                        steps.Add(new Step(Kind.Cubic, one, control, to));
                        now = to;
                        break;
                    default:
                        return steps;
                }
                before = kind;
            }
            return steps;
        }

        private static Dot Mirror(Dot control, Dot now) => new(2 * now.X - control.X, 2 * now.Y - control.Y);

        /// <summary>有新的字母就换，没有就接着用上一个。</summary>
        private bool Next(ref char command)
        {
            Skip();
            if (at >= text.Length) return false;
            if (char.IsAsciiLetter(text[at])) command = text[at++];
            return command != '\0';
        }

        private void Skip()
        {
            while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ',')) at++;
        }

        private bool Point(Dot origin, out Dot point)
        {
            point = default;
            if (!Number(out var x) || !Number(out var y)) return false;
            point = new Dot(origin.X + x, origin.Y + y);
            return true;
        }

        /// <summary>数字可以挨着写：<c>1.5.5-2</c> 是三个。</summary>
        private bool Number(out double value)
        {
            Skip();
            var start = at;
            if (at < text.Length && text[at] is '-' or '+') at++;
            var hasDot = false;
            while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.' && !hasDot)) hasDot |= text[at++] == '.';
            if (at < text.Length && text[at] is 'e' or 'E')
            {
                at++;
                if (at < text.Length && text[at] is '-' or '+') at++;
                while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
            }
            return double.TryParse(text.AsSpan(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
