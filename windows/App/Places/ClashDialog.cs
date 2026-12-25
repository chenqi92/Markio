using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>两边都改过、合不到一起的一篇：左右放在一起看，留哪一份。</summary>
internal static class ClashDialog
{
    public static async Task Show(XamlRoot root, AppModel model, DocCard copy)
    {
        if (copy.Original is not { } id) return;
        // 手上写到一半的先存好，比的才是现在的样子。
        await model.SaveAll(TimeSpan.FromSeconds(5));
        if (await model.Attempt(async () => (string[])[(await model.Library.Open(id)).Text, (await model.Library.Open(copy.Id)).Text]) is not [var mine, var theirs]) return;
        var (wide, high) = (Math.Min(980, root.Size.Width - 140), Math.Min(560, root.Size.Height - 260));
        UIElement Side(string name, string text, string other)
        {
            var side = new Grid { RowSpacing = 10, RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() }, Children = { Make.Words(name, Voice.Ui, 13.5, 600, Use.Ink2) } };
            var body = Compared.Of(model, text, other);
            Grid.SetRow(body, 1);
            side.Children.Add(body);
            return side;
        }
        var both = Make.Line("*,Auto,*", 22, Side("原来的", mine, theirs), Make.Upright(Use.Line), Side("另一份", theirs, mine));
        (both.Width, both.Height) = (wide, high);
        var dialog = Menus.Dialog(root, model.ClashName(copy), both);
        dialog.Resources["ContentDialogMaxWidth"] = wide + 60;
        dialog.Resources["ContentDialogMaxHeight"] = high + 220;
        (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText) = ("留原来的", "留另一份", "以后再说");
        dialog.DefaultButton = ContentDialogButton.None;
        var answer = await Menus.Show(dialog);
        if (answer != ContentDialogResult.None) model.Choose(copy, keepsCopy: answer == ContentDialogResult.Secondary);
    }
}
