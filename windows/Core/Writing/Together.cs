using Markio.Text;

namespace Markio.Writing;

/// <summary>
/// 同一篇在几个窗口里开着：文字、撤销、存没存都只有一份，在主窗口的模型手里那一个编辑器上（<c>root</c>）；
/// 别的窗口各有一个跟着它的，自己的光标、看法、翻到哪里、排版。哪一边改了字，别的几边当场跟上。
/// </summary>
public sealed partial class Editor
{
    private readonly Editor? root;
    private readonly List<Editor> twins = [];

    /// <summary>各自记着屏幕上涂到哪一次，不和别的窗口混在一起。</summary>
    private readonly Draft.Brush brush;

    /// <summary>别的窗口里也开着这一篇：这里关了，字还在那里。</summary>
    public bool IsShared => root is not null ? root.twins.Count > 1 || !root.IsLoose || root.Model.Tabs[Doc] is not null : twins.Count > 0;

    /// <summary>有一个窗口正拼着字，这时候不许换掉屏幕上的字，也不存。</summary>
    internal bool IsAnyComposing => IsComposing || twins.Exists(it => it.IsComposing);

    /// <summary>在另一个窗口里接着写 <paramref name="origin"/> 那一篇。</summary>
    /// <param name="model">那个窗口的。</param>
    internal Editor(Editor origin, AppModel model, PageStyle page, IRuler ruler)
    {
        (root, Model, Card, Page, this.ruler, Doc) = (origin, model, origin.Card, page, ruler, origin.Doc);
        (size, Language, Coding, Draft, Count, Headings) = (origin.size, origin.Language, origin.Coding, origin.Draft, origin.Count, origin.Headings);
        brush = Draft.NewBrush();
        Finding = new Finding(this);
        // 刚开出来的，看法、停在哪里和原来那边一样。
        Restore(origin.Mode, model.Tabs.Views.GetValueOrDefault(Doc) ?? origin.Stance);
        wasLocked = IsLocked;
        Pictures = new Pictures(model.Library, Card, () => Page.Width, model.IsImageDomainAllowed);
        Pictures.Arrived += FitPicture;
        deafen = () => origin.Changed -= Echo;
        origin.Changed += Echo;
        origin.twins.Add(this);
        model.Changed += Look;
        model.RemoteImagesChanged += ReloadRemotePictures;
        model.Hold(this);
        Outline();
    }

    /// <summary>存没存进去、为什么没存进去，都是原来那边说了算。</summary>
    private void Echo() => Changed?.Invoke();

    /// <summary>刚读出来、还没有窗口来接的。</summary>
    internal void Loosen() => IsLoose = true;

    /// <summary>这一边改了字，告诉别的几边。</summary>
    private void Share(Values<TextEdit> edits)
    {
        if (edits.Count == 0) return;
        var own = root ?? this;
        foreach (var other in own.twins.Append(own).ToList()) if (other != this) other.Follow(new TextChange(edits));
    }

    /// <summary>字已经在 <see cref="Draft"/> 里换过了，这一边的光标、样子跟上。</summary>
    private void Follow(TextChange change)
    {
        if (isClosed) return;
        Apply(change, isFresh: false, isOwn: false);
        Outline();
    }

    /// <summary>跟着的这一个收好了。字在原来那边，不用再留。</summary>
    private async Task<bool> Part(Editor origin)
    {
        isClosed = true;
        Leave();
        Finding.Close();
        StopWork();
        outlining?.Cancel();
        deafen();
        Model.Changed -= Look;
        Model.RemoteImagesChanged -= ReloadRemotePictures;
        Draft.Drop(brush);
        origin.twins.Remove(this);
        Model.Drop(this);
        var isSaved = await origin.Save();
        origin.Model.LetGo(origin);
        return isSaved;
    }
}
