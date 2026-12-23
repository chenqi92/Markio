using System.Globalization;
using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Editing;

/// <summary>以前存过的样子：左边挑哪一次，右边看那时候写的是什么，和现在不一样的地方垫着荧光。</summary>
internal static class HistoryDialog
{
    public static async Task Show(XamlRoot root, Editor editor)
    {
        if (await editor.Model.Attempt(() => editor.Model.Library.History(editor.Doc)) is not { } versions) return;
        var (wide, high) = (Math.Min(900, root.Size.Width - 120), Math.Min(540, root.Size.Height - 240));
        var list = new StackPanel();
        var paper = new Border { Padding = new Thickness(24, 0, 0, 0) };
        var both = Make.Line("190,Auto,*", 0, Rows.Scroll(list), Make.Upright(Use.Line), paper);
        (both.Width, both.Height) = (wide, high);
        var dialog = Menus.Dialog(root, "以前的版本", versions.Count == 0 ? Make.Empty(Glyph.History, "还没有以前的版本") : both);
        dialog.Resources["ContentDialogMaxWidth"] = wide + 60;
        dialog.Resources["ContentDialogMaxHeight"] = high + 220;
        dialog.CloseButtonText = "关闭";
        OldVersion? chosen = null;
        void Choose(OldVersion version)
        {
            chosen = version;
            paper.Child = Compared.Of(editor.Model, version.Text, editor.Draft.Text);
            foreach (var row in list.Children.OfType<Flat>()) row.Background = Worn.Brush(ReferenceEquals(row.Tag, version) ? Worn.Look[Use.Wash] : Tone.White.Faded(0));
        }
        foreach (var version in versions)
        {
            var count = version.Text.Count(it => !char.IsWhiteSpace(it)).ToString("N0", CultureInfo.InvariantCulture);
            var words = Make.Column(3, Make.Digits(version.Date.Precise(), 14, Use.Ink), Make.Digits($"{count} 字", 12.5)).With(it => it.Margin = new Thickness(10, 9, 10, 9));
            list.Children.Add(new Flat(words, $"{version.Date.Precise()}，{count} 字", () => Choose(version)) { Tag = version, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 14, 2) });
        }
        if (versions.Count > 0)
        {
            Choose(versions[0]);
            if (!editor.IsLocked) dialog.PrimaryButtonText = "放回这一版";
        }
        if (await Menus.Show(dialog) == ContentDialogResult.Primary && chosen is not null) editor.Replace(chosen.Text);
    }
}
