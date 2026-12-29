using System.Globalization;
using System.Text;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = System.IO.Path;

namespace Markio.Ui;

/// <summary>底部整批导入撤销条：导入刚完成或中途停下时浮现，点“撤销”整批移入回收站。</summary>
internal static class ImportUndoBanner
{
    public static Border Create(AppModel model)
    {
        var label = Make.Words("", Voice.Ui, 13.5, 500, Use.Ink);
        var undoBtn = new Button { Content = "撤销", Padding = new Thickness(12, 4, 12, 4) };
        var closeBtn = Flat.Icon(Glyph.Close, "收起", model.DismissImportUndo, 15);

        undoBtn.Click += (_, _) => _ = model.Attempt(model.UndoLastImport);

        var row = Make.Line("Auto,*,Auto,Auto", 10,
            Make.Icon(Glyph.Check, 17, Use.Ok),
            label,
            undoBtn,
            closeBtn);

        var bar = new Border
        {
            Child = row,
            Background = Worn.Brush(Use.Raised),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 8, 12, 8),
            Visibility = Visibility.Collapsed,
        };

        void Refresh()
        {
            if (model.LastImportUndo is { } undo)
            {
                label.Text = undo.Summary;
                bar.Visibility = Visibility.Visible;
            }
            else
            {
                bar.Visibility = Visibility.Collapsed;
            }
        }

        Refresh();
        model.ImportUndoChanged += Refresh;
        bar.Unloaded += (_, _) => model.ImportUndoChanged -= Refresh;
        return bar;
    }
}

/// <summary>笔记导入向导：挑文件或文件夹、自动识别 12 种来源、预览篇数与告警、支持中途停下与 OPML 转订阅。</summary>
internal static class ImportWizardDialog
{
    private static readonly (ImportSourceKind Kind, string Label)[] Sources =
    [
        (ImportSourceKind.Auto, "自动识别"),
        (ImportSourceKind.Folder, "Markdown / HTML 文件夹"),
        (ImportSourceKind.Obsidian, "Obsidian"),
        (ImportSourceKind.Notion, "Notion"),
        (ImportSourceKind.Bear, "Bear (.bear2bk)"),
        (ImportSourceKind.Docx, "Word (.docx)"),
        (ImportSourceKind.Enex, "印象笔记 (.enex)"),
        (ImportSourceKind.Lakebook, "语雀 (.lakebook)"),
        (ImportSourceKind.Siyuan, "思源笔记"),
        (ImportSourceKind.Flomo, "flomo"),
        (ImportSourceKind.Weread, "微信读书"),
        (ImportSourceKind.Logseq, "Logseq"),
        (ImportSourceKind.Roam, "Roam Research"),
    ];

    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, PlaceId? preferredPlace = null)
    {
        var writable = model.Writable.ToList();
        if (writable.Count == 0)
        {
            model.Say("没有能写的来源，先添加一个文件夹");
            return;
        }

        var selectedPlace = preferredPlace is { } pid && writable.Any(p => p.Id == pid)
            ? pid
            : writable[0].Id;
        var selectedKind = ImportSourceKind.Auto;
        string? pickedFile = null;
        string? pickedFolder = null;
        ImportPlan? currentPlan = null;
        var isRunning = false;
        var cancelRequested = false;

        var kindCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (_, label) in Sources) kindCombo.Items.Add(label);
        kindCombo.SelectedIndex = 0;

        var placeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var p in writable) placeCombo.Items.Add(p.Name);
        placeCombo.SelectedIndex = Math.Max(0, writable.FindIndex(p => p.Id == selectedPlace));

        var folderBox = new TextBox { PlaceholderText = "目标子文件夹（可留空）" };
        var passphraseBox = new PasswordBox { PlaceholderText = "印象笔记加密片段口令（无加密留空）" };
        var bearTrashCheck = new CheckBox { Content = "连 Bear 废纸篓一起导入", Visibility = Visibility.Collapsed };

        var pickFileBtn = new Button { Content = "挑文件…" };
        var pickFolderBtn = new Button { Content = "挑文件夹…" };
        var sourceLabel = Make.Words("未选择文件或文件夹", Voice.Ui, 13, use: Use.Ink2, lines: 2);
        var summaryBox = Make.Column(6);

        ContentDialog dialog = null!;

        async Task RebuildPreviewAsync()
        {
            summaryBox.Children.Clear();
            currentPlan = null;
            if (dialog is not null) dialog.IsPrimaryButtonEnabled = false;
            if (pickedFile is null && pickedFolder is null) return;

            var targetSub = folderBox.Text.Trim().Trim('/', '\\');
            var pass = passphraseBox.Password.Length > 0 ? passphraseBox.Password : null;
            var includeTrash = bearTrashCheck.IsChecked == true;

            summaryBox.Children.Add(Make.Words("正在解析预览…", Voice.Ui, 13, use: Use.Ink2));

            try
            {
                var plan = await Task.Run(() =>
                {
                    if (pickedFile is { } file)
                    {
                        var bytes = File.ReadAllBytes(file);
                        return NoteImporter.Preview(new NoteImporter.Input(
                            Kind: selectedKind,
                            TargetFolder: targetSub,
                            FileName: Path.GetFileName(file),
                            RawData: bytes,
                            EnexPassphrase: pass,
                            IncludeBearTrashed: includeTrash));
                    }
                    var dir = pickedFolder!;
                    var entries = CollectFolderEntries(dir);
                    return NoteImporter.Preview(new NoteImporter.Input(
                        Kind: selectedKind,
                        TargetFolder: targetSub,
                        FileName: Path.GetFileName(dir),
                        Entries: entries,
                        EnexPassphrase: pass,
                        IncludeBearTrashed: includeTrash));
                });

                summaryBox.Children.Clear();
                currentPlan = plan;

                if (!string.IsNullOrEmpty(plan.RejectedReason))
                {
                    summaryBox.Children.Add(Make.Words(plan.RejectedReason, Voice.Ui, 13.5, 500, Use.Bad, leading: 1.5, lines: 4));
                    return;
                }

                if (!string.IsNullOrEmpty(plan.DetectedOpml))
                {
                    var opmlBtn = new Button { Content = "导入到订阅" };
                    opmlBtn.Click += (_, _) =>
                    {
                        var count = model.ImportOpmlText(plan.DetectedOpml);
                        window.Say($"已导入 {count} 个订阅源", isGood: true);
                        if (dialog is not null) Menus.Close(dialog);
                    };
                    summaryBox.Children.Add(Make.Words("识别为 OPML 订阅清单", Voice.Ui, 13.5, 500, Use.Ink));
                    summaryBox.Children.Add(opmlBtn);
                    return;
                }

                var detectedName = Sources.FirstOrDefault(s => s.Kind == plan.Kind).Label ?? plan.Kind.Wire();
                summaryBox.Children.Add(Make.Words(
                    $"识别为 {detectedName}：{plan.DocList.Count} 篇笔记，{plan.AttachmentList.Count} 个附件",
                    Voice.Ui, 13.5, 600, Use.Ink, lines: 2));

                foreach (var w in plan.WarningList.Take(6))
                {
                    summaryBox.Children.Add(Make.Words($"{w.DocTitle}：{w.Detail}", Voice.Ui, 12.5, use: Use.Need, lines: 2));
                }
                if (plan.WarningList.Count > 6)
                {
                    summaryBox.Children.Add(Make.Words($"另有 {plan.WarningList.Count - 6} 条提示将在导入记录中列出", Voice.Ui, 12.5, use: Use.Ink3));
                }

                if (dialog is not null) dialog.IsPrimaryButtonEnabled = plan.DocList.Count > 0;
            }
            catch (Exception ex)
            {
                summaryBox.Children.Clear();
                summaryBox.Children.Add(Make.Words(ex.Message, Voice.Ui, 13.5, 500, Use.Bad, leading: 1.5, lines: 4));
            }
        }

        kindCombo.SelectionChanged += (_, _) =>
        {
            if (kindCombo.SelectedIndex >= 0 && kindCombo.SelectedIndex < Sources.Length)
            {
                selectedKind = Sources[kindCombo.SelectedIndex].Kind;
                bearTrashCheck.Visibility = selectedKind is ImportSourceKind.Auto or ImportSourceKind.Bear
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                _ = RebuildPreviewAsync();
            }
        };
        placeCombo.SelectionChanged += (_, _) =>
        {
            if (placeCombo.SelectedIndex >= 0 && placeCombo.SelectedIndex < writable.Count)
            {
                selectedPlace = writable[placeCombo.SelectedIndex].Id;
            }
        };
        folderBox.LostFocus += (_, _) => _ = RebuildPreviewAsync();
        passphraseBox.LostFocus += (_, _) => _ = RebuildPreviewAsync();
        bearTrashCheck.Click += (_, _) => _ = RebuildPreviewAsync();

        pickFileBtn.Click += async (_, _) =>
        {
            if (await Platform.PickImportFile(window) is not { } f) return;
            pickedFile = f;
            pickedFolder = null;
            sourceLabel.Text = Path.GetFileName(f);
            await RebuildPreviewAsync();
        };
        pickFolderBtn.Click += async (_, _) =>
        {
            if (await Platform.PickFolder(window) is not { } dir) return;
            pickedFolder = dir;
            pickedFile = null;
            sourceLabel.Text = dir;
            await RebuildPreviewAsync();
        };

        var runBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var stopBtn = new Button { Content = "停下", Visibility = Visibility.Collapsed };
        stopBtn.Click += (_, _) => cancelRequested = true;
        runBtnRow.Children.Add(pickFileBtn);
        runBtnRow.Children.Add(pickFolderBtn);
        runBtnRow.Children.Add(stopBtn);

        var body = Make.Column(12,
            runBtnRow,
            sourceLabel,
            new Pair("来源格式", kindCombo),
            new Pair("放进哪里", placeCombo),
            folderBox,
            passphraseBox,
            bearTrashCheck,
            Make.Hairline(),
            summaryBox);
        body.Width = Menus.Wide(root, 480);

        dialog = Menus.Dialog(root, "导入别的笔记", Rows.Scroll(body));
        dialog.PrimaryButtonText = "开始导入";
        dialog.CloseButtonText = "取消";
        dialog.IsPrimaryButtonEnabled = false;

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (isRunning || currentPlan is not { DocList.Count: > 0 } plan) return;
            isRunning = true;
            cancelRequested = false;
            dialog.IsPrimaryButtonEnabled = false;
            stopBtn.Visibility = Visibility.Visible;
            try
            {
                var ledger = model.OpenImportLedger();
                var outcome = await model.Library.ExecuteImport(plan, selectedPlace, ledger, () => cancelRequested);
                await model.Refresh();
                model.RecordImportUndo(selectedPlace, outcome);
                Menus.Close(dialog);
            }
            catch (Exception ex)
            {
                summaryBox.Children.Add(Make.Words(ex.Message, Voice.Ui, 13, use: Use.Bad, lines: 3));
                dialog.IsPrimaryButtonEnabled = true;
            }
            finally
            {
                isRunning = false;
                stopBtn.Visibility = Visibility.Collapsed;
            }
        };

        await Menus.Show(dialog);
    }

    private static List<ArchiveEntry> CollectFolderEntries(string rootDir)
    {
        var list = new List<ArchiveEntry>();
        var totalBytes = 0L;
        foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(rootDir, file).Replace(Path.DirectorySeparatorChar, '/');
            if (rel.Split('/').Any(seg => seg.StartsWith('.') && !seg.Equals(".obsidian", StringComparison.OrdinalIgnoreCase)))
                continue;
            var info = new FileInfo(file);
            if (info.Length > ArchiveLimits.MaxSingleEntryBytes) continue;
            totalBytes += info.Length;
            if (totalBytes > ArchiveLimits.MaxTotalBytes || list.Count >= ArchiveLimits.MaxEntryCount) break;
            list.Add(new ArchiveEntry(rel, File.ReadAllBytes(file), info.LastWriteTimeUtc));
        }
        return list;
    }
}

