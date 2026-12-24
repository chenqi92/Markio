namespace Markio.Writing;

/// <summary>一篇文档里用到的图。先占好地方，取来了再画上去。只在界面线程上用。</summary>
/// <param name="room">一行有多宽。</param>
public sealed class Pictures(ILibrary library, DocCard card, Func<double> room)
{
    /// <param name="Path">在来源里的位置。</param>
    /// <param name="Ink">是手写的话，解开了的样子。</param>
    public sealed record Sight(string Path, byte[] Data, double Width, double Height, Handwriting.InkFile? Ink);

    /// <summary>空的是正在取。</summary>
    private readonly Dictionary<string, (bool IsReady, Sight? Sight)> slots = [];

    /// <summary>图来了，用到它的几行要重新排。</summary>
    public event Action<string>? Arrived;

    public Sight? Find(string target) => slots.TryGetValue(target, out var slot) ? slot.Sight : null;

    /// <summary>一行里放得下多大就多大。原图比一行窄的不放大。</summary>
    public Picture Of(string target)
    {
        var width = room();
        if (!slots.TryGetValue(target, out var slot))
        {
            slots[target] = (false, null);
            Load(target);
        }
        if (!slots[target].IsReady) return new Picture(target, Width: width, Height: Math.Round(width / 2));
        if (slots[target].Sight is not { } sight) return new Picture(target);
        var scale = Math.Min(1, width / Math.Max(1, sight.Width));
        return new Picture(target, Width: Math.Round(sight.Width * scale), Height: Math.Round(sight.Height * scale), IsInk: sight.Ink is not null);
    }

    /// <summary>文件在别处换过了，下次用到时重新取。</summary>
    public void Forget()
    {
        foreach (var target in slots.Where(it => it.Value.IsReady).Select(it => it.Key).ToList()) slots.Remove(target);
    }

    private async void Load(string target)
    {
        // 正在排版时来要的，就算当场取得到，也等这一遍排完再说。
        await Task.Yield();
        slots[target] = (true, await Look(target));
        Arrived?.Invoke(target);
    }

    /// <summary>等它取来。打印、导出的时候用，那时候可能还没在屏幕上排过。</summary>
    public async Task<Sight?> Get(string target)
    {
        if (!slots.TryGetValue(target, out var slot) || !slot.IsReady) slots[target] = slot = (true, await Look(target));
        return slot.Sight;
    }

    private async Task<Sight?> Look(string target)
    {
        // 站外的图不去取：打开一篇文档不该让别人的网站知道。
        if (target.Contains("://", StringComparison.Ordinal)) return null;
        try
        {
            if (await library.Locate(target, card.Id) is not { } path) return null;
            var data = await library.Read(path, card.Place);
            return await Task.Run(() => Open(path, data));
        }
        catch (Trouble)
        {
            return null;
        }
    }

    private static Sight? Open(string path, byte[] data)
    {
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return Handwriting.InkFile.Parse(data) is { } ink ? new Sight(path, data, ink.Width, ink.Height - ink.Top, ink) : null;
        // 照片按两倍屏算，和别处看到的一样大。
        return ImageSize.Of(data) is { } size ? new Sight(path, data, size.Width / 2.0, size.Height / 2.0, null) : null;
    }
}
