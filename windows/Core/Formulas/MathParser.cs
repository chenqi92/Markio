using System.Globalization;
using System.Text;
using Markio.Text;
using static Markio.Formulas.MathNode;

namespace Markio.Formulas;

/// <summary>把 TeX 读成语法树。看不懂就抛 <see cref="Unknown"/>，由 <see cref="Formula.Of"/> 接住。</summary>
internal sealed class MathParser(string source, int depth = 0)
{
    public sealed class Unknown : Exception;

    public const int Most = 20_000;

    /// <summary>一层套一层最多这么深，再深栈就不够了。</summary>
    public const int Deepest = 48;

    private static readonly HashSet<string> stops = ["&", "\\\\", "\\cr", "\\newline", "\\end", "\\right", "\\middle"];

    private readonly Rune[] source = [.. source.EnumerateRunes()];
    private int at, depth = depth;
    private string font = "";

    public string? Tag { get; private set; }

    // 一个一个记号

    private static bool IsLetter(Rune it) => it.IsAscii && Rune.IsLetter(it);

    private static bool IsNumber(Rune it) => it.IsAscii && Rune.IsDigit(it);

    private bool Is(int place, char sign) => place < source.Length && source[place].Value == sign;

    private void Skip()
    {
        while (at < source.Length)
        {
            if (Rune.IsWhiteSpace(source[at])) at++;
            else if (Is(at, '%')) while (at < source.Length && !Is(at, '\n')) at++;
            else return;
        }
    }

    /// <summary>下一个记号到哪里为止，命令带着开头的反斜杠。</summary>
    private int End()
    {
        Skip();
        if (at >= source.Length) return at;
        if (!Is(at, '\\') || at + 1 >= source.Length) return at + 1;
        var end = at + 1;
        while (end < source.Length && IsLetter(source[end])) end++;
        return Math.Max(end, at + 2);
    }

    private string Token()
    {
        var end = End();
        return Text(at, end);
    }

    private string Text(int from, int to)
    {
        if (to == from + 1 && source[from].IsBmp) return char.ToString((char)source[from].Value);
        var words = new StringBuilder(to - from);
        for (var place = from; place < to; place++) words.Append(source[place].ToString());
        return words.ToString();
    }

    private string Next()
    {
        var end = End();
        var token = Text(at, end);
        at = end;
        return token;
    }

    private bool Take(string token)
    {
        var end = End();
        if (token.Length == 0 || Text(at, end) != token) return false;
        at = end;
        return true;
    }

    /// <summary>花括号里照原样的字。</summary>
    private string Raw()
    {
        if (!Take("{")) throw new Unknown();
        var (from, open) = (at, 1);
        for (; at < source.Length; at++)
        {
            if (Is(at, '\\')) at++;
            else if (Is(at, '{')) open++;
            else if (Is(at, '}') && --open == 0) return Text(from, at++);
        }
        throw new Unknown();
    }

    // 一串

    /// <summary>方括号里的一段。</summary>
    private MathNode? Optional()
    {
        if (!Take("[")) return null;
        var inside = List("]");
        return Take("]") ? One(inside) : throw new Unknown();
    }

    /// <summary>往里一层。太深的不认，不能把栈用完。</summary>
    private void Enter()
    {
        if (++depth > Deepest) throw new Unknown();
    }

    /// <summary>命令后面的一样东西：花括号里的一组，或者一个记号。</summary>
    private MathNode Argument()
    {
        if (Token().Length == 0) throw new Unknown();
        // `\hat \hat \hat…` 不写花括号也是一层套一层。
        Enter();
        var node = Empty;
        if (Take("{"))
        {
            var own = font;
            node = One(List("}"));
            font = own;
            if (!Take("}")) throw new Unknown();
        }
        else node = Atom() ?? Empty;
        depth--;
        return node;
    }

    private static MathNode One(List<MathNode> nodes) => nodes is [var only] ? only : nodes.Count == 0 ? Empty : new Row([.. nodes]);

    /// <summary>读到结束，<c>&amp;</c> 分列，<c>\\</c> 分行。</summary>
    public List<List<MathNode>> Rows(string end)
    {
        List<List<MathNode>> rows = [[]];
        while (true)
        {
            rows[^1].Add(One(List(end)));
            if (Take("&")) continue;
            if (Take("\\\\") || Take("\\cr") || Take("\\newline"))
            {
                Optional();
                rows.Add([]);
                continue;
            }
            if (Token() != end) throw new Unknown();
            if (rows.Count > 1 && rows[^1] is [Row { Nodes.Count: 0 }]) rows.RemoveAt(rows.Count - 1);
            return rows;
        }
    }

