using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui.Side;

/// <summary>移动到哪个文件夹。打几个字挑，上下键走，回车就挪。</summary>
internal static class FolderDialog
{
    public static async Task Show(XamlRoot root, AppModel model, IReadOnlyList<Where> files)
    {
        var (on, rows, all) = (0, new FixedRows(32) { Height = Math.Min(360, root.Size.Height - 300) }, (IReadOnlyList<Where>)[]);
        ContentDialog dialog = null!;
        Where? chosen = null;
        void Pick()
        {
            if (on >= all.Count) return;
            chosen = all[on];
            Menus.Close(dialog);
        }
        void Build() => rows.Show(all.Count, at => (all[at], at == on), at =>
        {
            var own = all[at];
            var place = model.PlaceOf(own.Place);
            var name = own.Path.Length == 0 ? place?.Name ?? "" : own.Path.Replace("/", " / ");
            var line = Make.Line("20,*", 10, Make.Icon(own.Path.Length == 0 && place is not null ? PlaceViews.Glyph(place) : Glyph.Folder, 18, at == on ? Use.WashInk : Use.Ink2), Make.Words(name, Voice.Ui, 14, use: at == on ? Use.WashInk : Use.Ink));
            line.Padding = new Thickness(10, 0, 10, 0);
            var row = new Flat(line, name, () =>
            {
                on = at;
                Pick();
            }) { HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
            if (at == on) row.Background = Worn.Brush(Use.Wash);
            return row;
        });
        var words = new LineField("文件夹", null, 14, 32)
        {
            Press = (key, _) =>
            {
                if (key == VirtualKey.Enter) Pick();
                else if (key is VirtualKey.Down or VirtualKey.Up)
                {
                    on = Math.Clamp(on + (key == VirtualKey.Down ? 1 : -1), 0, Math.Max(0, all.Count - 1));
                    Build();
                    rows.Reveal(on);
                }
                else return false;
                return true;
            },
        };
        void Look(string now)
        {
            (all, on) = (model.Rooms(files, now.Trim()), 0);
            Build();
            rows.Say(all.Count == 0 ? Make.Words("没有能放的文件夹", Voice.Ui, 14, use: Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center) : null);
        }
        words.Typed += Look;
        dialog = Menus.Dialog(root, files.Count == 1 ? $"把“{files[0].Name}”移动到" : $"把 {files.Count} 个移动到", Make.Column(10, words, rows).With(it => it.Width = Math.Min(440, root.Size.Width - 120)));
        dialog.CloseButtonText = "取消";
        dialog.DefaultButton = ContentDialogButton.None;
        words.Loaded += (_, _) => words.Enter();
        Look("");
        await Menus.Show(dialog);
        if (chosen is { } goal) await model.Move(files, goal);
    }
}
