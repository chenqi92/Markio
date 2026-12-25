using Markio.Writing;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Streams;

namespace Markio.Ui.Editing;

/// <summary>把图片文件变成屏幕上能画的。</summary>
internal static class Images
{
    /// <summary>挑图片的时候认哪几种。</summary>
    public static readonly string[] Kinds = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp", ".tif", ".tiff"];

    /// <summary>别的软件都认得的几种，原样放进去。</summary>
    private static readonly HashSet<string> kept = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp" };

    private sealed class DecodeState
    {
        public bool IsReady;
        public List<Action>? Waiters = [];

        public void MarkReady()
        {
            IsReady = true;
            var pending = Waiters;
            Waiters = null;
            if (pending is null) return;
            foreach (var waiter in pending) waiter();
        }
    }

    /// <summary>解一次就留着，这张图不用了跟着没。</summary>
    private static readonly ConditionalWeakTable<Pictures.Sight, BitmapImage> known = [];
    private static readonly ConditionalWeakTable<BitmapImage, DecodeState> states = [];

    public static BitmapImage Of(Pictures.Sight sight) => Of(sight, out _);

    public static BitmapImage Of(Pictures.Sight sight, out bool isReady, Action? onReady = null)
    {
        var bitmap = known.GetValue(sight, it =>
        {
            var image = new BitmapImage();
            var state = new DecodeState();
            states.Add(image, state);
            Fill(image, it.Data, state);
            return image;
        });
        if (!states.TryGetValue(bitmap, out var tracked))
        {
            isReady = true;
            return bitmap;
        }
        isReady = tracked.IsReady;
        if (!isReady && onReady is not null) tracked.Waiters?.Add(onReady);
        return bitmap;
    }

    private static readonly ConditionalWeakTable<byte[], BitmapImage> drawn = [];

    /// <summary>画好的图表，白天、夜里各一张。</summary>
    public static BitmapImage Of(DiagramDrawing drawing, bool isDark) => drawn.GetValue(isDark ? drawing.PngDark : drawing.Png, data =>
    {
        var image = new BitmapImage();
        Fill(image, data, null);
        return image;
    });

    private static async void Fill(BitmapImage image, byte[] data, DecodeState? state)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);
            await image.SetSourceAsync(stream);
            state?.MarkReady();
        }
        catch (Exception)
        {
            // 大小量得出来，内容却解不开：留着空白，不影响别的字。
            state?.MarkReady();
        }
    }

    /// <summary>整个文件读成能摆上来的，解不开就说出来。</summary>
    public static async Task<Microsoft.UI.Xaml.Media.ImageSource> Load(byte[] data, string path)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(data.AsBuffer());
        stream.Seek(0);
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var drawing = new SvgImageSource();
            return await drawing.SetSourceAsync(stream) == SvgImageSourceLoadStatus.Success ? drawing : throw new InvalidDataException();
        }
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    public static bool IsImage(string path) => Kinds.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>挑来的、拖进来的图，放在这一篇旁边的“附件”里。少见的几种换成 PNG，别的软件才打得开。</summary>
    public static async Task Attach(Editor editor, string path)
    {
        var data = await File.ReadAllBytesAsync(path);
        var kind = Path.GetExtension(path).ToLowerInvariant();
        if (!kept.Contains(kind)) (data, kind) = (await Platform.Png(data), ".png");
        await Attach(editor, data, kind);
    }

    public static Task Attach(Editor editor, byte[] data, string kind) => editor.Attach(data, $"图片 {DateTime.Now:yyyy-MM-dd HHmmss}{kind}", "附件");
}
