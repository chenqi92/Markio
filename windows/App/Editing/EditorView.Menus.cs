using Markio.Design;
using Markio.Handwriting;
using Markio.Ui.Code;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>链接、菜单、图片、手写。</summary>
internal sealed partial class EditorView
{
    // 链接

    private void Follow(Goal goal) => _ = model.Attempt(async () =>
    {
        if (editor is null) return;
        if (goal.IsExternal)
        {
            if (!Uri.TryCreate(goal.Target, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https" or "mailto")) throw new Trouble(TroubleCode.Other, $"打不开“{goal.Target}”");
            await Launcher.LaunchUriAsync(link);
            return;
        }
        if (goal.Target.Length == 0)
        {
            editor.Reveal(goal.Anchor);
            return;
        }
        var cards = await model.Library.Follow(goal.Target, Id);
        if (cards.Count == 0) throw new Trouble(TroubleCode.NotFound, $"找不到“{goal.Target}”");
        if ((cards.Count == 1 ? cards[0] : await Choose(cards)) is { } card) model.Show(card.Id, goal.Anchor);
    });

    /// <summary>有几篇同名的，让人挑一篇。</summary>
    private async Task<DocCard?> Choose(IReadOnlyList<DocCard> cards)
    {
        DocCard? chosen = null;
        ContentDialog dialog = null!;
        var rows = Make.Column(2);
        dialog = Menus.Dialog(body.XamlRoot, "有几篇都叫这个名字", rows);
        foreach (var card in cards)
        {
            rows.Children.Add(new Flat(Make.Words(card.Path, Voice.Ui, 14.5).With(it => it.Margin = new Thickness(10, 9, 10, 9)), card.Path, () =>
            {
                chosen = card;
                Menus.Close(dialog);
            }) { HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        dialog.CloseButtonText = "取消";
        await Menus.Show(dialog);
        return chosen;
    }

    // 菜单

    /// <summary>没存进去：为什么，再试一次，或者另存一份。</summary>
    private MenuFlyout Stuck() => Menus.Of(
        Menus.Note(editor!.Trouble?.Message ?? "已经存进去了"),
        Menus.Split(),
        editor.IsLocked ? Writable() : Menus.Item("再试一次", Glyph.Sync, () => model.Finish(editor.Retry)),
        Copies());

    private MenuFlyout Unlock() => Menus.Of(Writable(), Copies());

    private MenuFlyoutItem Writable() => Menus.Item("改成可以写", Glyph.Unlocked, () => _ = model.Attempt(() => model.SetReadOnly(editor!.Card.Place, false)));

    /// <summary>另存一份，放到哪个能写的来源里。</summary>
    private MenuFlyoutSubItem? Copies() => model.Writable.ToList() is { Count: > 0 } all
        ? Menus.Sub("另存一份", Glyph.Doc, all.Select(place => Menus.Item(place.Name, PlaceViews.Glyph(place), () => _ = model.Attempt(() => editor!.SaveCopy(place.Id)))))
        : null;

    private MenuFlyout More()
    {
        var own = editor!;
        var isDoc = own.Card.IsDoc;
        return Menus.Of(
            hands.Item(Does.Find), own.IsLocked ? null : hands.Item(Does.Replace), Menus.Split(), hands.Jobs(),
            own.IsLocked ? null : hands.Lines(), Menus.Split(),
            hands.Item(Does.Wrap), hands.Item(Does.Blanks), hands.Item(Does.Focus), Menus.Split(),
            Menus.Item("复制全文", Glyph.Doc, () => CopyAll(own)),
            hands.Item(Does.SaveAs), isDoc ? hands.Item(Does.Export) : null, isDoc ? hands.Item(Does.HandOff) : null, hands.Item(Does.Print), hands.Item(Does.History), Menus.Split(),
            own.IsLocked ? null : hands.Item(Does.RenameDoc),
            isDoc && !own.IsLocked ? hands.Item(Does.Retitle) : null,
            own.IsLocked || own.Card.IsLoose ? null : Menus.Item("删除", Glyph.Bin, () => _ = hands.Trash([new Where(own.Card.Place, own.Card.Path)]), Use.Bad));
    }

    /// <summary>账号块不跟着进剪贴板，那里别的软件看得到。真要的，选中了再复制。</summary>
    private void CopyAll(Editor own)
    {
        var (text, count) = Markio.Text.AccountBlocks.Strip(own.Draft.Text);
        Copier.Put(text);
        if (count > 0) window.Say($"复制好了，{count} 块账号没带上");
    }

    /// <summary>右键。点在链接上的，先给打开链接；停在标题上的，给改标题。</summary>
    private MenuFlyout Here(PageView page)
    {
        var goal = page.GoalAt(page.LastPoint);
        var hasWords = page.Chosen.Length > 0;
        MenuFlyoutItemBase?[] open = goal is null ? [] : [Menus.Item("打开链接", Glyph.Link, () => Follow(goal)), Menus.Split()];
        return Menus.Of([.. open, .. Clips(hasWords, page.Cut, page.Copy, page.Paste, page.ChooseAll), Menus.Split(), hands.Jobs(), .. Shapes()]);
    }

    private MenuFlyout HereInCode()
    {
        var own = code!;
        return Menus.Of([
            .. Clips(own.Chosen.Length > 0, own.Cut, own.Copy, own.Paste, () => editor!.Act(Text.CaretAction.Everything)), Menus.Split(),
            hands.Jobs(), editor!.IsLocked ? null : hands.Lines(), .. Shapes(), Menus.Split(), hands.Item(Does.Bookmark), hands.Item(Does.Fold)]);
    }

    private IEnumerable<MenuFlyoutItemBase?> Clips(bool hasWords, Action cut, Action copy, Action paste, Action all)
    {
        if (!editor!.IsLocked) yield return Menus.Item("剪切", null, cut, keys: "Ctrl+X").With(it => it.IsEnabled = hasWords);
        yield return Menus.Item("复制", null, copy, keys: "Ctrl+C").With(it => it.IsEnabled = hasWords);
        if (!editor.IsLocked) yield return Menus.Item("粘贴", null, paste, keys: "Ctrl+V");
        yield return Menus.Item("全选", null, all, keys: "Ctrl+A");
    }

    /// <summary>排版用的几样，和停在标题上时的改标题。</summary>
    private IEnumerable<MenuFlyoutItemBase?> Shapes()
    {
        if (editor is not { IsLocked: false } own || !own.Modes.Contains(ViewMode.Page)) yield break;
        var at = own.Selected.Start;
        var lines = own.Draft.Lines;
        var line = lines.LineAt(Math.Min(at, own.Draft.Length));
        var index = own.Headings.ToList().FindIndex(one => lines.LineAt(Math.Min(one.Range.Start, own.Draft.Length)) == line);
        if (index >= 0) yield return Menus.Item("改标题，链接跟着改…", Glyph.Edit, () => hands.Retitle(index));
        yield return hands.Sub("标题", Glyph.Heading, Acts.Headings);
        yield return hands.Sub("字", Glyph.Bold, Acts.Inks);
        yield return hands.Sub("段落", Glyph.Bullets, Acts.Blocks);
        yield return hands.Sub("插入", Glyph.Add, Acts.Extras.Concat(Acts.Inserts));
    }

    // 图片

    public void PickImage() => _ = model.Attempt(async () =>
    {
        if (editor is not { IsLocked: false } own) return;
        foreach (var path in await Platform.PickImages(window)) await Images.Attach(own, path);
        Write();
    });

    /// <summary>粘贴的是图，或者图片文件。</summary>
    private async Task<bool> Take(DataPackageView found)
    {
        // 图要写成链接，只有 Markdown 里才行。
        if (editor?.Card.IsDoc != true) return false;
        if (found.Contains(StandardDataFormats.StorageItems))
        {
            var images = (await found.GetStorageItemsAsync()).Select(it => it.Path).Where(Images.IsImage).ToList();
            foreach (var path in images) await Images.Attach(editor, path);
            if (images.Count > 0) return true;
        }
        // 从网页、文档里复制的一段，字和图都有，要的是字。
        if (found.Contains(StandardDataFormats.Text) || !found.Contains(StandardDataFormats.Bitmap)) return false;
        using var stream = await (await found.GetBitmapAsync()).OpenReadAsync();
        using var whole = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(whole);
        await Images.Attach(editor, await Platform.Png(whole.ToArray()), ".png");
        return true;
    }

    /// <summary>拖进来的图插在这里，别的文件打开。</summary>
    private void Drops()
    {
        stage.AllowDrop = true;
        stage.DragOver += (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            (args.AcceptedOperation, args.Handled) = (DataPackageOperation.Copy, true);
        };
        stage.Drop += (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.Handled = true;
            var wait = args.GetDeferral();
            if (editor is { IsLocked: false, Card.IsDoc: true })
            {
                if (code is not null && args.GetPosition(coding).X < coding.ActualWidth) code.Aim(args);
                else page?.Aim(args);
            }
            _ = model.Attempt(async () =>
            {
                try
                {
                    if (editor is { IsLocked: false } && await Take(args.DataView)) return;
                    foreach (var item in await args.DataView.GetStorageItemsAsync()) if (item.Path.Length > 0) await model.Open(item.Path);
                }
                finally
                {
                    wait.Complete();
                }
            });
        };
    }

    // 手写

    private InkPad? Pad => body.Children.OfType<InkPad>().FirstOrDefault();

    private void Continue(string target) => _ = model.Attempt(async () =>
    {
        if (await model.Library.Locate(target, Id) is { } path) OpenInk(path);
    });

    /// <param name="path">已经有的那一张，空的就是新的一张。</param>
    public void OpenInk(string? path)
    {
        if (editor is not null) OpenInk(new InkSheet(editor, path));
    }

    /// <summary>铺满这一栏来写。写好了还是原来的样子。</summary>
    private void OpenInk(InkSheet sheet)
    {
        if (editor is not { IsLocked: false } || Pad is not null) return;
        InkPad pad = null!;
        pad = new InkPad(model, sheet, () =>
        {
            body.Children.Remove(pad);
            Write();
        });
        Grid.SetRowSpan(pad, 3);
        Grid.SetColumnSpan(pad, 2);
        body.Children.Add(pad);
    }
}