    private List<MathNode> List(string end)
    {
        Enter();
        var nodes = new List<MathNode>();
        while (true)
        {
            var next = Token();
            if (next == end || stops.Contains(next)) break;
            if (next.Length == 0 || next == "}") throw new Unknown();
            // a \over b 这种把前后分开的。
            if (next is "\\over" or "\\choose" or "\\atop")
            {
                Next();
                var body = new Fraction(One(nodes), One(List(end)), HasLine: next == "\\over", Style: null);
                nodes = [next == "\\choose" ? new Fenced([body], "(", [], ")") : body];
                break;
            }
            if (Scripted() is { } node) nodes.Add(node);
        }
        depth--;
        return nodes;
    }

    /// <summary>一样东西连着它的上下标。</summary>
    private MathNode? Scripted()
    {
        MathNode? own = null;
        if (Token() is not ("^" or "_" or "'") && (own = Atom()) is null) return null;
        var isLimits = own is not null && WantsLimits(own);
        while (true)
        {
            if (Take("\\limits")) isLimits = true;
            else if (Take("\\nolimits")) isLimits = false;
            else break;
        }
        var (below, above, hasPrime) = ((MathNode?)null, (MathNode?)null, false);
        while (true)
        {
            if (Take("_"))
            {
                if (below is not null) throw new Unknown();
                below = Argument();
            }
            else if (Take("^"))
            {
                if (above is not null && !hasPrime) throw new Unknown();
                var node = Argument();
                (above, hasPrime) = (above is null ? node : new Row([above, node]), false);
            }
            else if (Token() == "'")
            {
                if (above is not null) throw new Unknown();
                var primes = "";
                while (Take("'")) primes += "′";
                (above, hasPrime) = (new Sign(primes, MathRole.Ordinary), true);
            }
            else return below is null && above is null ? own : new Scripts(own ?? Empty, below, above, isLimits);
        }
    }

    private static bool WantsLimits(MathNode node) => node switch
    {
        Sign it => it.Role == MathRole.Large && !"∫∬∭∮∯∰".Contains(it.Text, StringComparison.Ordinal),
        Name it => it.HasLimits,
        Accent it => it.Mark is "⏞" or "⏟",
        Roled it => it.Role == MathRole.Large,
        _ => false,
    };

    // 一样东西

    private Sign Letter(string it, bool isUpright = false) =>
        new(font == "rm" || isUpright && font.Length == 0 ? it : MathSigns.Dress(it, font.Length == 0 ? "it" : font), MathRole.Ordinary);

    /// <summary>空的是换字体这种自己不占地方的。</summary>
    private MathNode? Atom()
    {
        var token = Next();
        if (token == "{")
        {
            at--;
            return Argument();
        }
        if (!token.StartsWith('\\')) return Plain(token);
        return token.Length > 1 ? Command(token[1..]) : throw new Unknown();
    }

    /// <summary>字母、数字、标点、汉字。</summary>
    private MathNode Plain(string it)
    {
        if (it.Length == 0) throw new Unknown();
        var first = Rune.GetRuneAt(it, 0);
        if (IsNumber(first) || it == "." && at < source.Length && IsNumber(source[at]))
        {
            var from = at - 1;
            while (at < source.Length && (IsNumber(source[at]) || Is(at, '.') && at + 1 < source.Length && IsNumber(source[at + 1]))) at++;
            var (digits, own) = (Text(from, at), font is "it" or "rm" ? "" : font);
            return new Sign(own.Length == 0 ? digits : string.Concat(digits.Select(digit => MathSigns.Dress(char.ToString(digit), own))), MathRole.Ordinary);
        }
        if (IsLetter(first))
        {
            // \mathrm{abc} 是一个词，不是三个字母。
            if (font != "rm") return Letter(it);
            var from = at - 1;
            while (at < source.Length && IsLetter(source[at])) at++;
            return new Sign(Text(from, at), MathRole.Ordinary);
        }
        switch (it)
        {
            case "(" or "[": return new Sign(it, MathRole.Opening);
            case ")" or "]" or "!" or "?": return new Sign(it, MathRole.Closing);
            case "|" or "/" or ".": return new Sign(it, MathRole.Ordinary);
            case "-": return new Sign("−", MathRole.Binary);
            case "*": return new Sign("∗", MathRole.Binary);
            case "+": return new Sign(it, MathRole.Binary);
            case "=" or "<" or ">" or ":": return new Sign(it, MathRole.Relation);
            case "," or ";": return new Sign(it, MathRole.Punctuation);
            case "~": return new Space(0.25);
            case "$" or "#" or "\\" or "^" or "_" or "&" or "}": throw new Unknown();
        }
        if (first.Value is >= 'Α' and <= 'Ω') return Letter(it, isUpright: true);
        if (first.Value is >= 'α' and <= 'ω') return Letter(it);
        var kind = Rune.GetUnicodeCategory(first);
        if (kind == UnicodeCategory.MathSymbol)
        {
            return new Sign(it, joins.Contains(it) ? MathRole.Binary : relations.Contains(it) ? MathRole.Relation : MathRole.Ordinary);
        }
        if (first.Value < 0x2600 && kind == UnicodeCategory.OtherSymbol) return new Sign(it, MathRole.Ordinary);
        // 汉字和别的文字连着写在一起。
        var start = at - 1;
        while (at < source.Length && !source[at].IsAscii && Rune.GetUnicodeCategory(source[at]) != UnicodeCategory.MathSymbol && source[at].Value is not (>= 'Α' and <= 'ω')) at++;
        return new MathNode.Words(Text(start, at), MathVoice.Plain);
    }