/// <summary>网页剪藏：直接抓公开页面或开可见 WebView2“看见了再剪”，检查重复网址，落入“剪藏”文件夹。</summary>
internal static class WebClipDialog
{
    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, string? initialUrl = null)
    {
        var writable = model.Writable.ToList();
        if (writable.Count == 0)
        {
            model.Say("没有能写的来源，先添加一个文件夹");
            return;
        }

        var selectedPlace = writable[0].Id;
        ClipExtraction? extracted = null;
        DuplicateClipDecision duplicate = DuplicateClipDecision.None.It;

        var urlBox = new TextBox { Text = initialUrl ?? "", PlaceholderText = "https://..." };
        var fetchBtn = new Button { Content = "抓取" };
        var liveBtn = new Button { Content = "看见了再剪…" };

        var placeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var p in writable) placeCombo.Items.Add(p.Name);
        placeCombo.SelectedIndex = 0;

        var downloadImagesCheck = new CheckBox { Content = "下载文中图片到本地", IsChecked = true };
        var replaceExistingCheck = new CheckBox { Content = "覆盖上次剪过的原篇（未改过正文）", Visibility = Visibility.Collapsed, IsChecked = true };
        var statusWords = Make.Words("", Voice.Ui, 13, use: Use.Ink2, leading: 1.45, lines: 4);
        var titleBox = new TextBox { PlaceholderText = "标题", Visibility = Visibility.Collapsed };
        var previewBox = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 200,
            Visibility = Visibility.Collapsed,
        };

        ContentDialog dialog = null!;

        async Task ApplyExtractedAsync(ClipExtraction result)
        {
            extracted = result;
            if (result.IsBlocked)
            {
                statusWords.Text = result.BlockMessage ?? WebClipper.BrowserOpenMessage;
                statusWords.Foreground = Worn.Brush(Use.Need);
                titleBox.Visibility = previewBox.Visibility = replaceExistingCheck.Visibility = Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = false;
                return;
            }

            duplicate = await model.CheckDuplicateClip(selectedPlace, result.NormalizedUrl);
            switch (duplicate)
            {
                case DuplicateClipDecision.CanReplace(var path):
                    statusWords.Text = $"已剪过（{path}），可覆盖更新或另存一篇";
                    statusWords.Foreground = Worn.Brush(Use.Ink2);
                    replaceExistingCheck.Visibility = Visibility.Visible;
                    break;
                case DuplicateClipDecision.EditedLocallyMustSaveBeside(var path):
                    statusWords.Text = $"已剪过且本地改过（{path}），将另存新篇不覆盖你的改动";
                    statusWords.Foreground = Worn.Brush(Use.Need);
                    replaceExistingCheck.Visibility = Visibility.Collapsed;
                    break;
                default:
                    statusWords.Text = result.UsedFullPageFallback ? "已按整页兜底提取正文" : $"已提取正文（{result.Images.Count} 张图）";
                    statusWords.Foreground = Worn.Brush(Use.Ink2);
                    replaceExistingCheck.Visibility = Visibility.Collapsed;
                    break;
            }

            titleBox.Text = result.Title;
            titleBox.Visibility = Visibility.Visible;
            previewBox.Text = result.MarkdownBody;
            previewBox.Visibility = Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = result.MarkdownBody.Length > 0 || result.Title.Length > 0;
        }

        async Task RunDirectFetchAsync()
        {
            var raw = urlBox.Text.Trim();
            if (raw.Length == 0) return;
            if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                raw = "https://" + raw;
                urlBox.Text = raw;
            }
            fetchBtn.IsEnabled = false;
            statusWords.Text = "正在抓取网页…";
            statusWords.Foreground = Worn.Brush(Use.Ink2);
            try
            {
                var (st, hdrs, bytes) = await model.Library.FetchPublicWebData(raw);
                var ct = hdrs.FirstOrDefault(kv => kv.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value;
                var html = WebCharset.Decode(bytes, ct).Text;
                await ApplyExtractedAsync(WebClipper.Extract(raw, st, html));
            }
            catch (Exception ex)
            {
                statusWords.Text = ex.Message;
                statusWords.Foreground = Worn.Brush(Use.Bad);
            }
            finally
            {
                fetchBtn.IsEnabled = true;
            }
        }

        placeCombo.SelectionChanged += async (_, _) =>
        {
            if (placeCombo.SelectedIndex >= 0 && placeCombo.SelectedIndex < writable.Count)
            {
                selectedPlace = writable[placeCombo.SelectedIndex].Id;
                if (extracted is { IsBlocked: false } cur) await ApplyExtractedAsync(cur);
            }
        };
        fetchBtn.Click += (_, _) => _ = RunDirectFetchAsync();
        liveBtn.Click += async (_, _) =>
        {
            try
            {
                if (await Platform.CaptureLiveWebPage(window, urlBox.Text) is var (finalUrl, title, html))
                {
                    urlBox.Text = finalUrl;
                    var res = WebClipper.Extract(finalUrl, 200, html);
                    if (res.Title.Length == 0 && title.Length > 0) res = res with { Title = title };
                    await ApplyExtractedAsync(res);
                }
            }
            catch (Exception ex)
            {
                statusWords.Text = ex.Message;
                statusWords.Foreground = Worn.Brush(Use.Bad);
            }
        };

        var topLine = Make.Line("*,Auto,Auto", 8, urlBox, fetchBtn, liveBtn);
        var body = Make.Column(10,
            topLine,
            new Pair("放进哪里", placeCombo),
            downloadImagesCheck,
            replaceExistingCheck,
            statusWords,
            titleBox,
            previewBox);
        body.Width = Menus.Wide(root, 520);

        dialog = Menus.Dialog(root, "剪藏网页", Rows.Scroll(body));
        dialog.PrimaryButtonText = "收进剪藏";
        dialog.CloseButtonText = "取消";
        dialog.IsPrimaryButtonEnabled = false;

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (extracted is not { IsBlocked: false } cur) return;
            dialog.IsPrimaryButtonEnabled = false;
            var editedTitle = titleBox.Text.Trim();
            if (editedTitle.Length > 0 && editedTitle != cur.Title) cur = cur with { Title = editedTitle };
            var saved = await model.SaveExtractedClip(
                selectedPlace,
                cur,
                duplicate,
                replaceExisting: replaceExistingCheck.Visibility == Visibility.Visible && replaceExistingCheck.IsChecked == true,
                downloadImages: downloadImagesCheck.IsChecked == true);
            if (saved is not null)
            {
                window.Say($"已收进剪藏：{saved.Name}", isGood: true);
                Menus.Close(dialog);
            }
            else
            {
                dialog.IsPrimaryButtonEnabled = true;
            }
        };

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            dialog.Opened += (_, _) => _ = RunDirectFetchAsync();
        }

        await Menus.Show(dialog);
    }
}

