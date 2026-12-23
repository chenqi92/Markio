using Markio.Design;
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

    /// <summary>从来不换的一层：窗口顶上那条和内容都挂在它上面，换主题只换里面的。</summary>
    private readonly Grid root = new();
    private readonly Border grip = new() { Height = Bar.Tall, VerticalAlignment = VerticalAlignment.Top, Background = Worn.Brush(Tone.White.Faded(0)) };
    private Desk? desk;
    private bool isLeaving;

    public MainWindow(Wardrobe wardrobe, IMemory memory)
    {
        (this.wardrobe, this.memory) = (wardrobe, memory);
        model = new AppModel(library, memory);
        Title = "Markio";
        Content = root;
        root.Loaded += (_, _) => wardrobe.FollowSystem(root.ActualTheme == ElementTheme.Dark);
        root.ActualThemeChanged += (_, _) =>
        {
            if (wardrobe.Shade == Shade.Auto) wardrobe.FollowSystem(root.ActualTheme == ElementTheme.Dark);
        };
        wardrobe.Changed += Build;
        model.Troubled += Say;
        Build();
        Platform.Extend(this, grip, root);
        Place();
        AppWindow.Closing += async (_, args) =>
        {
            if (isLeaving) return;
            // 先把最后几个字写进文件再走。
            args.Cancel = true;
            await Leave();
        };
        Activated += (_, args) =>
        {
            // 切出去就存，不等那一会儿。
            if (args.WindowActivationState == WindowActivationState.Deactivated) desk?.Save();
        };
        _ = model.Begin();
    }

    /// <summary>照现在的主题搭一遍。</summary>
    private void Build()
    {
        Worn.Wear(wardrobe.Look);
        root.RequestedTheme = wardrobe.Shade switch { Shade.Light => ElementTheme.Light, Shade.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        root.Background = Worn.Brush(Use.Page);
        Platform.Tint(this, Worn.Look);
        desk?.Leave();
        desk = new Desk(this, model, wardrobe, memory);
        root.Children.Clear();
        root.Children.Add(grip);
        root.Children.Add(desk);
    }

    private async Task Leave()
    {
        desk?.Leave();
        KeepPlace();
        await model.Finished();
        await library.DisposeAsync();
        isLeaving = true;
        Close();
    }

    private async void Say(string trouble)
    {
        var last = root.Children.OfType<Toast>().FirstOrDefault();
        if (last is not null) root.Children.Remove(last);
        var toast = new Toast(trouble);
        root.Children.Add(toast);
        await Task.Delay(6000);
        root.Children.Remove(toast);
    }

    // 窗口多大、在哪里

    private void Place()
    {
        if (memory.Window is [var left, var top, var width, var height] && width > 300 && height > 200)
        {
            // 上次用的那块屏幕可能已经拔掉了。
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromRect(new RectInt32(left, top, width, height), Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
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
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: not Microsoft.UI.Windowing.OverlappedPresenterState.Restored }) return;
        memory.Window = [AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height];
    }
}
