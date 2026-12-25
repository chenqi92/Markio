using static System.Math;

namespace Markio.Text;

/// <summary>把扫出来的几样按位置排成树。</summary>
internal sealed partial class InlineParser
{
    /// <summary>还没走完的几层。</summary>
    private Pile<(Mark Mark, int Node)> opens;

    /// <summary><see cref="text"/> 里的位置换成块里的。</summary>
    private Span Origin(Span range)
    {
        var from = Origin(range.Start);
        return new Span(from, range.IsEmpty ? from : Origin(range.End - 1) + 1);
    }

    private int Origin(int place) => (shift is { } first ? first + place : content.Origin(place)) - start;

    private void Emit()
    {
        marks.Sort((one, other) => one.Start != other.Start ? one.Start - other.Start : other.End - one.End);
        var (cursor, piece, mark, entity, links) = (0, 0, 0, 0, 0);
        while (true)
        {
            var stop = opens.IsEmpty ? text.Count : opens.Last.Mark.To;
            var nextPiece = piece < pieces.Count ? pieces[piece].Start : int.MaxValue;
            var nextMark = mark < marks.Count ? marks[mark].Start : int.MaxValue;
            var next = Min(stop, Min(nextPiece, nextMark));
            AddWords(cursor, next, ref entity, links > 0);
            if (next == nextMark && nextMark < stop)
            {
                var it = marks[mark++];
                var range = Origin(new Span(it.Start, it.End));
                opens.Add((it, chunk.Nodes.Count));
                chunk.Nodes.Add(new Node(it.Kind, range.Start, range.End, it.Link));
                if (it.Kind == NodeKind.Link) links++;
                cursor = it.From;
            }
            else if (next == nextPiece && nextPiece < stop)
            {
                AddPiece(pieces[piece]);
                cursor = pieces[piece++].End;
            }
            else if (!opens.IsEmpty)
            {
                var (it, node) = opens.Pop();
                chunk.Nodes[node].Stop = chunk.Nodes.Count;
                if (it.Kind == NodeKind.Link) links--;
                cursor = it.End;
            }
            else break;
        }
    }

    private void AddPiece(in Piece piece)
    {
        var isBreak = piece.Kind is NodeKind.SoftBreak or NodeKind.HardBreak;
        var range = Origin(isBreak ? new Span(piece.From, piece.To) : new Span(piece.Start, piece.End));
        var node = new Node(piece.Kind, range.Start, range.End, piece.From, piece.To);
        var place = chunk.Nodes.Count;
        switch (piece.Kind)
        {
            case NodeKind.Link:
                (node.From, node.To) = (piece.Link, 0);
                chunk.Nodes.Add(node);
                if (piece.From < piece.To) AddText(piece.From, piece.To);
                break;
            case NodeKind.CodeSpan or NodeKind.MathSpan or NodeKind.DisplaySpan or NodeKind.Escape or NodeKind.HtmlSpan or NodeKind.BlockIdSpan:
                SetContent(ref node, piece.From, piece.To);
                chunk.Nodes.Add(node);
                break;
            default:
                chunk.Nodes.Add(node);
                break;
        }
        chunk.Nodes[place].Stop = chunk.Nodes.Count;
    }

    /// <summary>两样东西中间的文字。</summary>
    private void AddWords(int from, int to, ref int entity, bool isLinked)
    {
        if (from >= to) return;
        var sign = hasMail && !isLinked ? text.Find('@', from, to) : -1;
        while (sign >= 0)
        {
            var next = sign + 1;
            if (BareLink.Mail(text, sign, from, to) is { } range && !HasEntity(range))
            {
                AddPlain(from, range.Start, ref entity);
                AddMail(range);
                from = next = range.End;
            }
            sign = text.Find('@', next, to);
        }
        AddPlain(from, to, ref entity);
    }

    private void AddMail(Span range)
    {
        var (shown, place) = (text.Text(range), Origin(range));
        var url = shown.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? shown : "mailto:" + shown;
        chunk.Nodes.Add(new Node(NodeKind.Link, place.Start, place.End, chunk.Links.Count) { Stop = chunk.Nodes.Count + 2 });
        chunk.Links.Add(new LinkNode(LinkKind.Auto, Target.Of(url), place));
        AddText(range.Start, range.End);
    }

    private bool HasEntity(Span range)
    {
        foreach (var entity in entities.All)
        {
            if (entity.Start < range.End && entity.End > range.Start) return true;
        }
        return false;
    }

    /// <summary>没有别的写法的文字，里面的实体换成真正的字。</summary>
    private void AddPlain(int from, int to, ref int entity)
    {
        if (from >= to) return;
        while (entity < entities.Count && entities[entity].End <= from) entity++;
        if (entity >= entities.Count || entities[entity].Start >= to)
        {
            AddText(from, to);
            return;
        }
        var (range, begin) = (Origin(new Span(from, to)), chunk.Pool.Count);
        for (; entity < entities.Count && entities[entity].Start < to; entity++)
        {
            chunk.Pool.AddRange(text.Slice(from, entities[entity].Start));
            chunk.Pool.AddRange(entities[entity].Text);
            from = entities[entity].End;
        }
        chunk.Pool.AddRange(text.Slice(from, to));
        chunk.Nodes.Add(new Node(NodeKind.Text, range.Start, range.End, begin, chunk.Pool.Count) { IsPooled = true, Stop = chunk.Nodes.Count + 1 });
    }

    private void AddText(int from, int to)
    {
        var range = Origin(new Span(from, to));
        var node = new Node(NodeKind.Text, range.Start, range.End) { Stop = chunk.Nodes.Count + 1 };
        SetContent(ref node, from, to);
        chunk.Nodes.Add(node);
    }

    /// <summary>内容在原文里是连着的就指向原文，不然抄到 <see cref="Chunk.Pool"/> 里。</summary>
    private void SetContent(ref Node node, int from, int to)
    {
        var range = Origin(new Span(from, to));
        var isCode = node.Kind == NodeKind.CodeSpan;
        var hasBreak = (isCode || shift is null) && text.Find('\n', from, to) >= 0;
        if (range.Length == to - from && !hasBreak)
        {
            (node.From, node.To) = (range.Start, range.End);
            return;
        }
        (node.IsPooled, node.From) = (true, chunk.Pool.Count);
        chunk.Pool.AddRange(text.Slice(from, to));
        node.To = chunk.Pool.Count;
        if (isCode) chunk.Pool.All[node.From..].Replace('\n', ' ');
    }
}