/// <summary>订阅阅读侧栏面板（无订阅时不占侧栏第五格；也可从命令/菜单以对话框打开添加首个订阅或导入 OPML）。</summary>
internal sealed partial class FeedsPane : Grid, IPart
{
    private readonly MainWindow window;
    private readonly AppModel model;
    private readonly TextBox addUrlBox = new() { PlaceholderText = "输入订阅源或博客网址…" };
    private readonly ComboBox feedFilter = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel listColumn = new() { Spacing = 2 };
    private readonly Border readerHost = new();
    private string? selectedFeedUrl;
    private FeedItem? readingItem;
    private bool updatingFilter;

    public FeedsPane(MainWindow window, AppModel model)
    {
        (this.window, this.model) = (window, model);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var addBtn = Flat.Icon(Glyph.Add, "订阅", () => _ = AddFeedAsync(), 17);
        var refreshBtn = Flat.Icon(Glyph.Sync, "刷新订阅", () => _ = RefreshAsync(), 16);
        var moreBtn = Flat.Icon(Glyph.More, "OPML 与管理", () => { }, 16);
        moreBtn.Click += (_, _) => BuildManageMenu().ShowAt(moreBtn);

        var urlRow = Make.Line("*,Auto,Auto,Auto", 4, addUrlBox, addBtn, refreshBtn, moreBtn);
        var head = Make.Column(6, urlRow, feedFilter, Make.Hairline(Use.SideLine));
        head.Padding = new Thickness(10, 6, 10, 6);

        var mainSplit = new Grid();
        mainSplit.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainSplit.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(Rows.Scroll(listColumn), 0);
        Grid.SetRow(readerHost, 1);
        mainSplit.Children.Add(listColumn.Parent as FrameworkElement ?? Rows.Scroll(listColumn));
        mainSplit.Children.Clear();
        var listScroll = Rows.Scroll(listColumn);
        Grid.SetRow(listScroll, 0);
        mainSplit.Children.Add(listScroll);
        mainSplit.Children.Add(readerHost);

        Grid.SetRow(head, 0);
        Grid.SetRow(mainSplit, 1);
        Children.Add(head);
        Children.Add(mainSplit);

        feedFilter.SelectionChanged += (_, _) =>
        {
            if (updatingFilter) return;
            var subs = model.Feeds.AllSubscriptions;
            selectedFeedUrl = feedFilter.SelectedIndex <= 0 || feedFilter.SelectedIndex - 1 >= subs.Count
                ? null
                : subs[feedFilter.SelectedIndex - 1].FeedUrl;
            RebuildList();
        };

        model.FeedsChanged += RebuildAll;
        RebuildAll();
    }

    public void Leave() => model.FeedsChanged -= RebuildAll;

    public void Enter() => addUrlBox.Focus(FocusState.Programmatic);

    private async Task AddFeedAsync()
    {
        var raw = addUrlBox.Text.Trim();
        if (raw.Length == 0) return;
        if (await model.Attempt(() => model.AddFeedByUrl(raw)) is { } sub)
        {
            addUrlBox.Text = "";
            window.Say($"已订阅：{sub.Title}", isGood: true);
        }
    }

    private async Task RefreshAsync()
    {
        var added = await model.RefreshAllFeeds();
        window.Say(added > 0 ? $"收到了 {added} 篇新文章" : "订阅已是最新", isGood: true);
    }

    private MenuFlyout BuildManageMenu()
    {
        var items = new List<MenuFlyoutItemBase?>
        {
            Menus.Item("导入 OPML…", Glyph.PutDown, () => _ = ImportOpmlAsync()),
            model.HasFeedSubscriptions ? Menus.Item("导出 OPML…", Glyph.Share, () => _ = ExportOpmlAsync()) : null,
        };
        if (selectedFeedUrl is { } curUrl && model.Feeds.AllSubscriptions.FirstOrDefault(s => s.FeedUrl == curUrl) is { } sub)
        {
            items.Add(Menus.Split());
            items.Add(Menus.Item($"退订“{sub.Title}”", Glyph.Bin, () =>
            {
                model.Feeds.RemoveSubscription(curUrl);
                selectedFeedUrl = null;
                readingItem = null;
                model.NotifyFeedsChanged();
            }, Use.Bad));
        }
        return Menus.Of([.. items]);
    }

    private async Task ImportOpmlAsync()
    {
        if (await Platform.PickImportFile(window) is not { } file) return;
        var text = await File.ReadAllTextAsync(file, Encoding.UTF8);
        var added = model.ImportOpmlText(text);
        window.Say($"已导入 {added} 个订阅源", isGood: true);
        _ = model.RefreshAllFeeds();
    }

    private async Task ExportOpmlAsync()
    {
        if (await Platform.PickSave(window, "markio-feeds.opml", ".opml") is not { } file) return;
        var xml = FeedEngine.ExportOpml(model.Feeds.AllSubscriptions);
        await File.WriteAllTextAsync(file, xml, Encoding.UTF8);
        window.Say("已导出 OPML", "在资源管理器里显示", () => Platform.Reveal(file), isGood: true);
    }

    private void RebuildAll()
    {
        updatingFilter = true;
        var subs = model.Feeds.AllSubscriptions;
        feedFilter.Items.Clear();
        feedFilter.Items.Add($"全部订阅（{subs.Count}）");
        foreach (var s in subs) feedFilter.Items.Add(s.IsGone ? $"{s.Title}（已停更）" : s.Title);
        var idx = selectedFeedUrl is null ? 0 : subs.FindIndex(s => s.FeedUrl == selectedFeedUrl) + 1;
        feedFilter.SelectedIndex = idx >= 0 && idx < feedFilter.Items.Count ? idx : 0;
        updatingFilter = false;
        RebuildList();
    }

    private void RebuildList()
    {
        listColumn.Children.Clear();
        var items = model.Feeds.Items(selectedFeedUrl);
        if (items.Count == 0)
        {
            listColumn.Children.Add(Make.Words(
                model.HasFeedSubscriptions ? "暂无文章，点上方刷新获取" : "填入 RSS / Atom / JSON Feed 网址或导入 OPML",
                Voice.Ui, 13, use: Use.SideInk2, lines: 3).With(w => w.Margin = new Thickness(12, 18, 12, 18)));
            readerHost.Child = null;
            return;
        }

        foreach (var item in items.Take(120))
        {
            var title = Make.Words(item.Title, Voice.Ui, 13.5, item.IsRead ? 400 : 600, item.IsRead ? Use.SideInk2 : Use.SideInk, lines: 2);
            var dateStr = item.PublishedAt.ToLocalTime().ToString("MM-dd", CultureInfo.InvariantCulture);
            var line = Make.Line("*,Auto", 6, title, Make.Digits(dateStr, 11.5, Use.SideInk2));
            line.Padding = new Thickness(10, 7, 10, 7);
            var rowBtn = new Flat(line, item.Title, () =>
            {
                model.Feeds.MarkRead(item.FeedUrl, item.Id, true);
                readingItem = item;
                RebuildList();
                ShowReader(item);
            }) { HorizontalAlignment = HorizontalAlignment.Stretch };
            listColumn.Children.Add(rowBtn);
        }

        if (readingItem is not null) ShowReader(readingItem);
    }

