using Markio.Text;

namespace Markio.Writing;

/// <summary>正文里改了一个标题的说法，还有几处链接指着旧名字，要不要跟着改。</summary>
/// <param name="Was">改之前的那些标题，照它才算得出要改哪几处。</param>
public sealed record TitleOffer(string Old, string New, IReadOnlyList<Heading> Was, int Links);

/// <summary>
/// 在正文里直接改了标题的说法，指着旧名字的链接就断了。存好了、光标也离开那一行了，再问要不要跟着改；不点就什么都不写。
/// 几个窗口开着同一篇的，只在改的那个窗口里问，所以整篇只有一份，在主窗口的那个编辑器上。只在界面线程上用。
/// </summary>
internal sealed class Titling
{
    private readonly Editor root;

    /// <summary>上次问过以后的那些标题。空的是还不知道，下次数出来的就算。</summary>
    private IReadOnlyList<Heading>? was;

    /// <summary>现在的标题，和数的时候是哪一份文字。</summary>
    private (IReadOnlyList<Heading> All, long State) now = ([], -1);

    /// <summary>改过了，等存好、等光标离开那一行再问。</summary>
    private bool isWaiting;
    private CancellationTokenSource? asking;

    /// <summary>最后在哪个窗口里写的，和正在哪个窗口里问。</summary>
    private Editor writer, asker;

    private TitleOffer? offer;

    /// <summary>刚打开时文件里的字。头一回数标题之前就动手改了的，靠它才知道原来叫什么。</summary>
    public string? First { get; private set; }

    public Titling(Editor root, string first) => (this.root, writer, asker, First) = (root, root, root, first);

    /// <summary>这个窗口里该不该问。问着的那个窗口关了，就到主窗口里问。</summary>
    public TitleOffer? Offer(Editor own) => (asker.IsClosed ? root : asker) == own ? offer : null;

    public void Wrote(Editor by) => writer = by;

    /// <summary>重新数过标题了。</summary>
    /// <param name="state">数的是哪一份文字。</param>
    /// <param name="before">照 <see cref="First"/> 数的，一样的不用另数。</param>
    public void Counted(IReadOnlyList<Heading> all, long state, IReadOnlyList<Heading>? before)
    {
        // 数的时候又写了字、又从别处合进来了，等下一次。
        if (state != root.Draft.State) return;
        if (First is not null) (was, First) = (before ?? all, null);
        now = (all, state);
        Look();
    }

    /// <summary>存好了、光标挪了、拼音打完了。平常什么都没在等，马上就回去，不耽误写字。</summary>
    public void Stirred()
    {
        if (isWaiting && now.State == root.Draft.State) Look();
    }

    /// <summary>别处改的：链接由那边管，从头看起。</summary>
    public void Reset()
    {
        (was, First) = (null, null);
        Drop();
    }

    /// <summary>不改，或者已经改好了：从现在这些标题起重新看。</summary>
    public void Settle()
    {
        was = now.State == root.Draft.State ? now.All : null;
        Drop();
    }

    public void Stop() => asking?.Cancel();

    private void Drop()
    {
        Stop();
        isWaiting = false;
        Put(null);
    }

    private void Put(TitleOffer? next)
    {
        if (next == offer) return;
        offer = next;
        root.Tell();
    }

    private void Look()
    {
        // 正拼着字的时候，底下那一条不能忽然出来、收起，把纸顶得一动一动的。
        isWaiting = root.IsAnyComposing;
        if (isWaiting) return;
        var all = now.All;
        if (root.IsLocked || root.Card.IsLoose || !root.Card.IsDoc || root.Draft.IsPlain || was is not { } old || old.Count != all.Count)
        {
            Settle();
            return;
        }
        var changed = Enumerable.Range(0, all.Count).Where(at => old[at].Text != all[at].Text).Take(2).ToList();
        // 改回去了，或者一次改了好几个，认不出谁是谁。
        if (changed is not [var own])
        {
            Settle();
            return;
        }
        // 正问着的还是这一处，改的是别的地方。
        if (offer is not null && (offer.Old, offer.New) == (old[own].Text, all[own].Text)) return;
        Stop();
        Put(null);
        if (writer.IsOn(all[own].Range) || !root.IsSaved)
        {
            isWaiting = true;
            return;
        }
        Ask(old, all, own);
    }

    private async void Ask(IReadOnlyList<Heading> old, IReadOnlyList<Heading> all, int own)
    {
        var (mine, by) = (asking = new CancellationTokenSource(), writer);
        int links;
        try
        {
            links = (await root.Model.Library.Retitling(root.Doc, old)).Links;
        }
        catch (Trouble)
        {
            // 够不着，或者正好没了。下次再写、再存的时候还会来看。
            return;
        }
        if (mine.IsCancellationRequested) return;
        if (links == 0)
        {
            Settle();
            return;
        }
        // 问的时候又开始写了，照停下来的时候再说。
        if (now.State != root.Draft.State) return;
        if (root.IsAnyComposing || by.IsOn(all[own].Range))
        {
            isWaiting = true;
            return;
        }
        asker = by;
        Put(new TitleOffer(old[own].Text, all[own].Text, old, links));
    }
}

public sealed partial class Editor
{
    /// <summary>空的是跟着别的窗口的，问那一边。</summary>
    private readonly Titling? titles;

    private Titling Titles => titles ?? root!.Titles;

    /// <summary>底下那一句该问的：改了标题，还有链接指着旧名字。空的是没有。</summary>
    public TitleOffer? Offer => isClosed || IsLocked ? null : Titles.Offer(this);

    /// <summary>不改，或者已经改好了，不再问这一次。</summary>
    public void ForgetOffer() => Titles.Settle();

    /// <summary>光标、选着的字碰着这一行没有。</summary>
    internal bool IsOn(Span line) => !isClosed && (IsCoding ? (IEnumerable<Span>)Carets.Ranges : [PageChosen]).Any(it => it.Start <= line.End && line.Start <= it.End);

    internal void Tell() => Changed?.Invoke();
}
