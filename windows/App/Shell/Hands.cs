using Markio.Design;
using Markio.Text;
using Markio.Ui.Editing;
using Markio.Ui.Find;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Span = Markio.Text.Span;

namespace Markio.Ui;

/// <summary>把 <see cref="Act"/> 真的做出来。菜单、快捷键、快速打开、按钮都从这里走，做的是同一件事。</summary>
internal sealed class Hands(MainWindow window, AppModel model, IMemory memory, AddPlace adder, Desk desk)
{
    public MainWindow Window => window;
    public AddPlace Adder => adder;
    public IMemory Memory => memory;
    public XamlRoot Root => desk.XamlRoot!;

    private Editor? Editor => model.EditorOf(model.Doc);

    /// <summary>做好了，说一声。</summary>
    public void Good(string words) => window.Say(words, isGood: true);

    /// <summary>面板开着，大纲让出来。</summary>
    public bool IsChatOut => desk.IsChatOut;
    public void ShowChat(bool isOut) => desk.ShowChat(isOut);

    /// <summary>去设置里挑模型。</summary>
    public void PickModel() => window.OpenSettings(isAboutModels: true);

    // 菜单

    /// <summary>选了模型，又正开着一篇文档。正文还没读出来也算，不等它。</summary>
    public bool HasJobs => model.Assistant?.Now is not null && model.Doc is { } id && model.Known(id)?.IsDoc == true;

    /// <summary>让模型在这一篇里做的几件。</summary>
    public MenuFlyoutSubItem? Jobs() => !HasJobs ? null : Menus.Sub("交给模型", Glyph.Chat, JobItems);

    /// <summary>十几件画的是同一个图标，挤在一起反而不好认，不画。</summary>
    public IEnumerable<MenuFlyoutItemBase> JobItems => Acts.Jobs.Select(act => Item(act with { Glyph = null }));

    public MenuFlyoutItemBase Item(Act act)
    {
        var item = act.Does switch
        {
            Does.Side => Menus.Toggle(act.Name, desk.IsSideOut, () => Run(act)),
            Does.Outline => Menus.Toggle(act.Name, memory.ShowsOutline && !desk.IsChatOut, () => Run(act)),
            Does.Chat => Menus.Toggle(act.Name, desk.IsChatOut, () => desk.ShowChat(!desk.IsChatOut)),
            Does.Focus => Menus.Toggle(act.Name, desk.IsFocusing, () => Run(act)),
            Does.Wrap => Menus.Toggle(act.Name, memory.WrapsLines, () => Run(act)),
            Does.Blanks => Menus.Toggle(act.Name, memory.ShowsBlanks, () => Run(act)),
            _ => Menus.Item(act.Name, act.Glyph, () => Run(act)),
        };
        if (act.Label is { } keys) item.KeyboardAcceleratorTextOverride = keys;
        item.IsEnabled = act.Can(model);
        return item;
    }

    public MenuFlyoutItemBase Item(Does does) => Item(Acts.One(does));

    public MenuFlyoutSubItem Sub(string name, Glyph? glyph, IEnumerable<Act> acts) => Menus.Sub(name, glyph, acts.Select(Item));

    /// <summary>“行”那一个菜单：挪、排、清理、大小写、几个光标、折叠、书签。</summary>
    public MenuFlyoutSubItem Lines() => Menus.Sub("行", Glyph.Lines,
    [
        .. Acts.Moves.Select(Item), Menus.Split(), Sub("排序", null, Acts.Sorts), Sub("清理", null, Acts.Tidies), Sub("大小写", null, Acts.Cases), Menus.Split(),
        Sub("几个光标", null, Acts.Carets), Sub("折叠", null, Acts.Folds), Sub("书签", null, Acts.Marks),
    ]);

    // 做

    public void Run(Does does) => Run(Acts.One(does));

