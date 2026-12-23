using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui;

/// <summary>要关窗口了，有一篇没存进去：再试一次、另存一份，还是不要了。</summary>
internal static class UnsavedDialog
{
    /// <summary>返回假就是先不关。真的是这一篇处理过了，成没成再看一遍就知道。</summary>
    public static async Task<bool> Ask(XamlRoot root, AppModel model, Editor editor)
    {
        var why = editor.Trouble?.Message ?? "等了一会儿，还没有存完";
        var column = Make.Column(10, Make.Words($"{why}。不要了的话，没存进去的字就找不回来了。", Voice.Ui, 14, use: Use.Ink2, leading: 1.5, lines: 6));
        var dialog = Menus.Dialog(root, $"“{editor.Card.Name}”还没存进去", column);
        PlaceId? place = null;
        if (model.Writable.ToList() is { Count: > 0 } all)
        {
            var line = Make.Line("21,*,20", 11, Make.Icon(Glyph.Doc, 20), Make.Words("另存一份", Voice.Ui, 14.5, 550), Make.Icon(Glyph.Next, 19, Use.Ink3));
            line.Padding = new Thickness(8, 10, 4, 10);
            var copy = new Flat(line, "另存一份", () => { }) { Margin = new Thickness(-8, 0, -4, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            var menu = Menus.Of([.. all.Select(it => Menus.Item(it.Name, PlaceViews.Glyph(it), () =>
            {
                place = it.Id;
                Menus.Close(dialog);
            }))]);
            copy.Click += (_, _) => menu.ShowAt(copy, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
            column.Children.Add(copy);
        }
        // 退出键按的是“取消”，不能让它丢了字。
        (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText, dialog.DefaultButton) = ("再试一次", "不要了", "取消", ContentDialogButton.Primary);
        var answer = await Menus.Show(dialog);
        if (place is { } to)
        {
            await editor.SaveCopy(to);
            return true;
        }
        if (answer == ContentDialogResult.Secondary) await editor.GiveUp();
        return answer != ContentDialogResult.None;
    }
}
