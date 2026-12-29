using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>每处来源在这台设备上的同步设置、按需附件批量拉取、未跟/未碰名单与同步记录。</summary>
internal sealed class PlaceSettingsDialog
{
    private readonly MainWindow window;
    private readonly XamlRoot root;
    private readonly AppModel model;
    private readonly PlaceId placeId;
    private readonly ContentDialog dialog;
    private readonly ComboBox directionBox, attachBox, rhythmBox;
    private readonly TextBlock folderSummary, laterLabel;
    private readonly Button fetchButton;
    private readonly TextBox ignoredBox;
    private readonly bool isAlwaysReadOnly;
    private FolderTicks folders;
    private CancellationTokenSource? fetching;

    public static Task Show(MainWindow window, XamlRoot root, AppModel model, Place place) =>
        Menus.Show(new PlaceSettingsDialog(window, root, model, place).dialog);

    private PlaceSettingsDialog(MainWindow window, XamlRoot root, AppModel model, Place place)
    {
        (this.window, this.root, this.model, placeId, isAlwaysReadOnly, folders) = (window, root, model, place.Id, place.Origin.IsAlwaysReadOnly, place.Habits.Folders);
        var status = model.Status.GetValueOrDefault(place.Id) ?? new PlaceStatus();

        UIElement? certBanner = status.Certificate is { } cert
            ? Banner(
                cert.IsChanged ? "服务器换了证书" : "需要核对服务器证书",
                "核对证书…",
                () => _ = model.Attempt(async () => await CertificateDialog.Show(root, model, cert, place.Id)))
            : null;

        UIElement? refusedBanner = status.Refused is { } refused
            ? Banner(
                refused,
                "再试一次写入",
                () => model.Run(() => model.Library.Retry(place.Id)))
            : null;

        directionBox = isAlwaysReadOnly
            ? Picker("方向", ["只收"], 0).With(it => it.IsEnabled = false)
            : Picker("方向", ["两边都同步", "只收", "只发"], place.Habits.Direction switch
            {
                Direction.Receive => 1,
                Direction.Send => 2,
                _ => 0,
            });

        folderSummary = Make.Words(folders.IsAll ? "全部" : "部分", Voice.Ui, 13.5, use: Use.Ink2);
        var chooseFolders = Press.Of("选择…", () => _ = PickFolders());
        var folderRow = Make.Line("*,Auto,Auto", 10, Make.Words("同步的文件夹", Voice.Ui, 14), folderSummary, chooseFolders);

        attachBox = Picker("附件", ["不用流量取大的", "都取", "点开再取"], place.Habits.Attachments switch
        {
            Attaching.All => 1,
            Attaching.Asked => 2,
            _ => 0,
        });

        laterLabel = Make.Words($"还有 {status.Later} 个附件没取", Voice.Ui, 13.5);
        fetchButton = Press.Of("全部取下来", () => _ = ToggleFetchAll());
        var laterRow = status.Later > 0 ? Make.Line("*,Auto", 10, laterLabel, fetchButton) : null;

        rhythmBox = Picker("多久看一次", ["自动", "只在点了以后"], place.Habits.Rhythm == Rhythm.Asked ? 1 : 0);

        ignoredBox = new TextBox
        {
            Header = "不同步的",
            PlaceholderText = "一行一条，如 *.tmp 或 草稿/",
            Text = place.Habits.Ignored,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 84,
            MaxHeight = 160,
            FontFamily = Worn.Family(Voice.Mono),
            FontSize = 13,
            IsSpellCheckEnabled = false,
        };

        var logButton = Press.Of("同步记录…", () => _ = SyncLogDialog.Show(window, root, model, place.Id, place.Name));
        var logRow = Make.Line("*,Auto", 10, Make.Words("记录", Voice.Ui, 14), logButton);

        var unfollowedBox = status.Unfollowed.Count > 0 ? UntouchedSection($"只发模式未跟随（{status.Unfollowed.Count}）", status.Unfollowed) : null;
        var untouchedBox = status.Untouched.Count > 0 ? UntouchedSection($"未碰的条目（{status.Untouched.Count}）", status.Untouched) : null;

        var form = Make.Column(12, certBanner, refusedBanner, directionBox, folderRow, attachBox, laterRow, rhythmBox, ignoredBox, logRow, unfollowedBox, untouchedBox);
        form.Width = Menus.Wide(root, 440, 14);
        dialog = Menus.Dialog(root, place.Name, Rows.Scroll(form.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("保存", "取消");
        dialog.Closed += (_, _) => fetching?.Cancel();
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            args.Cancel = true;
            _ = Save();
        };
    }

    private static ComboBox Picker(string header, string[] labels, int selected)
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var label in labels) box.Items.Add(label);
        box.SelectedIndex = selected;
        return box;
    }

    private static Border Banner(string text, string actionText, Action act) => new()
    {
        Child = Make.Line("*,Auto", 10, Make.Words(text, Voice.Ui, 13.5, use: Use.Need, leading: 1.4, lines: 4), Press.Of(actionText, act)),
        Padding = new Thickness(12, 10, 12, 10),
        Background = Worn.Brush(Use.Sunk),
        CornerRadius = new CornerRadius(Worn.Skin.Radius),
    };

    private static Border UntouchedSection(string title, IReadOnlyList<Untouched> items)
    {
        var list = Make.Column(6, Make.Words(title, Voice.Ui, 13, 600, Use.Ink2));
        foreach (var item in items.Take(30))
        {
            list.Children.Add(Make.Column(
                2,
                Make.Words(item.Path, Voice.Mono, 12.5, lines: 2),
                Make.Words(item.Why, Voice.Ui, 12, use: Use.Ink3, lines: 2)));
        }
        return new Border
        {
            Child = list,
            Padding = new Thickness(12),
            Background = Worn.Brush(Use.Sunk),
            CornerRadius = new CornerRadius(Worn.Skin.Radius),
        };
    }

    private async Task PickFolders()
    {
        var picked = await FolderTicksDialog.Show(root, model, placeId, folders);
        if (picked is null) return;
        folders = picked;
        folderSummary.Text = folders.IsAll ? "全部" : "部分";
    }

    private async Task ToggleFetchAll()
    {
        if (fetching is { } active)
        {
            active.Cancel();
            fetching = null;
            fetchButton.Content = "全部取下来";
            return;
        }
        using var cts = new CancellationTokenSource();
        fetching = cts;
        fetchButton.Content = "停下";
        laterLabel.Text = "正在取附件…";
        try
        {
            var tree = await model.Library.Tree(placeId);
            var paths = tree.Files("").Where(node => node.IsLater).Select(node => node.Path).ToList();
            if (paths.Count > 0)
            {
                var progress = new Progress<Fetched>(got =>
                {
                    if (got.All is > 0 and var total)
                    {
                        var pct = Math.Clamp(got.Done * 100 / total, 0, 99);
                        laterLabel.Text = $"正在取附件 {pct}%";
                    }
                });
                await model.Library.Fetch(paths, placeId, progress, cts.Token);
                await model.Refresh();
            }
            laterLabel.Text = "已全部取下";
            fetchButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            var left = model.Status.GetValueOrDefault(placeId)?.Later ?? 0;
            laterLabel.Text = $"还有 {left} 个附件没取";
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.Cancelled)
        {
            var left = model.Status.GetValueOrDefault(placeId)?.Later ?? 0;
            laterLabel.Text = $"还有 {left} 个附件没取";
        }
        catch (Exception error)
        {
            laterLabel.Text = error.Message;
        }
        finally
        {
            if (ReferenceEquals(fetching, cts)) fetching = null;
            fetchButton.Content = "全部取下来";
        }
    }

    private async Task Save()
    {
        var direction = isAlwaysReadOnly
            ? Direction.Receive
            : directionBox.SelectedIndex switch
            {
                1 => Direction.Receive,
                2 => Direction.Send,
                _ => Direction.Both,
            };
        var attaching = attachBox.SelectedIndex switch
        {
            1 => Attaching.All,
            2 => Attaching.Asked,
            _ => Attaching.Thrifty,
        };
        var rhythm = rhythmBox.SelectedIndex == 1 ? Rhythm.Asked : Rhythm.Steady;
        var next = new Habits
        {
            Direction = direction,
            Folders = folders,
            Ignored = ignoredBox.Text,
            Attachments = attaching,
            Rhythm = rhythm,
        };
        dialog.IsPrimaryButtonEnabled = false;
        try
        {
            await model.Library.SetHabits(placeId, next);
            await model.Refresh();
            Menus.Close(dialog);
        }
        finally
        {
            dialog.IsPrimaryButtonEnabled = true;
        }
    }
}