    public void Run(Act act)
    {
        if (!act.Can(model)) return;
        // 换标签、开新的，键盘跟到正文去，不留在树里。
        if (act.Does is Does.CloseTab or Does.ReopenTab or Does.NextUsed or Does.LastUsed or Does.LeftTab or Does.RightTab or Does.Tab or Does.Back or Does.Ahead or Does.NewDoc or Does.Today or Does.OpenFile) desk.Rest();
        var editor = Editor;
        switch (act.Does)
        {
            case Does.NewDoc: _ = model.Attempt(NewDoc); break;
            case Does.Today: _ = model.Attempt(model.Today); break;
            case Does.FromTemplate: _ = model.Attempt(() => TemplatePickerDialog.Show(Root, model)); break;
            case Does.FromClipboard: _ = model.Attempt(async () => await model.NewDocFromClipboard(await Copier.Get())); break;
            case Does.QuickNote: QuickNoteWindow.ToggleOrShow(model); break;
            case Does.ImportNotes: _ = model.Attempt(() => ImportWizardDialog.Show(window, Root, model)); break;
            case Does.ClipWeb: _ = model.Attempt(() => WebClipDialog.Show(window, Root, model)); break;
            case Does.NewFolder: Reach(() => model.StartNaming(null, isFolder: true)); break;
            case Does.OpenFile: _ = model.Attempt(PickFiles); break;
            case Does.OpenFolder: _ = model.Attempt(adder.Folder); break;

            case Does.Save: if (editor is not null) model.Finish(editor.SaveNow); break;
            case Does.SaveAs: _ = model.Attempt(() => SaveAs(editor!)); break;
            case Does.ServerPublishNote: if (editor is not null) _ = model.Attempt(() => ServerNotePublishDialog.Show(window, Root, model, editor.Doc)); break;
            case Does.PublishPreview: if (editor is not null) _ = model.Attempt(() => PublishPreviewDialog.Show(window, Root, model, editor)); break;
            case Does.Export: _ = model.Attempt(() => Export(editor!)); break;
            case Does.ExportPdf: desk.View?.ExportPdf(); break;
            case Does.ExportDocx: if (editor is not null) _ = model.Attempt(() => Node5Exporters.ExportDocx(window, model, editor)); break;
            case Does.ExportEpub: if (editor is not null) _ = model.Attempt(() => Node5Exporters.ExportSingleEpub(window, model, editor)); break;
            case Does.GraphNear: _ = model.Attempt(() => NoteGraphDialog.Show(Root, model, model.Doc)); break;
            case Does.SendMail: desk.View?.SendMail(); break;
            case Does.DocStats: desk.ShowDocStats(); break;
            case Does.CopyRich: desk.View?.CopyAs(CopyFormat.RichText); break;
            case Does.CopyHtml: desk.View?.CopyAs(CopyFormat.Html); break;
            case Does.CopyPlain: desk.View?.CopyAs(CopyFormat.PlainText); break;
            case Does.CopyWeChat: desk.View?.CopyAs(CopyFormat.WeChat); break;
            case Does.HandOff: if (model.Doc is { } own) _ = HandOff([own]); break;
            case Does.History: _ = model.Attempt(() => HistoryDialog.Show(Root, editor!)); break;
            case Does.Print: desk.View?.Print(); break;
            case Does.RenameDoc: DocRows.Rename(model, editor!.Card, Root); break;
            case Does.Retitle: Retitle(null); break;

            case Does.Undo: editor!.Undo(); break;
            case Does.Redo: editor!.RedoStep(); break;
            case Does.PastePlain: desk.View?.PastePlain(); break;
            case Does.CjkSpacing:
                if (editor!.FormatCjkSpacing()) Good("已加上中英文空格");
                break;
            case Does.Find: desk.View?.Find(isReplacing: false); break;
            case Does.Replace: desk.View?.Find(isReplacing: true); break;
            case Does.FindNext: Step(isBackward: false); break;
            case Does.FindBefore: Step(isBackward: true); break;
            case Does.PickHits: editor!.Finding.PickAll(); desk.View?.Write(); break;

            case Does.Quick: desk.Ask(""); break;
            case Does.Commands: desk.Ask(">"); break;
            case Does.GoLine: desk.Ask(":"); break;
            case Does.GoSection: desk.Ask("#"); break;
            case Does.Back: model.Travel(isBack: true); break;
            case Does.Ahead: model.Travel(isBack: false); break;

            case Does.NewWindow: _ = window.OpenApart(); break;
            case Does.Apart: if (model.Doc is { } one) Apart(one); break;
            case Does.CloseTab: CloseTab(); break;
            case Does.ReopenTab: _ = model.Attempt(model.ReopenTab); break;
            case Does.CloseRest: _ = Close(model.Tabs.Ids(Tabs.Others.Rest, model.Doc)); break;
            case Does.CloseAll: _ = Close(model.Tabs.Ids(Tabs.Others.All)); break;
            case Does.NextUsed: model.Cycle(1); break;
            case Does.LastUsed: model.Cycle(-1); break;
            case Does.LeftTab: model.TurnBeside(-1); break;
            case Does.RightTab: model.TurnBeside(1); break;
            case Does.Tab: model.TurnTo(act.At); break;

            case Does.Shelf: Go(Section.Shelf.It); break;
            case Does.Calendar: DailyCalendarFlyout.Show(desk.Side, model); break;
            case Does.PinTodoWindow: PinnedTodoWindow.Toggle(model); break;
            case Does.LibraryStats: _ = model.Attempt(() => StatsViews.ShowLibraryStats(Root, model)); break;
            case Does.Feeds: OpenFeeds(); break;
            case Does.ExportSite: _ = model.Attempt(() => StaticSiteExportDialog.Show(window, Root, model)); break;
            case Does.ServerPublishBook:
                if (model.FirstServerPlace is { } sp1) _ = model.Attempt(() => ServerBookPublishDialog.Show(window, Root, model, sp1));
                break;
            case Does.ServerQuestions:
                if (model.FirstServerPlace is { } sp2) _ = model.Attempt(() => ServerQuestionsDialog.Show(window, Root, model, sp2));
                break;
            case Does.GraphFull: _ = model.Attempt(() => NoteGraphDialog.Show(Root, model, null)); break;
            case Does.Bin: Go(Section.Bin.It); break;
            case Does.Files: Look(SideView.Files); break;
            case Does.FindAll: Search(); break;
            case Does.ReplaceAll: Search(); desk.Side.Search?.Replace(true); break;
            case Does.Tags: Look(SideView.Tags); break;
            case Does.Todos: Look(SideView.Todos); break;
            case Does.Settings: window.OpenSettings(); break;

            case Does.Side: desk.ShowSide(!desk.IsSideOut); break;
            case Does.Outline:
                // 和面板换着用一处地方。
                memory.ShowsOutline = desk.IsChatOut || !memory.ShowsOutline;
                desk.ShowChat(false);
                desk.View?.Settle();
                desk.Settle();
                break;
            case Does.Focus: desk.IsFocusing = !desk.IsFocusing; break;
            case Does.Wrap: memory.WrapsLines = !memory.WrapsLines; desk.View?.Settle(); break;
            case Does.Blanks: memory.ShowsBlanks = !memory.ShowsBlanks; desk.View?.Settle(); break;
            case Does.ZoomIn: desk.Resize(Zoom.Next(memory.Zoom, 1)); break;
            case Does.ZoomOut: desk.Resize(Zoom.Next(memory.Zoom, -1)); break;
            case Does.ZoomBack: desk.Resize(1); break;

            case Does.Source: desk.View?.Turn(ViewMode.Source); break;
            case Does.Both: desk.View?.Turn(ViewMode.Both); break;
            case Does.Page: desk.View?.Turn(ViewMode.Page); break;

            case Does.NextSame: editor!.Act(CaretAction.Next); break;
            case Does.AllSame: editor!.Act(CaretAction.All); break;
            case Does.CaretAbove: editor!.Act(CaretAction.AddAbove); break;
            case Does.CaretBelow: editor!.Act(CaretAction.AddBelow); break;
            case Does.SplitCarets: editor!.Act(CaretAction.Split); break;
            case Does.Tool: _ = model.Attempt(() => editor!.Run(act.Tool!.Value)); break;
            case Does.DropMarked: _ = model.Attempt(() => editor!.Run(LineTool.Delete, onlyMarked: true)); break;
            case Does.KeepMarked: _ = model.Attempt(() => editor!.Run(LineTool.Keep, onlyMarked: true)); break;
            case Does.Fold: Fold(editor!); break;
            case Does.FoldAll: editor!.FoldAll(true); break;
            case Does.UnfoldAll: editor!.FoldAll(false); break;
            case Does.Bookmark: editor!.Bookmark(); break;
            case Does.NextBookmark: editor!.NextBookmark(); break;
            case Does.LastBookmark: editor!.NextBookmark(isBackward: true); break;
            case Does.ForgetBookmarks: editor!.ForgetBookmarks(); break;
            case Does.Format:
                if (!editor!.Take(act)) editor.Press(act.Format!);
                break;
            case Does.Underline:
                if (!editor!.Take(act)) editor.ToggleUnderline();
                break;
            case Does.QueryBuilder:
                _ = editor!.Take(act);
                desk.View?.OpenQueryBuilder();
                break;
            case Does.Picture: desk.View?.PickImage(); break;
            case Does.Ink: desk.View?.OpenInk((string?)null); break;
            case Does.Chat: desk.TurnChat(); break;
            case Does.Task:
                desk.Uncover();
                if (desk.View is { } view) _ = model.Attempt(() => view.Begin(act.Job!));
                break;
        }
    }