    private void ShowReader(FeedItem item)
    {
        var keepBtn = new Button { Content = "留下", Padding = new Thickness(10, 3, 10, 3) };
        keepBtn.Click += async (_, _) =>
        {
            if (await model.KeepFeedItemAsNote(item) is { } card)
            {
                window.Say($"已留进剪藏：{card.Name}", isGood: true);
            }
        };
        var starBtn = Flat.Icon(Glyph.Star, item.IsStarred ? "取消星标" : "星标", () =>
        {
            model.Feeds.ToggleStar(item.FeedUrl, item.Id);
            ShowReader(item);
        }, 15, item.IsStarred ? Use.Accent : Use.SideInk2);
        var closeBtn = Flat.Icon(Glyph.Close, "收起阅读", () =>
        {
            readingItem = null;
            readerHost.Child = null;
        }, 15);

        var head = Make.Line("*,Auto,Auto,Auto", 6,
            Make.Words(item.Title, Voice.Heading, 13.5, 600, Use.Ink, lines: 2),
            starBtn, keepBtn, closeBtn);

        var bodyText = Make.Words(item.Markdown.Trim(), Voice.Text, 13, use: Use.Ink, leading: 1.6, lines: 80);
        var scroll = new ScrollViewer { MaxHeight = 220, Content = bodyText };

        readerHost.Child = new Border
        {
            Background = Worn.Brush(Use.Page),
            BorderBrush = Worn.Brush(Use.SideLine),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 8, 10, 10),
            Child = Make.Column(8, head, scroll),
        };
    }

    public static async Task ShowDialog(MainWindow window, XamlRoot root, AppModel model)
    {
        var pane = new FeedsPane(window, model)
        {
            Width = Menus.Wide(root, 520),
            Height = 480,
        };
        var dialog = Menus.Dialog(root, "订阅", pane);
        dialog.CloseButtonText = "好";
        try
        {
            await Menus.Show(dialog);
        }
        finally
        {
            pane.Leave();
        }
    }
}

/// <summary>设置页“剪藏扩展与协议”组：本机 127.0.0.1 回环端口、六位码配对确认、已配对扩展撤销及 HKCU markio:// 协议开关。</summary>
internal static class ClipLoopbackSettingsPart
{
    public static StackPanel Create(AppModel model)
    {
        var panel = Make.Column(8);
        var statusHost = new Border();

        void RebuildStatus()
        {
            var inner = Make.Column(6);
            if (model.ClipLoopback.IsRunning)
            {
                inner.Children.Add(Make.Words($"本机监听：127.0.0.1:{model.ClipLoopback.Port}（只写不读）", Voice.Ui, 12.5, use: Use.Ink2));
            }

            foreach (var pending in model.PendingClipPairs)
            {
                var approveBtn = new Button { Content = "准许配对", Padding = new Thickness(10, 3, 10, 3) };
                var denyBtn = new Button { Content = "拒绝", Padding = new Thickness(10, 3, 10, 3) };
                approveBtn.Click += (_, _) => model.ApproveClipPairing(pending.PairId);
                denyBtn.Click += (_, _) => model.DismissClipPairing(pending.PairId);
                inner.Children.Add(Make.Line("*,Auto,Auto", 8,
                    Make.Words($"{pending.ExtensionName} 请求配对，核对六位码：{pending.Code}", Voice.Ui, 13, 600, Use.Need, lines: 2),
                    approveBtn,
                    denyBtn));
            }

            foreach (var paired in model.ClipLoopback.PairedList)
            {
                var revokeBtn = new Button { Content = "撤销", Padding = new Thickness(10, 3, 10, 3) };
                revokeBtn.Click += (_, _) => model.RevokePairedClipExtension(paired.Id);
                inner.Children.Add(Make.Line("*,Auto", 8,
                    Make.Words($"已配对扩展：{paired.ExtensionName}", Voice.Ui, 13, use: Use.Ink2),
                    revokeBtn));
            }
            statusHost.Child = inner.Children.Count > 0 ? inner : null;
        }

        Action refreshToggle = () => { };
        var loopbackPick = SettingsDialog.Picks(
            "浏览器扩展本机端口",
            [(false, "关"), (true, "开")],
            () => model.ClipLoopback.IsRunning,
            isOn =>
            {
                model.SetClipLoopbackEnabled(isOn);
                refreshToggle();
                RebuildStatus();
            },
            out refreshToggle);

        Action refreshProto = () => { };
        var protocolPick = SettingsDialog.Picks(
            "markio:// 剪藏唤起",
            [(false, "关"), (true, "开")],
            () => model.Memory.UrlProtocolEnabled || Platform.IsUrlProtocolRegistered(),
            isOn =>
            {
                var ok = Platform.SetUrlProtocolRegistered(isOn);
                model.Memory.UrlProtocolEnabled = isOn && ok;
                refreshProto();
            },
            out refreshProto);

        Action refreshAssoc = () => { };
        var assocPick = SettingsDialog.Picks(
            "关联 .md 文件（打开方式）",
            [(false, "关"), (true, "开")],
            () => model.Memory.FileAssociationEnabled || Platform.IsMarkdownFileAssociationRegistered(),
            isOn =>
            {
                var ok = Platform.SetMarkdownFileAssociationRegistered(isOn);
                model.Memory.FileAssociationEnabled = isOn && ok;
                refreshAssoc();
            },
            out refreshAssoc);

        RebuildStatus();
        model.ClipLoopbackChanged += RebuildStatus;
        panel.Unloaded += (_, _) => model.ClipLoopbackChanged -= RebuildStatus;

        panel.Children.Add(loopbackPick);
        panel.Children.Add(statusHost);
        panel.Children.Add(protocolPick);
        panel.Children.Add(assocPick);
        return panel;
    }
}

