namespace Markio;

/// <summary>侧栏现在看哪一样，开着还是收着，多宽。只在界面线程上用。</summary>
public sealed class SideState
{
    public const double Least = 200, Most = 420;

    private readonly Action touched;

    internal SideState(AppModel model, Action touched)
    {
        this.touched = touched;
        Sweep = new Sweeping(model);
        Tree.Changed += touched;
    }

    public event Action? Changed;

    public SideView View { get; private set; }
    public bool IsShowingFeeds { get; private set; }
    public bool IsShown { get; private set; } = true;
    public double Width { get; private set; } = 260;

    /// <summary>要在标签那一栏里展开哪一个。</summary>
    public string? Tag { get; set; }

    /// <summary>再按一次全库查找，光标回到输入框：每按一次加一。</summary>
    public int Searching { get; private set; }

    public TreeState Tree { get; } = new();

    /// <summary>全库查找和替换。</summary>
    public Sweeping Sweep { get; }

    /// <summary>换到这一样看，收着的打开。</summary>
    public void Look(SideView view)
    {
        (View, IsShowingFeeds, IsShown) = (view, false, true);
        if (view == SideView.Search) Searching++;
        Told();
    }

    /// <summary>切换到订阅栏（有订阅时侧栏第五项）。</summary>
    public void ShowFeeds()
    {
        (IsShowingFeeds, IsShown) = (true, true);
        Told();
    }

    public void Toggle()
    {
        IsShown = !IsShown;
        Told();
    }

    public void Resize(double width)
    {
        Width = Math.Clamp(width, Least, Most);
        Told();
    }

    private void Told()
    {
        Changed?.Invoke();
        touched();
    }

    internal Session.SideState Saved => new() { View = View, Width = Width, IsShown = IsShown, Open = [.. Tree.Open], Place = Tree.Place };

    internal void Restore(Session.SideState last)
    {
        (View, IsShown, Width) = (last.View, last.IsShown, Math.Clamp(last.Width, Least, Most));
        Tree.Restore(last.Open, last.Place);
        Changed?.Invoke();
    }
}