    /// <summary>字放大几倍。</summary>
    public void Scale(double zoom) => desk.Resize(zoom);

    private void Step(bool isBackward)
    {
        if (Editor is not { } editor) return;
        if (editor.Finding.IsShown) editor.Finding.Go(isBackward);
        else desk.View?.Find(isReplacing: false);
    }

    /// <summary>光标在的那一节：折着就打开，没折就折起来。</summary>
    private static void Fold(Editor editor)
    {
        var line = editor.Caret.Line - 1;
        if (editor.Folds.LastOrDefault(fold => fold.Line <= line && line <= fold.Last) is { Last: > 0 } own) editor.Fold(own, !editor.IsShut(own));
    }

    // 去哪里

    public void Go(Section section)
    {
        model.Section = section;
        model.Turn(null);
        desk.Tuck();
    }

    private void Look(SideView view) => Reach(() =>
    {
        model.Side.Look(view);
        desk.Side.Enter();
    });

    private void OpenFeeds()
    {
        if (model.HasFeedSubscriptions)
        {
            Reach(() =>
            {
                model.Side.ShowFeeds();
                desk.Side.Enter();
            });
        }
        else
        {
            _ = model.Attempt(() => FeedsPane.ShowDialog(window, Root, model));
        }
    }

    private void Search() => Look(SideView.Search);

