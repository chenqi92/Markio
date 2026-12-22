namespace Markio.Text;

/// <summary>文字里的一段，含头不含尾，位置按 UTF-16 算。</summary>
public readonly record struct Span(int Start, int End)
{
    public int Length => End - Start;
    public bool IsEmpty => Start == End;
    public bool Contains(int at) => at >= Start && at < End;
    public Span Shifted(int by) => new(Start + by, End + by);

    /// <summary>光标停在 <paramref name="at"/>。</summary>
    public static Span At(int at) => new(at, at);
}