/// <summary>发布预览：四平台（公众号四套浅色内联主题实时预览+服务端草稿箱、知乎语义 HTML、掘金/CSDN 干净 Markdown、小红书纯文字）及 PicGo/S3 图床。</summary>
internal static class PublishPreviewDialog
{
    private enum TargetPlatform { WeChat, Zhihu, Juejin, Xiaohongshu }

    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, Editor editor)
    {
        var rawText = AccountBlocks.Strip(editor.Draft.Text).Text;
        var docTitle = editor.Card.Name;
        var docFolder = editor.Card.Folder;
        var placeId = editor.Card.Place;

        var precheck = NotePublisher.PrecheckPublicNotice(rawText);
        var activePlatform = TargetPlatform.WeChat;
        var activeTheme = WeChatTheme.WarmMagazine;
        var uploadedImageUrls = new Dictionary<string, string>(StringComparer.Ordinal);
        var serverWeChatEnabled = !editor.Card.IsLoose && await model.Library.CheckServerWeChatEnabled(placeId);

        byte[]? LoadLocalImage(string target)
        {
            if (editor.Card.IsLoose || target.Contains("://", StringComparison.Ordinal)) return null;
            var rel = target.StartsWith('/')
                ? target.TrimStart('/')
                : (docFolder.Length == 0 ? target : $"{docFolder}/{target}");
            try
            {
                return model.Library.Read(Paths.Check(rel), placeId).GetAwaiter().GetResult();
            }
            catch
            {
                return null;
            }
        }

        var (htmlPreviewEl, setPreviewHtml) = Platform.CreateHtmlPreview(280);
        var textPreviewBox = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 280,
            Visibility = Visibility.Collapsed,
        };

        var metaLabel = Make.Words("", Voice.Ui, 12.5, use: Use.Ink2, lines: 2);
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var serverDraftBox = Make.Column(6);
        var authorBox = new TextBox { PlaceholderText = "作者（选填，最多 16 字）" };
        var digestBox = new TextBox { PlaceholderText = "摘要（选填，最多 120 字）" };
        var saveDraftBtn = new Button { Content = "存到服务端公众号草稿箱" };

        WeChatRenderedArticle RenderCurrentWeChat() =>
            NotePublisher.PrepareWeChat(rawText, docTitle, activeTheme, LoadLocalImage);

        void RebuildPreview()
        {
            themeRow.Visibility = activePlatform == TargetPlatform.WeChat ? Visibility.Visible : Visibility.Collapsed;
            serverDraftBox.Visibility = activePlatform == TargetPlatform.WeChat && serverWeChatEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;

            switch (activePlatform)
            {
                case TargetPlatform.WeChat:
                {
                    var article = RenderCurrentWeChat();
                    htmlPreviewEl.Visibility = Visibility.Visible;
                    textPreviewBox.Visibility = Visibility.Collapsed;
                    setPreviewHtml($"<!doctype html><html><meta charset=\"utf-8\"><body style=\"margin:16px;background:#ffffff;\">{article.Html}</body></html>");
                    var warn = article.MissingImages.Count > 0 ? $" · {article.MissingImages.Count} 张大图需手动上传或走图床" : "";
                    metaLabel.Text = $"带样式 {article.CharacterCount} 字符{warn}";
                    saveDraftBtn.IsEnabled = article.CharacterCount < 20_000;
                    break;
                }
                case TargetPlatform.Zhihu:
                {
                    var html = PublishTreeWriter.RenderZhihuHtml(rawText, t => uploadedImageUrls.GetValueOrDefault(t, t));
                    htmlPreviewEl.Visibility = Visibility.Collapsed;
                    textPreviewBox.Visibility = Visibility.Visible;
                    textPreviewBox.Text = html;
                    metaLabel.Text = $"知乎语义 HTML · {html.Length} 字符";
                    break;
                }
                case TargetPlatform.Juejin:
                {
                    var md = PublishTreeWriter.RenderStandardMarkdown(rawText, t => uploadedImageUrls.GetValueOrDefault(t, t));
                    htmlPreviewEl.Visibility = Visibility.Collapsed;
                    textPreviewBox.Visibility = Visibility.Visible;
                    textPreviewBox.Text = md;
                    metaLabel.Text = $"通用标准 Markdown · {md.Length} 字符";
                    break;
                }
                case TargetPlatform.Xiaohongshu:
                {
                    var xhs = PublishTreeWriter.RenderXiaohongshu(rawText, docTitle);
                    htmlPreviewEl.Visibility = Visibility.Collapsed;
                    textPreviewBox.Visibility = Visibility.Visible;
                    textPreviewBox.Text = xhs.Text;
                    metaLabel.Text = $"小红书纯文字 · {xhs.WordCount} 字";
                    break;
                }
            }
        }

        foreach (var theme in Enum.GetValues<WeChatTheme>())
        {
            var t = theme;
            var btn = new Button { Content = t.DisplayName(), Padding = new Thickness(10, 4, 10, 4) };
            btn.Click += (_, _) =>
            {
                activeTheme = t;
                RebuildPreview();
            };
            themeRow.Children.Add(btn);
        }

        var platformRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (plat, name) in new[]
        {
            (TargetPlatform.WeChat, "微信公众号"),
            (TargetPlatform.Zhihu, "知乎"),
            (TargetPlatform.Juejin, "掘金 / CSDN"),
            (TargetPlatform.Xiaohongshu, "小红书"),
        })
        {
            var p = plat;
            var btn = new Button { Content = name, Padding = new Thickness(10, 5, 10, 5) };
            btn.Click += (_, _) =>
            {
                activePlatform = p;
                RebuildPreview();
            };
            platformRow.Children.Add(btn);
        }

        saveDraftBtn.Click += async (_, _) =>
        {
            saveDraftBtn.IsEnabled = false;
            try
            {
                var article = RenderCurrentWeChat();
                var mediaId = await model.Library.SaveToServerWeChatDraft(
                    placeId,
                    article,
                    author: authorBox.Text.Trim(),
                    digest: digestBox.Text.Trim(),
                    sourceUrl: precheck.SourceUrl ?? "");
                window.Say($"已存入公众号草稿箱（{mediaId}）", isGood: true);
            }
            catch (Exception ex)
            {
                model.Say(ex.Message);
            }
            finally
            {
                saveDraftBtn.IsEnabled = true;
            }
        };
        serverDraftBox.Children.Add(Make.Line("*,*", 8, authorBox, digestBox));
        serverDraftBox.Children.Add(saveDraftBtn);

        // 图床折叠区（PicGo / PicList 与 S3 直传）
        var imageBedExpander = BuildImageBedSection(window, model, rawText, LoadLocalImage, uploadedImageUrls, RebuildPreview);

        var body = Make.Column(10,
            precheck.IsClippedSource && precheck.CopyrightReminder is { } notice
                ? Make.Words(notice, Voice.Ui, 13, 600, Use.Need, lines: 2)
                : null,
            platformRow,
            themeRow,
            metaLabel,
            new Border
            {
                BorderBrush = Worn.Brush(Use.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = Make.Column(0, htmlPreviewEl, textPreviewBox),
            },
            serverDraftBox,
            imageBedExpander);
        body.Width = Menus.Wide(root, 580);

        RebuildPreview();

        var dialog = Menus.Dialog(root, "发布预览", Rows.Scroll(body));
        dialog.Resources["ContentDialogMaxWidth"] = 680.0;
        dialog.PrimaryButtonText = "拷贝当前格式";
        dialog.CloseButtonText = "关闭";

        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            switch (activePlatform)
            {
                case TargetPlatform.WeChat:
                {
                    var art = RenderCurrentWeChat();
                    Copier.PutWeChatHtml(art.Html, art.PlainText);
                    window.Say("已拷好公众号排版，切去公众号后台粘贴即可", isGood: true);
                    break;
                }
                case TargetPlatform.Zhihu:
                {
                    var html = PublishTreeWriter.RenderZhihuHtml(rawText, t => uploadedImageUrls.GetValueOrDefault(t, t));
                    Copier.PutWeChatHtml(html, CopyFormatRenderer.Render(CopyFormat.PlainText, rawText));
                    window.Say("已拷好知乎格式", isGood: true);
                    break;
                }
                case TargetPlatform.Juejin:
                {
                    var md = PublishTreeWriter.RenderStandardMarkdown(rawText, t => uploadedImageUrls.GetValueOrDefault(t, t));
                    Copier.Put(md);
                    window.Say("已拷好标准 Markdown", isGood: true);
                    break;
                }
                case TargetPlatform.Xiaohongshu:
                {
                    var xhs = PublishTreeWriter.RenderXiaohongshu(rawText, docTitle);
                    Copier.Put(xhs.Text);
                    window.Say($"已拷好小红书文字（{xhs.WordCount} 字）", isGood: true);
                    break;
                }
            }
        };

        await Menus.Show(dialog);
    }

    private static StackPanel BuildImageBedSection(
        MainWindow window,
        AppModel model,
        string markdown,
        Func<string, byte[]?> loadLocalImage,
        Dictionary<string, string> uploadedMap,
        Action onUploaded)
    {
        var toggleBtn = new Button { Content = "图床上传（PicGo / S3）…", Padding = new Thickness(10, 4, 10, 4) };
        var detail = Make.Column(8);
        detail.Visibility = Visibility.Collapsed;
        toggleBtn.Click += (_, _) =>
            detail.Visibility = detail.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        var picGoPortBox = new TextBox { Text = "36677", PlaceholderText = "PicGo 端口" };
        var picGoKeyBox = new PasswordBox { PlaceholderText = "PicGo 密钥（选填）" };
        var uploadPicGoBtn = new Button { Content = "上传文中本地图到 PicGo" };

        var s3EndpointBox = new TextBox { PlaceholderText = "S3 Endpoint (https://...)" };
        var s3BucketBox = new TextBox { PlaceholderText = "Bucket" };
        var s3PublicBox = new TextBox { PlaceholderText = "公开访问域名 (https://img.example.com)" };
        var s3AkBox = new TextBox { PlaceholderText = "AccessKeyId" };
        var s3SkBox = new PasswordBox { PlaceholderText = "SecretAccessKey" };
        var uploadS3Btn = new Button { Content = "直传文中本地图到 S3 图床" };
        var statusLabel = Make.Words("", Voice.Ui, 12.5, use: Use.Ink2, lines: 2);

        List<string> LocalImageTargets() =>
        [
            .. Analysis.Analyze(markdown).Links
                .Where(l => l.Kind == LinkKind.Image && !l.IsExternal)
                .Select(l => l.Target)
                .Distinct(StringComparer.Ordinal),
        ];

        uploadPicGoBtn.Click += async (_, _) =>
        {
            var targets = LocalImageTargets();
            if (targets.Count == 0)
            {
                statusLabel.Text = "文中没有需要上传的本地图片";
                return;
            }
            var port = int.TryParse(picGoPortBox.Text.Trim(), out var p) ? p : 36677;
            var cfg = new ImageBedPicGoConfig("127.0.0.1", port, picGoKeyBox.Password.Trim());
            uploadPicGoBtn.IsEnabled = false;
            try
            {
                var count = 0;
                foreach (var t in targets)
                {
                    if (loadLocalImage(t) is not { Length: > 0 } bytes) continue;
                    uploadedMap[t] = await model.Library.UploadToPicGo(bytes, cfg);
                    count++;
                }
                statusLabel.Text = $"已通过 PicGo 上传 {count} 张图";
                window.Say(statusLabel.Text, isGood: true);
                onUploaded();
            }
            catch (Exception ex)
            {
                statusLabel.Text = ex.Message;
            }
            finally
            {
                uploadPicGoBtn.IsEnabled = true;
            }
        };

        uploadS3Btn.Click += async (_, _) =>
        {
            var targets = LocalImageTargets();
            if (targets.Count == 0)
            {
                statusLabel.Text = "文中没有需要上传的本地图片";
                return;
            }
            var cfg = new ImageBedS3Config(
                s3EndpointBox.Text.Trim(),
                s3BucketBox.Text.Trim(),
                s3AkBox.Text.Trim(),
                s3SkBox.Password.Trim(),
                s3PublicBox.Text.Trim());
            uploadS3Btn.IsEnabled = false;
            try
            {
                var count = 0;
                foreach (var t in targets)
                {
                    if (loadLocalImage(t) is not { Length: > 0 } bytes) continue;
                    var (pubUrl, diag) = await model.Library.UploadToS3ImageBed(bytes, cfg);
                    if (diag is not ImageBedVerifyDiagnostic.Ok)
                    {
                        statusLabel.Text = $"已上传但公网直链异常：{diag.GetType().Name}";
                        break;
                    }
                    uploadedMap[t] = pubUrl;
                    count++;
                }
                if (count > 0)
                {
                    statusLabel.Text = $"已上传并核实 {count} 张公网图床直链";
                    window.Say(statusLabel.Text, isGood: true);
                    onUploaded();
                }
            }
            catch (Exception ex)
            {
                statusLabel.Text = ex.Message;
            }
            finally
            {
                uploadS3Btn.IsEnabled = true;
            }
        };

        detail.Children.Add(Make.Line("120,*,Auto", 8, picGoPortBox, picGoKeyBox, uploadPicGoBtn));
        detail.Children.Add(Make.Line("*,*", 8, s3EndpointBox, s3BucketBox));
        detail.Children.Add(s3PublicBox);
        detail.Children.Add(Make.Line("*,*", 8, s3AkBox, s3SkBox));
        detail.Children.Add(uploadS3Btn);
        detail.Children.Add(statusLabel);

        return Make.Column(6, toggleBtn, detail);
    }
}

