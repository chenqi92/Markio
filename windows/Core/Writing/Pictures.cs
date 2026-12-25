using System.Globalization;
using System.Net.Http;

namespace Markio.Writing;

/// <summary>一篇文档里用到的图。先占好地方，取来了再画上去。只在界面线程上用。</summary>
/// <param name="room">一行有多宽。</param>
public sealed class Pictures(ILibrary library, DocCard card, Func<double> room, Func<string, bool>? isDomainAllowed = null)
{
    private static readonly HttpClient RemoteHttp = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <param name="Path">在来源里的位置。</param>
    /// <param name="Ink">是手写的话，解开了的样子。</param>
    public sealed record Sight(string Path, byte[] Data, double Width, double Height, Handwriting.InkFile? Ink);

    /// <summary>没取到这台设备上的那一格有多高。</summary>
    private const double Low = 64;

    /// <param name="IsReady">假的是正在看。</param>
    /// <param name="Later">附件还没取下来，它在来源里的位置。</param>
    private sealed record Slot(bool IsReady, Sight? Sight = null, string? Later = null, bool IsRemoteBlocked = false, string RemoteHost = "");

    private readonly Dictionary<string, Slot> slots = [];
    private readonly HashSet<string> allowedOnce = new(StringComparer.Ordinal);

    /// <summary>正取着的，取到了多少，和怎么停。</summary>
    private readonly Dictionary<string, (Fetched Got, CancellationTokenSource Stop)> fetching = [];

    /// <summary>图来了，用到它的几行要重新排。取着的时候每来一点也说一声。</summary>
    public event Action<string>? Arrived;

    public Sight? Find(string target) => slots.TryGetValue(target, out var slot) ? slot.Sight : null;

    /// <summary>还没取到这台设备上的，它在来源里的位置。取来了的、根本没有的是空的。</summary>
    public string? Later(string target) => slots.TryGetValue(target, out var slot) ? slot.Later : null;

    /// <summary>正取着的，取到了多少。没在取是空的。</summary>
    public Fetched? Got(string target) => fetching.TryGetValue(target, out var one) ? one.Got : null;

    private int? Percent(string target) => Got(target) is not { } got ? null : got.All is > 0 and var all ? (int)Math.Clamp(got.Done * 100 / all, 0, 99) : 0;

