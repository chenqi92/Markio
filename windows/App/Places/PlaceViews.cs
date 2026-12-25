using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>一处来源在各个地方长什么样。</summary>
internal static class PlaceViews
{
    public static Glyph Glyph(Place place) => place.Origin switch
    {
        Origin.Peer => Design.Glyph.Share,
        Origin.Git => Design.Glyph.Code,
        Origin.OneDrive => Design.Glyph.Layers,
        Origin.Dropbox => Design.Glyph.PutDown,
        Origin.Baidu or Origin.Alipan or Origin.WebDav => Design.Glyph.Drive,
        Origin.S3 => Design.Glyph.Bucket,
        _ => Design.Glyph.Folder,
    };

    /// <summary>几个来源看着不一样时，才值得说一篇在哪里。</summary>
    public static bool Differ(AppModel model) => model.Places.DistinctBy(Glyph).Count() > 1;

    public static Grid Row(AppModel model, Place place)
    {
        var name = Make.Line("Auto,Auto,*", 10, Make.Words(place.Name, Voice.Ui, 14.5, 550), new PlaceMark(model, place.Id));
        var line = Make.Line("21,*,Auto", 11, Make.Icon(Glyph(place), 20), name, Make.Digits($"{model.DocsOf(new Section.OfPlace(place.Id)).Count} 篇", 13));
        line.Padding = new Thickness(8, 12, 8, 12);
        return line;
    }

    public static MenuFlyout Menu(AppModel model, AddPlace adder, Place place, XamlRoot root, MainWindow? window = null)
    {
        var menu = Menus.Of(Items(model, adder, place, root, window));
        Head(menu, model, place);
        return menu;
    }

    /// <summary>一处来源能做的事。</summary>
    public static MenuFlyoutItemBase?[] Items(AppModel model, AddPlace adder, Place place, XamlRoot root, MainWindow? window = null) =>
    [
        Menus.Item("现在同步", Design.Glyph.Sync, () => model.Run(() => model.Library.Refresh(place.Id))),
        Menus.Item("附件…", Design.Glyph.Paperclip, () => _ = model.Attempt(() => PlaceExtraDialogs.ShowAttachments(root, model, place))),
        window is not null && !place.IsReadOnly
            ? Menus.Item("导入别的笔记到这里…", Design.Glyph.PutDown, () => _ = model.Attempt(() => ImportWizardDialog.Show(window, root, model, place.Id)))
            : null,
        window is not null && model.ServerSiteOf(place.Id) is not null
            ? Menus.Item("网站公开…", Design.Glyph.Globe, () => _ = model.Attempt(() => ServerBookPublishDialog.Show(window, root, model, place.Id)))
            : null,
        window is not null && model.ServerSiteOf(place.Id) is { } siteInfo
            ? Menus.Item(siteInfo.Waiting > 0 ? $"访客问题（{siteInfo.Waiting}）…" : "访客问题…", Design.Glyph.Chat, () => _ = model.Attempt(() => ServerQuestionsDialog.Show(window, root, model, place.Id)))
            : null,
        window is not null
            ? Menus.Item("导出为静态网站…", Design.Glyph.Globe, () => _ = model.Attempt(() => StaticSiteExportDialog.Show(window, root, model, initialPlace: place.Id)))
            : null,
        place.Origin.IsRemote ? Menus.Item("同步设置与记录…", Design.Glyph.Filter, () => _ = adder.Settings(place, root)) : null,
        !place.Origin.IsRemote ? Menus.Item("让别的设备连这处…", Design.Glyph.Share, () => _ = adder.Host(place, root)) : null,
        place.Origin switch
        {
            Origin.Own => null,
            Origin.Folder => Menus.Item("重新选文件夹…", Design.Glyph.Move, () => _ = adder.Mend(place, root)),
            Origin.Peer => Menus.Item("改设备地址…", Design.Glyph.Settings, () => _ = adder.Mend(place, root)),
            Origin.Git or Origin.OneDrive or Origin.Dropbox or Origin.Baidu or Origin.Alipan => Menus.Item("改文件夹或重新登录…", Design.Glyph.Settings, () => _ = adder.Mend(place, root)),
            _ => Menus.Item("改地址和密码…", Design.Glyph.Settings, () => _ = adder.Mend(place, root)),
        },
        Menus.Item("打开所在的文件夹", Design.Glyph.Folder, () => _ = Reveal(model, place)),
        Menus.Item("改来源的名字", Design.Glyph.Edit, () => _ = model.Attempt(async () =>
        {
            if (await Menus.AskName(root, "改来源的名字", place.Name) is not { } name) return;
            await model.Library.Rename(place.Id, name);
            await model.Refresh();
        })),
        place.Origin.IsAlwaysReadOnly ? null : Menus.Toggle("只看不改", place.IsReadOnly, () => _ = adder.SetReadOnly(place)),
        Menus.Split(),
        Menus.Item("断开", Design.Glyph.Close, () => _ = adder.Leave(place, root), Use.Bad),
    ];

    /// <summary>菜单顶上写着这会儿怎么样，开着的时候也跟着变。还有几个没传要把文件看一遍才知道，知道了再添上。</summary>
    private static void Head(MenuFlyout menu, AppModel model, Place place)
    {
        var (about, unsent) = (Menus.Note(""), 0);
        void Look()
        {
            about.Text = Words(model.Status.GetValueOrDefault(place.Id) ?? new PlaceStatus(), unsent);
            if (about.Text.Length == 0 || menu.Items[0] == about) return;
            menu.Items.Insert(0, about);
            menu.Items.Insert(1, Menus.Split());
        }
        Look();
        model.StatusChanged += Look;
        menu.Closed += (_, _) => model.StatusChanged -= Look;
        if (place.Origin.IsRemote) _ = model.Attempt(async () =>
        {
            unsent = await model.Library.Unsent(place.Id);
            Look();
        });
    }

    private static string Words(PlaceStatus status, int unsent)
    {
        if (status.Progress is { } work) return $"正在同步，{work.Done} / {work.All}";
        var last = status.LastSynced is { } date ? $"上次同步：{date.Short()}" : null;
        var later = status.Later > 0 ? $"还有 {status.Later} 个附件没取" : null;
        return string.Join('\n', ((string?[])[status.Why(), last, unsent > 0 ? $"还有 {unsent} 个没传" : null, later]).OfType<string>());
    }

    private static Task Reveal(AppModel model, Place place) => model.Attempt(async () => await Windows.System.Launcher.LaunchFolderPathAsync(await model.Library.Location(place.Id)));

    /// <summary>对面一下少了一大批，删不删由人定。</summary>
    public static async Task AskHeld(XamlRoot root, AppModel model, Place place)
    {
        var held = model.Status[place.Id].Held;
        var names = string.Join('\n', held.Take(6)) + (held.Count > 6 ? "\n……" : "");
        var dialog = Menus.Dialog(root, $"“{place.Name}”少了 {held.Count} 篇", Make.Words(names, Voice.Ui, 14, use: Use.Ink2, leading: 1.6, lines: 8));
        (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText) = ("不是，补回来", "是我删的", "以后再说");
        var answer = await Menus.Show(dialog);
        if (answer != ContentDialogResult.None) model.Run(() => model.Library.AnswerHeld(place.Id, answer == ContentDialogResult.Secondary));
    }
}
