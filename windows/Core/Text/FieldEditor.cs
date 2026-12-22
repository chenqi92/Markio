namespace Markio.Text;

/// <summary>改一个属性。只动那一个字段，引号、列表的写法和换行符都照原来的样子。</summary>
internal sealed class FieldEditor
{
    private readonly string text;
    private readonly string key;
    private readonly Front? front;

    /// <summary>整篇用的换行符，以第一处为准。</summary>
    private readonly string newline;

    public FieldEditor(string text, string key)
    {
        (this.text, this.key, front) = (text, key, Front.Read(new Units(text)));
        newline = text.IndexOf('\n') is > 0 and var first && text[first - 1] == '\r' ? "\r\n" : "\n";
    }

    public Values<TextEdit> Set(FrontValue value)
    {
        TextEdit edit;
        if (front?.Find(key) is { } entry)
        {
            if (IsSame(entry.Value, value)) return [];
            edit = Change(entry, value);
        }
        else if (front is not null) edit = new TextEdit(Span.At(front.Close), Line(value) + newline);
        else edit = new TextEdit(Span.At(Start), $"---{newline}{Line(value)}{newline}---{newline}");
        return ReadsBack(value, [edit]) ? [edit] : throw new EditException(EditFailure.Invalid);
    }

    public Values<TextEdit> Remove()
    {
        var gone = front?.Entries.FindAll(it => Fold.Same(it.Key, key)) ?? [];
        if (front is null || gone.Count == 0) return [];
        if (gone.Count == front.Entries.Count && !front.HasOtherLines)
        {
            var whole = new TextEdit(new Span(front.Range.Start, front.Body), "");
            // 正文本身以 `---` 开头时，去掉整块会让正文变成属性，那就留一块空的。
            if (ReadsBack(null, [whole])) return [whole];
        }
        gone.Reverse();
        TextEdit[] edits = [.. gone.Select(it => new TextEdit(it.Lines, ""))];
        return ReadsBack(null, edits) ? [.. edits] : throw new EditException(EditFailure.Invalid);
    }

    private int Start => text.StartsWith('\uFEFF') ? 1 : 0;

    /// <summary>改完再读一遍：这个字段得是要的值，别的字段和正文不能变。</summary>
    /// <remarks>写得进去不等于读得回来，例如带换行的 <see cref="FrontValue.Raw"/> 可能把后面的字段也吞掉。</remarks>
    private bool ReadsBack(FrontValue? value, TextEdit[] edits)
    {
        var changed = Edits.Put(edits, text);
        var after = Front.Read(new Units(changed));
        var (now, then) = (Others(after), Others(front));
        return IsSame(after?.Find(key)?.Value, value)
            && now.Count == then.Count && now.Zip(then).All(it => Fold.Same(it.First.Key, it.Second.Key) && IsSame(it.First.Value, it.Second.Value))
            && changed.AsSpan(after?.Body ?? Start).SequenceEqual(text.AsSpan(front?.Body ?? Start));
    }

    private List<Front.Entry> Others(Front? front) => front?.Entries.FindAll(it => !Fold.Same(it.Key, key)) ?? [];

    /// <summary>重音的合写和拆写算同一个值，不为这个去改文件。</summary>
    private static bool IsSame(FrontValue? one, FrontValue? other) => (one, other) switch
    {
        (FrontValue.Text a, FrontValue.Text b) => Fold.Same(a.Value, b.Value),
        (FrontValue.Raw a, FrontValue.Raw b) => Fold.Same(a.Value, b.Value),
        (FrontValue.List a, FrontValue.List b) => a.Items.SequenceEqual(b.Items, Fold.Comparer.It),
        _ => one == other,
    };

