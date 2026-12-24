using System.Globalization;
using System.Net;
using Markio.Text;

namespace Markio.Formulas;

/// <summary>公式写成 MathML，浏览器自己排。</summary>
public static class WebMath
{
    public static string Of(Formula formula, string source, bool isDisplay)
    {
        var body = $"<mrow>{Write(formula.Root, isDisplay ? MathStyle.Display : MathStyle.Text)}</mrow>";
        if (formula.Tag is { } tag) body = $"<mtable displaystyle=\"true\" class=\"mk-tagged\"><mtr><mtd>{body}</mtd><mtd><mtext>({Safe(tag)})</mtext></mtd></mtr></mtable>";
        return $"<math{(isDisplay ? " display=\"block\"" : "")}><semantics>{body}<annotation encoding=\"application/x-tex\">{Safe(source.Trim())}</annotation></semantics></math>";
    }

    /// <summary>配着上面的标签用的字体和几条样式。</summary>
    public static string Sheet() => $$"""@font-face { font-family: "Markio Math"; src: url(data:font/woff2;base64,{{Convert.ToBase64String(MathFont.File())}}) format("woff2") }""" + "\n" + style;

    private const string style = """
        math { font-family: "Markio Math", "Cambria Math", "STIX Two Math", "Latin Modern Math", math }
        .mk-b { font-weight: 700 } .mk-i { font-style: italic } .mk-sf { font-family: sans-serif } .mk-tt { font-family: monospace }
        .mk-l { text-align: left } .mk-r { text-align: right } .mk-tagged { width: 100% } .mk-tagged > mtr > mtd:last-child { width: 1% }
        mtd { padding: .2em .4em } .mk-aligned > mtr > mtd { padding: .25em 0 } .mk-tagged > mtr > mtd { padding: 0 }
        .mk-aligned > mtr > mtd:nth-child(odd):not(:first-child) { padding-left: 2em }
        .mk-tight > mtr > mtd { padding: .05em .2em } .mk-boxed { border: 1px solid; padding: .25em .35em }
        .mk-cancel { background: linear-gradient(to top left, transparent calc(50% - .5px), currentColor, transparent calc(50% + .5px)) }
        """;

    private static string Safe(string words) => WebUtility.HtmlEncode(words);

    private static string Em(double width) => (Math.Round(width * 1000) / 1000).ToString(CultureInfo.InvariantCulture) + "em";

    /// <summary>正好一个元素，能当底数、分子。</summary>
    private static string One(MathNode node, MathStyle now) => $"<mrow>{Write(node, now)}</mrow>";

    private static string Write(MathNode node, MathStyle now)
    {
        // 分子分母、根号里面，不比外面大。
        var inner = now == MathStyle.Display ? MathStyle.Text : now;
        switch (node)
        {
            case MathNode.Row it: return Spread(it.Nodes, now);
            case MathNode.Sign it: return Sign(it.Text, it.Role, now);
            case MathNode.Name it: return $"<mi mathvariant=\"normal\">{Safe(it.Text)}</mi>";
            case MathNode.Words it:
                var voice = it.Voice switch { MathVoice.Bold => " class=\"mk-b\"", MathVoice.Italic => " class=\"mk-i\"", MathVoice.Sans => " class=\"mk-sf\"", MathVoice.Mono => " class=\"mk-tt\"", _ => "" };
                // 两头的空格浏览器会吃掉，换成不会断的。
                return $"<mtext{voice}>{Safe(it.Text).Replace(' ', '\u00A0')}</mtext>";
            case MathNode.Space it: return $"<mspace width=\"{Em(it.Width)}\"/>";
            case MathNode.Fraction it:
                var body = $"<mfrac{(it.HasLine ? "" : " linethickness=\"0\"")}>{One(it.Top, inner)}{One(it.Bottom, inner)}</mfrac>";
                return it.Style is { } own ? Styled(own, body) : body;
            case MathNode.Root it: return it.Index is { } index ? $"<mroot>{One(it.Inside, inner)}{One(index, MathStyle.Tiny)}</mroot>" : $"<msqrt>{Write(it.Inside, inner)}</msqrt>";
            case MathNode.Scripts it: return Scripts(it, it.IsLimits && now == MathStyle.Display, now);
            case MathNode.Fenced it:
                var whole = "<mrow>" + Fence(it.Left, "prefix");
                for (var at = 0; at < it.Parts.Count; at++) whole += (at > 0 ? Fence(it.Middles[at - 1], "infix") : "") + Write(it.Parts[at], now);
                return whole + Fence(it.Right, "postfix") + "</mrow>";
            case MathNode.Sized it:
                var form = it.Role switch { MathRole.Opening => "prefix", MathRole.Closing => "postfix", _ => "infix" };
                return $"<mo form=\"{form}\" stretchy=\"true\" symmetric=\"true\" lspace=\"0\" rspace=\"0\" minsize=\"{Em(it.Height)}\" maxsize=\"{Em(it.Height)}\">{Safe(it.Text)}</mo>";
            case MathNode.Accent it:
                var sign = $"<mo stretchy=\"{(it.IsWide ? "true" : "false")}\">{Safe(it.Mark)}</mo>";
                return it.IsBelow ? $"<munder accentunder=\"true\">{One(it.Base, now)}{sign}</munder>" : $"<mover accent=\"true\">{One(it.Base, now)}{sign}</mover>";
            case MathNode.Arrow it:
                static string Pad(MathNode node) => $"<mpadded width=\"+1em\" lspace=\".5em\">{One(node, MathStyle.Script)}</mpadded>";
                var arrow = $"<mo stretchy=\"true\" minsize=\"1.6em\">{Safe(it.Mark)}</mo>";
                return it.Below is { } below ? $"<munderover>{arrow}{Pad(below)}{Pad(it.Above)}</munderover>" : $"<mover>{arrow}{Pad(it.Above)}</mover>";
            case MathNode.Grid it: return Grid(it);
            case MathNode.Styled it: return Styled(it.Style, Write(it.Inside, it.Style));
            case MathNode.Roled it: return One(it.Inside, now);
            case MathNode.Phantom it: return $"<mphantom>{Write(it.Inside, now)}</mphantom>";
            case MathNode.Boxed it: return $"<mrow class=\"mk-boxed\">{Write(it.Inside, now)}</mrow>";
            case MathNode.Cancelled it: return $"<mrow class=\"mk-cancel\">{Write(it.Inside, now)}</mrow>";
            default: return "";
        }
    }

    /// <summary>算式里的运算、关系浏览器自己会空开，函数名两边要自己空。</summary>
    private static string Spread(Values<MathNode> nodes, MathStyle now)
    {
        var whole = new System.Text.StringBuilder();
        MathNode? last = null;
        foreach (var node in nodes)
        {
            if (last is not null && (IsName(last) && IsWordy(node) || IsName(node) && (IsWordy(last) || last is MathNode.Sign { Role: MathRole.Closing }))) whole.Append("<mspace width=\"0.167em\"/>");
            // 打头的、跟在别的运算后面的减号是负号，挨着后面的字。
            whole.Append(node is MathNode.Sign { Role: MathRole.Binary, Text: var text } && (last is null || WantsMore(last)) ? Sign(text, MathRole.Ordinary, now) : Write(node, now));
            last = node;
        }
        return whole.ToString();
    }

    private static bool IsName(MathNode node) => node is MathNode.Name || node is MathNode.Scripts it && IsName(it.Base);

    /// <summary>后面还等着东西，这时候来的减号不是在相减。</summary>
    private static bool WantsMore(MathNode node) => node is MathNode.Arrow or MathNode.Sign { Role: MathRole.Binary or MathRole.Relation or MathRole.Opening or MathRole.Punctuation or MathRole.Large };

    /// <summary>字母、数字、分式这些实在的东西。</summary>
    private static bool IsWordy(MathNode node) => node switch
    {
        MathNode.Sign it => it.Role == MathRole.Ordinary,
        MathNode.Space or MathNode.Row => false,
        MathNode.Scripts it => IsWordy(it.Base) || IsName(it.Base),
        _ => true,
    };

    private static string Sign(string text, MathRole role, MathStyle now)
    {
        var safe = Safe(text);
        return role switch
        {
            MathRole.Ordinary or MathRole.Inner when text.All(it => char.IsNumber(it) || it == '.') => $"<mn>{safe}</mn>",
            // 负号、撇号这些当普通的字，不让浏览器照运算空开。
            MathRole.Ordinary or MathRole.Inner => $"<mi mathvariant=\"normal\">{safe}</mi>",
            MathRole.Opening => $"<mo form=\"prefix\" stretchy=\"false\">{safe}</mo>",
            MathRole.Closing => $"<mo form=\"postfix\" stretchy=\"false\">{safe}</mo>",
            MathRole.Binary or MathRole.Relation => $"<mo form=\"infix\" stretchy=\"false\"{(now >= MathStyle.Script ? " lspace=\"0\" rspace=\"0\"" : "")}>{safe}</mo>",
            MathRole.Punctuation => $"<mo separator=\"true\">{safe}</mo>",
            _ => $"<mo movablelimits=\"false\">{safe}</mo>",
        };
    }

    private static string Fence(string text, string form) => text.Length == 0 ? "" : $"<mo form=\"{form}\" fence=\"true\" stretchy=\"true\" symmetric=\"true\">{Safe(text)}</mo>";

    private static string Styled(MathStyle style, string body) => $"<mstyle displaystyle=\"{(style == MathStyle.Display ? "true" : "false")}\" scriptlevel=\"{Math.Max(0, (int)style - 1)}\">{body}</mstyle>";

    private static string Scripts(MathNode.Scripts it, bool isOver, MathStyle now)
    {
        var (below, above, body) = (it.Below is { } low ? One(low, MathStyle.Script) : null, it.Above is { } high ? One(high, MathStyle.Script) : null, One(it.Base, now));
        var name = (below, above) switch { (not null, not null) => isOver ? "munderover" : "msubsup", (not null, null) => isOver ? "munder" : "msub", (null, not null) => isOver ? "mover" : "msup", _ => null };
        return name is null ? body : $"<{name}>{body}{below}{above}</{name}>";
    }

    private static string Grid(MathNode.Grid it)
    {
        var name = it.IsDisplay && it.Sides is [MathSide.End, _] ? " class=\"mk-aligned\"" : it.IsTight ? " class=\"mk-tight\"" : "";
        var whole = new System.Text.StringBuilder($"<mtable{(it.IsDisplay ? " displaystyle=\"true\"" : "")}{name}>");
        foreach (var cells in it.Rows)
        {
            whole.Append("<mtr>");
            for (var at = 0; at < cells.Count; at++)
            {
                var body = Write(cells[at], it.IsDisplay ? MathStyle.Display : MathStyle.Text);
                whole.Append((it.Sides.Count == 0 ? MathSide.Center : it.Sides[at % it.Sides.Count]) switch
                {
                    // 等号写在一列的开头时，前面补一个空的，浏览器才照中间的样子空开。
                    MathSide.Start => $"<mtd class=\"mk-l\">{(at > 0 && body.StartsWith("<mo", StringComparison.Ordinal) ? "<mrow></mrow>" : "")}{body}</mtd>",
                    MathSide.End => $"<mtd class=\"mk-r\">{body}</mtd>",
                    _ => $"<mtd>{body}</mtd>",
                });
            }
            whole.Append("</mtr>");
        }
        return whole.Append("</mtable>").ToString();
    }
}
