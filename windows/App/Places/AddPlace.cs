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
        Menus.Item("WebDAV", Glyph.Drive, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, isS3: false))),
        Menus.Item("S3", Glyph.Bucket, () => _ = model.Attempt(() => RemoteDialog.Show(root, model, isS3: true))),
    ];

    /// <summary>挑一个文件夹添成来源，侧栏跟着看它。</summary>
    public async Task Folder()
    {
        if (await Platform.PickFolder(window) is { } path) await model.Open(path);
    }

    /// <summary>直接到能修的地方：文件夹重新选一个，服务器改地址和密码。应用自己的文件夹没有别处可选，再看一遍。</summary>
    public Task Mend(Place place, XamlRoot root) => model.Attempt(async () =>
    {
        switch (place.Origin)
        {
            case Origin.Folder:
                await Relocate(place, root);
                break;
            case Origin.Own or Origin.Git or Origin.OneDrive or Origin.Dropbox:
                await model.Library.Refresh(place.Id);
                break;
            default:
                await RemoteDialog.Show(root, model, place.Origin is Origin.S3, place);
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
