using Markio.Text;

namespace Markio.Writing;

/// <summary>
/// 一张只看的条子：不是文件、可是要照正文那一套排的字，比如正往外说的回答。不存、不进标签、不能改；多出来的字接在后面，前面排好的不重排。
/// </summary>
public sealed partial class Editor
{
    /// <summary>是一张条子。</summary>
    private readonly bool isSlip;
    public bool IsSlip => isSlip;

    /// <summary>还在往外说：图表先照原文放着，说完了再画，不然每多一个字就要重画一次。</summary>
    public bool IsGrowing { get; private set; }

    public Editor(AppModel model, string text, PageStyle page, IRuler ruler, bool isGrowing = false)
    {
        (isSlip, IsGrowing, Model, Page, this.ruler, Doc) = (true, isGrowing, model, page, ruler, Guid.NewGuid());
        // 编一个哪处来源都没有的，别处问起来都是不能改、找不到。
        Card = new DocCard(Doc, Guid.NewGuid(), "回答.md", "回答", "", DateTimeOffset.UtcNow);
        Coding = new Coding();
        Draft = new Draft(text);
        brush = Draft.NewBrush();
        saved = new Saved(text, "");
        Finding = new Finding(this);
        titles = new Titling(this, text);
        wasLocked = true;
        Pictures = new Pictures(model.Library, Card, () => Page.Width);
        Pictures.Arrived += FitPicture;
        deafen = () => { };
    }

    /// <summary>现在是这些字。多半只是后面多了一截，只动不一样的那一段。</summary>
    public void Tell(string now, bool isGrowing)
    {
        if (!isSlip) throw new InvalidOperationException("不是条子");
        var wasGrowing = IsGrowing;
        IsGrowing = isGrowing;
        var old = Draft.Text;
        if (now != old)
        {
            var head = old.AsSpan().CommonPrefixLength(now);
            if (head > 0 && char.IsHighSurrogate(old[head - 1])) head--;
            var (tail, most) = (0, Math.Min(old.Length, now.Length) - head);
            while (tail < most && old[old.Length - 1 - tail] == now[now.Length - 1 - tail]) tail++;
            if (tail > 0 && char.IsLowSurrogate(old[old.Length - tail])) tail--;
            var edit = new TextEdit(new Span(head, old.Length - tail), now[head..(now.Length - tail)]);
            Draft.Edit(edit.Range, edit.Text);
            Apply(new TextChange([edit]), isFresh: false, isOwn: false);
        }
        if (wasGrowing && !isGrowing) FitDiagrams();
    }

    /// <summary>条子不看了。</summary>
    public void Tear()
    {
        if (!isSlip) throw new InvalidOperationException("不是条子");
        (isClosed, surface) = (true, null);
        Pictures.Arrived -= FitPicture;
    }
}
