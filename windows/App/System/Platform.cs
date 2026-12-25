using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Markio.Ui;

/// <summary>要靠 Windows 才能做的几件事。预览工程里另有一份同名的。</summary>
internal static partial class Platform
{
    /// <summary>一行的输入框。</summary>
    public sealed partial class Field : TextBox;

    public static Fonts Fonts { get; } = new(InstalledFonts(), kind => kind switch
    {
        "serif" => "SimSun",
        "monospace" => "Consolas",
        _ => "Microsoft YaHei UI",
    });

    public static ISecretStore Secrets { get; } = new Credentials();

    public static INetwork Network { get; } = new Airwaves();

    /// <summary>电脑要睡了、醒了叫一声，在后台线程上。</summary>
    public static void Dozing(Action<bool> hear) => Airwaves.Dozing(hear);

    /// <summary>目录、索引、旧版本放在这里，丢了可以重建。</summary>
    public static string Home { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Markio");

    /// <summary>应用自己开的来源放在这里，资源管理器里看得见。</summary>
    public static string Files { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Markio");

    /// <summary>右上角三个窗口按钮占多宽。</summary>
    public static double Caption => 140;

    /// <summary><paramref name="layers"/> 里画的东西跟着文本框一起滚，和字错不开。</summary>
    public static void Track(ScrollViewer scroll, params UIElement[] layers)
    {
        var moved = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scroll);
        foreach (var layer in layers)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(layer, true);
            var visual = ElementCompositionPreview.GetElementVisual(layer);
            var follow = visual.Compositor.CreateExpressionAnimation("scroll.Translation.Y");
            follow.SetReferenceParameter("scroll", moved);
            visual.StartAnimation("Translation.Y", follow);
        }
    }

