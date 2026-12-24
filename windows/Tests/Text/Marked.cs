using System.Text;
using Markio.Text;

namespace Markio.Tests.Text;

/// <summary>用例里带记号的文字：<c>‹…›</c> 是一段，<c>|</c> 是光标。</summary>
internal sealed class Marked
{
    public string Text { get; }
    public List<Span> Ranges { get; } = [];
    public List<Carets.Caret> Carets { get; } = [];

    /// <param name="hasCarets"><c>|</c> 是光标，不然竖线是普通的字。选中的一段里贴着哪一头，光标就在哪一头。</param>
    public Marked(string marked, bool hasCarets = false)
    {
        var (text, open, isBackward) = (new StringBuilder(), -1, false);
        foreach (var unit in marked)
        {
            switch (unit)
            {
                case '‹':
                    (open, isBackward) = (text.Length, false);
                    break;
                case '›':
                    var range = new Span(open, text.Length);
                    Ranges.Add(range);
                    Carets.Add(isBackward ? new Carets.Caret(range.End, range.Start) : new Carets.Caret(range.Start, range.End));
                    open = -1;
                    break;
                case '|' when hasCarets:
                    if (open >= 0) isBackward = open == text.Length;
                    else Carets.Add(new Carets.Caret(text.Length, text.Length));
                    break;
                default: text.Append(unit); break;
            }
        }
        Text = text.ToString();
    }

    public static string Put(IEnumerable<Span> ranges, string text)
    {
        var output = new StringBuilder(text);
        foreach (var range in ranges.Reverse()) output.Insert(range.End, '›').Insert(range.Start, '‹');
        return output.ToString();
    }

    public static string Put(IEnumerable<Carets.Caret> carets, string text)
    {
        var output = new StringBuilder(text);
        foreach (var caret in carets.Reverse())
        {
            var (range, isBackward) = (caret.Range, caret.Head < caret.Anchor);
            if (range.IsEmpty) output.Insert(caret.Head, '|');
            else output.Insert(range.End, isBackward ? "›" : "|›").Insert(range.Start, isBackward ? "‹|" : "‹");
        }
        return output.ToString();
    }
}
