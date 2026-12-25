using Markio.Chat;
using Markio.Ui.Chat;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Span = Markio.Text.Span;

namespace Markio.Ui.Editing;

/// <summary>在这一篇里替人做一件事的那张卡片：挨着说的那一段摆，跟着一起滚。</summary>
internal sealed partial class EditorView
{
    private ErrandCard? card;

    /// <summary>摆在那一段的下面还是上面。摆定了就不换，字多了也不会跳来跳去。</summary>
    private bool isUnder;

    /// <summary>让模型在这一篇里做这一件。手上那张写好了还没用上的，先问换不换。</summary>
    public async Task Begin(ChatTask job, string? language = null)
    {
        if (editor is null || model.Chat is not { } chat || chat.Begin(job, language) is not { } errand) return;
        if (!await chat.Take(errand, old => Menus.Ask(body.XamlRoot, $"写好的“{old.Job.Name}”还没用上", "换掉就没了。", "换掉")))
        {
            card?.Enter();
            return;
        }
        // 问的时候换了主题的，新的一页自己会摆。
        if (!isLeft) Put(errand);
        if (!job.NeedsWords) _ = errand.Start();
    }

    /// <param name="isEntering">键盘放进卡片里。</param>
    private void Put(Errand errand, bool isEntering = true)
    {
        Unpin();
        ErrandCard made = null!;
        made = card = new ErrandCard(errand, hands.Memory.Zoom, words =>
        {
            Copier.Put(words);
            errand.Copied();
            window.Say("拷贝好了", isGood: true);
        }, () =>
        {
            if (card != made) return;
            Unpin();
            // 那一篇关了、删了的，不是人收起来的，键盘不用回来。
            var isGone = errand.IsDropped;
            model.Chat?.Drop(errand);
            if (!isGone) Write();
        });
        Grid.SetRow(made, 1);
        body.Children.Add(made);
        made.SizeChanged += (_, _) => Follow(isFresh: false);
        Follow(isFresh: true);
        if (isEntering) made.Enter();
    }

    /// <summary>退出键收起来的。写好了还没用上的，按错了还拿得回来。</summary>
    private void Fold(ErrandCard old)
    {
        var errand = old.Errand;
        old.Close();
        if (errand.IsUnused) window.Say($"“{errand.Job.Name}”收起来了", "拿回来", () =>
        {
            if (!isLeft && model.Chat?.Return(errand) == true) Put(errand);
        });
    }

    /// <summary>卡片从这一页上拿走。事情还接着做，新的一页再摆出来。</summary>
    private void Unpin()
    {
        if (card is not { } old) return;
        old.Leave();
        card = null;
        body.Children.Remove(old);
    }

    /// <summary>跟着那一段走。滚出去了的停在边上，看得见。</summary>
    private void Follow(bool isFresh)
    {
        if (card is not { } own || stage.ActualHeight < 1) return;
        var (wide, high) = (stage.ActualWidth, stage.ActualHeight);
        own.Width = Math.Min(560, wide - 24);
        var isWhole = own.Errand.Job.On == TaskOn.Page;
        // 写的时候原来那一段可能找不到了，还停在开始的地方。
        var at = own.Errand.Place ?? new Span(Math.Min(own.Errand.Range.Start, editor!.Draft.Length), Math.Min(own.Errand.Range.End, editor.Draft.Length));
        if (own.Errand.Job.On == TaskOn.Before) at = Span.At(at.End);
        var isInCode = code is not null && (page is null || editor!.IsCoding);
        var (left, top, bottom) = isWhole ? (wide, high, high) : isInCode ? code!.Spot(at) : page?.Spot(at) ?? default;
        var shift = isInCode || isWhole ? 0 : wide - paper.ActualWidth;
        if (isFresh) isUnder = high - bottom >= Math.Min(320, high * 0.45) || high - bottom >= top;
        var room = isWhole ? high * 0.7 : isUnder ? high - Math.Clamp(bottom, 0, high) - 20 : Math.Clamp(top, 0, high) - 20;
        own.MaxHeight = Math.Clamp(room, Math.Min(260, high - 16), Math.Max(260, high * 0.75));
        var tall = Math.Min(own.ActualHeight > 1 ? own.ActualHeight : 90, own.MaxHeight);
        var y = isWhole ? high - tall - 14 : isUnder ? bottom + 8 : top - tall - 8;
        own.Margin = new Thickness(Math.Clamp(isWhole ? (wide - own.Width) / 2 : left + shift - 18, 12, Math.Max(12, wide - own.Width - 12)), Math.Clamp(y, 8, Math.Max(8, high - tall - 8)), 0, 0);
    }
}
