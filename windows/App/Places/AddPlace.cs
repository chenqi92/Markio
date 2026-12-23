using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui;

/// <summary>点了先问从哪里来：本机的文件夹，或者连一个服务器。</summary>
internal sealed class AddPlace(MainWindow window, AppModel model)
{
    public void Attach(Button button) => button.Click += (_, _) => Menu(button.XamlRoot).ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });

    private MenuFlyout Menu(XamlRoot root) => Menus.Of(
        Menus.Item("打开文件夹", Glyph.Folder, () => _ = Folder()),
        Menus.Item("WebDAV", Glyph.Drive, () => _ = RemoteDialog.Show(root, model, isS3: false)),
        Menus.Item("S3", Glyph.Bucket, () => _ = RemoteDialog.Show(root, model, isS3: true)));

    private async Task Folder()
    {
        if (await Platform.PickFolder(window) is { } path) model.Run(() => model.Library.AddFolder(path));
    }
}
