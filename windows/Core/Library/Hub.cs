namespace Markio;

/// <summary>把发生的事告诉在听的人。按先后一件一件说，听的人慢了、出错了都不耽误资料库。</summary>
internal sealed class Hub
{
    private readonly TaskScheduler scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;

    /// <summary>列表一下子变很多次时，合成一次说。</summary>
    private readonly HashSet<PlaceId> saved = [];

    public event Action<LibraryEvent>? Happened;

    public void Tell(LibraryEvent what) =>
        Task.Factory.StartNew(() => Happened?.Invoke(what), CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler);

    public void DocsChanged(PlaceId place)
    {
        lock (saved)
        {
            if (!saved.Add(place)) return;
        }
        Task.Delay(150).ContinueWith(_ =>
        {
            lock (saved) saved.Remove(place);
            Tell(new LibraryEvent.Docs(place));
        }, TaskScheduler.Default);
    }
}
