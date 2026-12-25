using Markio.Chat;
using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui.Chat;

/// <summary>以前的对话：找、打开、改名、存成一篇、删。</summary>
internal static class ChatList
{
    /// <param name="kept">存成了一篇笔记，说一声。</param>
    /// <param name="shut">收起来以后键盘去哪里：打开它的那个按钮多半已经换成新的了。</param>
    public static void Show(FrameworkElement at, AppModel model, ChatState chat, Action kept, Action shut)
    {
        const double wide = 316;
        var rows = new FixedRows(36) { Height = 36 };
        var flyout = new Flyout { FlyoutPresenterStyle = Panels.Of(new Thickness(6), wide + 14) };
        var words = new LineField("找以前的对话", null, 13.5, 32) { Margin = new Thickness(4, 4, 4, 6) };
        var asked = 0;
        words.Typed += now => _ = Look(now);
        flyout.Content = Make.Column(0, words, rows).With(it => it.Width = wide);
        flyout.Opened += (_, _) => words.Enter();
        flyout.Then(shut);
        _ = Look("");
        flyout.ShowAt(at, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });

        async Task Look(string now)
        {
            var mine = ++asked;
            var all = await chat.Assistant.History(now.Trim());
            if (mine != asked) return;
            rows.Height = Math.Clamp(all.Count * rows.High + 4, 60, 380);
            rows.Say(all.Count > 0 ? null : Make.Words(now.Trim().Length > 0 ? "没有找到" : "还没有说过话", Voice.Ui, 13.5, use: Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center));
            rows.Show(all.Count, one => (all[one], all[one].Id == chat.Now.Id), one => Row(all[one]));
        }

        Grid Row(ChatCard card)
        {
            var isOn = card.Id == chat.Now.Id;
            var use = isOn ? Use.WashInk : Use.Ink;
            var line = Make.Line("*,Auto", 8, Make.Words(card.Name, Voice.Ui, 13.5, isOn ? 600 : 400, use), Make.Digits(card.Changed.Short(), 12, isOn ? Use.WashInk : Use.Ink3));
            line.Padding = new Thickness(10, 0, 4, 0);
            var open = new Flat(line, $"{card.Name}，{card.Changed.Short()}", () =>
            {
                flyout.Hide();
                _ = model.Attempt(() => chat.Open(card.Id));
            }) { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            if (isOn) open.Background = Worn.Brush(Use.Wash);
            var more = Flat.Icon(Glyph.More, "更多", () => { }, 17).With(it => (it.Width, it.Height) = (30, 30));
            MenuFlyout Menu() => Menus.Of(
                Menus.Item("改名", Glyph.Edit, () => After(async () =>
                {
                    if (await Menus.AskName(at.XamlRoot, "改名", card.Name) is { } name) await chat.Assistant.Rename(card.Id, name, model.Library);
                })),
                Menus.Item("存成一篇笔记", Glyph.Doc, () => After(async () =>
                {
                    if (await chat.Keep(card.Id)) kept();
                })), Menus.Split(),
                Menus.Item("删除", Glyph.Bin, () => After(async () =>
                {
                    if (await Menus.Ask(at.XamlRoot, $"删除“{card.Name}”？", "删了就找不回来了。", "删除")) await chat.Assistant.Delete(card.Id);
                }), Use.Bad));
            more.Click += (_, _) => Menu().ShowAt(more);
            var row = Make.Line("*,Auto", 0, open, more);
            Menus.Context(row, Menu);
            return row;
        }

        void After(Func<Task> work)
        {
            flyout.Hide();
            _ = model.Attempt(work);
        }
    }
}