    public static (string CleanLabel, int? Width) SplitWidthLabel(string rawLabel)
    {
        if (string.IsNullOrEmpty(rawLabel)) return ("", null);
        var trimmed = rawLabel.Trim();
        if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var onlyNum) && onlyNum is >= 40 and <= 2400)
        {
            return ("", onlyNum);
        }
        var pipe = rawLabel.LastIndexOf('|');
        if (pipe >= 0 && int.TryParse(rawLabel[(pipe + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var tailNum) && tailNum is >= 40 and <= 2400)
        {
            return (rawLabel[..pipe], tailNum);
        }
        return (rawLabel, null);
    }

    public static Picture ApplyRequestedWidth(Picture picture, int? requestedWidth, double maxWidth)
    {
        if (requestedWidth is not (> 0 and var req) || picture.Height <= 0 || picture.IsLater || picture.IsRemoteBlocked)
        {
            return picture with { RequestedWidth = requestedWidth };
        }
        var clampedW = Math.Min(maxWidth, req);
        var ratio = picture.Height / Math.Max(1.0, picture.Width);
        return picture with { Width = Math.Round(clampedW), Height = Math.Max(1, Math.Round(clampedW * ratio)), RequestedWidth = req };
    }

    /// <summary>只允许取这一张外链图。</summary>
    public void AllowOnce(string target)
    {
        allowedOnce.Add(target);
        slots.Remove(target);
        slots[target] = new Slot(false);
        Load(target);
    }

    /// <summary>外链域名白名单变化后，重新检查所有站外图片。</summary>
    public void ReloadRemotes()
    {
        foreach (var target in slots.Keys.Where(k => AppModel.ExtractRemoteHost(k) is not null).ToList())
        {
            slots.Remove(target);
            slots[target] = new Slot(false);
            Load(target);
        }
    }

    /// <summary>别处取来了一个附件，用到它的重新看。</summary>
    public void Came(string path)
    {
        foreach (var target in slots.Where(it => it.Value.Later == path && !fetching.ContainsKey(it.Key)).Select(it => it.Key).ToList()) Load(target);
    }

    /// <summary>一行里放得下多大就多大。原图比一行窄的不放大。</summary>
    public Picture Of(string target)
    {
        var width = room();
        if (!slots.TryGetValue(target, out var slot))
        {
            if (AppModel.ExtractRemoteHost(target) is { } blockedHost && !IsRemotePermitted(target))
            {
                slots[target] = slot = new Slot(true, IsRemoteBlocked: true, RemoteHost: blockedHost);
                return new Picture(target, Width: width, Height: Low, IsRemoteBlocked: true, RemoteHost: blockedHost);
            }
            slots[target] = slot = new Slot(false);
            Load(target);
        }
        if (!slot.IsReady) return new Picture(target, Width: width, Height: Math.Round(width / 2));
        if (slot.IsRemoteBlocked) return new Picture(target, Width: width, Height: Low, IsRemoteBlocked: true, RemoteHost: slot.RemoteHost);
        if (slot.Later is not null) return new Picture(target, Width: width, Height: Low, IsLater: true, Percent: Percent(target));
        if (slot.Sight is not { } sight) return new Picture(target);
        var scale = Math.Min(1, width / Math.Max(1, sight.Width));
        return new Picture(target, Width: Math.Round(sight.Width * scale), Height: Math.Round(sight.Height * scale), IsInk: sight.Ink is not null);
    }

    private bool IsRemotePermitted(string target) =>
        allowedOnce.Contains(target) || isDomainAllowed?.Invoke(target) == true;

    /// <summary>文件在别处换过了，下次用到时重新取。</summary>
    public void Forget()
    {
        foreach (var target in slots.Where(it => it.Value.IsReady).Select(it => it.Key).ToList()) slots.Remove(target);
    }

    private async void Load(string target)
    {
        // 正在排版时来要的，就算当场取得到，也等这一遍排完再说。
        await Task.Yield();
        slots[target] = await Look(target);
        Arrived?.Invoke(target);
    }

    /// <summary>点开了才取的，现在就取，取好了自己画上。再叫一次 <see cref="Stop"/> 就不取了。没取成的抛 <see cref="Trouble"/>。</summary>
    public async Task Fetch(string target)
    {
        if (Later(target) is not { } path || fetching.ContainsKey(target)) return;
        using var stop = new CancellationTokenSource();
        fetching[target] = (new Fetched(0, null), stop);
        Arrived?.Invoke(target);
        try
        {
            await library.Fetch(path, card.Place, new Progress<Fetched>(got =>
            {
                if (!fetching.TryGetValue(target, out var now) || now.Stop != stop) return;
                fetching[target] = (got, stop);
                Arrived?.Invoke(target);
            }), stop.Token);
        }
        catch (OperationCanceledException)
        {
            // 自己不要了。
        }
        finally
        {
            fetching.Remove(target);
            slots[target] = await Look(target);
            Arrived?.Invoke(target);
        }
    }

    public void Stop(string target)
    {
        if (fetching.TryGetValue(target, out var one)) one.Stop.Cancel();
    }

    /// <summary>等它取来。打印、导出的时候用，那时候可能还没在屏幕上排过。没取到这台设备上的不去取，当成没有。</summary>
    public async Task<Sight?> Get(string target)
    {
        if (!slots.TryGetValue(target, out var slot) || !slot.IsReady) slots[target] = slot = await Look(target);
        return slot.Sight;
    }

    private async Task<Slot> Look(string target)
    {
        if (target.Contains("://", StringComparison.Ordinal))
        {
            if (AppModel.ExtractRemoteHost(target) is not { } host) return new Slot(true);
            if (!IsRemotePermitted(target)) return new Slot(true, IsRemoteBlocked: true, RemoteHost: host);
            try
            {
                var remoteBytes = await RemoteHttp.GetByteArrayAsync(target);
                return new Slot(true, ImageSize.Of(remoteBytes) is { } size ? new Sight(target, remoteBytes, size.Width / 2.0, size.Height / 2.0, null) : null);
            }
            catch (Exception)
            {
                return new Slot(true);
            }
        }
        string? path = null;
        try
        {
            path = await library.Locate(target, card.Id);
            if (path is null) return new Slot(true);
            var data = await library.Read(path, card.Place);
            // 照片只读文件头里的宽高先占准地方，不用等整张图解码；手写 SVG 放到后台去解。
            if (!path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                return new Slot(true, ImageSize.Of(data) is { } size ? new Sight(path, data, size.Width / 2.0, size.Height / 2.0, null) : null);
            }
            return new Slot(true, await Task.Run(() => OpenSvg(path, data)));
        }
        catch (Trouble trouble)
        {
            return new Slot(true, Later: trouble.Code == TroubleCode.Away ? path : null);
        }
    }

    private static Sight? OpenSvg(string path, byte[] data) =>
        Handwriting.InkFile.Parse(data) is { } ink ? new Sight(path, data, ink.Width, ink.Height - ink.Top, ink) : null;
}
