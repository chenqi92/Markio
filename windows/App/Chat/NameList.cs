using Markio.Chat;
using Markio.Design;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace Markio.Ui.Chat;

/// <summary>挑模型的那张名单。</summary>
internal static class NameList
{
    /// <summary>从对方拉来的名单，能找；名单里没有的照打的用。</summary>
    /// <param name="now">正用着的那个。</param>
    /// <param name="pull">去拉一次，真的是重新拉。</param>
    public static void Show(Flat at, string? now, Func<bool, Task<IReadOnlyList<ModelName>>> pull, Action<ModelName> choose)
    {
        const double wide = 340;
        var rows = new FixedRows(32) { Height = 200 };
        var flyout = new Flyout { FlyoutPresenterStyle = Panels.Of(new Thickness(6), wide + 14) };
        var (all, shown, isLooking, why) = ((IReadOnlyList<ModelName>)[], (IReadOnlyList<ModelName>)[], true, (string?)null);
        LineField words = null!;
        var again = Flat.Icon(Glyph.Sync, "重新拉名单", () => Pull(true), 16).With(it => (it.Width, it.Height) = (28, 24));
        words = new LineField("找，或者直接写名字", again, 14, 32)
        {
            Margin = new Thickness(4, 4, 4, 6),
            Press = (key, _) =>
            {
                if (key != VirtualKey.Enter || shown.Count == 0) return false;
                Choose(shown[0]);
                return true;
            },
        };
        words.Typed += _ => List();
        flyout.Content = Make.Column(0, words, rows).With(it => it.Width = wide);
        flyout.Opened += (_, _) => words.Enter();
        List();
        // 比名单窄的那一格在右半边，照右边对齐，名单不伸到对话框外头。
        flyout.ShowAt(at, new FlyoutShowOptions { Placement = at.ActualWidth < wide ? FlyoutPlacementMode.BottomEdgeAlignedRight : FlyoutPlacementMode.BottomEdgeAlignedLeft });
        Pull(false);

        async void Pull(bool isAgain)
        {
            (isLooking, why) = (true, null);
            List();
            try
            {
                all = await pull(isAgain);
            }
            catch (Exception error)
            {
                // 拉不到就手填，说清楚为什么。
                why = error is Trouble ? error.Message : $"拉不到名单：{error.Message}";
            }
            isLooking = false;
            List();
        }

        void List()
        {
            var goal = words.Text.Trim();
            List<ModelName> found = [.. all.Where(one => goal.Length == 0 || one.Id.Contains(goal, StringComparison.OrdinalIgnoreCase) || one.Name.Contains(goal, StringComparison.OrdinalIgnoreCase))];
            // 打全了名单里的一个，就是它；没有一样的，末尾给一条照打的用。
            if (goal.Length > 0 && !all.Any(one => one.Id.Equals(goal, StringComparison.Ordinal))) found.Add(new ModelName(goal, ""));
            shown = found;
            rows.Say(shown.Count > 0 ? null : isLooking ? new ProgressRing { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Worn.Brush(Use.Accent) }
                : Make.Words(why ?? "名单是空的，直接写名字", Voice.Ui, 13.5, use: why is null ? Use.Ink2 : Use.Bad, leading: 1.45, lines: 5).With(it => (it.HorizontalAlignment, it.Margin) = (HorizontalAlignment.Center, new Thickness(14, 0, 14, 0))));
            rows.Height = Math.Clamp(shown.Count * rows.High + 4, 110, 340);
            rows.Show(shown.Count, one => (shown[one], shown[one].Id == now), one =>
            {
                var (it, isNow) = (shown[one], shown[one].Id == now);
                var isOwn = !all.Contains(it);
                var name = isOwn ? $"用“{it.Id}”" : it.Name.Length > 0 ? it.Name : it.Id;
                var line = Make.Line("*,Auto,18", 8, Make.Words(name, Voice.Ui, 13.5, isNow ? 600 : 400), it.Context is { } most ? Make.Digits(most >= 1_000_000 ? $"{most / 1_000_000.0:0.#}M" : $"{most / 1000}K", 12) : null, isNow ? Make.Icon(Glyph.Check, 16, Use.Accent) : null);
                line.Padding = new Thickness(10, 0, 8, 0);
                var row = new Flat(line, name, () => Choose(it)) { HorizontalAlignment = HorizontalAlignment.Stretch };
                if (it.Id != name && !isOwn) ToolTipService.SetToolTip(row, it.Id);
                return row;
            });
        }

        void Choose(ModelName one)
        {
            flyout.Hide();
            choose(one);
        }
    }
}
