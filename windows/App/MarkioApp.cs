using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

public sealed partial class MarkioApp : Application
{
    private static MainWindow? window;

    /// <summary>没料到的错记在这里。</summary>
    internal static Faults Faults { get; } = new(Path.Combine(Platform.Home, "faults.log"));

    /// <summary>从系统里来的、要打开的文件：开的时候给的，和开着的时候又交过来的。</summary>
    internal static Inbox Inbox { get; } = new();

    /// <summary>窗口开始退了，再开一次的不要再来找这一个。</summary>
    internal static Action Leaving { get; set; } = () => { };

    public MarkioApp()
    {
        UnhandledException += (_, args) =>
        {
            Faults.Note(args.Exception);
            // 界面上哪一处出了错，不能连着正在写的一起没了。窗口都没出来的就让它退，不然留个看不见的占着，再开都交给它。
            args.Handled = window is not null;
            window?.Hold(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            window?.Keep();
            if (args.ExceptionObject is Exception error) Faults.Note(error);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Faults.Note(args.Exception);
            args.SetObserved();
        };
    }

    /// <summary>又开了一次，把开着的窗口叫到前面来。哪个线程都能叫。返回假是正在退，让它等等自己开。</summary>
    /// <param name="files">又开的那一次带着的文件。</param>
    internal static bool Call(IReadOnlyList<string>? files = null)
    {
        // 正在退的不接，不然文件交到它手里就没了。
        if (window is { IsLeaving: true }) return false;
        Inbox.Put(files ?? []);
        // 窗口还没搭好的，马上就出来了。
        return window is not { } now || now.DispatcherQueue.TryEnqueue(now.Come);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        var design = Path.Combine(AppContext.BaseDirectory, "design");
        var skins = Directory.GetFiles(Path.Combine(design, "themes"), "*.json").Select(it => Skin.Parse(File.ReadAllText(it))).OrderBy(it => it.Order).ToList();
        Worn.Covers = new CoverArt(File.ReadAllText(Path.Combine(design, "covers.json")));
        var memory = new SavedMemory(Path.Combine(Platform.Home, "memory.json"));
        var first = new MainWindow(new Wardrobe(skins, memory), memory);
        first.Activate();
        window = first;
    }
}
