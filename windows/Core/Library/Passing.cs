namespace Markio;

/// <summary>记不上也不耽误正事的：目录、索引、历史都能从原件重新算出来，或者少一份也不要紧。</summary>
internal static class Passing
{
    public static void Try(Action work)
    {
        try
        {
            work();
        }
        catch (DatabaseFailure)
        {
        }
    }
}
