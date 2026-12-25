using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>行里的几个字：粗体、代码、链接，和垫在底下、画在旁边的东西。</summary>
internal sealed class Runs(PageStyle page, TextLook ground, int length)
{
    public Mixer Mixer { get; } = new(length);
    public List<Wash> Washes { get; } = [];
    public List<Dots> Dots { get; } = [];
    public List<Lead> Leads { get; } = [];

    public void Add(RunKind kind, Span range, string words)
    {
        if (range.IsEmpty) return;
        switch (kind)
        {
            case RunKind.Strong:
                Mixer.Add(range, look => look with { Weight = 700 });
                break;
            case RunKind.Emphasis:
                Emphasise(range, words);
                break;
            case RunKind.Strike:
                Mixer.Add(range, look => look with { Ink = page[Use.Ink3], IsStruck = true });
                break;
            case RunKind.Highlight:
                Washes.Add(new Wash(range, Use.Mark, ground.Size));
                break;
            case RunKind.Code or RunKind.Math:
                var (face, size) = (page.Font(Voice.Mono), Math.Round(ground.Size * 0.88 * 2) / 2);
                Mixer.Add(range, look => look with { Face = face, Size = size, Spacing = 0 });
                Washes.Add(new Wash(range, Use.Sunk, size));
                break;
            case RunKind.Formula:
                // 露着原文的时候和行内代码一个样。
                var (own, small) = (page.Font(Voice.Mono), Math.Round(ground.Size * 0.88 * 2) / 2);
                Mixer.Add(range, look => look with { Face = own, Size = small, Spacing = 0 });
                break;
            case RunKind.Ink ink:
                var tone = page[Use.K1 + (int)ink.Of];
                Mixer.Add(range, look => look with { Ink = tone });
                break;
            case RunKind.Html:
                Mixer.Add(range, look => look with { Ink = page[Use.Ink3] });
                break;
            case RunKind.Tag or RunKind.Footnote or RunKind.Image:
                Mixer.Add(range, look => look with { Ink = page[Use.Link] });
                break;
            case RunKind.Link link:
                Mixer.Add(range, look => look with { Ink = page[Use.Link] });
                Leads.Add(new Lead(range, new Goal(link.Target, link.Anchor, link.IsExternal)));
                break;
        }
    }

    /// <summary>中文加点，西文才斜过来：汉字没有斜体，硬斜很难看。</summary>
    private void Emphasise(Span range, string words)
    {
        Dots.Add(new Dots(range, ground.Size, ground.Ink));
        var from = range.Start;
        while (from < range.End)
        {
            var isHan = Scripts.Of(words[from]) == Script.Han;
            var to = from + 1;
            while (to < range.End && Scripts.Of(words[to]) == Script.Han == isHan) to++;
            if (!isHan) Mixer.Add(new Span(from, to), look => look with { IsLeaning = true });
            from = to;
        }
    }

    /// <summary>
    /// 中文和西文、数字挨着的地方空开一点。行内代码的底色比字宽，两头也让出这点地方。
    /// <paramref name="skip"/> 是收着的几段，排好序的。
    /// </summary>
    public void Space(Span range, List<Span> skip, string words)
    {
        var pads = new Dictionary<int, double>();
        void Pad(int at, double width)
        {
            if (at >= range.Start) pads[at] = pads.GetValueOrDefault(at) + width;
        }
        var codes = Washes.Where(it => it.Use == Use.Sunk).ToList();
        var (next, last, before) = (0, -1, Script.Other);
        for (var at = range.Start; at < range.End; at++)
        {
            while (next < skip.Count && skip[next].End <= at) next++;
            if (next < skip.Count && skip[next].Contains(at)) continue;
            var script = Scripts.Of(words[at]);
            if (script != before && script != Script.Other && before != Script.Other) Pad(last, ground.Size * 0.16);
            // 底色左边那点地方，由前一个看得见的字让出来。
            if (codes.Exists(it => it.Range.Start == at)) Pad(last, PageStyle.WashPad(ground.Size));
            if (codes.Exists(it => it.Range.End - 1 == at)) Pad(at, PageStyle.WashPad(ground.Size));
            (last, before) = (at, script);
        }
        foreach (var (at, width) in pads) Mixer.Add(new Span(at, at + 1), look => look with { Spacing = look.Spacing + width });
    }

    /// <summary>同行成对的 <c>&lt;u&gt;…&lt;/u&gt;</c> 给中间文字画下划线。</summary>
    public void UnderlineHtml(string words)
    {
        var cursor = 0;
        while (cursor < words.Length)
        {
            var open = words.IndexOf("<u>", cursor, StringComparison.OrdinalIgnoreCase);
            if (open < 0) break;
            var close = words.IndexOf("</u>", open + 3, StringComparison.OrdinalIgnoreCase);
            if (close < 0) break;
            if (close > open + 3)
            {
                Mixer.Add(new Span(open + 3, close), look => look with { IsUnderlined = true });
            }
            cursor = close + 4;
        }
    }
}

internal enum Script { Han, Latin, Other }

internal static class Scripts
{
    public static Script Of(char unit) => (int)unit switch
    {
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x61 and <= 0x7A or >= 0xC0 and <= 0x24F or >= 0x370 and <= 0x52F => Script.Latin,
        // 汉字、假名、谚文；标点自己带着空，不算。
        >= 0x3041 and <= 0x30FF or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
            or >= 0xD840 and <= 0xD87F or >= 0xDC00 and <= 0xDFFF => Script.Han,
        _ => Script.Other,
    };
}
