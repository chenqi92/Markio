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

    public static Task<byte[]> Png(byte[] data) => Task.FromResult(data);

    public static Task Print(Window window, string title, string page) => File.WriteAllTextAsync(Path.Combine(root, "print.html"), page);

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
