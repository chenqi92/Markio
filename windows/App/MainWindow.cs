using System.Net.NetworkInformation;
using Markio.Design;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Markio.Ui;

internal sealed partial class MainWindow : Window
{
    private readonly Wardrobe wardrobe;
    private readonly IMemory memory;
    private readonly FileLibrary library = new(Platform.Home, Platform.Files, Environment.MachineName, Platform.Secrets);
    private readonly AppModel model;
    private readonly AddPlace adder;

    /// <summary>从来不换的一层：窗口顶上那条和内容都挂在它上面，换主题只换里面的。</summary>
    private readonly Grid root = new();
    private readonly Border grip = new() { Height = Bar.Tall, VerticalAlignment = VerticalAlignment.Top, Background = Worn.Brush(Tone.White.Faded(0)) };
    private Desk? desk;
    private bool isAsking, isLeft;

    /// <summary>字都存好了，正在传最后几个文件。这时候再开一次的，等着自己开。</summary>
    public bool IsLeaving { get; private set; }

    public MainWindow(Wardrobe wardrobe, IMemory memory)
    {
        (this.wardrobe, this.memory) = (wardrobe, memory);
        model = new AppModel(library, memory);
        adder = new AddPlace(this, model);
        Title = "Markio";
        Content = root;
        root.Loaded += (_, _) => wardrobe.FollowSystem(root.ActualTheme == ElementTheme.Dark);
        root.ActualThemeChanged += (_, _) =>
        {
            if (wardrobe.Shade == Shade.Auto) wardrobe.FollowSystem(root.ActualTheme == ElementTheme.Dark);
        };
        wardrobe.Changed += Build;
        model.Troubled += Say;
        model.Baffled += MarkioApp.Faults.Note;
        Build();
        Platform.Extend(this, grip, root);
        Place();
        AppWindow.Closing += (sender, args) =>
        {
            if (isLeft) return;
            // 先把最后几个字写进文件再走。
            args.Cancel = true;
            _ = model.Attempt(Leave);
        };
        Activated += (sender, args) =>
        {
            // 切出去就存、就传，不等那一会儿；回来马上看看别处改了什么。
            if (args.WindowActivationState == WindowActivationState.Deactivated) _ = model.Attempt(() => model.Leave());
            else library.Wake();
        };
        NetworkChange.NetworkAddressChanged += Connected;
        _ = model.Attempt(model.Begin);
    }

    /// <summary>网断了又连上，不等它隔很久才再试。这一声在后台线程上。</summary>
    private void Connected(object? sender, EventArgs args)
    {
        try
        {
            if (NetworkInterface.GetIsNetworkAvailable()) library.Wake();
        }
        catch (NetworkInformationException)
        {
            // 系统也说不清，等它自己隔一会儿再试。
        }
    }

    /// <summary>照现在的主题搭一遍。正写着的那一篇不关，光标、撤销、滚到哪里都带过去。</summary>
    private void Build()
    {
        root.RequestedTheme = wardrobe.Shade switch { Shade.Light => ElementTheme.Light, Shade.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        Worn.Wear(wardrobe.Look);
        root.Background = Worn.Brush(Use.Page);
        Platform.Tint(this, Worn.Look);
        var baton = desk?.Detach() ?? default;
        desk = new Desk(this, model, memory, adder, baton);
        root.Children.Clear();
        root.Children.Add(grip);
        root.Children.Add(desk);
    }

    public void OpenSettings() => _ = model.Attempt(async () =>
    {
        // 在里面换了主题，关掉以后已经是另一张纸了，光标要自己放回去。
        var wasWriting = desk?.IsWriting == true;
        await SettingsDialog.Show(root.XamlRoot, model, wardrobe, adder);
        if (wasWriting) desk?.Write();
    });

    /// <summary>写着的手写先放进文章里，没放成返回假。</summary>
    public Task<bool> PutInk() => desk?.PutInk() ?? Task.FromResult(true);

    // 叫到前面、出了事、要走了

    /// <summary>又开了一次：不另开一个，把这个窗口叫到前面来。</summary>
    public void Come()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        Platform.Front(this);
    }

    /// <summary>没料到的错。没存的字当场先留一份，再照常存。</summary>
    public void Hold(Exception error)
    {
        model.KeepNow(TimeSpan.FromSeconds(3));
        Say($"没做成：{error.Message}");
        _ = model.Attempt(() => model.SaveAll(TimeSpan.FromSeconds(5)));
    }

    /// <summary>程序马上就没了，只来得及留一份。哪个线程都能叫。</summary>
    public void Keep() => model.KeepNow(TimeSpan.FromSeconds(3));

    private async Task Leave()
    {
        if (isAsking || IsLeaving) return;
        isAsking = true;
        try
        {
            if (!await CanLeave()) return;
        }
        finally
        {
            isAsking = false;
        }
        IsLeaving = true;
        MarkioApp.Leaving();
        NetworkChange.NetworkAddressChanged -= Connected;
        try
        {
            KeepPlace();
            desk?.Leave();
            // 字都在文件里了，剩下的是往服务器上传，不用看着它等。
            Platform.Hide(this);
            await model.Quit();
        }
        finally
        {
            isLeft = true;
            Close();
        }
    }

    /// <summary>都存进去了才走。没存成的一篇一篇问。</summary>
    private async Task<bool> CanLeave()
    {
        if (!await PutInk()) return false;
        while (await model.SaveAll(TimeSpan.FromSeconds(5)) is [var first, ..])
        {
            if (!await UnsavedDialog.Ask(root.XamlRoot, model, first)) return false;
        }
        return true;
    }

    private Toast? toast;

    private void Say(string trouble)
    {
        if (toast is not null) root.Children.Remove(toast);
        var now = toast = new Toast(trouble);
        root.Children.Add(now);
        _ = Fade(now);
    }

    private async Task Fade(Toast one)
    {
        await Task.Delay(6000);
        root.Children.Remove(one);
    }

    // 窗口多大、在哪里

    private void Place()
    {
        if (memory.Window is [var left, var top, var width, var height] && width > 300 && height > 200)
        {
            // 上次用的那块屏幕可能已经拔掉了。
            var area = Platform.Room(new RectInt32(left, top, width, height));
            var isInside = left < area.X + area.Width - 80 && left + width > area.X + 80 && top >= area.Y - 20 && top < area.Y + area.Height - 80;
            if (isInside) AppWindow.MoveAndResize(new RectInt32(left, top, width, height));
            else AppWindow.Resize(new SizeInt32(Math.Min(width, area.Width), Math.Min(height, area.Height)));
            return;
        }
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        AppWindow.Resize(new SizeInt32((int)(1240 * scale), (int)(820 * scale)));
    }

    private void KeepPlace()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return;
        memory.Window = [AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height];
    }
}