    /// <summary>要在侧栏里做的，侧栏先出来。</summary>
    private void Reach(Action act)
    {
        desk.ShowSide(true);
        act();
    }

    /// <summary>树里正选着的那个文件夹里新建一篇，没有就放在正看着的文集里。</summary>
    private Task NewDoc()
    {
        if (desk.IsSideOut && model.Side.View == SideView.Files && model.Side.Tree.Room is { } room && model.CanWrite(room.Place)) return model.Make("未命名", room, isFolder: false);
        return model.NewDoc();
    }

    // 打开

    /// <summary>打开一个文件：文档、文字、图在标签里看，别的交给系统。</summary>
    public Task Open(Where own, bool isPassing = false) => model.Attempt(async () =>
    {
        desk.Tuck();
        // 附件还没取到这台设备上的，点开就是要取。
        await model.Library.Fetch(own.Path, own.Place);
        if (await model.Open(own, isPassing: isPassing)) return;
        if (FileNode.KindOf(own.Path) == FileKind.Picture)
        {
            await model.View(own, isPassing);
            return;
        }
        var file = Path.Combine(await model.Library.Location(own.Place), own.Path.Replace('/', Path.DirectorySeparatorChar));
        if (Inbox.IsProgram(file)) Platform.Reveal(file);
        else Platform.Launch(file);
    });

    /// <summary>在另一个窗口里打开。这边开着的还开着，两边写的是同一份。</summary>
    public void Apart(Where own) => _ = window.OpenApart(async other =>
    {
        if (!await other.Open(own)) await other.View(own);
    });

    public void Apart(DocId id) => _ = window.OpenApart(other =>
    {
        other.Show(id);
        return Task.CompletedTask;
    });

