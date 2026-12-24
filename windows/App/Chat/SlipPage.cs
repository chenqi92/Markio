using Markio.Design;
using Markio.Ui.Editing;
using Markio.Writing;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Chat;

/// <summary>一段照正文那一套排的字，有多高铺多高。回答、卡片里都用它。</summary>
internal sealed partial class SlipPage : Grid
{
    /// <summary>比正文小一点。</summary>
    private const double Size = 15;

    private readonly PageView view;
    private readonly double zoom;

    public Editor Editor { get; }

    /// <summary>变高、变矮了。</summary>
    public event Action? Grown;

    /// <param name="give">拷贝出去之前再换一下的。</param>
    public SlipPage(AppModel model, string text, bool isGrowing, double wide, double zoom, Action<Goal> follow, Func<string, string>? give = null)
    {
        this.zoom = zoom;
        Editor = new Editor(model, text, Face(Math.Max(120, wide)), new Ruler(), isGrowing);
        view = new PageView(Editor) { Follow = follow, Give = give ?? (words => words) };
        view.Grown += () => Grown?.Invoke();
        Children.Add(view);
        SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width > 1 && args.NewSize.Width != args.PreviousSize.Width) Editor.Use(Face(args.NewSize.Width));
        };
    }

    private PageStyle Face(double wide) => new(Worn.Look, Math.Floor(wide), true, Size / Worn.Skin.Type.Size * zoom, Worn.Face) { IsSlip = true };

    /// <summary>排好以后有多高。</summary>
    public double Tall => view.Height;

    /// <summary>外面滚到了哪里，露着的是哪一段。</summary>
    public void See(double from, double to) => view.See(from, to);

    public void Leave()
    {
        view.Leave();
        Editor.Tear();
    }
}
