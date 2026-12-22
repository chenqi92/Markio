using System.Buffers;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>各种写法的链接。</summary>
internal sealed partial class InlineParser
{
    private static readonly SearchValues<char> MailName =
        SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz.!#$%&'*+/=?^_`{|}~-");

    private Pile<Bracket> brackets;

    /// <summary>外面这几个方括号里面已经有链接了，不能再当链接。</summary>
    private int deadBrackets;

    /// <param name="Signs">开始时已经有几个强调记号。</param>
    private record struct Bracket(bool IsImage, int Start, int From, int Signs)
    {
        public bool HasInner { get; set; }
    }

    private void OpenBracket(bool isImage)
    {
        if (!brackets.IsEmpty) brackets.Last.HasInner = true;
        var from = at;
        at += isImage ? 2 : 1;
        brackets.Add(new Bracket(isImage, from, at, signs.Count));
    }

    private void DropBracket()
    {
        brackets.Pop();
        deadBrackets = System.Math.Min(deadBrackets, brackets.Count);
    }

    private void CloseBracket()
    {
        var close = at++;
        if (brackets.IsEmpty) return;
        var open = brackets.Last;
        // 链接里不能再套链接。
        if (!open.IsImage && brackets.Count <= deadBrackets)
        {
            DropBracket();
            return;
        }
        var kind = open.IsImage ? LinkKind.Image : LinkKind.Markdown;
        if (Destination() is var (from, to, stop))
        {
            var url = Entity.Unescape(text, from, to);
            at = stop;
            AddLink(open, close, new LinkNode(kind, Target.Of(url), Origin(Target.Place(text, from, to, url))));
            return;
        }
        // `[文字][名字]`、`[名字][]`、`[名字]`。
        var (key, end) = ("", at);
        if (LinkScan.Label(text, at) is >= 0 and var label)
        {
            key = LinkScan.Key(text, at + 1, label - 1);
            end = label;
        }
        if (key.Length == 0 && !open.HasInner) key = LinkScan.Key(text, open.From, close);
        if (key.Length > 0 && Named(key) is { } target)
        {
            at = end;
            AddLink(open, close, new LinkNode(kind, target, Definition: key));
            return;
        }
        if (!open.HasInner && !open.IsImage && text[open.From] == '^' && close > open.From + 1) AddNote(open, close);
        DropBracket();
    }

    private void AddNote(in Bracket open, int close)
    {
        var name = LinkScan.Key(text, open.From + 1, close);
        chunk.Ask("^" + name);
        if (!names.Notes.Contains(name)) return;
        while (!pieces.IsEmpty && pieces.Last.Start > open.Start) pieces.Pop();
        while (!entities.IsEmpty && entities.Last.Start > open.Start) entities.Pop();
        ForgetSigns(open.Signs);
        pieces.Add(new Piece(NodeKind.FootnoteMark, open.Start, at, chunk.Names.Count, 0));
        chunk.Names.Add(text.Text(open.From + 1, close));
    }

    private Target? Named(string key)
    {
        chunk.Ask(key);
        return names.Links.GetValueOrDefault(key);
    }

    /// <summary><c>(目标 "标题")</c>，从 <c>(</c> 开始。</summary>
    private (int From, int To, int End)? Destination()
    {
        if (text[at] != '(' || LinkScan.Destination(text, text.SkipSpaces(at + 1, text.Count)) is not { } place) return null;
        var end = text.SkipSpaces(place.End, text.Count);
        if (end > place.End && LinkScan.Title(text, end) is >= 0 and var title) end = text.SkipSpaces(title, text.Count);
        if (text[end] != ')') return null;
        var (from, to) = text.Trim(place.From, place.To);
        return (from, to, end + 1);
    }

    private void AddLink(in Bracket open, int close, LinkNode link)
    {
        marks.Add(new Mark(NodeKind.Link, open.Start, open.From, close, at, chunk.Links.Count));
        chunk.Links.Add(link);
        DropBracket();
        PairSigns(open.Signs);
        ForgetSigns(open.Signs);
        if (!open.IsImage) deadBrackets = brackets.Count;
    }

    private void ForgetSigns(int bottom)
    {
        while (lastSign >= bottom) lastSign = signs[lastSign].Before;
        if (lastSign >= 0) signs[lastSign].After = -1;
        signs.Cut(bottom);
    }

    /// <summary>裸网址显示出来的就是地址自己，里面不再认别的。</summary>
    private void AddLeaf(LinkNode link, int from, Span words = default)
    {
        pieces.Add(new Piece(NodeKind.Link, from, at, words.Start, words.End, chunk.Links.Count));
        chunk.Links.Add(link);
    }

