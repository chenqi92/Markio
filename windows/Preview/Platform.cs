using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Markio.Ui;

/// <summary>看样子用的替身：字体去问 fontconfig，密码只记在内存里，文件放在 <c>MARKIO_HOME</c>。</summary>
internal static class Platform
{
    /// <summary>这边的文本框，按键已经处理过了还会照样再打一个字，拦一下。</summary>
    public sealed partial class Box : RichEditBox
    {
        private bool isDone;

        public Func<IReadOnlyList<Markio.Text.Span>> Secrets { get; init; } = () => [];

        public Box() => Loaded += (_, _) =>
        {
            AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, args) =>
            {
                Free();
                if (args.Handled && !IsReadOnly) isDone = IsReadOnly = true;
            }), true);
            AddHandler(KeyUpEvent, new KeyEventHandler((_, _) => Free()), true);
        };

        private void Free()
        {
            if (isDone) isDone = IsReadOnly = false;
        }
    }

    /// <summary>一行的输入框，也有同样的毛病。</summary>
    public sealed partial class Field : TextBox
    {
        private bool isDone;

        public Field() => Loaded += (_, _) =>
        {
            AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, args) =>
            {
                Free();
                if (args.Handled && !IsReadOnly) isDone = IsReadOnly = true;
            }), true);
            AddHandler(KeyUpEvent, new KeyEventHandler((_, _) => Free()), true);
        };

        private void Free()
        {
            if (isDone) isDone = IsReadOnly = false;
        }
    }

    private sealed class Pocket : ISecretStore
    {
        private readonly Dictionary<string, string> all = [];

        public string? Secret(string name)
        {
            lock (all) return all.GetValueOrDefault(name);
        }

        public void Set(string name, string? secret)
        {
            lock (all)
            {
                if (secret is null) all.Remove(name);
                else all[name] = secret;
            }
        }
    }

    private static readonly string root = Environment.GetEnvironmentVariable("MARKIO_HOME") ?? Path.Combine(Path.GetTempPath(), "markio-preview");

    public static Fonts Fonts { get; } = new(InstalledFonts(), kind => kind switch { "serif" => "Noto Serif CJK SC", "monospace" => "DejaVu Sans Mono", _ => "Noto Sans CJK SC" });
    public static ISecretStore Secrets { get; } = new Pocket();
    public static INetwork Network { get; } = new PlainNetwork();

    public static void Dozing(Action<bool> hear)
    {
    }

    public static Writing.IDiagramArtist Artist { get; } = new Drawer();
    public static string Home { get; } = Path.Combine(root, "home");
    public static string Files { get; } = Path.Combine(root, "files");
    public static double Caption => 10;

    public static void Track(ScrollViewer scroll, params UIElement[] layers) => scroll.ViewChanged += (_, _) =>
    {
        foreach (var layer in layers) layer.RenderTransform = new TranslateTransform { Y = -scroll.VerticalOffset };
    };

    public static void Extend(Window window, FrameworkElement grip, FrameworkElement root)
    {
    }

    public static RectInt32 Room(RectInt32 place) => place;

    public static void Front(Window window)
    {
    }

    public static void Hide(Window window)
    {
    }

    public static void Tint(Window window, Design.Look look)
    {
    }

    public static Task<string?> PickFolder(Window window) => Task.FromResult(Environment.GetEnvironmentVariable("MARKIO_PICK"));

    public static Task<IReadOnlyList<string>> PickImages(Window window) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>挑哪几个文件、存到哪里，也照环境里写的来。</summary>
    public static Task<IReadOnlyList<string>> PickFiles(Window window) =>
        Task.FromResult<IReadOnlyList<string>>(Environment.GetEnvironmentVariable("MARKIO_FILES")?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? []);

    public static Task<string?> PickSave(Window window, string name, string kind) => Task.FromResult<string?>(Path.Combine(root, name));

    public static void Reveal(string path) => Console.WriteLine($"指给人看：{path}");

    public static void Launch(string path) => Console.WriteLine($"交给系统打开：{path}");

    public static Task<byte[]> Png(byte[] data) => Task.FromResult(data);

    public static Task Print(Window window, string title, string page) => File.WriteAllTextAsync(Path.Combine(root, "print.html"), page);

    public static Task ExportPdf(
        Window window,
        string page,
        string outputFile,
        string? docTitle = null,
        IReadOnlyList<PdfOutlineHeading>? headings = null) => File.WriteAllTextAsync(outputFile, page);

    public static Task<string?> PickImportFile(Window window) =>
        Task.FromResult(Environment.GetEnvironmentVariable("MARKIO_IMPORT_FILE"));

    public static (FrameworkElement Element, Action<string> SetHtml) CreateHtmlPreview(double minHeight = 320)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
        var scroll = new ScrollViewer { MinHeight = minHeight, Content = block };
        return (scroll, html => block.Text = WebClipper.DomText(Markio.Text.HtmlPaste.MiniDom.Parse(html)).Trim());
    }

    public static Task<(string Url, string Title, string Html)?> CaptureLiveWebPage(Window owner, string initialUrl) =>
        Task.FromResult<(string Url, string Title, string Html)?>(null);

    public static bool IsUrlProtocolRegistered() => false;

    public static bool SetUrlProtocolRegistered(bool enabled) => false;

    public static bool IsMarkdownFileAssociationRegistered() => false;

    public static bool SetMarkdownFileAssociationRegistered(bool enabled) => false;

    public static Task ConfigureJumpList() => Task.CompletedTask;

    public static void SetAlwaysOnTop(Window window, bool alwaysOnTop, int width, int height)
    {
    }

    public static Task SendMail(string subject, string body) => Task.CompletedTask;

    public static void SyncTodoNotifications(IReadOnlyList<Todo> todos, bool enabled)
    {
    }

    public static bool RegisterGlobalHotkey(Window window, string hotkeySpec, Action onTriggered) => false;

    public static void UnregisterGlobalHotkey(Window window)
    {
    }

    public static void ConfigureTray(
        Window window,
        bool enabled,
        Action onOpen,
        Action onQuickNote,
        Action onToday,
        Func<IReadOnlyList<(string Name, Action Open)>> recentProvider,
        Action onSync,
        Action onQuit)
    {
    }

    private static string[] InstalledFonts()
    {
        using var list = Process.Start(new ProcessStartInfo("fc-list", ": family") { RedirectStandardOutput = true })!;
        return [.. list.StandardOutput.ReadToEnd().Split(['\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }
}

/// <summary>滚到哪里搭哪几行。滚出去的就不要了：一行搭起来很快，留着反而要管它是不是旧的。</summary>
internal sealed partial class RowFactory(Func<object, UIElement> make) : ElementFactory
{
    protected override UIElement GetElementCore(Microsoft.UI.Xaml.Controls.ElementFactoryGetArgs args) => make(args.Data);

    protected override void RecycleElementCore(Microsoft.UI.Xaml.Controls.ElementFactoryRecycleArgs args) => args.Element = null;
}