    private static readonly HashSet<string> joins = [.. MathSigns.Joins.Values], relations = [.. MathSigns.Relations.Values];

    private MathNode? Command(string name)
    {
        if (Symbol(name) is { } own) return own;
        if (MathSigns.Styled.TryGetValue(name, out var dress)) return Dressed(name, dress);
        if (Cover(name) is var (mark, isWide, isBelow)) return new Accent(Argument(), mark, isWide, isBelow);
        if (MathSigns.Arrows.TryGetValue(name, out mark)) return Arrowed(mark);
        return Reach(name) ?? Alone(name);
    }

    /// <summary>一个命令就是一个字，或者一段空。</summary>
    private MathNode? Symbol(string name)
    {
        if (MathSigns.Letters.TryGetValue(name, out var it)) return Letter(it);
        if (MathSigns.Signs.TryGetValue(name, out it)) return it is "…" or "⋯" or "⋱" ? new Sign(it, MathRole.Inner) : Letter(it, isUpright: true);
        if (MathSigns.Joins.TryGetValue(name, out it)) return new Sign(it, MathRole.Binary);
        if (MathSigns.Relations.TryGetValue(name, out it)) return new Sign(it, MathRole.Relation);
        if (MathSigns.Larges.TryGetValue(name, out it)) return new Sign(it, MathRole.Large);
        if (MathSigns.Functions.TryGetValue(name, out var hasLimits)) return new Name(MathSigns.Spaced.GetValueOrDefault(name) ?? name, hasLimits);
        if (MathSigns.Opens.TryGetValue(name, out it)) return new Sign(it, MathRole.Opening);
        if (MathSigns.Closes.TryGetValue(name, out it)) return new Sign(it, MathRole.Closing);
        return MathSigns.Spaces.TryGetValue(name, out var width) ? new Space(width) : null;
    }

    private static (string Mark, bool IsWide, bool IsBelow)? Cover(string name) =>
        MathSigns.Accents.TryGetValue(name, out var mark) ? (mark, false, false) : MathSigns.Wides.TryGetValue(name, out mark) ? (mark, true, false) : MathSigns.Unders.TryGetValue(name, out mark) ? (mark, true, true) : null;

    private MathNode? Dressed(string name, string own)
    {
        var was = font;
        font = own;
        // \bf 这种管到这一组结束，\mathbf 只管后面一样。
        if (!name.StartsWith("math", StringComparison.Ordinal) && name is not ("boldsymbol" or "bm" or "symbf" or "pmb")) return null;
        var node = Argument();
        font = was;
        return node;
    }

    private Arrow Arrowed(string mark)
    {
        var below = Optional();
        return new Arrow(mark, Argument(), below);
    }

    private string Delimiter()
    {
        var token = Next();
        var name = token.StartsWith('\\') ? token[1..] : token;
        if (token == ".") return "";
        if (token == "\\|") return "‖";
        return token.Length > 0 && (MathSigns.Opens.TryGetValue(name, out var found) || MathSigns.Closes.TryGetValue(name, out found) || MathSigns.Fences.TryGetValue(name, out found)) ? found : throw new Unknown();
    }