/// <summary>点着勾要同步哪些文件夹，默认全部。</summary>
internal static class FolderTicksDialog
{
    public static async Task<FolderTicks?> Show(XamlRoot root, AppModel model, PlaceId place, FolderTicks initial)
    {
        var choices = await model.Library.FolderChoices(place);
        var ticks = initial;
        var rows = new StackPanel { Spacing = 4 };

        void Rebuild()
        {
            rows.Children.Clear();
            var allBox = new CheckBox
            {
                Content = "全部文件夹",
                IsThreeState = true,
                IsChecked = ticks.IsAll ? true : ticks.State("") == FolderTicks.Tick.Off ? false : null,
            };
            allBox.Click += (_, _) =>
            {
                ticks = ticks.IsAll ? FolderTicks.All.With("", isOn: false) : FolderTicks.All;
                Rebuild();
            };
            rows.Children.Add(allBox);
            rows.Children.Add(Make.Hairline());

            if (choices.Folders.Count == 0)
            {
                rows.Children.Add(Make.Words("还没有子文件夹", Voice.Ui, 13.5, use: Use.Ink3));
                return;
            }

            foreach (var item in choices.Folders)
            {
                var depth = item.Path.Count(ch => ch == '/');
                var state = ticks.State(item.Path);
                var name = item.Path[(item.Path.LastIndexOf('/') + 1)..];
                var label = item.Files is > 0 and var count ? $"{name}（{count}）" : name;
                var box = new CheckBox
                {
                    Content = label,
                    IsThreeState = true,
                    IsChecked = state switch
                    {
                        FolderTicks.Tick.On => true,
                        FolderTicks.Tick.Off => false,
                        _ => null,
                    },
                    Margin = new Thickness(depth * 18, 0, 0, 0),
                };
                var folderPath = item.Path;
                box.Click += (_, _) =>
                {
                    ticks = ticks.With(folderPath, state != FolderTicks.Tick.On);
                    Rebuild();
                };
                rows.Children.Add(box);
            }
        }

        Rebuild();
        rows.Width = Menus.Wide(root, 400, 14);
        var dialog = Menus.Dialog(root, "同步的文件夹", Rows.Scroll(rows.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("确定", "取消");
        return await Menus.Show(dialog) == ContentDialogResult.Primary ? ticks : null;
    }
}

/// <summary>同步记录：每趟一行，点开看每个文件，支持复制与导出脱敏文本。</summary>
internal static class SyncLogDialog
{
    public static async Task Show(MainWindow window, XamlRoot root, AppModel model, PlaceId place, string placeName)
    {
        var passes = (await model.Library.SyncLog(place, 100)).ToList();
        var hasMore = passes.Count == 100;
        var expanded = new HashSet<long>();
        var stepsByPass = new Dictionary<long, IReadOnlyList<SyncStep>>();
        var list = new StackPanel { Spacing = 8 };

        var copyBtn = Press.Of("复制", () => _ = model.Attempt(async () => Copier.Put(await model.Library.SyncLogText(place))));
        var saveBtn = Press.Of("导出…", () => _ = model.Attempt(async () =>
        {
            var text = await model.Library.SyncLogText(place);
            var suggested = $"{(placeName.Length > 0 ? placeName : "同步")}-同步记录.txt";
            if (await Platform.PickSave(window, suggested, ".txt") is { } path)
            {
                await File.WriteAllTextAsync(path, text);
            }
        }));
        var tools = Make.Row(8, copyBtn, saveBtn);

        void Rebuild()
        {
            list.Children.Clear();
            if (passes.Count > 0) list.Children.Add(tools);
            if (passes.Count == 0)
            {
                list.Children.Add(Make.Words("还没有同步记录", Voice.Ui, 14, use: Use.Ink3));
                return;
            }

            foreach (var pass in passes)
            {
                var isOpen = expanded.Contains(pass.Id);
                var summary = pass.Summary.Length > 0 ? pass.Summary : "已同步";
                var time = pass.Until is { } until ? $"{pass.Date.Short()} – {until.Short()}" : pass.Date.Short();
                var currentPass = pass;
                var header = new Flat(
                    Make.Line(
                        "*,Auto", 10,
                        Make.Column(2, Make.Words(summary, Voice.Ui, 14, 500, pass.Why is null ? Use.Ink : Use.Need, lines: 2), Make.Digits(time, 12)),
                        Make.Words(isOpen ? "收起" : "明细", Voice.Ui, 12.5, use: Use.Ink3))
                    .With(it => it.Padding = new Thickness(8, 6, 8, 6)),
                    summary,
                    () => _ = ToggleAsync(currentPass));

                var block = Make.Column(4, header);
                if (isOpen && stepsByPass.TryGetValue(pass.Id, out var steps))
                {
                    var detail = new StackPanel { Spacing = 4, Margin = new Thickness(12, 0, 8, 6) };
                    if (steps.Count == 0)
                    {
                        detail.Children.Add(Make.Words("没有单独的文件记录", Voice.Ui, 12.5, use: Use.Ink3));
                    }
                    else
                    {
                        foreach (var step in steps)
                        {
                            var kindText = StepName(step.Kind);
                            var pathAndWhy = Make.Column(
                                1,
                                step.Path.Length > 0 ? Make.Words(step.Path, Voice.Mono, 12, lines: 2).With(it => it.IsTextSelectionEnabled = true) : null,
                                step.Why is { Length: > 0 } why ? Make.Words(why, Voice.Ui, 12, use: Use.Ink3, lines: 2) : null);
                            detail.Children.Add(Make.Line(
                                "38,*", 8,
                                Make.Words(kindText, Voice.Ui, 11.5, 600, step.Kind == StepKind.Failed ? Use.Bad : Use.Ink2),
                                pathAndWhy));
                        }
                    }
                    block.Children.Add(detail);
                }
                list.Children.Add(block);
                list.Children.Add(Make.Hairline());
            }

            if (hasMore && passes.Count > 0)
            {
                var lastId = passes[^1].Id;
                list.Children.Add(Press.Of("更早的记录", () => _ = LoadMoreAsync(lastId)));
            }
        }

        async Task ToggleAsync(SyncPass pass)
        {
            if (!expanded.Remove(pass.Id))
            {
                expanded.Add(pass.Id);
                if (!stepsByPass.ContainsKey(pass.Id))
                {
                    stepsByPass[pass.Id] = await model.Library.SyncLog(place, pass);
                }
            }
            Rebuild();
        }

        async Task LoadMoreAsync(long beforeId)
        {
            var more = await model.Library.SyncLog(place, 100, beforeId);
            passes.AddRange(more);
            hasMore = more.Count == 100;
            Rebuild();
        }

        Rebuild();
        list.Width = Menus.Wide(root, 480, 14);
        var dialog = Menus.Dialog(root, $"{placeName} 的记录", Rows.Scroll(list.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        dialog.CloseButtonText = "关闭";
        await Menus.Show(dialog);
    }

    private static string StepName(StepKind kind) => kind switch
    {
        StepKind.Taken => "收",
        StepKind.Sent => "传",
        StepKind.Trashed => "回收",
        StepKind.Removed => "删",
        StepKind.Moved => "改名",
        StepKind.Split => "另存",
        StepKind.Failed => "失败",
        StepKind.Left => "未跟",
        StepKind.Later => "待取",
        StepKind.Said => "记",
        _ => "记",
    };
}