    public async Task Open(IReadOnlyList<Where> files)
    {
        foreach (var own in files.Where(own => model.Side.Tree.Node(own)?.Kind != FileKind.Folder)) await Open(own);
    }

    /// <summary>双击：不再是临时的。</summary>
    public void KeepOpen(Where own)
    {
        if (model.Doc is { } id && model.Known(id) is { } card && card.Place == own.Place && card.Path == own.Path) model.Tabs.Keep(id);
        else _ = Open(own);
    }

    private async Task PickFiles()
    {
        foreach (var file in await Platform.PickFiles(window)) await model.Open(file);
    }

    // 关

    private void CloseTab()
    {
        if (model.Doc is { } id) _ = Close([id]);
        // 没有标签可关了，才关窗口。
        else if (model.Tabs.List.Count == 0) window.Quit();
    }

    /// <summary>有没存的字、又关了自动保存的，问一句。正写着的手写先放进文章里。</summary>
    public Task Close(IReadOnlyCollection<DocId> ids) => model.Attempt(async () =>
    {
        if (ids.Count == 0 || !await desk.PutInk(ids) || !await Chat.ErrandCard.CanLose(Root, model.Chat?.Unused(ids) ?? [])) return;
        var unsaved = await model.CloseTabs(ids);
        if (unsaved.Count == 0) return;
        var name = unsaved.Count == 1 && model.Known(unsaved[0]) is { } card ? $"“{card.Name}”还没存" : $"有 {unsaved.Count} 篇还没存";
        var dialog = Menus.Dialog(Root, name, null);
        (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText) = ("存", "不存", "取消");
        var answer = await Menus.Show(dialog);
        if (answer == ContentDialogResult.None) return;
        foreach (var editor in unsaved.Select(id => model.EditorOf(id)).OfType<Editor>())
        {
            if (answer == ContentDialogResult.Primary) await editor.SaveNow();
            else await editor.GiveUp();
            // 没存进去的不能关，字还在这里。
            if (editor.Trouble is not null) return;
        }
        await model.CloseTabs(ids, isSure: true);
    });

    // 一个文件

    /// <summary>别的几篇叫同一个名字的，链接要写上文件夹才认得准。</summary>
    public string LinkTo(Where own)
    {
        var name = Path.GetFileNameWithoutExtension(own.Name);
        var isAlone = model.Docs.Count(card => card.Place == own.Place && Path.GetFileNameWithoutExtension(card.File).Equals(name, StringComparison.OrdinalIgnoreCase)) <= 1;
        return $"[[{(isAlone ? name : own.Path[..^Path.GetExtension(own.Path).Length])}]]";
    }

    private async Task<string> FileOf(Where own) => Path.Combine(await model.Library.Location(own.Place), own.Path.Replace('/', Path.DirectorySeparatorChar));

    public Task CopyPath(IReadOnlyList<Where> files) => model.Attempt(async () => Copier.Put(string.Join('\n', await Task.WhenAll(files.Select(FileOf)))));

    public Task Reveal(Where own) => model.Attempt(async () => Platform.Reveal(await FileOf(own)));

    /// <summary>单独打开的文件不在哪个来源里，问它自己在哪里。</summary>
    public Task Reveal(DocId id) => model.Attempt(async () => Platform.Reveal(await model.Library.FileOf(id)));

    public Task CopyPath(DocId id) => model.Attempt(async () => Copier.Put(await model.Library.FileOf(id)));

    public Task History(Where own) => model.Attempt(async () =>
    {
        await Open(own);
        // 要先读出来，才有得比。
        for (var wait = 0; wait < 100 && Editor?.Card.Path != own.Path; wait++) await Task.Delay(50);
        if (Editor is { } editor && editor.Card.Path == own.Path) await HistoryDialog.Show(Root, editor);
    });

    public void Move(IReadOnlyList<Where> files) => _ = model.Attempt(() => FolderDialog.Show(Root, model, files));