    /// <summary>里面还要再读一层的命令。空的是不认得。</summary>
    private MathNode? Reach(string name)
    {
        switch (name)
        {
            case "frac" or "binom": return Divided(name == "frac", null);
            case "dfrac" or "cfrac" or "dbinom": return Divided(name != "dbinom", MathStyle.Display);
            case "tfrac" or "tbinom": return Divided(name == "tfrac", MathStyle.Text);
            case "sqrt":
                var index = Optional();
                return new Root(Argument(), index);
            case "left": return Fence();
            case "begin": return Surroundings();
            case "substack": return Stack();
            case "overset" or "stackrel" or "underset": return Noted(name);
            // 管到这一组结束。
            case "displaystyle": return new Styled(MathStyle.Display, Rest());
            case "textstyle": return new Styled(MathStyle.Text, Rest());
            case "scriptstyle": return new Styled(MathStyle.Script, Rest());
            case "scriptscriptstyle": return new Styled(MathStyle.Tiny, Rest());
            case "textcolor":
                Raw();
                return Argument();
            case "pmod": return new Row([new Space(0.6), new Sign("(", MathRole.Opening), new Name("mod", false), new Space(0.33), Argument(), new Sign(")", MathRole.Closing)]);
            case "pod": return new Row([new Space(0.6), new Sign("(", MathRole.Opening), Argument(), new Sign(")", MathRole.Closing)]);
            case "phantom" or "hphantom" or "vphantom": return new Phantom(Argument());
            case "boxed" or "fbox": return new Boxed(Argument());
            case "cancel" or "bcancel" or "xcancel": return new Cancelled(Argument());
            case "mathop": return new Roled(Argument(), MathRole.Large);
            case "mathbin": return new Roled(Argument(), MathRole.Binary);
            case "mathrel": return new Roled(Argument(), MathRole.Relation);
            case "mathopen": return new Roled(Argument(), MathRole.Opening);
            case "mathclose": return new Roled(Argument(), MathRole.Closing);
            case "mathpunct": return new Roled(Argument(), MathRole.Punctuation);
            case "mathord" or "mathinner" or "smash" or "ensuremath": return new Roled(Argument(), MathRole.Ordinary);
            default: return null;
        }
    }

    private MathNode Divided(bool hasLine, MathStyle? style)
    {
        var (top, bottom) = (Argument(), Argument());
        var body = new Fraction(top, bottom, hasLine, style);
        return hasLine ? body : new Fenced([body], "(", [], ")");
    }

    private MathNode Noted(string name)
    {
        var (note, own) = (Argument(), Argument());
        var body = new Scripts(own, name == "underset" ? note : null, name == "underset" ? null : note, IsLimits: true);
        return name == "stackrel" ? new Roled(body, MathRole.Relation) : body;
    }

    private Grid Stack()
    {
        if (!Take("{")) throw new Unknown();
        var rows = Rows("}");
        return Take("}") ? new Grid(Formula.Of(rows), [MathSide.Center], IsTight: true, IsDisplay: false) : throw new Unknown();
    }

    /// <summary>里面不会再套着别的。空的是不占地方的。</summary>
    private MathNode? Alone(string name)
    {
        foreach (var (end, role) in ((string, MathRole)[])[("l", MathRole.Opening), ("r", MathRole.Closing), ("m", MathRole.Relation), ("", MathRole.Ordinary)])
        {
            if (name.EndsWith(end, StringComparison.Ordinal) && MathSigns.Sizes.TryGetValue(name[..^end.Length], out var size)) return new Sized(Delimiter(), size, role);
        }
        switch (name)
        {
            case "text" or "textrm" or "mbox" or "hbox" or "textnormal": return Said(Raw(), MathVoice.Plain);
            case "textbf": return Said(Raw(), MathVoice.Bold);
            case "textit": return Said(Raw(), MathVoice.Italic);
            case "textsf": return Said(Raw(), MathVoice.Sans);
            case "texttt": return Said(Raw(), MathVoice.Mono);
            case "operatorname" or "operatornamewithlimits":
                var isOver = Take("*") || name != "operatorname";
                var words = Raw().Replace("\\,", " ").Replace("\\ ", " ").Replace("\\-", "-").Replace("{", "").Replace("}", "");
                return words.Contains('\\') ? throw new Unknown() : new Name(words, isOver);
            case "|" or "Vert": return new Sign("‖", MathRole.Ordinary);
            case "vert": return new Sign("|", MathRole.Ordinary);
            case "backslash": return new Sign("\\", MathRole.Ordinary);
            case "%" or "$" or "#" or "&" or "_": return new Sign(name, MathRole.Ordinary);
            case "not":
                var token = Next();
                var plain = token.StartsWith('\\') ? MathSigns.Relations.GetValueOrDefault(token[1..]) : token is "=" or "<" or ">" ? token : null;
                return plain is null ? throw new Unknown() : new Sign(MathSigns.Crossed.GetValueOrDefault(plain) ?? plain + '\u0338', MathRole.Relation);
            case "bmod" or "mod": return new Roled(new Name("mod", false), MathRole.Binary);
            case "tag":
                Take("*");
                words = Raw();
                Tag = words.Contains('\\') ? throw new Unknown() : words;
                return null;
            case "color" or "label" or "hspace" or "vspace" or "mspace" or "hskip" or "kern" or "mkern":
                Raw();
                return null;
            case "nonumber" or "notag" or "allowbreak" or "nobreak" or "hline" or "/" or "-" or "relax" or "bigskip": return null;
            default: throw new Unknown();
        }
    }

