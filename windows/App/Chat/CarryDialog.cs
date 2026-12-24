using Markio.Chat;
using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui.Chat;

/// <summary>挑带上哪几篇、哪个文件夹、哪个标签。打几个字找，回车就带上；几篇的能一次挑好几篇。</summary>
internal static class CarryDialog
{
    public static async Task<IReadOnlyList<Carry>> Show(XamlRoot root, ChatState chat, CarryKind kind, string title)
    {
        var (on, rows, all) = (0, new FixedRows(32) { Height = Math.Min(360, root.Size.Height - 300) }, (IReadOnlyList<Carry>)[]);
        var (picked, isMany, isDone, asked) = (new List<Carry>(), kind == CarryKind.Doc, false, 0);
        ContentDialog dialog = null!;
        void Pick()
        {
            if (on >= all.Count) return;
            if (!isMany) picked = [all[on]];
            else if (!picked.Remove(all[on])) picked.Add(all[on]);
            Build();
            if (!isMany) Close();
        }
        void Close()
        {
            isDone = true;
            Menus.Close(dialog);
        }
        void Build()
        {
            rows.Show(all.Count, at => (all[at], at == on, picked.Contains(all[at])), Row);
            if (isMany) (dialog.PrimaryButtonText, dialog.IsPrimaryButtonEnabled) = (picked.Count > 1 ? $"带上 {picked.Count} 篇" : "带上", picked.Count > 0);
        }
        Flat Row(int at)
        {
            var (own, isOn, isPicked) = (all[at], at == on, picked.Contains(all[at]));
            var use = isOn ? Use.WashInk : Use.Ink;
            var name = own.Kind == CarryKind.Folder ? own.Name.Replace("/", " / ") : own.Name;
            var line = Make.Line("20,Auto,*,18", 10, Make.Icon(own.Kind switch { CarryKind.Folder => Glyph.Folder, CarryKind.Tag => Glyph.Tag, _ => Glyph.Doc }, 18, isOn ? Use.WashInk : Use.Ink2), Make.Words(name, Voice.Ui, 14, use: use).With(it => it.MaxWidth = 260),
                own.Kind == CarryKind.Doc ? Make.Words(Path.GetDirectoryName(own.Path)?.Replace('\\', '/') ?? "", Voice.Ui, 12.5, use: isOn ? Use.WashInk : Use.Ink3) : null, isPicked ? Make.Icon(Glyph.Check, 17, Use.Accent) : null);
            line.Padding = new Thickness(10, 0, 10, 0);
            var row = new Flat(line, name, () =>
            {
                on = at;
                Pick();
            }) { HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
            AutomationProperties.SetItemStatus(row, isPicked ? "选上了" : "");
            if (isOn) row.Background = Worn.Brush(Use.Wash);
            return row;
        }
        LineField? words = null;
        words = new LineField("找", null, 14, 32)
        {
            Press = (key, _) =>
            {
                if (key == VirtualKey.Enter) Pick();
                else if (key is VirtualKey.Down or VirtualKey.Up)
                {
                    on = Math.Clamp(on + (key == VirtualKey.Down ? 1 : -1), 0, Math.Max(0, all.Count - 1));
                    Build();
                    rows.Reveal(on);
                    if (on < all.Count) Aloud.Say(words!.Box, all[on].Name);
                }
                else return false;
                return true;
            },
        };
        async Task Look(string now)
        {
            var mine = ++asked;
            var found = await chat.Offer(kind, now);
            if (mine != asked) return;
            (all, on) = (found, 0);
            Build();
            rows.Say(all.Count == 0 ? Make.Words("没有找到", Voice.Ui, 14, use: Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center) : null);
        }
        words.Typed += now => _ = Look(now);
        dialog = Menus.Dialog(root, title, Make.Column(10, words, rows).With(it => it.Width = Math.Min(440, root.Size.Width - 120)));
        dialog.CloseButtonText = "取消";
        dialog.DefaultButton = ContentDialogButton.None;
        words.Loaded += (_, _) => words.Enter();
        await Look("");
        return await Menus.Show(dialog) == ContentDialogResult.Primary || isDone ? picked : [];
    }
}
