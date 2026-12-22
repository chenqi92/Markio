using System.Text;

namespace Markio.Text;

public enum EditFailure
{
    /// <summary>文字已经变了，手里的结果是旧的，要重新解析。</summary>
    Stale,
    /// <summary>要写的内容不合规矩，例如空的属性名、写进去就读不回来的值。</summary>
    Invalid,
    /// <summary>这种地方不能这么改，例如把裸网址换成站内链接。</summary>
    Unsupported,
}

public sealed class EditException(EditFailure failure) : Exception(failure.ToString())
{
    public EditFailure Failure => failure;
}

/// <summary>最小改动的编辑：只给出“把哪一段换成什么”，没提到的字一个不动。</summary>
/// <remarks>
/// 返回的几处从后往前、互不重叠，和 <see cref="TextChange.Edits"/> 一样。已经是那个样子就是空的。做不到的抛
/// <see cref="EditException"/>。
/// </remarks>
public static class Edits
{
    /// <summary>改一个属性，没有就加上；整篇没有属性时在最前面加一块。</summary>
    public static Values<TextEdit> SetField(string key, FrontValue value, string text) => new FieldEditor(text, key).Set(value);

    /// <summary>删一个属性，连同那几行。删完什么都不剩时，把整块属性也去掉。</summary>
    public static Values<TextEdit> RemoveField(string key, string text) => new FieldEditor(text, key).Remove();

    public static Values<TextEdit> SetTask(TaskItem task, bool isDone, string text)
    {
        var (start, end) = task.Mark;
        if (end != start + 1 || start <= 0 || end >= text.Length || text[start - 1] != '[' || text[end] != ']') throw new EditException(EditFailure.Stale);
        var wasDone = text[start] switch
        {
            ' ' => false,
            'x' or 'X' => true,
            _ => throw new EditException(EditFailure.Stale),
        };
        return wasDone == isDone ? [] : [new TextEdit(task.Mark, isDone ? "x" : " ")];
    }

    /// <summary>
    /// 改一个链接的目标，<c>#标题</c>、显示文字和其余写法都留着。<paramref name="target"/> 是没有编码的路径或完整网址。
    /// </summary>
    /// <remarks>换成网址时原来的 <c>#标题</c> 不留。引用式链接改的是定义，用同一个定义的会一起变。</remarks>
    public static Values<TextEdit> SetTarget(Link link, string target, string text)
    {
        var links = Analysis.Analyze(text).Links;
        if (!links.Contains(link)) throw new EditException(EditFailure.Stale);
        if (string.IsNullOrWhiteSpace(target) || target.Any(YamlScalar.IsControl)) throw new EditException(EditFailure.Invalid);
        // 目标藏在引用的写法里，没找到该改哪几个字。
        var isLost = link.TargetRange.IsEmpty && link.Target.Length > 0;
        if (isLost || link.Kind == LinkKind.Auto && !Target.HasScheme(target)) throw new EditException(EditFailure.Unsupported);
        var edits = LinkWriter.Edits(text, links, new Dictionary<Span, string> { [link.TargetRange] = target });
        return edits is null ? throw new EditException(EditFailure.Invalid) : [.. edits];
    }

    /// <summary>
    /// 几处一起改完。顺序不限，位置都按改之前的算；出界、切在字中间、互相重叠的一处也不改，报 <see cref="EditFailure.Invalid"/>。
    /// 同一处的几个插入按给出的顺序排。
    /// </summary>
    public static string Apply(IEnumerable<TextEdit> edits, string text)
    {
        var (output, from) = (new StringBuilder(text.Length), 0);
        foreach (var (range, with) in edits.OrderBy(it => it.Range.Start).ThenBy(it => it.Range.End))
        {
            if (range.Start < from || range.End < range.Start || !IsEdge(range.Start) || !IsEdge(range.End)) throw new EditException(EditFailure.Invalid);
            output.Append(text, from, range.Start - from).Append(with);
            from = range.End;
        }
        return output.Append(text, from, text.Length - from).ToString();

        bool IsEdge(int at) => at == text.Length || at < text.Length && !char.IsLowSurrogate(text[at]);
    }

    /// <summary>已经知道没有错的几处，从后往前排好了。</summary>
    internal static string Put(IReadOnlyList<TextEdit> edits, string text)
    {
        var output = new StringBuilder(text);
        foreach (var (range, with) in edits) output.Remove(range.Start, range.Length).Insert(range.Start, with);
        return output.ToString();
    }
}