    /// <summary>读完这一组剩下的。</summary>
    private MathNode Rest()
    {
        Enter();
        var nodes = new List<MathNode>();
        while (true)
        {
            var next = Token();
            if (next.Length == 0 || next is "}" or "]" || stops.Contains(next)) break;
            if (Scripted() is { } node) nodes.Add(node);
        }
        depth--;
        return One(nodes);
    }

    /// <summary>公式里的一段话，里面还能再写 <c>$…$</c>。</summary>
    private MathNode Said(string text, MathVoice voice)
    {
        var (nodes, parts) = (new List<MathNode>(), text.Split('$'));
        for (var part = 0; part < parts.Length; part++)
        {
            if (parts[part].Length == 0) continue;
            if (part % 2 == 1)
            {
                try
                {
                    nodes.Add(One(new MathParser(parts[part], depth + 1).List("")));
                    continue;
                }
                catch (Unknown)
                {
                    // 里面写得不对，就当平常的字。
                }
            }
            var plain = parts[part];
            foreach (var (from, to) in unsaid) plain = plain.Replace(from, to);
            nodes.Add(new MathNode.Words(plain, voice));
        }
        return One(nodes);
    }

    private static readonly (string From, string To)[] unsaid = [("\\ ", " "), ("\\,", " "), ("\\{", "{"), ("\\}", "}"), ("\\%", "%"), ("\\_", "_"), ("\\&", "&"), ("\\#", "#"), ("~", " ")];

    private Fenced Fence()
    {
        var (left, own) = (Delimiter(), font);
        var (parts, middles) = (new List<MathNode>(), new List<string>());
        while (true)
        {
            parts.Add(One(List("\\right")));
            if (Take("\\middle"))
            {
                middles.Add(Delimiter());
                continue;
            }
            if (!Take("\\right")) throw new Unknown();
            font = own;
            return new Fenced([.. parts], left, [.. middles], Delimiter());
        }
    }

    /// <summary><c>\begin{…}</c> 到 <c>\end{…}</c>。</summary>
    private MathNode Surroundings()
    {
        var name = Raw();
        var plain = name.EndsWith('*') ? name[..^1] : name;
        List<MathSide> sides = [];
        if (plain == "array")
        {
            foreach (var letter in Raw()) if (letter is 'l' or 'c' or 'r') sides.Add(letter switch { 'l' => MathSide.Start, 'c' => MathSide.Center, _ => MathSide.End });
        }
        if (plain is "alignat" or "alignedat") Raw();
        var own = font;
        Enter();
        var rows = Rows("\\end");
        depth--;
        font = own;
        if (!Take("\\end") || Raw() != name) throw new Unknown();
        return plain switch
        {
            "matrix" or "array" => Made(sides),
            "smallmatrix" => Made([], isTight: true),
            "pmatrix" => Wrap("(", ")"),
            "bmatrix" => Wrap("[", "]"),
            "Bmatrix" => Wrap("{", "}"),
            "vmatrix" => Wrap("|", "|"),
            "Vmatrix" => Wrap("‖", "‖"),
            "cases" or "dcases" => Wrap("{", "", MathSide.Start),
            "rcases" => Wrap("", "}", MathSide.Start),
            "align" or "aligned" or "split" or "alignat" or "alignedat" or "eqnarray" or "flalign" => Made([MathSide.End, MathSide.Start], isDisplay: true),
            "gather" or "gathered" or "equation" or "multline" => Made([], isDisplay: true),
            _ => throw new Unknown(),
        };

        Grid Made(List<MathSide> each, bool isTight = false, bool isDisplay = false) => new(Formula.Of(rows), each.Count == 0 ? [MathSide.Center] : [.. each], isTight, isDisplay);

        Fenced Wrap(string left, string right, MathSide? side = null) => new([Made(side is { } one ? [one] : [])], left, [], right);
    }
}