/// <summary>节点五直接导出器：单篇 Word (.docx)、单篇与整本文集 EPUB 3.3 电子书、带公开清单预检的静态网站。</summary>
internal static class Node5Exporters
{
    private static byte[]? TryReadDocImage(AppModel model, PlaceId place, string docFolder, bool isLoose, string target)
    {
        if (isLoose || target.Contains("://", StringComparison.Ordinal)) return null;
        var rel = target.StartsWith('/')
            ? target.TrimStart('/')
            : (docFolder.Length == 0 ? target : $"{docFolder}/{target}");
        try
        {
            return model.Library.Read(Paths.Check(rel), place).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public static async Task ExportDocx(MainWindow window, AppModel model, Editor editor)
    {
        if (await Platform.PickSave(window, Path.GetFileNameWithoutExtension(editor.Card.File) + ".docx", ".docx") is not { } file)
            return;
        var cleanMd = AccountBlocks.Strip(editor.Draft.Text).Text;
        var card = editor.Card;
        var (data, _) = await Task.Run(() => DocxExporter.Export(
            cleanMd,
            title: card.Name,
            loadImageData: t => TryReadDocImage(model, card.Place, card.Folder, card.IsLoose, t)));
        await File.WriteAllBytesAsync(file, data);
        window.Say($"导出好了：{Path.GetFileName(file)}", "在资源管理器里显示", () => Platform.Reveal(file), isGood: true);
    }

    public static async Task ExportSingleEpub(MainWindow window, AppModel model, Editor editor)
    {
        if (await Platform.PickSave(window, Path.GetFileNameWithoutExtension(editor.Card.File) + ".epub", ".epub") is not { } file)
            return;
        var cleanMd = AccountBlocks.Strip(editor.Draft.Text).Text;
        var card = editor.Card;
        var modifiedIso = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var bytes = await Task.Run(() => EpubExporter.Export(
            title: card.Name,
            chapters: [new EpubChapterInput(card.Name, cleanMd, card.Path)],
            identifierSeed: $"{card.Place}|{card.Path}",
            modifiedIso: modifiedIso,
            loadImageData: t => TryReadDocImage(model, card.Place, card.Folder, card.IsLoose, t)));
        await File.WriteAllBytesAsync(file, bytes);
        window.Say($"导出好了：{Path.GetFileName(file)}", "在资源管理器里显示", () => Platform.Reveal(file), isGood: true);
    }

    public static async Task ExportBookEpub(MainWindow window, AppModel model, Book book)
    {
        if (await Platform.PickSave(window, book.Name + ".epub", ".epub") is not { } file)
            return;
        var orderedChapters = model.ChaptersOfBook(book);
        var chapterInputs = new List<EpubChapterInput>();
        foreach (var ch in orderedChapters)
        {
            foreach (var card in ch.Docs)
            {
                if (await model.Attempt(() => model.Library.Open(card.Id, isQuiet: true)) is not { } opened) continue;
                var cleanMd = AccountBlocks.Strip(opened.Text).Text;
                chapterInputs.Add(new EpubChapterInput(card.Name, cleanMd, card.Path));
            }
        }
        var modifiedIso = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var bytes = await Task.Run(() => EpubExporter.Export(
            title: book.Name,
            chapters: chapterInputs,
            identifierSeed: $"book|{book.Id}",
            modifiedIso: modifiedIso,
            loadImageData: t => TryReadDocImage(model, book.Place, book.Folder, false, t)));
        await File.WriteAllBytesAsync(file, bytes);
        window.Say($"已导出整本电子书：{Path.GetFileName(file)}", "在资源管理器里显示", () => Platform.Reveal(file), isGood: true);
    }
}

/// <summary>文件夹转静态网站对话框：先跑公开预检清单（公开篇数、跳过草稿私密篇数、剪藏版权提醒、附件及重名），确认后输出。</summary>
internal static class StaticSiteExportDialog
{
    private sealed record ScopeOption(string Label, PlaceId Place, string FolderPrefix);

    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, PlaceId? initialPlace = null, Book? initialBook = null)
    {
        if (model.Places.Count == 0) return;
        var scopes = new List<ScopeOption>();
        foreach (var p in model.Places)
            scopes.Add(new ScopeOption($"整个来源：{p.Name}", p.Id, ""));
        foreach (var b in model.Books.Where(b => b.Folder.Length > 0))
            scopes.Add(new ScopeOption($"文集：{b.Name}", b.Place, b.Folder));

        var initialIdx = 0;
        if (initialBook is not null)
        {
            var hit = scopes.FindIndex(s => s.Place == initialBook.Place && s.FolderPrefix == initialBook.Folder);
            if (hit >= 0) initialIdx = hit;
        }
        else if (initialPlace is { } pid)
        {
            var hit = scopes.FindIndex(s => s.Place == pid && s.FolderPrefix.Length == 0);
            if (hit >= 0) initialIdx = hit;
        }

        var scopeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var s in scopes) scopeCombo.Items.Add(s.Label);
        scopeCombo.SelectedIndex = initialIdx;

        var titleBox = new TextBox { Text = initialBook?.Name ?? model.Places[0].Name, PlaceholderText = "网站标题" };
        var siteUrlBox = new TextBox { PlaceholderText = "站点公开网址（选填，填了生成 Atom 订阅与 sitemap）" };
        var authorBox = new TextBox { Text = "Markio", PlaceholderText = "作者" };
        var preflightColumn = Make.Column(6);

        Dictionary<string, string> loadedFiles = [];
        Dictionary<string, byte[]> loadedAssets = [];
        StaticSitePreflight? currentPreflight = null;
        ContentDialog dialog = null!;

        async Task RunPreflightAsync()
        {
            if (scopeCombo.SelectedIndex < 0 || scopeCombo.SelectedIndex >= scopes.Count) return;
            var scope = scopes[scopeCombo.SelectedIndex];
            preflightColumn.Children.Clear();
            preflightColumn.Children.Add(Make.Words("正在清点公开范围…", Voice.Ui, 13, use: Use.Ink2));
            if (dialog is not null) dialog.IsPrimaryButtonEnabled = false;

            var prefix = scope.FolderPrefix.Length == 0 ? "" : scope.FolderPrefix + "/";
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);

            foreach (var card in model.Docs.Where(d => d.Place == scope.Place && d.IsDoc))
            {
                if (prefix.Length > 0 && !card.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var rel = prefix.Length > 0 ? card.Path[prefix.Length..] : card.Path;
                if (await model.Attempt(() => model.Library.Open(card.Id, isQuiet: true)) is not { } opened) continue;
                var cleanMd = AccountBlocks.Strip(opened.Text).Text;
                files[rel] = cleanMd;

                var cardDir = StaticSiteExporter.ParentDir(rel);
                foreach (var link in Analysis.Analyze(cleanMd).Links.Where(l => !l.IsExternal))
                {
                    var cand = cardDir.Length == 0 ? link.Target : $"{cardDir}/{link.Target}";
                    var fullInPlace = prefix.Length > 0 ? $"{scope.FolderPrefix}/{cand}" : cand;
                    if (assets.ContainsKey(cand)) continue;
                    try
                    {
                        var bytes = await model.Library.Read(Paths.Check(fullInPlace), scope.Place);
                        if (bytes.Length > 0) assets[cand] = bytes;
                    }
                    catch
                    {
                    }
                }
            }

            loadedFiles = files;
            loadedAssets = assets;
            currentPreflight = await Task.Run(() => StaticSiteExporter.Preflight(files, assets));

            preflightColumn.Children.Clear();
            preflightColumn.Children.Add(Make.Words(
                $"将公开 {currentPreflight.ExportedPaths.Count} 篇笔记、{currentPreflight.ReferencedAttachments.Count} 个被引用附件（约 {Math.Max(1, currentPreflight.TotalBytes / 1024)} KB）",
                Voice.Ui, 13.5, 600, Use.Ink, lines: 2));
            if (currentPreflight.SkippedPrivateOrDraft.Count > 0)
            {
                preflightColumn.Children.Add(Make.Words(
                    $"已自动跳过私密 / 草稿 / 模板 {currentPreflight.SkippedPrivateOrDraft.Count} 篇",
                    Voice.Ui, 12.5, use: Use.Ink2));
            }
            if (currentPreflight.UnreferencedAttachments.Count > 0)
            {
                preflightColumn.Children.Add(Make.Words(
                    $"已排除未引用附件 {currentPreflight.UnreferencedAttachments.Count} 个",
                    Voice.Ui, 12.5, use: Use.Ink2));
            }
            if (currentPreflight.ClippedCopyrightPaths.Count > 0)
            {
                preflightColumn.Children.Add(Make.Words(
                    $"注意：其中含 {currentPreflight.ClippedCopyrightPaths.Count} 篇网页剪藏文章，公开前请确认作者授权",
                    Voice.Ui, 12.5, 500, Use.Need, lines: 2));
            }
            if (currentPreflight.CollisionRenames.Count > 0)
            {
                preflightColumn.Children.Add(Make.Words(
                    $"有 {currentPreflight.CollisionRenames.Count} 篇同名网页已自动编号避免互盖",
                    Voice.Ui, 12.5, use: Use.Ink2));
            }
            if (dialog is not null) dialog.IsPrimaryButtonEnabled = currentPreflight.ExportedPaths.Count > 0;
        }

        scopeCombo.SelectionChanged += (_, _) => _ = RunPreflightAsync();

        var body = Make.Column(10,
            new Pair("导出范围", scopeCombo),
            new Pair("网站标题", titleBox),
            siteUrlBox,
            authorBox,
            Make.Hairline(),
            preflightColumn);
        body.Width = Menus.Wide(root, 500);

        dialog = Menus.Dialog(root, "导出静态网站", Rows.Scroll(body));
        dialog.PrimaryButtonText = "选文件夹并导出…";
        dialog.CloseButtonText = "取消";
        dialog.IsPrimaryButtonEnabled = false;

        dialog.Opened += (_, _) => _ = RunPreflightAsync();
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (currentPreflight is not { ExportedPaths.Count: > 0 }) return;
            if (await Platform.PickFolder(window) is not { } dstDir) return;
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var siteTitle = titleBox.Text.Trim().Length > 0 ? titleBox.Text.Trim() : "Markio";
                var siteUrl = siteUrlBox.Text.Trim();
                var author = authorBox.Text.Trim().Length > 0 ? authorBox.Text.Trim() : "Markio";
                await Task.Run(() => StaticSiteExporter.ExportToDirectory(loadedFiles, siteTitle, dstDir, siteUrl, author, loadedAssets));
                window.Say($"静态网站已生成：{Path.GetFileName(dstDir)}", "打开文件夹", () => Platform.Reveal(Path.Combine(dstDir, "index.html")), isGood: true);
                Menus.Close(dialog);
            }
            catch (Exception ex)
            {
                preflightColumn.Children.Add(Make.Words(ex.Message, Voice.Ui, 13, use: Use.Bad, lines: 3));
                dialog.IsPrimaryButtonEnabled = true;
            }
        };

        await Menus.Show(dialog);
    }
}

