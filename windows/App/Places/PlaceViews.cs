using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>一处来源在各个地方长什么样。</summary>
internal static class PlaceViews
{
    public static Glyph Glyph(Place place) => place.Origin switch
    {
        Origin.WebDav => Design.Glyph.Drive,
        Origin.S3 => Design.Glyph.Bucket,
        _ => Design.Glyph.Folder,
    };

    /// <summary>几个来源看着不一样时，才值得说一篇在哪里。</summary>
    public static bool Differ(AppModel model) => model.Places.DistinctBy(Glyph).Count() > 1;

    public static Grid Row(AppModel model, Place place)
    {
        var name = Make.Row(10, Make.Words(place.Name, Voice.Ui, 14.5, 550), Mark(model.Status.GetValueOrDefault(place.Id)));
        var line = Make.Line("21,*,Auto", 11, Make.Icon(Glyph(place), 20), name, Make.Digits($"{model.DocsOf(new Section.OfPlace(place.Id)).Count} 篇", 13));
        line.Padding = new Thickness(8, 12, 8, 12);
        return line;
    }

    /// <summary>在同步就转，没同步成就亮一下，平常什么都没有。</summary>
    public static UIElement? Mark(PlaceStatus? status)
    {
        if (status is { IsSyncing: true }) return new ProgressRing { Width = 14, Height = 14, Foreground = Worn.Brush(Use.Ink3), VerticalAlignment = VerticalAlignment.Center }.Named("正在同步");
        if (status?.Trouble is not { } trouble) return null;
        var mark = Make.Icon(Design.Glyph.Trouble, 17, Use.Need).Named(trouble);
        ToolTipService.SetToolTip(mark, trouble);
        return mark;
    }

    public static MenuFlyout Menu(AppModel model, Place place, XamlRoot root) => Menus.Of(
        Menus.Item("现在同步", Design.Glyph.Sync, () => model.Run(() => model.Library.Refresh(place.Id))),
        Menus.Item("打开所在的文件夹", Design.Glyph.Folder, () => _ = Reveal(model, place)),
        Menus.Item("改名", Design.Glyph.Edit, async () =>
        {
            if (await Menus.AskName(root, "改名", place.Name) is { } name) model.Run(() => model.Library.Rename(place.Id, name));
        }),
        Menus.Toggle("只看不改", place.IsReadOnly, () => model.Run(() => model.Library.SetReadOnly(place.Id, !place.IsReadOnly))),
        Menus.Split(),
        Menus.Item("断开", Design.Glyph.Close, () => model.Run(() => model.Library.Remove(place.Id)), Use.Bad));

    private static Task Reveal(AppModel model, Place place) => model.Attempt(async () => await Windows.System.Launcher.LaunchFolderPathAsync(await model.Library.Location(place.Id)));

    /// <summary>对面一下少了一大批，删不删由人定。</summary>
    public static async Task AskHeld(XamlRoot root, AppModel model, Place place)
    {
        var held = model.Status[place.Id].Held;
        var names = string.Join('\n', held.Take(6)) + (held.Count > 6 ? "\n……" : "");
        var dialog = Menus.Dialog(root, $"“{place.Name}”少了 {held.Count} 篇", Make.Words(names, Voice.Ui, 14, use: Use.Ink2, leading: 1.6, lines: 8));
        (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText) = ("不是，补回来", "是我删的", "以后再说");
        var answer = await dialog.ShowAsync();
        if (answer != ContentDialogResult.None) model.Run(() => model.Library.AnswerHeld(place.Id, answer == ContentDialogResult.Secondary));
    }
}
