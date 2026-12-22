using System.Text;

namespace Markio.Text;

/// <summary>一块里去掉标记以后的纯文字，给搜索、标题、任务列表用。</summary>
/// <param name="text">这一块的原文，从它的开头数起。</param>
internal sealed class PlainText(Chunk chunk, Units text)
{
    private readonly StringBuilder output = new();

    /// <summary>刚过去一处软换行，还没定要不要补空格。</summary>
    private bool isBroken;

    /// <summary>
    /// 节点 <paramref name="at"/> 里的文字，不含脚注编号和 HTML 标签。算锚点时图片的说明也不算：GitHub 只看显示出来的字。
    /// </summary>
    public string Of(int at, bool isAnchor = false)
    {
        output.Clear();
        isBroken = false;
        for (var stop = chunk.Nodes[at].Stop; at < stop;)
        {
            ref var node = ref chunk.Nodes[at++];
            switch (node.Kind)
            {
                case NodeKind.Text or NodeKind.Escape or NodeKind.CodeSpan or NodeKind.MathSpan or NodeKind.DisplaySpan
                    or NodeKind.Math or NodeKind.Code or NodeKind.Indented or NodeKind.Diagram:
                    Push(node.IsPooled ? chunk.Pool.All[node.From..node.To] : text.Slice(node.From, node.To));
                    break;
                case NodeKind.SoftBreak: isBroken = true; break;
                case NodeKind.HardBreak: Separate(' '); break;
                case NodeKind.HtmlSpan: if (text.Has("<br", node.Start)) Separate(' '); break;
                case NodeKind.HeadRow or NodeKind.Row: Separate('\n'); break;
                case NodeKind.Cell: Separate('\t'); break;
                case NodeKind.Link:
                    var link = chunk.Links[node.From];
                    if (isAnchor && link.Kind is LinkKind.Image or LinkKind.Embed) at = node.Stop;
                    else if (link.Kind is LinkKind.Wiki or LinkKind.Embed)
                    {
                        Push(link.Shown);
                        at = node.Stop;
                    }
                    break;
            }
        }
        return output.ToString();
    }

    private void Push(ReadOnlySpan<char> more)
    {
        if (more.IsEmpty) return;
        // 原文里为了好编辑折的行，中文之间接回去不能留空格，否则一个词被拆成两半，搜不到也读不顺。
        if (isBroken && output.Length > 0 && !(Letter.JoinsWithoutSpace(Last) && Letter.JoinsWithoutSpace(Graphemes.Code(more, 0)))) output.Append(' ');
        isBroken = false;
        output.Append(more);
    }

    private int Last
    {
        get
        {
            var last = output[^1];
            if (!char.IsSurrogate(last)) return last;
            return output.Length > 1 && char.IsSurrogatePair(output[^2], last) ? char.ConvertToUtf32(output[^2], last) : Letter.Broken;
        }
    }

    private void Separate(char mark)
    {
        isBroken = false;
        // 第一行、每行第一格前面不用隔开。
        if (output.Length > 0 && !(mark == '\t' && output[^1] == '\n')) output.Append(mark);
    }
}