    /// <summary><c>[[目标#标题|显示]]</c>。跨行的、目标和标题都空着的，不是双链。</summary>
    private bool Wiki(bool isEmbed)
    {
        var (start, from) = (at, at + (isEmbed ? 3 : 2));
        var (end, bar) = (from, -1);
        for (; end < text.Count && end - from <= 2000; end++)
        {
            var unit = text[end];
            if (unit is ']' or '[' or '\n') break;
            if (unit == '|' && bar < 0) bar = end;
            if (unit == '\\' && IsPunctuation(text[end + 1]))
            {
                if (text[++end] == '|' && bar < 0) bar = end;
            }
        }
        if (text[end] != ']' || text[end + 1] != ']') return false;
        var stop = bar < 0 ? end : bar;
        if (bar >= 0 && stop > from && text[stop - 1] == '\\') stop--;
        var hash = text.Find('#', from, stop);
        var name = text.TrimWhite(from, hash < 0 ? stop : hash);
        var anchor = hash < 0 ? default : text.TrimWhite(hash + 1, stop);
        if (name.IsEmpty && anchor.IsEmpty) return false;
        var label = bar < 0 ? "" : Words.Replace(text.Text(text.TrimWhite(bar + 1, end)), @"\|", "|");
        at = end + 2;
        var target = Target.Named(text.Text(name), anchor.IsEmpty ? null : text.Text(anchor));
        var place = Origin(name.IsEmpty ? Span.At(from) : name);
        AddLeaf(new LinkNode(isEmbed ? LinkKind.Embed : LinkKind.Wiki, target, place, label.Length == 0 ? null : label), start);
        deadBrackets = brackets.Count;
        return true;
    }

    /// <summary><c>&lt;https://…&gt;</c>、<c>&lt;a@b.com&gt;</c>、HTML 标签和注释。</summary>
    private bool Angle()
    {
        var start = at;
        if (Address(start + 1) is var (close, isMail))
        {
            at = close + 1;
            var url = (isMail ? "mailto:" : "") + Entity.Unescape(text, start + 1, close);
            var place = Target.Place(text, start + 1, close, url);
            AddLeaf(new LinkNode(LinkKind.Auto, Target.Of(url), Origin(place)), start, new Span(start + 1, close));
            return true;
        }
        var end = Markup(start);
        if (end < 0) return false;
        at = end;
        pieces.Add(new Piece(NodeKind.HtmlSpan, start, end, start, end));
        return true;
    }

    private (int Close, bool IsMail)? Address(int from)
    {
        if (!IsAlphanumeric(text[from]) && !IsPunctuation(text[from])) return null;
        var end = from;
        while (end < text.Count && text[end] > ' ' && text[end] is not ('<' or '>')) end++;
        if (text[end] != '>') return null;
        var colon = text.Find(':', from, System.Math.Min(end, from + 33));
        if (colon - from >= 2 && IsLetter(text[from]))
        {
            var at = from;
            while (at < colon && (IsAlphanumeric(text[at]) || text[at] is '+' or '-' or '.')) at++;
            if (at == colon) return (end, false);
        }
        var sign = text.Find('@', from, end);
        if (sign <= from || text.Slice(from, sign).ContainsAnyExcept(MailName)) return null;
        return text.Text(sign + 1, end).Split('.').All(IsHostPart) ? (end, true) : null;
    }

    private static bool IsHostPart(string part) =>
        part.Length is > 0 and <= 63 && part[0] != '-' && part[^1] != '-' && part.All(unit => IsAlphanumeric(unit) || unit == '-');

    /// <summary>标签或注释到哪里为止，不是就是 -1。</summary>
    private int Markup(int start)
    {
        if (text[start + 1] == '?') return Find("?>", start + 2, '?');
        if (text[start + 1] != '!') return HtmlScan.TagStop(text, start, text.Count);
        if (text.Has("--", start + 2))
        {
            if (text[start + 4] == '>') return start + 5;
            return text.Has("->", start + 4) ? start + 6 : Find("-->", start + 4, '-');
        }
        if (text.Has("[cdata[", start + 2)) return Find("]]>", start + 9, '[');
        return IsLetter(text[start + 2]) ? Find(">", start + 3, '!') : -1;
    }

    /// <summary>没有结尾的只找一次，一长串没写完的注释不会越来越慢。</summary>
    private int Find(string close, int from, char kind)
    {
        if (unclosed.Contains(kind)) return -1;
        var found = text.Slice(from, text.Count).IndexOf(close);
        if (found >= 0) return from + found + close.Length;
        unclosed.Add(kind);
        return -1;
    }

    /// <summary>停在 <c>:</c> 或 <c>w</c> 上，看看是不是网址。</summary>
    private bool BareAddress()
    {
        if (!brackets.IsEmpty) return false;
        var start = at;
        if (text[at] == ':')
        {
            if (text[at + 1] != '/' || text[at + 2] != '/') return false;
            var floor = Floor;
            while (start > floor && at - start < 6 && IsLetter(text[start - 1])) start--;
        }
        else if (!text.Has("www.", at) || at > 0 && !IsSpace(text[at - 1]) && !"*_~([".Contains(text[at - 1])) return false;

        var length = BareLink.Length(text, start);
        if (length > 2 && text[start + length - 1] == '=' && text[start + length - 2] == '=' && IsInHighlight) length -= 2;
        if (length == 0 || !BareLink.HasHost(text, start, start + length)) return false;
        at = start + length;
        var shown = text.Text(start, at);
        var url = Lower(text[start]) == 'w' ? "http://" + shown : shown;
        var place = Target.Place(text, start, at, url);
        AddLeaf(new LinkNode(LinkKind.Auto, Target.Of(url), Origin(place)), start, new Span(start, at));
        return true;
    }

    /// <summary><c>==见 https://a.com==</c>：结尾的等号是高亮的，不是网址的。</summary>
    private bool IsInHighlight
    {
        get
        {
            var sign = lastSign;
            while (sign >= 0 && signs[sign].Unit != '=') sign = signs[sign].Before;
            return sign >= 0 && signs[sign].CanOpen;
        }
    }
}
