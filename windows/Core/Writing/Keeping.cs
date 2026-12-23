using Markio.Text;

namespace Markio.Writing;

/// <summary>多久存一次。</summary>
/// <param name="Pause">停笔这么久就存。</param>
/// <param name="Most">一直不停笔，从第一处没存的改动算起，最多这么久。</param>
/// <param name="Again">没存进去，隔这么久自己再试。</param>
internal readonly record struct Beat(TimeSpan Pause, TimeSpan Most, TimeSpan Again)
{
    public static Beat Usual { get; } = new(TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
}

/// <summary>存。存不进去就先留在应用自己这里，字不丢。</summary>
public sealed partial class Editor
{
    private readonly record struct Saved(string Text, string Version);

    private readonly SemaphoreSlim writing = new(1, 1);
    private CancellationTokenSource? saving;

    /// <summary>磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。</summary>
    private Saved saved;

    /// <summary>从什么时候起有没存的字。</summary>
    private long? unsaved;

    /// <summary>已经说过的那句。同一个原因连着没存成，只说一次。</summary>
    private string? told;

    internal Beat Beat { get; set; } = Beat.Usual;

    /// <summary>为什么没存进去。空的就是没事。</summary>
    public Trouble? Trouble { get; private set; }

    /// <summary>没存进去的字在应用自己这里留了一份，关掉也丢不了。</summary>
    public bool IsKept { get; private set; }

    /// <summary>留过底稿，或者正要留。后来的字没留下，先前那份也要记得清。</summary>
    private bool hasRescue;

    /// <summary>写的都在文件里了。</summary>
    public bool IsSaved => Draft.Text == saved.Text;

    private void ScheduleSave()
    {
        Changed?.Invoke();
        Outline();
        var now = Environment.TickCount64;
        unsaved ??= now;
        var rest = TimeSpan.FromMilliseconds(unsaved.Value - now) + Beat.Most;
        SaveAfter(rest < Beat.Pause ? rest : Beat.Pause);
    }

    private async void SaveAfter(TimeSpan wait)
    {
        saving?.Cancel();
        var mine = saving = new CancellationTokenSource();
        try
        {
            // 至少让一下，正说到一半的那件事先说完。
            await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(1), mine.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        // 拼音打完了会再叫一次。存到一半不许被下一次打字取消。
        if (!IsComposing) await Save();
    }

    /// <summary>
    /// 现在就存。返回写的是不是都在文件里了。没存进去的已经留了底稿，原因在 <see cref="Trouble"/>；再叫一次就是再试一次。
    /// 一次只存一份，存的时候又写了字就接着再存。
    /// </summary>
    public async Task<bool> Save()
    {
        await writing.WaitAsync();
        try
        {
            unsaved = null;
            while (!IsSaved)
            {
                var text = Draft.Text;
                switch (await Model.Library.Save(Doc, text, saved.Version))
                {
                    case SaveResult.Written written:
                        saved = new Saved(text, written.Version);
                        break;
                    // 正打着拼音，这时候把字换了，输入法就乱了。打完再存。
                    case SaveResult.ChangedOnDisk when IsComposing:
                        return false;
                    case SaveResult.ChangedOnDisk disk:
                        await TakeIn(disk.Text, disk.Version);
                        break;
                }
            }
            await Calm();
            return true;
        }
        catch (Exception error)
        {
            await Keep(error as Trouble ?? new Trouble(TroubleCode.Other, $"没存进去：{error.Message}", error));
            return false;
        }
        finally
        {
            writing.Release();
        }
    }

    /// <summary>人点的“再试一次”。还是没成也要再说一声，不然看着像没点到。</summary>
    public Task<bool> Retry()
    {
        told = null;
        return Save();
    }

    /// <summary>没存进去：先留一份在应用自己这里，再说是为什么。</summary>
    private async Task Keep(Trouble why)
    {
        Trouble = why;
        var words = why.Message;
        try
        {
            await KeepAside();
        }
        catch (Exception error)
        {
            words = $"{why.Message}。这台电脑上也留不下，先把字复制出来：{error.Message}";
        }
        if (words != told) Model.Say(words);
        told = words;
        // 留的时候又写了字的，照停笔来存，不跟着等。
        if (!isClosed && unsaved is null) SaveAfter(Beat.Again);
        Changed?.Invoke();
    }

    /// <summary>等不及存完了，没存的先留下。存着的那一次不管它，后来存成了会自己清掉。</summary>
    internal async Task KeepAside()
    {
        if (IsSaved) return;
        IsKept = false;
        await Model.Library.Keep(Spare());
        IsKept = true;
        // 留的时候，存着的那一次正好成了。
        if (IsSaved) await Calm();
    }

    /// <summary>这会儿的底稿。</summary>
    internal Rescue Spare()
    {
        hasRescue = true;
        return Rescue.Of(Card, Draft.Text, saved.Text, saved.Version);
    }

    /// <summary>没存进去的字不要了：回到磁盘上的样子，底稿也清掉。</summary>
    public async Task GiveUp()
    {
        if (Draft.Replace(saved.Text) is { } change) Apply(change);
        await Calm();
    }

    /// <summary>都存好了，或者改回了原样，留着的那份就不要了。</summary>
    private async Task Calm()
    {
        var (isKnown, isNews) = (hasRescue, hasRescue || Trouble is not null);
        // 先记成没有了再去清：清的时候又留下的，是新的一份。
        (IsKept, hasRescue, Trouble, told) = (false, false, null, null);
        try
        {
            if (isKnown) await Model.Library.Discard(Doc);
        }
        catch (Trouble)
        {
            // 字已经在文件里了，多留一份不碍事，下次打开时再清。
        }
        if (isNews) Changed?.Invoke();
    }

    /// <summary>接着上次没存进去的写。磁盘上现在的当成别处来的，先合到一起，再照常存。</summary>
    private async Task Resume(OpenedDoc opened)
    {
        await writing.WaitAsync();
        try
        {
            if (opened.Version != saved.Version) await TakeIn(opened.Text, opened.Version);
        }
        catch (Trouble)
        {
            // 合不上，又没处放另一份。接下来存的时候会说。
        }
        finally
        {
            writing.Release();
        }
        await Save();
    }

    /// <summary>
    /// 照现在的样子在 <paramref name="place"/> 里另存一份，打开它。没存进去的字都在那一份里了，这一篇就回到磁盘上的样子，底稿也清掉。返回存成没有。
    /// </summary>
    public async Task<bool> SaveCopy(PlaceId place)
    {
        var text = Draft.Text;
        if (await Model.Attempt(() => Model.Library.Create(place, "", Paths.Stem(Card.Path), text)) is not { } copy) return false;
        // 另存的时候又写了字，那几个字还只有这里有，不能退回去，过一会儿照常存。原来那里也许正卡着，不等它。
        if (Draft.Text == text) await GiveUp();
        await Model.Refresh();
        Model.Show(copy.Id);
        return true;
    }

    /// <summary>
    /// 关掉之前把最后几个字存好。返回存成没有：没存成的已经留了底稿，下次打开接着写；连底稿也没留下的不关，等人再打开。
    /// </summary>
    public async Task<bool> Close()
    {
        if (isClosed) return IsSaved;
        isClosed = true;
        Leave();
        saving?.Cancel();
        var isSaved = await Save();
        if (!isSaved && !IsKept)
        {
            // 盘满了，哪儿都写不下，这些字只有这里有。
            (isClosed, IsLoose) = (false, true);
            SaveAfter(Beat.Again);
            return false;
        }
        deafen();
        Model.Changed -= Look;
        outlining?.Cancel();
        // 没存成的留着原样，下次打开还认得。
        if (isSaved) await Model.Tidy(Card.Id);
        Model.Drop(this);
        return isSaved;
    }

    /// <summary>别处改过这一篇，并进来。</summary>
    private async Task CatchUp()
    {
        Pictures.Forget();
        while (IsComposing) await Task.Delay(300);
        await writing.WaitAsync();
        try
        {
            if (isClosed) return;
            await Model.Attempt(async () =>
            {
                var fresh = await Model.Library.Open(Doc);
                Card = fresh.Card;
                if (fresh.Version != saved.Version) await TakeIn(fresh.Text, fresh.Version);
            });
        }
        finally
        {
            writing.Release();
        }
        ScheduleSave();
    }

    /// <summary>两边改的合成一份。合不到一起，我写的留在这里，别处的另存一份，两份都在。</summary>
    private async Task TakeIn(string theirs, string version)
    {
        if (Merge.Text(saved.Text, Draft.Text, theirs) is { } merged)
        {
            saved = new Saved(theirs, version);
            if (Draft.Replace(merged) is { } change) Apply(change);
            return;
        }
        await Model.Library.SetAside(Doc, theirs);
        saved = new Saved(theirs, version);
    }
}
