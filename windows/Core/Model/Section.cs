namespace Markio;

/// <summary>正看着哪一栏。</summary>
public abstract record Section
{
    private Section() { }

    public sealed record Shelf : Section { public static readonly Shelf It = new(); }

    public sealed record All : Section { public static readonly All It = new(); }

    public sealed record Todos : Section { public static readonly Todos It = new(); }

    public sealed record Search : Section { public static readonly Search It = new(); }

    public sealed record Bin : Section { public static readonly Bin It = new(); }

    public sealed record OfBook(string Id) : Section;

    public sealed record OfPlace(PlaceId Id) : Section;

    public sealed record OfTag(string Name) : Section;
}
