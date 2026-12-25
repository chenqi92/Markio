using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui;

/// <summary>添一处来源、把断了的修好、断开。添的时候先问从哪里来：本机的文件夹，或者连一个服务器。</summary>
internal sealed class AddPlace(MainWindow window, AppModel model)
{
    public void Attach(Button button) => button.Click += (_, _) => Menu(button.XamlRoot).ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });

    private MenuFlyout Menu(XamlRoot root) => Menus.Of(Items(root));

    /// <summary>从哪里来：本机的文件夹，或者连一个服务器。</summary>
    public MenuFlyoutItemBase[] Items(XamlRoot root) =>
    [
        Menus.Item("打开文件夹", Glyph.Folder, () => _ = model.Attempt(Folder)),
        Menus.Split(),
        Menus.Item("另一台设备", Glyph.Share, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.Peer))),
        Menus.Item("Git", Glyph.Code, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.Git))),
        Menus.Item("OneDrive", Glyph.Layers, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.OneDrive))),
        Menus.Item("Dropbox", Glyph.PutDown, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.Dropbox))),
        Menus.Item("百度网盘", Glyph.Drive, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.Baidu))),
        Menus.Item("阿里云盘", Glyph.Drive, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.Alipan))),
        Menus.Item("WebDAV", Glyph.Drive, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.WebDav))),
        Menus.Item("S3", Glyph.Bucket, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, RemoteKind.S3))),
    ];

    /// <summary>挑一个文件夹添成来源，侧栏跟着看它。</summary>
    public async Task Folder()
    {
        if (await Platform.PickFolder(window) is { } path) await model.Open(path);
    }

    public Task Settings(Place place, XamlRoot root) => model.Attempt(() => PlaceSettingsDialog.Show(window, root, model, place));

    public Task Host(Place place, XamlRoot root) => model.Attempt(() => PeerHostDialog.Show(root, model, place));

    /// <summary>直接到能修的地方：文件夹重新选一个，证书变了先核对，不让写的再试一次，其余打开连接页。</summary>
    public Task Mend(Place place, XamlRoot root) => model.Attempt(async () =>
    {
        var status = model.Status.GetValueOrDefault(place.Id);
        if (status?.Certificate is { } cert)
        {
            await CertificateDialog.Show(root, model, cert, place.Id);
            return;
        }
        if (status?.Refused is not null)
        {
            await model.Library.Retry(place.Id);
            await model.Refresh();
            return;
        }
        switch (place.Origin)
        {
            case Origin.Folder:
                await Relocate(place, root);
                break;
            case Origin.Own:
                await model.Library.Refresh(place.Id);
                break;
            case Origin.Peer:
                await RemoteDialog.Show(root, model, RemoteKind.Peer, place);
                break;
            case Origin.Git:
                await RemoteDialog.Show(root, model, RemoteKind.Git, place);
                break;
            case Origin.OneDrive:
                await RemoteDialog.Show(root, model, RemoteKind.OneDrive, place);
                break;
            case Origin.Dropbox:
                await RemoteDialog.Show(root, model, RemoteKind.Dropbox, place);
                break;
            case Origin.Baidu:
                await RemoteDialog.Show(root, model, RemoteKind.Baidu, place);
                break;
            case Origin.Alipan:
                await RemoteDialog.Show(root, model, RemoteKind.Alipan, place);
                break;
            case Origin.S3:
                await RemoteDialog.Show(root, model, RemoteKind.S3, place);
                break;
            default:
                await RemoteDialog.Show(root, model, RemoteKind.WebDav, place);
                break;
        }
        await model.Refresh();
    });

    private async Task Relocate(Place place, XamlRoot root)
    {
        if (await Platform.PickFolder(window) is not { } path) return;
        var overlap = await model.Library.Overlap(place.Id, path);
        if (overlap.IsDoubtful && !await Menus.Ask(root, $"这里只找得到 {overlap.Known} 篇里的 {overlap.Found} 篇，还用这个文件夹吗？", null, "就用这个")) return;
        await model.Library.Relocate(place.Id, path);
        await model.Refresh();
        // 刚才存不进去的，这就存进去，不等它隔一会儿自己再试。
        await model.SaveAll(TimeSpan.FromSeconds(5));
    }

    /// <summary>只看不改，还是能写。锁上以后手写就存不进去了，先放好。</summary>
    public Task SetReadOnly(Place place) => model.Attempt(async () =>
    {
        if (place.IsReadOnly || await window.PutInk()) await model.SetReadOnly(place.Id, !place.IsReadOnly);
    });

    /// <summary>断开。真有没传上去的才问一句。</summary>
    public Task Leave(Place place, XamlRoot root) => model.Attempt(async () =>
    {
        if (!await window.PutInk()) return;
        var unsent = await model.Unsent(place.Id);
        if (unsent > 0 && !await Menus.Ask(root, $"断开“{place.Name}”？", $"有 {unsent} 个文件还没传上去，断开后只留在这台设备里。", "断开")) return;
        await model.Remove(place.Id);
    });
}