    /// <summary>新加的一行（列表可能是几行），不含最后的换行。</summary>
    private string Line(FrontValue value)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Any(YamlScalar.IsControl)) throw new EditException(EditFailure.Invalid);
        return YamlScalar.Write(key, Words.Has(key, ":") ? YamlQuote.Double : YamlQuote.None, inList: false) + ":" + AfterColon(value, YamlQuote.None);
    }

    /// <summary>冒号后面的内容，含开头的空格或换行。</summary>
    private string AfterColon(FrontValue value, YamlQuote quote)
    {
        switch (value)
        {
            case FrontValue.Text it:
                return it.Value.Length == 0 && quote == YamlQuote.None ? "" : " " + YamlScalar.Write(it.Value, quote, inList: false);
            case FrontValue.Bool it:
                return it.Value ? " true" : " false";
            case FrontValue.Number it:
                return " " + (Numeral.Write(it.Value) ?? throw new EditException(EditFailure.Invalid));
            case FrontValue.List it:
                var items = it.Items.Select(item => YamlScalar.Write(item, quote, inList: true));
                if (BlockIndent is not { } indent || it.Items.Count == 0) return $" [{string.Join(", ", items)}]";
                return string.Concat(items.Select(item => ItemHead(indent) + item));
            case FrontValue.Raw it:
                // 嵌套的内容带着自己的缩进，要另起一行。
                return (Words.Starts(it.Value, " ") || Words.Starts(it.Value, "-") ? newline : " ") + it.Value;
            default:
                throw new EditException(EditFailure.Invalid);
        }
    }

    private string ItemHead(int indent) => newline + new string(' ', indent) + "- ";

    /// <summary>这篇里别的列表是不是每项一行，是就照着写。</summary>
    private int? BlockIndent => front?.Entries.Find(it => it.Shape.Kind == Front.ShapeKind.BlockList)?.Shape.Indent;

    private TextEdit Change(Front.Entry entry, FrontValue value)
    {
        if (value is FrontValue.List { Items: { Count: > 0 } items } && entry is { Value: FrontValue.List, Items.Count: > 0 }) return ChangeList(entry, [.. items]);
        var written = AfterColon(value, entry.Shape.Quote);
        // 一行写完的只换值，冒号后面的空格和行尾的注释都留着。
        if (entry.Shape.Kind is Front.ShapeKind.Scalar or Front.ShapeKind.FlowList && Words.Starts(written, " ")) return new TextEdit(entry.Place, written[1..]);
        return new TextEdit(new Span(entry.AfterColon, entry.Place.End), written);
    }

    /// <summary>列表只动变了的那几项，前后没变的连引号带注释都留着。两边都不是空的。</summary>
    private TextEdit ChangeList(Front.Entry entry, List<string> now)
    {
        var old = entry.Items;
        var (head, tail, least) = (0, 0, Math.Min(old.Count, now.Count));
        while (head < least && Fold.Same(old[head].Text, now[head])) head++;
        while (tail < least - head && Fold.Same(old[^(tail + 1)].Text, now[^(tail + 1)])) tail++;
        // 原来每一项都用同一种引号时，新加的也用它。
        var quote = old.TrueForAll(it => it.Quote == old[0].Quote) ? old[0].Quote : YamlQuote.None;
        var added = now[head..^tail].ConvertAll(it => YamlScalar.Write(it, quote, inList: true));
        var between = entry.Shape.Kind == Front.ShapeKind.BlockList ? ItemHead(entry.Shape.Indent) : ", ";
        var gone = old[head..^tail];
        if (gone.Count > 0)
        {
            if (added.Count > 0) return new TextEdit(new Span(gone[0].Range.Start, gone[^1].Range.End), string.Join(between, added));
            // 只删：连同前面的分隔一起；删的是开头几项时，连同后面的分隔。
            var range = head > 0 ? new Span(EndOf(old[head - 1], entry), EndOf(gone[^1], entry)) : new Span(gone[0].Range.Start, old[^tail].Range.Start);
            return new TextEdit(range, "");
        }
        // 只加：接在前一项后面；加在最前面时，放在第一项前面。
        if (head > 0) return new TextEdit(Span.At(EndOf(old[head - 1], entry)), string.Concat(added.Select(it => between + it)));
        return new TextEdit(Span.At(old[0].Range.Start), string.Concat(added.Select(it => it + between)));
    }

    /// <summary>一项到哪里为止。每项一行的算到行尾，后面的注释跟着它走。</summary>
    private int EndOf(Front.Item item, Front.Entry entry) =>
        entry.Shape.Kind == Front.ShapeKind.BlockList ? new Units(text).LineEnd(item.Range.End) : item.Range.End;
}