/// <summary>笔记关系图（1–3 跳近邻与全库关系图、按文集八种非紫色调着色、孤立笔记开关、拖拽持久化与无障碍清单模式）。</summary>
internal static class NoteGraphDialog
{
    private static Tone ToneOfBook(GraphBookColor color) => color switch
    {
        GraphBookColor.Teal => new Tone(255, 0x1F, 0x7A, 0x7A),
        GraphBookColor.Amber => new Tone(255, 0xC7, 0x82, 0x1C),
        GraphBookColor.Moss => new Tone(255, 0x4C, 0x85, 0x3C),
        GraphBookColor.Coral => new Tone(255, 0xD4, 0x5B, 0x4B),
        GraphBookColor.Cobalt => new Tone(255, 0x2C, 0x6C, 0xB0),
        GraphBookColor.Ochre => new Tone(255, 0xA6, 0x7C, 0x2E),
        GraphBookColor.Slate => new Tone(255, 0x5C, 0x6B, 0x78),
        _ => new Tone(255, 0x9C, 0x57, 0x38),
    };

    public static async Task Show(XamlRoot root, AppModel model, DocId? centerDoc)
    {
        var (graph, pathToId, centerKey) = await model.BuildNoteGraphAsync(centerDoc);
        var isNeighborhood = centerKey is not null;
        var hops = 1;
        var showIsolated = false;
        var listMode = false;
        string? filterBook = null;
        string? filterTag = null;
        string? selectedPath = centerKey;

        var panX = 0.0;
        var panY = 0.0;
        string? draggingNodePath = null;
        var isPanning = false;
        Windows.Foundation.Point lastPtr = default;

        GraphSnapshot snapshot = new([], [], 0, []);
        List<GraphNode> laidNodes = [];

        var canvas = new Canvas
        {
            Background = Worn.Brush(Use.Sunk),
            Height = 400,
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 2000, 400) },
        };
        var listPanel = Make.Column(4);
        var listScroll = new ScrollViewer { Height = 400, Content = listPanel, Visibility = Visibility.Collapsed };
        var detailBar = Make.Line("*,Auto", 8);
        var isolatedCheck = new CheckBox { Content = "孤立笔记", Visibility = isNeighborhood ? Visibility.Collapsed : Visibility.Visible };

        ContentDialog dialog = null!;

        void RenderCanvas()
        {
            canvas.Children.Clear();
            var w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 540;
            var h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 400;
            canvas.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, w, h) };
            var cx = w / 2 + panX;
            var cy = h / 2 + panY;

            var byPath = laidNodes.ToDictionary(n => n.Path, StringComparer.Ordinal);
            var edgeBrush = Worn.Brush(Worn.Look[Use.Ink3].Faded(0.35));

            foreach (var edge in snapshot.Edges)
            {
                if (!byPath.TryGetValue(edge.Source, out var u) || !byPath.TryGetValue(edge.Target, out var v)) continue;
                canvas.Children.Add(new Line
                {
                    X1 = cx + u.X,
                    Y1 = cy + u.Y,
                    X2 = cx + v.X,
                    Y2 = cy + v.Y,
                    Stroke = edgeBrush,
                    StrokeThickness = 1.2,
                    IsHitTestVisible = false,
                });
            }

            foreach (var node in laidNodes)
            {
                var r = Math.Clamp(6.0 + Math.Sqrt(node.Degree) * 2.2, 6.0, 16.0);
                var isSelected = node.Path == selectedPath;
                var dot = new Ellipse
                {
                    Width = r * 2,
                    Height = r * 2,
                    Fill = Worn.Brush(ToneOfBook(node.Color)),
                    Stroke = isSelected ? Worn.Brush(Use.Heading) : Worn.Brush(Use.Page),
                    StrokeThickness = isSelected ? 2.5 : 1.2,
                };
                Canvas.SetLeft(dot, cx + node.X - r);
                Canvas.SetTop(dot, cy + node.Y - r);
                var nodePath = node.Path;
                dot.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    selectedPath = nodePath;
                    draggingNodePath = nodePath;
                    lastPtr = e.GetCurrentPoint(canvas).Position;
                    canvas.CapturePointer(e.Pointer);
                    UpdateDetailBar();
                    RenderCanvas();
                };
                dot.DoubleTapped += (_, e) =>
                {
                    e.Handled = true;
                    if (pathToId.TryGetValue(nodePath, out var id))
                    {
                        Menus.Close(dialog);
                        model.Show(id);
                    }
                };
                canvas.Children.Add(dot);

                if (laidNodes.Count <= 80 || isSelected || node.Degree >= 3)
                {
                    var lbl = Make.Words(node.Title, Voice.Ui, 11.5, isSelected ? 600 : 400, Use.Ink);
                    lbl.IsHitTestVisible = false;
                    Canvas.SetLeft(lbl, cx + node.X + r + 4);
                    Canvas.SetTop(lbl, cy + node.Y - 8);
                    canvas.Children.Add(lbl);
                }
            }
        }

        void RenderAccessibleList()
        {
            listPanel.Children.Clear();
            if (snapshot.AccessibleRows.Count == 0)
            {
                listPanel.Children.Add(Make.Words("当前筛选下没有相连的笔记", Voice.Ui, 13, use: Use.Ink2));
                return;
            }
            foreach (var row in snapshot.AccessibleRows)
            {
                var linksSummary = $"连出 {row.OutgoingTitles.Count} · 连入 {row.IncomingTitles.Count}";
                var line = Make.Line("*,Auto", 8,
                    Make.Words($"{row.Title}（{row.Book}）", Voice.Ui, 13.5, 500, Use.Ink),
                    Make.Digits(linksSummary, 12, Use.Ink2));
                line.Padding = new Thickness(10, 7, 10, 7);
                var rowPath = row.Path;
                listPanel.Children.Add(new Flat(line, $"{row.Title}，{linksSummary}", () =>
                {
                    if (pathToId.TryGetValue(rowPath, out var id))
                    {
                        Menus.Close(dialog);
                        model.Show(id);
                    }
                }) { HorizontalAlignment = HorizontalAlignment.Stretch });
            }
        }

        void UpdateDetailBar()
        {
            detailBar.Children.Clear();
            if (selectedPath is not null && laidNodes.FirstOrDefault(n => n.Path == selectedPath) is { } sel)
            {
                var info = Make.Words($"{sel.Title} · {sel.Book} · {sel.Degree} 条连接", Voice.Ui, 13, 500, Use.Ink);
                var openBtn = new Button { Content = "打开这篇", Padding = new Thickness(10, 4, 10, 4) };
                openBtn.Click += (_, _) =>
                {
                    if (pathToId.TryGetValue(sel.Path, out var id))
                    {
                        Menus.Close(dialog);
                        model.Show(id);
                    }
                };
                Grid.SetColumn(info, 0);
                Grid.SetColumn(openBtn, 1);
                detailBar.Children.Add(info);
                detailBar.Children.Add(openBtn);
            }
        }

        void Recompute()
        {
            snapshot = isNeighborhood && centerKey is not null
                ? graph.Neighborhood(centerKey, hops, filterBook, filterTag)
                : graph.FullGraph(filterBook, filterTag, showIsolated);
            isolatedCheck.Content = $"孤立笔记（{snapshot.IsolatedCount}）";
            isolatedCheck.Visibility = isNeighborhood ? Visibility.Collapsed : Visibility.Visible;
            laidNodes = graph.ComputeLayout(snapshot, reduceMotion: Motion.IsReduced);
            UpdateDetailBar();
            if (listMode) RenderAccessibleList();
            else RenderCanvas();
        }

        canvas.SizeChanged += (_, _) => { if (!listMode) RenderCanvas(); };
        canvas.PointerPressed += (_, e) =>
        {
            isPanning = true;
            draggingNodePath = null;
            lastPtr = e.GetCurrentPoint(canvas).Position;
            canvas.CapturePointer(e.Pointer);
        };
        canvas.PointerMoved += (_, e) =>
        {
            if (draggingNodePath is null && !isPanning) return;
            var cur = e.GetCurrentPoint(canvas).Position;
            var dx = cur.X - lastPtr.X;
            var dy = cur.Y - lastPtr.Y;
            lastPtr = cur;
            if (draggingNodePath is { } np && laidNodes.FirstOrDefault(n => n.Path == np) is { } curNode)
            {
                laidNodes = graph.DragNode(np, curNode.X + dx, curNode.Y + dy, snapshot with { Nodes = laidNodes });
                RenderCanvas();
            }
            else if (isPanning)
            {
                panX += dx;
                panY += dy;
                RenderCanvas();
            }
        };
        canvas.PointerReleased += (_, e) =>
        {
            draggingNodePath = null;
            isPanning = false;
            canvas.ReleasePointerCapture(e.Pointer);
        };

        var scopeCombo = new ComboBox();
        if (centerKey is not null)
        {
            scopeCombo.Items.Add("附近 1 跳");
            scopeCombo.Items.Add("附近 2 跳");
            scopeCombo.Items.Add("附近 3 跳");
        }
        scopeCombo.Items.Add("全库关系图");
        scopeCombo.SelectedIndex = 0;
        scopeCombo.SelectionChanged += (_, _) =>
        {
            if (centerKey is not null && scopeCombo.SelectedIndex < 3)
            {
                isNeighborhood = true;
                hops = scopeCombo.SelectedIndex + 1;
            }
            else
            {
                isNeighborhood = false;
            }
            (panX, panY) = (0, 0);
            Recompute();
        };

        var allBooks = model.Books.Select(b => b.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var bookCombo = new ComboBox { PlaceholderText = "全部文集" };
        bookCombo.Items.Add("全部文集");
        foreach (var b in allBooks) bookCombo.Items.Add(b);
        bookCombo.SelectedIndex = 0;
        bookCombo.SelectionChanged += (_, _) =>
        {
            filterBook = bookCombo.SelectedIndex <= 0 ? null : allBooks[bookCombo.SelectedIndex - 1];
            Recompute();
        };

        var allTags = model.Tags.Select(t => t.Name).Take(40).ToList();
        var tagCombo = new ComboBox { PlaceholderText = "全部标签" };
        tagCombo.Items.Add("全部标签");
        foreach (var t in allTags) tagCombo.Items.Add("#" + t);
        tagCombo.SelectedIndex = 0;
        tagCombo.SelectionChanged += (_, _) =>
        {
            filterTag = tagCombo.SelectedIndex <= 0 ? null : allTags[tagCombo.SelectedIndex - 1];
            Recompute();
        };

        isolatedCheck.Click += (_, _) =>
        {
            showIsolated = isolatedCheck.IsChecked == true;
            Recompute();
        };

        var modeBtn = new Button { Content = "清单视图" };
        modeBtn.Click += (_, _) =>
        {
            listMode = !listMode;
            modeBtn.Content = listMode ? "图谱视图" : "清单视图";
            canvas.Visibility = listMode ? Visibility.Collapsed : Visibility.Visible;
            listScroll.Visibility = listMode ? Visibility.Visible : Visibility.Collapsed;
            if (listMode) RenderAccessibleList();
            else RenderCanvas();
        };

        var controls = Make.Row(8, scopeCombo, bookCombo, tagCombo, isolatedCheck, modeBtn);
        var body = Make.Column(10, controls, canvas, listScroll, detailBar);
        body.Width = Menus.Wide(root, 600);

        dialog = Menus.Dialog(root, isNeighborhood ? "这一篇附近的关系图" : "全库关系图", body);
        dialog.Resources["ContentDialogMaxWidth"] = 700.0;
        dialog.CloseButtonText = "好";
        dialog.Opened += (_, _) => Recompute();

        await Menus.Show(dialog);
    }
}
