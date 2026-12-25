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

    /// <summary>文件里的是 <see cref="Draft"/> 的哪一份。撤销回到这一份，就又都存好了。空的是对不上哪一份。</summary>
    private long? savedState;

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
    public Trouble? Trouble { get => root is null ? field : root.Trouble; private set; }

    /// <summary>没存进去的字在应用自己这里留了一份，关掉也丢不了。</summary>
    public bool IsKept { get => root is null ? field : root.IsKept; private set; }

    /// <summary>留过底稿，或者正要留。后来的字没留下，先前那份也要记得清。</summary>
    private bool hasRescue;

    /// <summary>写的都在文件里了。</summary>
    public bool IsSaved
    {
        get
        {
            if (root is not null) return root.IsSaved;
            // 条子没有文件，没什么要存的。
            if (isSlip) return true;
            if (Draft.State == savedState) return true;
            if (!Draft.Holds(saved.Text)) return false;
            savedState = Draft.State;
            return true;
        }
    }

    private void ScheduleSave()
    {
        // 开始改了，就不再是只看一眼。别处改的不算。
        if (!IsSaved) Model.Tabs.Keep(Doc);
        Titles.Wrote(this);
        Model.Touched();
        if (root is not null)
        {
            Outline();
            root.ScheduleSave();
            // 存是那边存，写的是这个窗口。
            Titles.Wrote(this);
            return;
        }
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
        if (!IsAnyComposing) await Save();
    }

    /// <summary>
    /// 停笔了、切走了、要关窗口了。关了自动保存的只留底稿，等人按了 Ctrl+S 才写进文件。返回写的是不是都在文件里了。
    /// </summary>
    public async Task<bool> Save()
    {
        Mend();
        if (root is not null) return await root.Save();
        if (Model.SavesItself) return await SaveNow();
        unsaved = null;
        if (IsSaved)
        {
            await Calm();
            return true;
        }
        try
        {
            await KeepAside();
        }
        catch (Exception error)
        {
            await Keep(error as Trouble ?? new Trouble(TroubleCode.Other, $"没留下底稿：{error.Message}", error));
        }
        return false;
    }

    /// <summary>
    /// 现在就存。返回写的是不是都在文件里了。没存进去的已经留了底稿，原因在 <see cref="Trouble"/>；再叫一次就是再试一次。
    /// 一次只存一份，存的时候又写了字就接着再存。
    /// </summary>
    public async Task<bool> SaveNow()
    {
        Mend();
        if (root is not null) return await root.SaveNow();
        await writing.WaitAsync();
        try
        {
            unsaved = null;
            while (!IsSaved)
            {
                var (text, state) = (Draft.Text, Draft.State);
                switch (await Model.Library.Save(Doc, text, saved.Version, Coding))
                {
                    case SaveResult.Written written:
                        (saved, savedState) = (new Saved(text, written.Version), state);
                        Even(text, state);
                        break;
                    // 正打着拼音，这时候把字换了，输入法就乱了。打完再存。
                    case SaveResult.ChangedOnDisk when IsAnyComposing:
                        return false;
                    case SaveResult.ChangedOnDisk disk:
                        await TakeIn(disk.Text, disk.Version);
                        break;
                }
            }
            await Calm();
            Titles.Stirred();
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

    /// <summary>写进文件的换行都换成了一种，手上的也换成一样的，不然别处再改时对不到一起。</summary>
    private void Even(string text, long state)
    {
        if (Coding.Newline == Newline.Mixed || Draft.State != state || IsAnyComposing) return;
        var isEven = Coding.Newline == Newline.Lf ? !text.Contains('\r') : text.AsSpan().Count("\r\n") is var pairs && pairs == text.AsSpan().Count('\n') && pairs == text.AsSpan().Count('\r');
        if (isEven) return;
        var even = Coding.Unify(text);
        if (Draft.Replace(even, isTied: true) is { } change) Apply(change);
        (saved, savedState) = (saved with { Text = even }, Draft.State);
    }

    // 编码

    /// <summary>改存成别的编码、别的换行，马上写进文件。存不下的字说清楚是哪一个，文件不动。返回改了没有。</summary>
    public async Task<bool> Recode(Coding now)
    {
        if (root is not null) return await root.Recode(now);
        // 就是因为有字存不下才来换编码的，不用先照老的再存一次。
        if (now == Coding || IsLocked || Trouble?.Code != TroubleCode.Unencodable && !await SaveNow()) return false;
        await writing.WaitAsync();
        try
        {
            var (text, state) = (Draft.Text, Draft.State);
            return await Model.Attempt(async () =>
            {
                if (await Model.Library.Save(Doc, text, saved.Version, now) is not SaveResult.Written written) throw new Trouble(TroubleCode.Other, $"“{Card.Name}”刚在别处改过，等它合好了再改一次");
                (Coding, saved, savedState) = (now, new Saved(text, written.Version), state);
                Even(text, state);
                await Calm();
                Changed?.Invoke();
            });
        }
        finally
        {
            writing.Release();
        }
    }

    /// <summary>认错了编码，照人说的重新读。读不通就还是原来的样子。</summary>
    public async Task<bool> Reread(TextEncoding encoding)
    {
        if (root is not null) return await root.Reread(encoding);
        if (!await SaveNow()) return false;
        await writing.WaitAsync();
        try
        {
            return await Model.Attempt(async () =>
            {
                var fresh = await Model.Library.Reopen(Doc, encoding);
                (Coding, saved) = (fresh.Coding, new Saved(fresh.Text, fresh.Version));
                Titles.Reset();
                if (Draft.Replace(fresh.Text) is { } change) Apply(change);
                savedState = Draft.State;
                Outline();
                Changed?.Invoke();
            });
        }
        finally
        {
            writing.Release();
        }
    }

    /// <summary>人点的“再试一次”。还是没成也要再说一声，不然看着像没点到。</summary>
    public Task<bool> Retry()
    {
        if (root is not null) return root.Retry();
        told = null;
        return SaveNow();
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
        if (root is not null)
        {
            await root.KeepAside();
            return;
        }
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
        if (root is not null) return root.Spare();
        hasRescue = true;
        return Rescue.Of(Card, Draft.Text, saved.Text, saved.Version);
    }

    /// <summary>没存进去的字不要了：回到磁盘上的样子，底稿也清掉。</summary>
    public async Task GiveUp()
    {
        if (root is not null)
        {
            await root.GiveUp();
            return;
        }
        if (Draft.Replace(saved.Text) is { } change) Apply(change);
        savedState = Draft.State;
        Outline();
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

    /// <summary>收好了，不能再用。</summary>
    public bool IsClosed => isClosed;

    /// <summary>
    /// 关掉之前把最后几个字存好。返回存成没有：没存成的已经留了底稿，下次打开接着写；连底稿也没留下的不关，等人再打开。
    /// </summary>
    public Task<bool> Close() => closing is { IsCompleted: false } running ? running : closing = CloseNow();

    /// <summary>正关着的那一次。又叫一次关的等它存完、收好，不能先说关好了。</summary>
    private Task<bool>? closing;

    private async Task<bool> CloseNow()
    {
        if (isClosed) return IsSaved;
        if (root is not null) return await Part(root);
        isClosed = true;
        Leave();
        Finding.Close();
        StopWork();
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
        Model.RemoteImagesChanged -= ReloadRemotePictures;
        outlining?.Cancel();
        Titles.Stop();
        // 没存成的留着原样，下次打开还认得。
        if (isSaved) await Model.Tidy(Card.Id);
        Model.Drop(this);
        return isSaved;
    }

    /// <summary>别处改过这一篇，并进来。</summary>
    private async Task CatchUp()
    {
        Pictures.Forget();
        while (IsAnyComposing) await Task.Delay(300);
        await writing.WaitAsync();
        try
        {
            if (isClosed) return;
            await Model.Attempt(async () =>
            {
                var fresh = await Model.Library.Open(Doc, isQuiet: true);
                (Card, Coding) = (fresh.Card, fresh.Coding);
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
        // 手上没有没存的字，就是别处的那一份，几十兆的日志不用去合。
        if ((IsSaved ? theirs : Merge.Text(saved.Text, Draft.Text, theirs)) is { } merged)
        {
            (saved, savedState) = (new Saved(theirs, version), null);
            // 别处改的标题，链接由那边跟着改，这里不问。
            Titles.Reset();
            if (Draft.Replace(merged) is { } change) Apply(change);
            Outline();
            return;
        }
        await Model.Library.SetAside(Doc, theirs);
        (saved, savedState) = (new Saved(theirs, version), null);
    }
}
