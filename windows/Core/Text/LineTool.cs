namespace Markio.Text;

/// <summary>一行一行的事：挪、删、排、去重。</summary>
/// <remarks>
/// 没选中就对整篇，选中了只管碰到的行；挪、删、留、再来一行、接起来、加注释只管光标在的行。大小写只改选中的字。
/// 篇末换行后面的空行不算一行，结尾有没有换行、每个地方用的是哪种换行都不变。
/// </remarks>
public enum LineTool
{
    MoveUp, MoveDown, Duplicate, Delete, Join,
    /// <summary>只留下碰到的行，别的都删掉。</summary>
    Keep,
    Sort, SortDown, SortNumber, SortNumberDown, SortLength, SortLengthDown, Reverse,
    Unique, DropBlank, Trim,
    Upper, Lower, Title,
    TabsToSpaces, SpacesToTabs,
    Comment,
}

public static class LineTools
{
    /// <summary>没选中的时候对整篇。</summary>
    private static bool IsWhole(LineTool tool) => tool is not (LineTool.MoveUp or LineTool.MoveDown or LineTool.Duplicate or LineTool.Delete or LineTool.Join or LineTool.Keep or LineTool.Comment);

    /// <summary>要改哪里，和改完以后的光标。没有要改的是空的。大文件放在后台算，取消了就停下。</summary>
    /// <param name="carets">从前往后排。</param>
    /// <param name="language">文件的扩展名或者语言的名字，加注释用。</param>
    public static TextChange? Change(this LineTool tool, string text, IReadOnlyList<Span> carets, string? language = null, CancellationToken cancel = default)
    {
        var all = carets.Select(it => new Span(Math.Clamp(it.Start, 0, text.Length), Math.Clamp(it.End, 0, text.Length)));
        if (new LineWork(new Units(text), [.. all], IsWhole(tool), cancel).Run(tool, language) is not { Edits.Count: > 0 } work) return null;
        work.Edits.Reverse();
        return new TextChange([.. work.Edits], new Carets(work.Carets).Ranges);
    }
}
