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

    /// <summary>让模型在这一篇里做这一件。</summary>
    public void Begin(ChatTask job, string? language = null)
    {
        if (editor is null || model.Chat is not { } chat || chat.Begin(job, language) is not { } errand) return;
        Drop();
        Put(errand);
        if (!job.NeedsWords) _ = errand.Start();
    }

    private void Put(Errand errand)
    {
        ErrandCard made = null!;
        made = card = new ErrandCard(errand, hands.Memory.Zoom, words =>
        {
            Copier.Put(words);
            window.Say("拷贝好了", isGood: true);
        }, () =>
        {
            if (card != made) return;
            Drop();
            Write();
        });
        Grid.SetRow(made, 1);
        body.Children.Add(made);
        made.SizeChanged += (_, _) => Follow(isFresh: false);
        Follow(isFresh: true);
        made.Enter();
    }

    /// <summary>不要了：正说着的停下，卡片收起来。</summary>
    private void Drop()
    {
        card?.Errand.Stop();
        Unpin();
    }

    private Errand? Unpin()
    {
        if (card is not { } old) return null;
        old.Leave();
        card = null;
        body.Children.Remove(old);
        return old.Errand;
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
