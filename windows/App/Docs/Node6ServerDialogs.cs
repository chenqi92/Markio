using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>节点六：自建服务端 `/api/v1/*` 单篇公开、整本文集公开与访客问答 / 未写到空白对话框。</summary>
internal static class ServerNotePublishDialog
{
    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, DocId docId)
    {
        if (model.Known(docId) is not { } card || card.IsLoose) return;

        ServerNoteDetail? detail = null;
        var hasEditedFew = false;
        var desiredFew = false;
        var isWorking = false;

        var stateWords = Make.Words("正在查询服务端状态…", Voice.Ui, 13.5, use: Use.Ink2, lines: 2);
        var audienceWords = Make.Words("", Voice.Ui, 13.5, 500, Use.Ink, lines: 2);
        var fewCheck = new CheckBox { Content = "只给请来的人看", Visibility = Visibility.Collapsed };
        var urlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        var copyUrlBtn = new Button { Content = "复制公开网址" };
        var openUrlBtn = new Button { Content = "打开网页" };
        var withdrawBtn = new Button { Content = "收回公开", Visibility = Visibility.Collapsed };
        var noticeWords = Make.Words("", Voice.Ui, 12.5, use: Use.Ink2, lines: 3);
        urlRow.Children.Add(copyUrlBtn);
        urlRow.Children.Add(openUrlBtn);

        ContentDialog dialog = null!;

        void Render()
        {
            if (detail is not { } cur)
            {
                if (dialog is not null) dialog.IsPrimaryButtonEnabled = false;
                return;
            }
            var effectiveFew = hasEditedFew ? desiredFew : cur.Few;
            var statusDesc = cur.State switch
            {
                "same" => cur.IsPublic ? "已公开（与库里一致）" : "未公开",
                "changed" => "公开后又改过，点更新即可生效",
                "fresh" => "尚未公开",
                "held" => "已设为不公开",
                "draft" => "草稿（开头写着 draft: true，服务端不公开）",
                _ => cur.State,
            };
            stateWords.Text = $"状态：{statusDesc}";
            audienceWords.Text = effectiveFew ? "谁能打开：只给请来的人和站主看" : "谁能打开：所有人都能打开";
            fewCheck.Visibility = !cur.IsPublic && cur.State != "held" ? Visibility.Visible : Visibility.Collapsed;
            fewCheck.IsChecked = effectiveFew;
            urlRow.Visibility = !string.IsNullOrEmpty(cur.Url) ? Visibility.Visible : Visibility.Collapsed;
            withdrawBtn.Visibility = cur.IsPublic ? Visibility.Visible : Visibility.Collapsed;
            withdrawBtn.IsEnabled = !isWorking;
            if (dialog is not null)
            {
                dialog.PrimaryButtonText = cur.IsPublic ? "同步并更新" : "同步并公开";
                dialog.IsPrimaryButtonEnabled = !isWorking && cur.State != "draft";
            }
        }

        async Task ReloadAsync(bool syncFirst)
        {
            if (syncFirst)
            {
                await model.SaveAll(TimeSpan.FromSeconds(5));
                await model.Library.Flush(TimeSpan.FromSeconds(15));
            }
            try
            {
                detail = await model.Library.ServerGetNote(card.Place, card.Path);
                if (!hasEditedFew) desiredFew = detail.Few;
                Render();
            }
            catch (ServerApiError err) when (err.Status == 404 && !syncFirst)
            {
                await ReloadAsync(syncFirst: true);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
        }

        fewCheck.Click += (_, _) =>
        {
            desiredFew = fewCheck.IsChecked == true;
            hasEditedFew = true;
            Render();
        };
        copyUrlBtn.Click += (_, _) =>
        {
            if (detail?.Url is { Length: > 0 } u)
            {
                Copier.Put(u);
                window.Say("已复制公开网址", isGood: true);
            }
        };
        openUrlBtn.Click += (_, _) =>
        {
            if (detail?.Url is { Length: > 0 } u && Uri.TryCreate(u, UriKind.Absolute, out var uri))
            {
                _ = Windows.System.Launcher.LaunchUriAsync(uri);
            }
        };
        withdrawBtn.Click += async (_, _) =>
        {
            if (detail is not { } cur || isWorking) return;
            isWorking = true;
            Render();
            try
            {
                detail = await model.Library.ServerDeleteNote(card.Place, card.Path, cur.Etag);
                noticeWords.Text = "已从网站收回";
            }
            catch (ServerApiError err) when (err.IsChanged)
            {
                noticeWords.Text = err.Message;
                await ReloadAsync(syncFirst: false);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
            finally
            {
                isWorking = false;
                Render();
            }
        };

        var body = Make.Column(10,
            Make.Words(card.Name, Voice.Heading, 16, 600, Use.Heading, lines: 2),
            stateWords,
            audienceWords,
            fewCheck,
            urlRow,
            withdrawBtn,
            noticeWords);
        body.Width = Menus.Wide(root, 440);

        dialog = Menus.Dialog(root, "公开到网站", body);
        dialog.PrimaryButtonText = "同步并公开";
        dialog.CloseButtonText = "关闭";
        dialog.IsPrimaryButtonEnabled = false;

        using var pollCts = new CancellationTokenSource();
        dialog.Opened += (_, _) =>
        {
            _ = ReloadAsync(syncFirst: false);
            _ = PollEveryMinuteAsync(pollCts.Token, () => ReloadAsync(syncFirst: false));
        };
        dialog.Closed += (_, _) => pollCts.Cancel();

        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (detail is not { } cur || isWorking) return;
            isWorking = true;
            noticeWords.Text = "正在把最新改动同步到服务端…";
            Render();
            try
            {
                await model.SaveAll(TimeSpan.FromSeconds(5));
                await model.Library.Flush(TimeSpan.FromSeconds(15));
                bool? fewArg = hasEditedFew ? desiredFew : null;
                detail = await model.Library.ServerPutNote(card.Place, card.Path, fewArg, cur.Etag);
                hasEditedFew = false;
                desiredFew = detail.Few;
                noticeWords.Text = "已公开到网站";
                _ = model.ProbeServerSitesAsync(card.Place);
            }
            catch (ServerApiError err) when (err.IsChanged || err.Code == "few_differs")
            {
                hasEditedFew = false;
                noticeWords.Text = err.Message;
                await ReloadAsync(syncFirst: false);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
            finally
            {
                isWorking = false;
                Render();
            }
        };

        await Menus.Show(dialog);
    }

    internal static async Task PollEveryMinuteAsync(CancellationToken token, Func<Task> tick)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
            while (await timer.WaitForNextTickAsync(token))
            {
                await tick();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

internal static class ServerBookPublishDialog
{
    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, PlaceId place, string? initialFolder = null)
    {
        IReadOnlyList<ServerBookSummary> books = [];
        var selectedFolder = initialFolder ?? "";
        ServerBookDetail? detail = null;
        var chosenPaths = new HashSet<string>(StringComparer.Ordinal);
        var isWorking = false;
        var updatingCombo = false;

        var bookCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var autoCheck = new CheckBox { Content = "改过的和新写的自动公开" };
        var fewCheck = new CheckBox { Content = "只给请来的人看" };
        var urlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        var copyUrlBtn = new Button { Content = "复制文集网址" };
        var openUrlBtn = new Button { Content = "打开网页" };
        urlRow.Children.Add(copyUrlBtn);
        urlRow.Children.Add(openUrlBtn);

        var warningsBox = Make.Column(4);
        var notesColumn = Make.Column(4);
        var selectAllBtn = new Button { Content = "全选可公开篇目", Padding = new Thickness(10, 3, 10, 3) };
        var withdrawBtn = new Button { Content = "取消公开整本", Visibility = Visibility.Collapsed };
        var noticeWords = Make.Words("", Voice.Ui, 12.5, use: Use.Ink2, lines: 3);

        ContentDialog dialog = null!;

        void RenderDetail(bool resetChecks)
        {
            warningsBox.Children.Clear();
            notesColumn.Children.Clear();
            if (detail is not { } cur)
            {
                if (dialog is not null) dialog.IsPrimaryButtonEnabled = false;
                return;
            }
            if (resetChecks)
            {
                autoCheck.IsChecked = cur.Summary.Auto;
                fewCheck.IsChecked = cur.Summary.Few;
                chosenPaths = cur.Summary.IsPublic
                    ? cur.Notes.Where(n => n.IsPublic || (n.State == "fresh" && cur.Summary.Auto)).Select(n => n.Path).ToHashSet(StringComparer.Ordinal)
                    : cur.Notes.Where(n => n.CanSelectForPublish).Select(n => n.Path).ToHashSet(StringComparer.Ordinal);
            }

            urlRow.Visibility = !string.IsNullOrEmpty(cur.Summary.Url) ? Visibility.Visible : Visibility.Collapsed;
            withdrawBtn.Visibility = cur.Summary.IsPublic ? Visibility.Visible : Visibility.Collapsed;
            withdrawBtn.IsEnabled = !isWorking;

            if (cur.Pictures > 0 || cur.Files.Count > 0)
            {
                warningsBox.Children.Add(Make.Words($"跟随公开 {cur.Pictures} 张图片、{cur.Files.Count} 个附件", Voice.Ui, 12.5, use: Use.Ink2));
            }
            foreach (var lost in cur.Lost)
            {
                warningsBox.Children.Add(Make.Words($"《{lost.Title}》里有 {lost.Count} 处链接指向未公开文章", Voice.Ui, 12.5, use: Use.Need, lines: 2));
            }

            foreach (var item in cur.Notes)
            {
                var cb = new CheckBox
                {
                    Content = string.IsNullOrEmpty(item.Group) ? item.Title : $"{item.Title}（{item.Group}）",
                    IsChecked = chosenPaths.Contains(item.Path),
                    IsEnabled = item.CanSelectForPublish,
                };
                var itemPath = item.Path;
                cb.Click += (_, _) =>
                {
                    if (cb.IsChecked == true) chosenPaths.Add(itemPath);
                    else chosenPaths.Remove(itemPath);
                    if (dialog is not null) dialog.IsPrimaryButtonEnabled = !isWorking && (cur.Summary.IsPublic || chosenPaths.Count > 0);
                };
                notesColumn.Children.Add(Make.Line("*,Auto", 8, cb, Make.Words(item.StateLabel, Voice.Ui, 12, use: Use.Ink3)));
            }

            if (dialog is not null)
            {
                dialog.PrimaryButtonText = cur.Summary.IsPublic ? "保存并更新" : "公开所选篇目";
                dialog.IsPrimaryButtonEnabled = !isWorking && (cur.Summary.IsPublic || chosenPaths.Count > 0);
            }
        }

        async Task LoadFolderAsync(string folder, bool resetChecks)
        {
            try
            {
                detail = await model.Library.ServerGetBook(place, folder);
                selectedFolder = detail.Summary.Folder;
                RenderDetail(resetChecks);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
        }

        async Task RefreshBooksListAsync(bool initial)
        {
            try
            {
                if (initial)
                {
                    await model.SaveAll(TimeSpan.FromSeconds(5));
                    await model.Library.Flush(TimeSpan.FromSeconds(10));
                }
                books = await model.Library.ServerListBooks(place);
                updatingCombo = true;
                bookCombo.Items.Clear();
                foreach (var b in books)
                {
                    var badge = b.IsPublic ? (b.Changes > 0 ? $"（已公开 · {b.Changes} 处待更新）" : "（已公开）") : "";
                    bookCombo.Items.Add($"{b.Name}{badge}");
                }
                if (initial)
                {
                    if (initialFolder is not null)
                    {
                        await LoadFolderAsync(initialFolder, resetChecks: true);
                    }
                    else if (books.Count > 0)
                    {
                        await LoadFolderAsync(books[0].Folder, resetChecks: true);
                    }
                }
                else if (detail is not null)
                {
                    await LoadFolderAsync(selectedFolder, resetChecks: false);
                }
                var selIdx = books.ToList().FindIndex(b => b.Folder == selectedFolder);
                if (selIdx >= 0) bookCombo.SelectedIndex = selIdx;
                updatingCombo = false;
            }
            catch (Exception ex)
            {
                updatingCombo = false;
                noticeWords.Text = ex.Message;
            }
        }

        bookCombo.SelectionChanged += (_, _) =>
        {
            if (updatingCombo || bookCombo.SelectedIndex < 0 || bookCombo.SelectedIndex >= books.Count) return;
            _ = LoadFolderAsync(books[bookCombo.SelectedIndex].Folder, resetChecks: true);
        };
        selectAllBtn.Click += (_, _) =>
        {
            if (detail is not { } cur) return;
            chosenPaths = cur.Notes.Where(n => n.CanSelectForPublish).Select(n => n.Path).ToHashSet(StringComparer.Ordinal);
            RenderDetail(resetChecks: false);
        };
        copyUrlBtn.Click += (_, _) =>
        {
            if (detail?.Summary.Url is { Length: > 0 } u)
            {
                Copier.Put(u);
                window.Say("已复制文集网址", isGood: true);
            }
        };
        openUrlBtn.Click += (_, _) =>
        {
            if (detail?.Summary.Url is { Length: > 0 } u && Uri.TryCreate(u, UriKind.Absolute, out var uri))
            {
                _ = Windows.System.Launcher.LaunchUriAsync(uri);
            }
        };
        withdrawBtn.Click += async (_, _) =>
        {
            if (detail is not { } cur || isWorking) return;
            isWorking = true;
            RenderDetail(resetChecks: false);
            try
            {
                await model.Library.ServerDeleteBook(place, selectedFolder, cur.Etag);
                noticeWords.Text = "已取消公开";
                await RefreshBooksListAsync(initial: false);
                await LoadFolderAsync(selectedFolder, resetChecks: true);
            }
            catch (ServerApiError err) when (err.IsChanged)
            {
                noticeWords.Text = err.Message;
                await LoadFolderAsync(selectedFolder, resetChecks: true);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
            finally
            {
                isWorking = false;
                RenderDetail(resetChecks: false);
            }
        };

        var notesScroll = new ScrollViewer { MaxHeight = 220, Content = notesColumn };
        var body = Make.Column(10,
            new Pair("文集", bookCombo),
            autoCheck,
            fewCheck,
            urlRow,
            warningsBox,
            Make.Hairline(),
            Make.Row(8, selectAllBtn, withdrawBtn),
            notesScroll,
            noticeWords);
        body.Width = Menus.Wide(root, 520);

        dialog = Menus.Dialog(root, "网站文集公开", Rows.Scroll(body));
        dialog.PrimaryButtonText = "公开所选篇目";
        dialog.CloseButtonText = "关闭";
        dialog.IsPrimaryButtonEnabled = false;

        using var pollCts = new CancellationTokenSource();
        dialog.Opened += (_, _) =>
        {
            _ = RefreshBooksListAsync(initial: true);
            _ = ServerNotePublishDialog.PollEveryMinuteAsync(pollCts.Token, () => RefreshBooksListAsync(initial: false));
        };
        dialog.Closed += (_, _) => pollCts.Cancel();

        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (detail is not { } cur || isWorking) return;
            isWorking = true;
            RenderDetail(resetChecks: false);
            try
            {
                var docs = cur.Notes.Where(n => chosenPaths.Contains(n.Path) && n.CanSelectForPublish).Select(n => n.Path).ToList();
                detail = await model.Library.ServerPutBook(
                    place,
                    selectedFolder,
                    docs: docs,
                    auto: autoCheck.IsChecked == true,
                    few: fewCheck.IsChecked == true,
                    ifMatch: cur.Etag);
                RenderDetail(resetChecks: true);
                noticeWords.Text = "已更新公开文集";
                await RefreshBooksListAsync(initial: false);
            }
            catch (ServerApiError err) when (err.IsChanged)
            {
                noticeWords.Text = err.Message;
                await LoadFolderAsync(selectedFolder, resetChecks: true);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
            finally
            {
                isWorking = false;
                RenderDetail(resetChecks: false);
            }
        };

        await Menus.Show(dialog);
    }
}

internal static class ServerQuestionsDialog
{
    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, PlaceId initialPlace)
    {
        var serverPlaces = model.Places.Where(p => model.ServerSiteOf(p.Id) is not null).ToList();
        if (serverPlaces.Count == 0) return;

        var activePlace = serverPlaces.Any(p => p.Id == initialPlace) ? initialPlace : serverPlaces[0].Id;
        var activeTab = "waiting";
        IReadOnlyList<ServerQuestionItem> questions = [];
        IReadOnlyList<ServerGapItem> gaps = [];
        ServerQuestionThread? thread = null;
        IReadOnlyList<ServerQuestionRef> refs = [];
        var isSending = false;

        var placeCombo = new ComboBox { Visibility = serverPlaces.Count > 1 ? Visibility.Visible : Visibility.Collapsed };
        foreach (var p in serverPlaces) placeCombo.Items.Add(p.Name);
        placeCombo.SelectedIndex = Math.Max(0, serverPlaces.FindIndex(p => p.Id == activePlace));

        var waitingTabBtn = new Button { Content = "等着回" };
        var allTabBtn = new Button { Content = "全部提问" };
        var gapsTabBtn = new Button { Content = "没写到的" };

        var leftList = Make.Column(2);
        var rightDetail = Make.Column(8);
        var replyBox = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = "用 Markdown 回复访客…", Height = 84 };
        var noticeWords = Make.Words("", Voice.Ui, 12.5, use: Use.Ink2, lines: 2);

        ContentDialog dialog = null!;

        async Task LoadThreadAsync(string questionId)
        {
            try
            {
                thread = await model.Library.ServerGetQuestion(activePlace, questionId);
                try { refs = await model.Library.ServerGetQuestionRefs(activePlace, questionId); }
                catch { refs = []; }
                RenderRightPane();
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
        }

        async Task ReloadListAsync()
        {
            noticeWords.Text = "";
            try
            {
                if (activeTab == "gaps")
                {
                    gaps = await model.Library.ServerListGaps(activePlace);
                    RenderGaps();
                }
                else
                {
                    var filter = activeTab == "waiting" ? "waiting" : null;
                    var page = await model.Library.ServerListQuestions(activePlace, filter);
                    questions = page.Questions;
                    RenderQuestionsList();
                    if (thread is { } cur && questions.Any(q => q.Id == cur.Id))
                    {
                        await LoadThreadAsync(cur.Id);
                    }
                    else if (questions.Count > 0)
                    {
                        await LoadThreadAsync(questions[0].Id);
                    }
                    else
                    {
                        thread = null;
                        refs = [];
                        RenderRightPane();
                    }
                }
                _ = model.ProbeServerSitesAsync(activePlace);
            }
            catch (Exception ex)
            {
                noticeWords.Text = ex.Message;
            }
        }

        void RenderGaps()
        {
            leftList.Children.Clear();
            rightDetail.Children.Clear();
            if (gaps.Count == 0)
            {
                leftList.Children.Add(Make.Words("暂无访客搜不到答案的问题", Voice.Ui, 13, use: Use.Ink2));
                return;
            }
            foreach (var gap in gaps)
            {
                var writeBtn = new Button
                {
                    Content = "写一篇",
                    Padding = new Thickness(8, 3, 8, 3),
                    Visibility = model.CanWrite(activePlace) ? Visibility.Visible : Visibility.Collapsed,
                };
                var ignoreBtn = new Button { Content = "不用管了", Padding = new Thickness(8, 3, 8, 3) };
                var g = gap;
                writeBtn.Click += async (_, _) =>
                {
                    var stem = ImportNames.CleanSegment(g.Question, "访客提问");
                    var created = await model.Attempt(() => model.Library.Create(activePlace, "", stem, $"# {g.Question}\n\n"));
                    if (created is not null)
                    {
                        await model.Refresh();
                        Menus.Close(dialog);
                        model.Show(created.Id);
                    }
                };
                ignoreBtn.Click += async (_, _) =>
                {
                    try
                    {
                        await model.Library.ServerDeleteGap(activePlace, g.Question);
                        await ReloadListAsync();
                    }
                    catch (Exception ex)
                    {
                        noticeWords.Text = ex.Message;
                    }
                };
                leftList.Children.Add(Make.Line("*,Auto,Auto", 8,
                    Make.Words($"{g.Question}（搜过 {g.Count} 次）", Voice.Ui, 13.5, 500, Use.Ink, lines: 2),
                    writeBtn,
                    ignoreBtn));
            }
        }

        void RenderQuestionsList()
        {
            leftList.Children.Clear();
            if (questions.Count == 0)
            {
                leftList.Children.Add(Make.Words("当前没有访客提问", Voice.Ui, 13, use: Use.Ink2));
                return;
            }
            foreach (var item in questions)
            {
                var qid = item.Id;
                var line = Make.Column(3,
                    Make.Line("*,Auto", 6,
                        Make.Words(item.Question, Voice.Ui, 13.5, item.State == "waiting" ? 600 : 400, Use.Ink),
                        Make.Words(item.StateLabel, Voice.Ui, 11.5, use: Use.Ink3)),
                    Make.Words(item.Last.Text, Voice.Ui, 12, use: Use.Ink2, lines: 2));
                line.Padding = new Thickness(8, 6, 8, 6);
                leftList.Children.Add(new Flat(line, item.Question, () => _ = LoadThreadAsync(qid))
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                });
            }
        }

        void RenderRightPane()
        {
            rightDetail.Children.Clear();
            if (activeTab == "gaps" || thread is not { } cur) return;

            var solvedBtn = new Button { Content = "已解决", Padding = new Thickness(8, 3, 8, 3) };
            var waitBtn = new Button { Content = "等着回", Padding = new Thickness(8, 3, 8, 3) };
            var spamBtn = new Button { Content = "垃圾", Padding = new Thickness(8, 3, 8, 3) };

            async Task ChangeStateAsync(string next)
            {
                try
                {
                    thread = await model.Library.ServerSetQuestionState(activePlace, cur.Id, next, cur.Etag);
                    await ReloadListAsync();
                }
                catch (ServerApiError err) when (err.IsChanged)
                {
                    noticeWords.Text = err.Message;
                    await LoadThreadAsync(cur.Id);
                }
                catch (Exception ex)
                {
                    noticeWords.Text = ex.Message;
                }
            }

            solvedBtn.Click += (_, _) => _ = ChangeStateAsync("solved");
            waitBtn.Click += (_, _) => _ = ChangeStateAsync("waiting");
            spamBtn.Click += (_, _) => _ = ChangeStateAsync("spam");

            rightDetail.Children.Add(Make.Line("*,Auto,Auto,Auto", 6,
                Make.Words(cur.Question, Voice.Heading, 15, 600, Use.Heading, lines: 2),
                solvedBtn, waitBtn, spamBtn));

            var msgColumn = Make.Column(6);
            foreach (var m in cur.Messages)
            {
                msgColumn.Children.Add(new Border
                {
                    Background = Worn.Brush(Use.Sunk),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7),
                    Child = Make.Column(2,
                        Make.Words(m.Mine ? "站主" : "访客", Voice.Ui, 11.5, 600, Use.Ink3),
                        Make.Words(m.Text, Voice.Text, 13.5, use: Use.Ink, leading: 1.55, lines: 40)),
                });
            }
            rightDetail.Children.Add(new ScrollViewer { MaxHeight = 190, Content = msgColumn });

            if (refs.Count > 0)
            {
                var refsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                foreach (var r in refs.Take(6))
                {
                    var refLink = r.Link;
                    var btn = new Button { Content = $"插入 {refLink}", Padding = new Thickness(8, 3, 8, 3) };
                    ToolTipService.SetToolTip(btn, r.Text);
                    btn.Click += (_, _) =>
                    {
                        var curTxt = replyBox.Text;
                        replyBox.Text = curTxt.Length == 0 || curTxt.EndsWith(' ') ? curTxt + refLink : $"{curTxt} {refLink}";
                    };
                    refsRow.Children.Add(btn);
                }
                rightDetail.Children.Add(new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = refsRow,
                });
            }

            var sendBtn = new Button { Content = "发送回复", IsEnabled = !isSending };
            sendBtn.Click += async (_, _) =>
            {
                var txt = replyBox.Text.Trim();
                if (txt.Length == 0 || isSending) return;
                isSending = true;
                sendBtn.IsEnabled = false;
                try
                {
                    thread = await model.Library.ServerReplyQuestion(activePlace, cur.Id, txt, cur.Etag);
                    replyBox.Text = "";
                    window.Say("已发送回复", isGood: true);
                    await ReloadListAsync();
                }
                catch (ServerApiError err) when (err.IsChanged)
                {
                    noticeWords.Text = err.Message;
                    await LoadThreadAsync(cur.Id);
                }
                catch (Exception ex)
                {
                    noticeWords.Text = ex.Message;
                }
                finally
                {
                    isSending = false;
                    sendBtn.IsEnabled = true;
                }
            };
            rightDetail.Children.Add(replyBox);
            rightDetail.Children.Add(sendBtn);
        }

        placeCombo.SelectionChanged += (_, _) =>
        {
            if (placeCombo.SelectedIndex < 0 || placeCombo.SelectedIndex >= serverPlaces.Count) return;
            activePlace = serverPlaces[placeCombo.SelectedIndex].Id;
            thread = null;
            _ = ReloadListAsync();
        };
        waitingTabBtn.Click += (_, _) => { activeTab = "waiting"; _ = ReloadListAsync(); };
        allTabBtn.Click += (_, _) => { activeTab = "all"; _ = ReloadListAsync(); };
        gapsTabBtn.Click += (_, _) => { activeTab = "gaps"; _ = ReloadListAsync(); };

        var topBar = Make.Row(8, placeCombo, waitingTabBtn, allTabBtn, gapsTabBtn);
        var split = Make.Line("220,*", 12,
            new ScrollViewer { Height = 360, Content = leftList },
            rightDetail);

        var body = Make.Column(10, topBar, Make.Hairline(), split, noticeWords);
        body.Width = Menus.Wide(root, 620);

        dialog = Menus.Dialog(root, "访客问题", body);
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        dialog.CloseButtonText = "完成";

        using var pollCts = new CancellationTokenSource();
        dialog.Opened += (_, _) =>
        {
            _ = ReloadListAsync();
            _ = ServerNotePublishDialog.PollEveryMinuteAsync(pollCts.Token, ReloadListAsync);
        };
        dialog.Closed += (_, _) => pollCts.Cancel();

        await Menus.Show(dialog);
    }
}
