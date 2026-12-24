using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Text;

namespace Markio.Ui;

/// <summary>怎么找的三个小开关。一篇里找和全库找用的是同一组。</summary>
internal static class QueryOptions
{
    public static StackPanel Of(Query query, Action<Query> change, Use on = Use.Wash, Use onInk = Use.WashInk, Use off = Use.Ink2)
    {
        Flat One(string name, string sign, bool isOn, Query next, bool isLined = false)
        {
            var words = Make.Words(sign, Voice.Mono, 12, 500, isOn ? onInk : off);
            words.HorizontalAlignment = HorizontalAlignment.Center;
            if (isLined) words.TextDecorations = TextDecorations.Underline;
            return SideRow.Lit(words, name, isOn, () => change(next), 25, on).With(it => it.Height = 22);
        }
        return Make.Row(1,
            One("区分大小写", "Aa", query.IsCaseSensitive, query with { IsCaseSensitive = !query.IsCaseSensitive }),
            One("整个词", "ab", query.IsWholeWord, query with { IsWholeWord = !query.IsWholeWord }, isLined: true),
            One("正则", ".*", query.IsRegex, query with { IsRegex = !query.IsRegex }));
    }
}
