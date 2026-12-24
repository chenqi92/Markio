using Markio.Design;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>改一节的标题，指到它的链接一起改。先看得到改哪几处、改成什么，能去掉某一处；改完一步撤得回来。</summary>
internal static class RetitleDialog
{
    /// <summary>打一个新的标题。返回改了多少，没改是空的。</summary>
    public static Task<ReplaceReport?> Show(XamlRoot root, AppModel model, DocId doc, int heading, string old) =>
        Show(root, model, "改标题", old, name => model.Library.Retitling(doc, heading, name));

    /// <summary>正文里已经改好了，只剩链接：不再问名字，直接列出要改的几处。</summary>
    public static Task<ReplaceReport?> Show(XamlRoot root, AppModel model, DocId doc, TitleOffer offer) =>
        Show(root, model, $"“{offer.Old}”改成了“{offer.New}”", null, _ => model.Library.Retitling(doc, offer.Was));

    /// <param name="old">现在叫什么，放在名字框里。空的是标题已经改好了。</param>
    private static async Task<ReplaceReport?> Show(XamlRoot root, AppModel model, string title, string? old, Func<string, Task<Retitling>> plans)
    {
        var (plan, leaving, isLooking) = ((Retitling?)null, new HashSet<string>(), (CancellationTokenSource?)null);
        var list = new StackPanel();
        var scroll = Rows.Scroll(list).With(it => it.Height = Math.Min(320, root.Size.Height - 340));
        var about = Make.Words("", Voice.Ui, 13, use: Use.Ink2, leading: 1.4, lines: 2);
        AutomationProperties.SetLiveSetting(about, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        ContentDialog dialog = null!;
        var isDone = false;
        var name = old is null ? null : new LineField("新的标题", null, 15, 34)
        {
            Text = old,
            Press = (key, _) =>
            {
                if (key != VirtualKey.Enter || !dialog.IsPrimaryButtonEnabled) return false;
                isDone = true;
                Menus.Close(dialog);
                return true;
            },
        };
        dialog = Menus.Dialog(root, title, Make.Column(10, name, about, scroll).With(it => it.Width = Math.Min(560, root.Size.Width - 120)));
        dialog.Resources["ContentDialogMaxWidth"] = 660.0;
        (dialog.PrimaryButtonText, dialog.CloseButtonText, dialog.IsPrimaryButtonEnabled) = ("改", "取消", false);
        if (name is not null)
        {
            name.Typed += now => _ = Look(now);
            name.Loaded += (_, _) => name.Enter();
        }
        await Look(old ?? "");
        if (await Menus.Show(dialog) != ContentDialogResult.Primary && !isDone || plan is null) return null;
        return await model.Side.Sweep.Retitle(plan, leaving);

        async Task Look(string now)
        {
            isLooking?.Cancel();
            var mine = isLooking = new CancellationTokenSource();
            var clean = now.Trim();
            var isEmpty = old is not null && clean.Length == 0;
            dialog.IsPrimaryButtonEnabled = false;
            if (old is not null && !isEmpty) await Task.Delay(120);
            if (mine.IsCancellationRequested) return;
            // 名字没变的时候也看一眼有哪几处会跟着改，先心里有数。
            var found = isEmpty ? null : await model.Attempt(() => plans(clean));
            if (mine.IsCancellationRequested) return;
            plan = found;
            leaving.IntersectWith(found?.Files.SelectMany(file => file.Lines).Select(line => line.Id) ?? []);
            Build(clean);
        }

        void Build(string clean)
        {
            list.Children.Clear();
            var links = plan?.Files.Sum(file => file.Lines.Count(line => !line.IsHeading && !leaving.Contains(line.Id))) ?? 0;
            about.Text = plan is null ? "" : plan.Links == 0 ? "没有别处指到这一节" : $"{links} 处链接跟着改";
            // 标题已经改好了的，一处都不留就没有什么可改。
            dialog.IsPrimaryButtonEnabled = plan is not null && (old is null ? links > 0 : clean.Length > 0 && clean != old);
            foreach (var file in plan?.Files ?? [])
            {
                var rows = file.Lines.Where(line => !line.IsHeading).ToList();
                if (rows.Count == 0) continue;
                list.Children.Add(Make.Words(file.Path, Voice.Ui, 13, 600, Use.Ink2).With(it => it.Margin = new Thickness(0, 10, 0, 2)));
                foreach (var line in rows) list.Children.Add(Row(line, clean));
            }
            foreach (var skip in plan?.Skipped ?? []) list.Children.Add(Make.Words($"{skip.Path}：{skip.Why}", Voice.Ui, 12.5, use: Use.Need, leading: 1.4, lines: 2).With(it => it.Margin = new Thickness(0, 8, 0, 0)));
        }

        CheckBox Row(Retitling.Line line, string clean)
        {
            var words = SearchPane.Words(HitWords.Of(line.Hit.Text, [line.Hit.Mark], line.New), Use.Ink);
            words.TextTrimming = TextTrimming.CharacterEllipsis;
            var box = new CheckBox { Content = words, IsChecked = !leaving.Contains(line.Id), MinHeight = 28, MinWidth = 0, Padding = new Thickness(6, 3, 0, 3), HorizontalAlignment = HorizontalAlignment.Stretch }.Named($"第 {line.Hit.Line} 行：{line.Hit.Text.Trim()}");
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) leaving.Remove(line.Id);
                else leaving.Add(line.Id);
                Build(clean);
            };
            return box;
        }
    }
}
