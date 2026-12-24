using Markio.Design;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Editing;

/// <summary>带走一份：有哪几个文件、多大、什么带不上，去掉不要的，放成文件夹或者压缩包。</summary>
internal static class ParcelDialog
{
    /// <summary>返回放在哪里，没放是空的。</summary>
    public static async Task<string?> Show(MainWindow window, XamlRoot root, Parcel parcel)
    {
        var column = Make.Column(10).With(it => it.Width = Math.Min(560, root.Size.Width - 120));
        var list = new StackPanel();
        var scroll = Rows.Scroll(list).With(it => it.Height = Math.Min(330, root.Size.Height - 330));
        var about = Make.Words("", Voice.Ui, 13.5, 600, Use.Ink);
        AutomationProperties.SetLiveSetting(about, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var linked = new CheckBox { Content = Make.Words("链接指到的几篇也带上", Voice.Ui, 14), MinHeight = 28, MinWidth = 0 }.Named("链接指到的几篇也带上");
        linked.Click += (_, _) => _ = parcel.Look(linked.IsChecked == true);
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed };
        foreach (var one in (UIElement[])[linked, about, scroll, bar]) column.Children.Add(one);
        var dialog = Menus.Dialog(root, $"带走“{parcel.Name}”", column);
        dialog.Resources["ContentDialogMaxWidth"] = 660.0;
        (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText) = ("压缩包…", "文件夹…", "取消");
        string? made = null;
        // 抄的时候对话框留着，看得到到哪里了，点取消就停。
        dialog.PrimaryButtonClick += (_, args) => Do(args, async () => await Platform.PickSave(window, parcel.Name + ".zip", ".zip") is { } file ? await parcel.ToZip(file, Path.GetTempPath()) : null);
        dialog.SecondaryButtonClick += (_, args) => Do(args, async () => await Platform.PickFolder(window) is { } folder ? await parcel.ToFolder(folder) : null);
        dialog.CloseButtonClick += (_, args) =>
        {
            if (parcel.Step is null) return;
            args.Cancel = true;
            parcel.Stop();
        };
        dialog.Closing += (_, args) =>
        {
            // 退出键也是先停下来。
            if (parcel.Step is null) return;
            args.Cancel = true;
            parcel.Stop();
        };
        parcel.Changed += Build;
        Build();
        _ = parcel.Look(withLinked: false);
        await Menus.Show(dialog);
        parcel.Changed -= Build;
        parcel.Stop();
        return made;

        async void Do(ContentDialogButtonClickEventArgs args, Func<Task<string?>> work)
        {
            args.Cancel = true;
            made = await work();
            if (made is not null) Menus.Close(dialog);
        }

        void Build()
        {
            var isWorking = parcel.Step is not null;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = !isWorking && parcel.Count > 0;
            (bar.Visibility, linked.IsEnabled, list.IsHitTestVisible) = (isWorking ? Visibility.Visible : Visibility.Collapsed, !isWorking, !isWorking);
            if (parcel.Step is { } step)
            {
                (bar.Maximum, bar.Value) = (Math.Max(1, step.All), step.Done);
                return;
            }
            about.Text = parcel.Plan is null ? "正在看有哪些文件" : parcel.Summary;
            list.Children.Clear();
            if (parcel.Plan is not { } plan) return;
            foreach (var file in plan.Files) list.Children.Add(Row(file));
            List<string> left = [.. plan.Missed.Select(one => $"{one.Link}　{Parcel.Why(one.Why)}"), .. plan.Away.Select(path => $"{path}　还没下载到这台电脑上")];
            if (plan.Secrets > 0) left.Add($"{plan.Secrets} 块账号密码　去掉了");
            if (left.Count == 0) return;
            list.Children.Add(Make.Words("带不上的", Voice.Ui, 13, 600, Use.Need).With(it => it.Margin = new Thickness(0, 12, 0, 2)));
            foreach (var words in left) list.Children.Add(Make.Words(words, Voice.Ui, 13, use: Use.Ink2, leading: 1.45, lines: 2).With(it => it.Margin = new Thickness(0, 3, 0, 3)));
        }

        CheckBox Row(Outgoing.File file)
        {
            var name = Make.Line("18,*,Auto", 8, Make.Icon(SideRow.GlyphOf(FileNode.KindOf(file.Path)), 16), Make.Words(file.Goal, Voice.Ui, 13.5), Make.Digits(Parcel.Weigh(file.Size), 12.5));
            var box = new CheckBox { Content = name, IsChecked = !parcel.IsLeaving(file.Path), MinHeight = 28, MinWidth = 0, Padding = new Thickness(6, 3, 0, 3), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch }.Named($"{file.Goal}，{Parcel.Weigh(file.Size)}");
            ToolTipService.SetToolTip(box, file.Path);
            box.Click += (_, _) => parcel.Leave(file.Path, box.IsChecked != true);
            return box;
        }
    }
}