    /// <summary>装着东西的文件夹先问一句。</summary>
    public Task Trash(IReadOnlyList<Where> files) => model.Attempt(async () =>
    {
        var inside = await model.Trash(files);
        if (inside == 0) return;
        var name = files.Count == 1 ? $"删除“{files[0].Name}”？" : $"删除这 {files.Count} 个？";
        if (await Menus.Ask(Root, name, $"文件夹里有 {inside} 个文件，会一起放进回收站。", "删除")) await model.Trash(files, isSure: true);
    });

    // 拿出去

    private async Task SaveAs(Editor editor)
    {
        if (await Platform.PickSave(window, editor.Card.File, Path.GetExtension(editor.Card.File)) is not { } file) return;
        // 挑名字的时候系统已经问过要不要换掉。
        var card = await model.Library.SaveAs(editor.Draft.Text, editor.Coding, file, isReplacing: true);
        await model.Refresh();
        await model.Open(await model.Library.FileOf(card.Id));
    }

    private async Task Export(Editor editor)
    {
        if (await Platform.PickSave(window, Path.GetFileNameWithoutExtension(editor.Card.File) + ".html", ".html") is not { } file) return;
        await File.WriteAllTextAsync(file, await WebPage.Of(editor, Worn.Skin, Worn.Face));
        desk.Say($"导出好了：{Path.GetFileName(file)}", "在资源管理器里显示", () => Platform.Reveal(file));
    }

    public Task HandOff(IReadOnlyList<Where> files) => model.Attempt(async () =>
    {
        var docs = new List<DocId>();
        foreach (var own in files.Where(own => FileNode.KindOf(own.Path) == FileKind.Doc && model.Side.Tree.Node(own)?.Kind != FileKind.Folder)) docs.Add(await model.Library.IdOf(own.Path, own.Place));
        // 选的是文件夹，就是里面的每一篇。
        foreach (var own in files.Where(own => model.Side.Tree.Node(own)?.Kind == FileKind.Folder)) docs.AddRange(model.Trees[own.Place].Files(own.Path).Select(node => node.Doc).OfType<DocId>());
        await HandOff([.. docs.Distinct()]);
    });

    public async Task HandOff(IReadOnlyList<DocId> docs)
    {
        if (docs.Count == 0) return;
        if (await ParcelDialog.Show(window, Root, new Parcel(model, docs)) is { } made) desk.Say($"放好了：{Path.GetFileName(made)}", "在资源管理器里显示", () => Platform.Reveal(made));
    }

    /// <summary>改一节的标题，指到它的链接一起改。</summary>
    /// <param name="heading">大纲里的第几节，不说就是光标在的那一节。</param>
    public void Retitle(int? heading) => _ = model.Attempt(async () =>
    {
        if (Editor is not { IsLocked: false } editor) return;
        await editor.Save();
        var all = Analysis.Analyze(editor.Draft.Text).Headings;
        var at = heading ?? all.ToList().FindLastIndex(one => one.Range.Start <= editor.Selected.Start);
        if (at < 0 || at >= all.Count) return;
        Told(await RetitleDialog.Show(Root, model, editor.Doc, at, all[at].Text));
    });

    /// <summary>标题在正文里已经改好了，让指着旧名字的链接跟上。取消了还问着，改过了就不再问。</summary>
    public void Relink(Editor editor) => _ = model.Attempt(async () =>
    {
        if (editor.Offer is not { } offer) return;
        // 又写了几个字的，先存好，看的是文件里的。
        await editor.Save();
        if (await RetitleDialog.Show(Root, model, editor.Doc, offer) is not { } report) return;
        if (report.Files.Count > 0) editor.ForgetOffer();
        Told(report);
    });

    public void InsertTable(int rows, int columns) => desk.View?.InsertTable(rows, columns);

    public void NotifyReport(ReplaceReport? report) => Told(report);

    private void Told(ReplaceReport? report)
    {
        if (report is { CanUndo: true }) desk.Say($"改了 {report.Files.Count} 个文件里的 {report.Count} 处", "撤销", () => _ = model.Side.Sweep.Undo());
        // 看过以后又变了的跳过去了，一处都没改成要说一声。
        else if (report is { Skipped: [var first, ..] }) model.Say($"{Path.GetFileName(first.Path)}：{first.Why}");
    }
}