    /// <summary>内容一直画到窗口顶上，顶上那一条能拖动，里面的按钮照样能点。</summary>
    public static void Extend(Window window, FrameworkElement grip, FrameworkElement root)
    {
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(grip);
        window.AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Markio.ico"));
        var input = InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id);
        var last = Array.Empty<RectInt32>();
        root.LayoutUpdated += (_, _) =>
        {
            if (root.XamlRoot is not { } xaml) return;
            var now = Buttons(root, grip.ActualHeight).Select(it => Pixels(it, xaml.RasterizationScale)).ToArray();
            if (now.AsSpan().SequenceEqual(last)) return;
            last = now;
            input.SetRegionRects(NonClientRegionKind.Passthrough, now);
        };
    }

    /// <summary>这一块地方落在哪个屏幕上，那个屏幕有多大能用。</summary>
    public static RectInt32 Room(RectInt32 place) => DisplayArea.GetFromRect(place, DisplayAreaFallback.Primary).WorkArea;

    /// <summary>到最前面来。</summary>
    public static void Front(Window window) => SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>先从屏幕上拿走，手上的事接着做完。</summary>
    public static void Hide(Window window) => window.AppWindow.Hide();

    public static void Tint(Window window, Design.Look look)
    {
        var bar = window.AppWindow.TitleBar;
        var ink = look[Design.Use.BarInk2];
        (bar.ButtonBackgroundColor, bar.ButtonInactiveBackgroundColor) = (Colors.Transparent, Colors.Transparent);
        (bar.ButtonForegroundColor, bar.ButtonInactiveForegroundColor) = (ink.Color(), ink.Faded(0.6).Color());
        (bar.ButtonHoverForegroundColor, bar.ButtonHoverBackgroundColor) = (ink.Color(), look[Design.Use.BarInk].Faded(0.1).Color());
        (bar.ButtonPressedForegroundColor, bar.ButtonPressedBackgroundColor) = (ink.Color(), look[Design.Use.BarInk].Faded(0.16).Color());
    }

    /// <summary>顶上那一条里能点的东西。</summary>
    private static IEnumerable<Rect> Buttons(FrameworkElement root, double height)
    {
        var waiting = new Stack<DependencyObject>([root]);
        while (waiting.TryPop(out var at))
        {
            if (at is UIElement { Visibility: Visibility.Collapsed }) continue;
            if (at is FrameworkElement element && at != root)
            {
                var box = element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (box.Top >= height) continue;
                if (at is Button or TextBox)
                {
                    yield return box;
                    continue;
                }
                // 长长的列表不用往里找，里面不会有伸到顶上的按钮。
                if (at is ItemsRepeater or RichEditBox) continue;
            }
            for (var one = VisualTreeHelper.GetChildrenCount(at) - 1; one >= 0; one--) waiting.Push(VisualTreeHelper.GetChild(at, one));
        }
    }

    private static RectInt32 Pixels(Rect box, double scale) =>
        new((int)Math.Round(box.X * scale), (int)Math.Round(box.Y * scale), (int)Math.Round(box.Width * scale), (int)Math.Round(box.Height * scale));

    public static async Task<string?> PickFolder(Window window) =>
        (await new FolderPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary }.PickSingleFolderAsync())?.Path;

    public static async Task<IReadOnlyList<string>> PickImages(Window window)
    {
        var picker = new FileOpenPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var kind in Editing.Images.Kinds) picker.FileTypeFilter.Add(kind);
        return [.. (await picker.PickMultipleFilesAsync()).Select(it => it.Path)];
    }

    public static async Task<IReadOnlyList<string>> PickFiles(Window window)
    {
        var picker = new FileOpenPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        return [.. (await picker.PickMultipleFilesAsync()).Select(it => it.Path)];
    }

    /// <summary>存到哪里、叫什么。已经有的，系统会先问要不要换掉。</summary>
    /// <param name="kind">扩展名，带点。没有的随人写。</param>
    public static async Task<string?> PickSave(Window window, string name, string kind)
    {
        var picker = new FileSavePicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
        if (kind.Length > 0) (picker.DefaultFileExtension, picker.FileTypeChoices[kind.TrimStart('.').ToUpperInvariant()]) = (kind, [kind]);
        else picker.SuggestedFileName = name;
        return (await picker.PickSaveFileAsync())?.Path;
    }

    // 资源管理器

    /// <summary>打开它在的文件夹，把它选上。路径里有空格、逗号、汉字都一样，不经过命令行。</summary>
    public static void Reveal(string path)
    {
        var list = ILCreateFromPath(path);
        if (list == IntPtr.Zero) throw new Trouble(TroubleCode.NotFound, $"“{Path.GetFileName(path)}”不在了");
        try
        {
            if (SHOpenFolderAndSelectItems(list, 0, IntPtr.Zero, 0) != 0) throw new Trouble(TroubleCode.Other, "资源管理器没有打开");
        }
        finally
        {
            ILFree(list);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ILCreateFromPathW")]
    private static extern IntPtr ILCreateFromPath(string path);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr list);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);

    /// <summary>用系统里管这种文件的那个软件打开。</summary>
    public static void Launch(string path)
    {
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new Trouble(TroubleCode.Other, $"打不开“{Path.GetFileName(path)}”", error);
        }
    }

    /// <summary>系统认得的图，换成 PNG。</summary>
    public static async Task<byte[]> Png(byte[] data)
    {
        try
        {
            using var from = new MemoryStream(data).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(from);
            using var picture = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            using var to = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, to);
            encoder.SetSoftwareBitmap(picture);
            await encoder.FlushAsync();
            var whole = new byte[to.Size];
            await to.AsStreamForRead().ReadExactlyAsync(whole);
            return whole;
        }
        catch (COMException error)
        {
            throw new Trouble(TroubleCode.Unreadable, "这种图片打不开", error);
        }
    }

    // 装了哪些字体

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, Letters, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }

    private delegate int FontFound(ref LogFont font, IntPtr metrics, uint type, IntPtr data);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumFontFamiliesExW")]
    private static extern int EnumFontFamilies(IntPtr dc, ref LogFont filter, FontFound found, IntPtr data, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    private static HashSet<string> InstalledFonts()
    {
        const byte anyCharSet = 1;
        var names = new HashSet<string>();
        var screen = GetDC(IntPtr.Zero);
        try
        {
            var filter = new LogFont { Letters = anyCharSet, FaceName = "" };
            EnumFontFamilies(screen, ref filter, (ref LogFont font, IntPtr _, uint _, IntPtr _) =>
            {
                names.Add(font.FaceName);
                return 1;
            }, IntPtr.Zero, 0);
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, screen);
        }
        return names;
    }
}

/// <summary>滚到哪里搭哪几行。滚出去的就不要了：一行搭起来很快，留着反而要管它是不是旧的。</summary>
internal sealed partial class RowFactory(Func<object, UIElement> make) : IElementFactory
{
    public UIElement GetElement(Microsoft.UI.Xaml.ElementFactoryGetArgs args) => make(args.Data);

    public void RecycleElement(Microsoft.UI.Xaml.ElementFactoryRecycleArgs args) => args.Element = null;
}
