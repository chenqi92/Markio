namespace Markio.Text;

/// <summary>一块的骨架：只有块，行内的还没认。位置按整篇算。</summary>
internal sealed class Sketch(int start)
{
    public int Start => start;

    /// <summary>叶子的 <c>From</c>、<c>To</c> 是 <see cref="Segments"/> 的下标。</summary>
    public Pile<Node> Nodes;
    public Pile<Segment> Segments;
    public Pile<Fence> Fences;

    public Chunk Chunk { get; } = new();

    /// <param name="Node">是 <see cref="Nodes"/> 里的哪一个。</param>
    /// <param name="Info">围栏后面写的字。</param>
    internal record struct Fence(int Node, char Mark, int Length, Span Info, bool IsClosed = false);
}
