using System.Globalization;
using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Block = Markio.Writing.Block;

namespace Markio.Ui.Editing;

/// <summary>最多 8×8 拖选或指选的插表小格子。</summary>
internal static class TableGridFlyout
{
    public static void Show(FrameworkElement anchor, Action<int, int> onPick)
    {
        const int maxDim = 8;
        const double cellSide = 22;
        var flyout = new Flyout { FlyoutPresenterStyle = Panels.Of(new Thickness(10, 8, 10, 10), 240) };
        var label = Make.Digits("2 × 3", 12.5, Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center);
        var cells = new Border[maxDim, maxDim];
        var (hoverRows, hoverCols, dragging) = (2, 3, false);

        void Highlight(int rCount, int cCount)
        {
            (hoverRows, hoverCols) = (Math.Clamp(rCount, 1, maxDim), Math.Clamp(cCount, 1, maxDim));
            label.Text = $"{hoverRows} × {hoverCols}";
            for (var r = 0; r < maxDim; r++)
            {
                for (var c = 0; c < maxDim; c++)
                {
                    var active = r < hoverRows && c < hoverCols;
                    cells[r, c].Background = Worn.Brush(active ? Use.Wash : Use.Sunk);
                    cells[r, c].BorderBrush = Worn.Brush(active ? Use.Accent : Use.Line);
                }
            }
        }

        var grid = new Grid { RowSpacing = 3, ColumnSpacing = 3 };
        for (var i = 0; i < maxDim; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cellSide) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cellSide) });
        }

        for (var r = 0; r < maxDim; r++)
        {
            for (var c = 0; c < maxDim; c++)
            {
                var (rowIdx, colIdx) = (r + 1, c + 1);
                var box = new Border
                {
                    Width = cellSide,
                    Height = cellSide,
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                };
                box.PointerEntered += (_, _) => Highlight(rowIdx, colIdx);
                box.PointerPressed += (_, _) =>
                {
                    dragging = true;
                    Highlight(rowIdx, colIdx);
                };
                box.PointerReleased += (_, _) =>
                {
                    dragging = false;
                    flyout.Hide();
                    onPick(hoverRows, hoverCols);
                };
                cells[r, c] = box;
                Grid.SetRow(box, r);
                Grid.SetColumn(box, c);
                grid.Children.Add(box);
            }
        }

        grid.PointerMoved += (_, args) =>
        {
            if (!dragging) return;
            var pt = args.GetCurrentPoint(grid).Position;
            var c = Math.Clamp((int)(pt.X / (cellSide + 3)) + 1, 1, maxDim);
            var r = Math.Clamp((int)(pt.Y / (cellSide + 3)) + 1, 1, maxDim);
            Highlight(r, c);
        };

        Highlight(2, 3);
        flyout.Content = Make.Column(8, grid, label);
        flyout.ShowAt(anchor, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }
}

/// <summary>选中一段文字停一下浮出的气泡工具条（设置里能关）。</summary>
internal sealed partial class SelectionFormatBar : Grid
{
    private readonly Editor editor;
    private readonly PageView page;
    private readonly Hands hands;
    private CancellationTokenSource? debounce;

    public SelectionFormatBar(Editor editor, PageView page, Hands hands)
    {
        (this.editor, this.page, this.hands) = (editor, page, hands);
        (Background, BorderBrush, BorderThickness, CornerRadius, Padding) = (
            Worn.Brush(Use.Raised), Worn.Brush(Use.Line), new Thickness(1),
            new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 9)), new Thickness(4, 3, 4, 3));
        (HorizontalAlignment, VerticalAlignment, Visibility) = (HorizontalAlignment.Left, VerticalAlignment.Top, Visibility.Collapsed);
        (Shadow, Translation) = (new Microsoft.UI.Xaml.Media.ThemeShadow(), new System.Numerics.Vector3(0, 0, 20));
        BuildButtons();
    }

    private void BuildButtons()
    {
        Flat Tool(Glyph glyph, string tip, Action run) =>
            Flat.Icon(glyph, tip, () =>
            {
                HideNow();
                run();
                page.Write();
            }, 16).With(b => (b.Width, b.Height, b.AllowFocusOnInteraction) = (28, 26, false));

        var headingBtn = Flat.Icon(Glyph.Heading, "标题", () => { }, 16).With(b => (b.Width, b.Height, b.AllowFocusOnInteraction) = (28, 26, false));
        headingBtn.Click += (_, _) => Menus.Of([.. Acts.Headings.Select(act => Menus.Item(act.Name, act.Glyph, () =>
        {
            HideNow();
            hands.Run(act);
            page.Write();
        }, keys: act.Label))]).ShowAt(headingBtn);

        var row = Make.Row(2,
            Tool(Glyph.Bold, "加粗", () => editor.Press(TextKey.Strong)),
            Tool(Glyph.Italic, "强调", () => editor.Press(TextKey.Emphasis)),
            Tool(Glyph.Underline, "下划线", editor.ToggleUnderline),
            Tool(Glyph.Strike, "删除线", () => editor.Press(TextKey.Strike)),
            Tool(Glyph.Mark, "划重点", () => editor.Press(TextKey.Highlight)),
            Tool(Glyph.Code, "代码", () => editor.Press(TextKey.Code)),
            Tool(Glyph.Link, "链接", () => editor.Press(TextKey.Link)),
            headingBtn);

        if (hands.HasJobs)
        {
            var aiBtn = Flat.Icon(Glyph.Chat, "AI 改写", () => { }, 16).With(b => (b.Width, b.Height, b.AllowFocusOnInteraction) = (28, 26, false));
            aiBtn.Click += (_, _) => Menus.Of([.. hands.JobItems]).ShowAt(aiBtn);
            row.Children.Add(aiBtn);
        }
        Children.Add(row);
    }

    public void HideNow()
    {
        debounce?.Cancel();
        Visibility = Visibility.Collapsed;
    }

    public void Update()
    {
        debounce?.Cancel();
        if (!hands.Memory.ShowsSelectionBar || editor.IsLocked || editor.IsComposing || !editor.Card.IsDoc)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        var sel = page.Selection;
        if (sel.IsEmpty || sel.Length > 4000)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        var mine = debounce = new CancellationTokenSource();
        _ = ShowLater(sel, mine.Token);
    }

    private async Task ShowLater(Span sel, CancellationToken token)
    {
        try
        {
            await Task.Delay(220, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (token.IsCancellationRequested || page.Selection != sel || sel.IsEmpty) return;
        var (left, top, bottom) = page.Spot(sel);
        var barWidth = 276.0;
        var x = Math.Clamp(left - 12, 8, Math.Max(8, page.ActualWidth - barWidth - 8));
        var y = top >= 42 ? top - 38 : Math.Min(Math.Max(8, page.ActualHeight - 40), bottom + 8);
        Margin = new Thickness(x, y, 0, 0);
        Visibility = Visibility.Visible;
    }
}

/// <summary>排版视图悬停配件：段落左侧块把手、表格右/下加号、代码块右上角复制与换语言、双链 0.4 秒预览浮窗。</summary>
internal sealed partial class PageHoverChrome : Canvas
{
    private readonly Editor editor;
    private readonly PageView page;
    private readonly Hands hands;
    private readonly Flat blockInsertBtn;
    private readonly Flat blockHandle;
    private readonly Flat tableAddCol;
    private readonly Flat tableAddRow;
    private readonly Border codeTools;
    private readonly Flat codeLangBtn;
    private Border? wikiPreview;
    private CancellationTokenSource? wikiTimer;
    private Goal? pendingGoal;
    private int hoveredOffset = -1;
    private Span hoveredCodeRange;

    public PageHoverChrome(Editor editor, PageView page, Hands hands)
    {
        (this.editor, this.page, this.hands) = (editor, page, hands);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);

        blockInsertBtn = Flat.Icon(Glyph.Add, "在此插入块（也可在行首输入 /）", ShowInsertBlockMenu, 13.5, Use.Ink3)
            .With(b => (b.Width, b.Height, b.Visibility, b.AllowFocusOnInteraction) = (20, 24, Visibility.Collapsed, false));

        blockHandle = Flat.Icon(Glyph.Within, "段落菜单", ShowBlockMenu, 15, Use.Ink3)
            .With(b => (b.Width, b.Height, b.Visibility, b.AllowFocusOnInteraction, b.CanDrag) = (22, 24, Visibility.Collapsed, false, true));
        blockHandle.DragStarting += OnBlockDragStarting;

        tableAddCol = Flat.Icon(Glyph.Add, "右边加一列", () =>
        {
            if (hoveredOffset >= 0) editor.ApplyTable(new TableEdit.Action.InsertColumn(TableEdit.Direction.Right), hoveredOffset);
        }, 14, Use.Ink2).With(b => (b.Width, b.Height, b.Visibility, b.Background, b.BorderBrush, b.BorderThickness, b.AllowFocusOnInteraction) =
            (22, 22, Visibility.Collapsed, Worn.Brush(Use.Raised), Worn.Brush(Use.Line), new Thickness(1), false));

        tableAddRow = Flat.Icon(Glyph.Add, "下面加一行", () =>
        {
            if (hoveredOffset >= 0) editor.ApplyTable(new TableEdit.Action.InsertRow(TableEdit.Direction.Below), hoveredOffset);
        }, 14, Use.Ink2).With(b => (b.Width, b.Height, b.Visibility, b.Background, b.BorderBrush, b.BorderThickness, b.AllowFocusOnInteraction) =
            (22, 22, Visibility.Collapsed, Worn.Brush(Use.Raised), Worn.Brush(Use.Line), new Thickness(1), false));

        codeLangBtn = new Flat(Make.Words("语言", Voice.Ui, 11.5, use: Use.Ink2).With(t => t.Margin = new Thickness(6, 2, 6, 2)), "换语言", ChangeCodeLanguage)
        {
            Height = 22, AllowFocusOnInteraction = false,
        };
        var codeCopyBtn = new Flat(Make.Words("复制", Voice.Ui, 11.5, use: Use.Ink2).With(t => t.Margin = new Thickness(6, 2, 6, 2)), "复制代码", CopyCodeBlock)
        {
            Height = 22, AllowFocusOnInteraction = false,
        };
        codeTools = new Border
        {
            Child = Make.Row(2, codeLangBtn, codeCopyBtn),
            Background = Worn.Brush(Use.Raised),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(2, 1, 2, 1),
            Visibility = Visibility.Collapsed,
        };

        Children.Add(blockInsertBtn);
        Children.Add(blockHandle);
        Children.Add(tableAddCol);
        Children.Add(tableAddRow);
        Children.Add(codeTools);

        page.PointerMoved += OnPagePointerMoved;
        page.PointerExited += (_, _) => HideHandles();
        page.AllowDrop = true;
        page.DragOver += OnPageDragOver;
        page.Drop += OnPageDrop;
    }

    public void Leave()
    {
        wikiTimer?.Cancel();
        DismissWikiPreview();
        page.PointerMoved -= OnPagePointerMoved;
    }

    public void HideHandles()
    {
        blockInsertBtn.Visibility = blockHandle.Visibility = tableAddCol.Visibility = tableAddRow.Visibility = codeTools.Visibility = Visibility.Collapsed;
    }

    private void OnPagePointerMoved(object sender, PointerRoutedEventArgs args)
    {
        var pt = args.GetCurrentPoint(page).Position;
        CheckWikilinkHover(pt);

        if (!editor.Card.IsDoc || editor.Sheet.Rows.Count == 0)
        {
            HideHandles();
            return;
        }

        if (page.HitRowAt(pt) is not var (rowIdx, rowTop, rowBottom))
        {
            HideHandles();
            return;
        }

        var row = editor.Sheet.Rows[rowIdx];
        hoveredOffset = row.Start;
        var margin = editor.Page.Margin;
        var rightEdge = margin + editor.Page.Width;

        // 1. 表格：右边与下边各露一个小加号
        if (!editor.IsLocked && row.Look.Block is Block.Table)
        {
            var (first, last) = TableRowBounds(rowIdx);
            var (_, tableTop, _) = page.RowBounds(first);
            var (_, _, tableBottom) = page.RowBounds(last);
            SetLeft(tableAddCol, Math.Min(page.ActualWidth - 26, rightEdge + 4));
            SetTop(tableAddCol, Math.Clamp((tableTop + tableBottom) / 2 - 11, 6, Math.Max(6, page.ActualHeight - 28)));
            SetLeft(tableAddRow, Math.Max(8, margin + editor.Page.Width / 2 - 11));
            SetTop(tableAddRow, Math.Clamp(tableBottom - 6, 6, Math.Max(6, page.ActualHeight - 26)));
            tableAddCol.Visibility = tableAddRow.Visibility = Visibility.Visible;
        }
        else
        {
            tableAddCol.Visibility = tableAddRow.Visibility = Visibility.Collapsed;
        }

        // 2. 代码块：右上角复制、换语言
        if (row.Look.Block is Block.Code && editor.CodeBlockAt(row.Start) is { } cb)
        {
            hoveredCodeRange = cb.Range;
            var firstCodeRow = editor.Sheet.At(cb.Range.Start);
            var (_, codeTop, _) = page.RowBounds(firstCodeRow);
            if (codeLangBtn.Content is TextBlock langTxt) langTxt.Text = cb.Language.Length > 0 ? cb.Language : "语言";
            codeLangBtn.Visibility = editor.IsLocked ? Visibility.Collapsed : Visibility.Visible;
            SetLeft(codeTools, Math.Max(8, rightEdge - 108));
            SetTop(codeTools, Math.Max(4, codeTop + 6));
            codeTools.Visibility = Visibility.Visible;
        }
        else
        {
            codeTools.Visibility = Visibility.Collapsed;
        }

        // 3. 段落左边就地插入 (+) 与块把手 (≡)
        if (!editor.IsLocked && row.Look.Block is not Block.Front && margin >= 26)
        {
            if (margin >= 46)
            {
                SetLeft(blockInsertBtn, Math.Max(2, margin - 46));
                SetTop(blockInsertBtn, Math.Max(2, rowTop + 2));
                blockInsertBtn.Visibility = Visibility.Visible;
            }
            else
            {
                blockInsertBtn.Visibility = Visibility.Collapsed;
            }

            if (row.Look.Kind is not PaintKind.Gap)
            {
                SetLeft(blockHandle, Math.Max(2, margin - 25));
                SetTop(blockHandle, Math.Max(2, rowTop + 2));
                blockHandle.Visibility = Visibility.Visible;
            }
            else
            {
                blockHandle.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            blockInsertBtn.Visibility = blockHandle.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowInsertBlockMenu()
    {
        if (hoveredOffset < 0 || editor.IsLocked) return;
        var items = new List<MenuFlyoutItemBase?>
        {
            Menus.Item("表格…", Glyph.Table, () => TableGridFlyout.Show(blockInsertBtn, (r, c) =>
            {
                editor.Jump(Span.At(Math.Min(hoveredOffset, editor.Draft.Length)));
                hands.InsertTable(r, c);
            })),
        };
        foreach (var act in Acts.Headings.Take(3).Concat(Acts.Blocks).Concat(Acts.Extras).Concat(Acts.Inserts.Where(a => a.Name != "表格")))
        {
            items.Add(Menus.Item(act.Name, act.Glyph, () =>
            {
                editor.Jump(Span.At(Math.Min(hoveredOffset, editor.Draft.Length)));
                hands.Run(act);
                page.Write();
            }, keys: act.Label));
        }
        Menus.Of([.. items]).ShowAt(blockInsertBtn, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }

    private (int First, int Last) TableRowBounds(int at)
    {
        var (first, last) = (at, at);
        while (first > 0 && editor.Sheet.Rows[first - 1].Look.Block is Block.Table) first--;
        while (last + 1 < editor.Sheet.Rows.Count && editor.Sheet.Rows[last + 1].Look.Block is Block.Table) last++;
        return (first, last);
    }

    private void ShowBlockMenu()
    {
        if (hoveredOffset < 0 || editor.BlockAt(hoveredOffset) is not { } info) return;
        BuildBlockMenu(editor, hands, info).ShowAt(blockHandle);
    }

    public static MenuFlyout BuildBlockMenu(Editor editor, Hands hands, Editor.BlockInfo info) =>
        Menus.Of(
            Menus.Item("上移", Glyph.Up, () => editor.MoveBlock(info.Index, -1)).With(i => i.IsEnabled = info.Index > 0),
            Menus.Item("下移", Glyph.Down, () => editor.MoveBlock(info.Index, 1)).With(i => i.IsEnabled = info.Index + 1 < info.TotalBlocks),
            Menus.Item("再来一份", Glyph.Copy, () => editor.DuplicateBlock(info.Range)),
            Menus.Sub("换成", Glyph.Swap,
            [
                Menus.Item("正文", Glyph.Lines, () => editor.ConvertBlock(info.Range, "body")),
                Menus.Item("大标题", Glyph.Heading, () => editor.ConvertBlock(info.Range, "h1")),
                Menus.Item("标题", Glyph.Heading, () => editor.ConvertBlock(info.Range, "h2")),
                Menus.Item("小标题", Glyph.Heading, () => editor.ConvertBlock(info.Range, "h3")),
                Menus.Item("四级标题", Glyph.Heading, () => editor.ConvertBlock(info.Range, "h4")),
                Menus.Item("列表", Glyph.Bullets, () => editor.ConvertBlock(info.Range, "list")),
                Menus.Item("待办", Glyph.Todo, () => editor.ConvertBlock(info.Range, "todo")),
                Menus.Item("引用", Glyph.Quote, () => editor.ConvertBlock(info.Range, "quote")),
                Menus.Item("代码块", Glyph.Braces, () => editor.ConvertBlock(info.Range, "code")),
            ]),
            Menus.Item("拷贝这一段的链接", Glyph.Link, () =>
            {
                Copier.Put(editor.SectionLinkAt(info.Range.Start));
                hands.Good("已复制段落链接");
            }),
            Menus.Split(),
            Menus.Item("删除", Glyph.Bin, () => editor.DeleteBlock(info.Range), Use.Bad));

    private const string BlockDragFormat = "Markio.BlockIndex";

    private void OnBlockDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (hoveredOffset < 0 || editor.BlockAt(hoveredOffset) is not { } info) return;
        args.Data.SetData(BlockDragFormat, info.Index.ToString(CultureInfo.InvariantCulture));
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnPageDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(BlockDragFormat)) return;
        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
    }

    private async void OnPageDrop(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(BlockDragFormat)) return;
        args.Handled = true;
        var wait = args.GetDeferral();
        try
        {
            var raw = await args.DataView.GetDataAsync(BlockDragFormat) as string;
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var fromIdx)) return;
            var pt = args.GetPosition(page);
            if (page.HitRowAt(pt) is not var (targetRow, _, _)) return;
            if (editor.BlockAt(editor.Sheet.Rows[targetRow].Start) is not { } targetInfo || targetInfo.Index == fromIdx) return;
            var step = targetInfo.Index > fromIdx ? 1 : -1;
            var cur = fromIdx;
            while (cur != targetInfo.Index && editor.MoveBlock(cur, step)) cur += step;
        }
        finally
        {
            wait.Complete();
        }
    }

    private void CopyCodeBlock()
    {
        if (editor.CodeBlockAt(hoveredCodeRange.Start) is not { } cb) return;
        Copier.Put(cb.Code);
        hands.Good("已复制代码");
    }

    private void ChangeCodeLanguage()
    {
        if (editor.IsLocked || editor.CodeBlockAt(hoveredCodeRange.Start) is not { } cb) return;
        var common = (string[])["", "swift", "kotlin", "csharp", "go", "python", "javascript", "typescript", "json", "bash", "sql", "html", "css", "查询"];
        var items = common.Select(lang => Menus.Toggle(lang.Length == 0 ? "无语言" : lang, cb.Language.Equals(lang, StringComparison.OrdinalIgnoreCase), () =>
        {
            editor.ChangeCodeBlockLanguage(cb.Range, lang);
            page.Write();
        })).ToList<MenuFlyoutItemBase?>();
        items.Add(Menus.Split());
        items.Add(Menus.Item("其他语言…", Glyph.Edit, () => _ = editor.Model.Attempt(async () =>
        {
            if (await Menus.AskName(hands.Root, "代码块语言", cb.Language) is { } custom)
            {
                editor.ChangeCodeBlockLanguage(cb.Range, custom);
                page.Write();
            }
        })));
        Menus.Of([.. items]).ShowAt(codeLangBtn);
    }

    // MARK: - 双链指上去 0.4 秒浮出预览（能滚）

    private void CheckWikilinkHover(Point pt)
    {
        if (wikiPreview is not null && IsPointerNearPreview(pt)) return;
        var goal = page.GoalAt(pt);
        if (goal is not { IsExternal: false })
        {
            pendingGoal = null;
            wikiTimer?.Cancel();
            DismissWikiPreview();
            return;
        }
        if (goal == pendingGoal) return;
        pendingGoal = goal;
        wikiTimer?.Cancel();
        var mine = wikiTimer = new CancellationTokenSource();
        _ = ShowWikilinkPreviewAfterDelay(goal, pt, mine.Token);
    }

    private bool IsPointerNearPreview(Point pt)
    {
        if (wikiPreview is not { Visibility: Visibility.Visible } card) return false;
        var left = GetLeft(card);
        var top = GetTop(card);
        var w = card.ActualWidth > 0 ? card.ActualWidth : 300;
        var h = card.ActualHeight > 0 ? card.ActualHeight : 180;
        return pt.X >= left - 12 && pt.X <= left + w + 12 && pt.Y >= top - 12 && pt.Y <= top + h + 12;
    }

    private async Task ShowWikilinkPreviewAfterDelay(Goal goal, Point anchorPt, CancellationToken token)
    {
        try
        {
            await Task.Delay(400, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (token.IsCancellationRequested) return;

        string title;
        string bodyText;
        Action openTarget;
        if (goal.Target.Length == 0)
        {
            title = goal.Anchor ?? editor.Card.Name;
            bodyText = EmbedResolver.ExtractSection(editor.Draft.Text, goal.Anchor);
            openTarget = () => editor.Reveal(goal.Anchor);
        }
        else
        {
            var matched = await editor.Model.Attempt(() => editor.Model.Library.Follow(goal.Target, editor.Doc));
            if (token.IsCancellationRequested || matched is not [var targetCard, ..]) return;
            var raw = editor.Model.EditorOf(targetCard.Id)?.Draft.Text
                ?? (await editor.Model.Attempt(() => editor.Model.Library.Open(targetCard.Id, isQuiet: true)))?.Text;
            if (token.IsCancellationRequested || raw is null) return;
            title = string.IsNullOrEmpty(goal.Anchor) ? targetCard.Name : $"{targetCard.Name} · {goal.Anchor}";
            bodyText = EmbedResolver.ExtractSection(raw, goal.Anchor);
            openTarget = () => editor.Model.Show(targetCard.Id, goal.Anchor);
        }

        if (bodyText.Length > 1200) bodyText = bodyText[..1200] + "…";
        DismissWikiPreview();

        var titleBtn = new Flat(Make.Words(title, Voice.Heading, 13.5, 600, Use.Link), title, () =>
        {
            DismissWikiPreview();
            openTarget();
        }) { HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false };

        var previewScroll = new ScrollViewer
        {
            Content = Make.Words(bodyText.Length == 0 ? "（空）" : bodyText, Voice.Text, 13, use: Use.Ink, leading: 1.55, lines: 40),
            MaxHeight = 190,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsTabStop = false,
        };

        var card = new Border
        {
            Width = 310,
            Child = Make.Column(6, titleBtn, Make.Hairline(), previewScroll),
            Background = Worn.Brush(Use.Raised),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 10)),
            Padding = new Thickness(12, 10, 12, 10),
            Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 24),
        };
        card.PointerExited += (_, _) => DismissWikiPreview();
        SetLeft(card, Math.Clamp(anchorPt.X - 20, 8, Math.Max(8, page.ActualWidth - 322)));
        SetTop(card, anchorPt.Y + 24 + 210 > page.ActualHeight ? Math.Max(8, anchorPt.Y - 220) : anchorPt.Y + 20);
        wikiPreview = card;
        Children.Add(card);
    }

    private void DismissWikiPreview()
    {
        if (wikiPreview is not { } old) return;
        wikiPreview = null;
        Children.Remove(old);
    }
}

/// <summary>链接就地改字和地址、表格右键菜单、图片右键菜单（改宽度、另存、换一张、外链放行）。</summary>
internal static class LinkAndTableMenus
{
    public static async Task EditLinkDialog(XamlRoot root, Editor editor, Link link, Action done)
    {
        var labelBox = new TextBox { Header = "文字", Text = link.Label ?? "", MinWidth = Menus.Wide(root, 340) };
        var urlBox = new TextBox { Header = "地址", Text = link.Anchor is { Length: > 0 } a ? $"{link.Target}#{a}" : link.Target, MinWidth = Menus.Wide(root, 340) };
        var dialog = Menus.Dialog(root, "修改链接", Make.Column(10, labelBox, urlBox));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("好", "取消");
        if (await Menus.Show(dialog) == ContentDialogResult.Primary && urlBox.Text.Trim().Length > 0)
        {
            editor.RewriteLink(link, labelBox.Text, urlBox.Text);
        }
        done();
    }

    public static MenuFlyoutSubItem TableSubMenu(Editor editor, int? atOffset = null) =>
        Menus.Sub("表格", Glyph.Table,
        [
            Menus.Item("上面加一行", Glyph.Up, () => editor.ApplyTable(new TableEdit.Action.InsertRow(TableEdit.Direction.Above), atOffset)),
            Menus.Item("下面加一行", Glyph.Down, () => editor.ApplyTable(new TableEdit.Action.InsertRow(TableEdit.Direction.Below), atOffset)),
            Menus.Item("左边加一列", null, () => editor.ApplyTable(new TableEdit.Action.InsertColumn(TableEdit.Direction.Left), atOffset)),
            Menus.Item("右边加一列", null, () => editor.ApplyTable(new TableEdit.Action.InsertColumn(TableEdit.Direction.Right), atOffset)),
            Menus.Split(),
            Menus.Sub("列对齐", null,
            [
                Menus.Item("左对齐", null, () => editor.ApplyTable(new TableEdit.Action.Align(TableEdit.Alignment.Left), atOffset)),
                Menus.Item("居中", null, () => editor.ApplyTable(new TableEdit.Action.Align(TableEdit.Alignment.Center), atOffset)),
                Menus.Item("右对齐", null, () => editor.ApplyTable(new TableEdit.Action.Align(TableEdit.Alignment.Right), atOffset)),
                Menus.Item("默认", null, () => editor.ApplyTable(new TableEdit.Action.Align(TableEdit.Alignment.None), atOffset)),
            ]),
            Menus.Item("上移这一行", null, () => editor.ApplyTable(new TableEdit.Action.MoveRow(TableEdit.Direction.Up), atOffset)),
            Menus.Item("下移这一行", null, () => editor.ApplyTable(new TableEdit.Action.MoveRow(TableEdit.Direction.Down), atOffset)),
            Menus.Item("左移这一列", null, () => editor.ApplyTable(new TableEdit.Action.MoveColumn(TableEdit.Direction.Left), atOffset)),
            Menus.Item("右移这一列", null, () => editor.ApplyTable(new TableEdit.Action.MoveColumn(TableEdit.Direction.Right), atOffset)),
            Menus.Split(),
            Menus.Item("删除这一行", Glyph.Bin, () => editor.ApplyTable(new TableEdit.Action.RemoveRow(), atOffset), Use.Bad),
            Menus.Item("删除这一列", Glyph.Bin, () => editor.ApplyTable(new TableEdit.Action.RemoveColumn(), atOffset), Use.Bad),
            Menus.Item("删除整张表", Glyph.Bin, () => editor.DeleteTable(atOffset), Use.Bad),
        ]);

    public static IEnumerable<MenuFlyoutItemBase?> ImageMenuItems(
        MainWindow window,
        Hands hands,
        Editor editor,
        Picture picture,
        int rowStartOffset,
        Action<string> openPhoto,
        Action restoreFocus)
    {
        var link = editor.LinkAt(rowStartOffset, picture.Target);
        if (picture.IsRemoteBlocked)
        {
            yield return Menus.Item("取这一张", Glyph.PutDown, () => editor.Pictures.AllowOnce(picture.Target));
            if (picture.RemoteHost.Length > 0)
            {
                yield return Menus.Item($"“{picture.RemoteHost}”的图都取", Glyph.Globe, () => editor.Model.AllowImageDomain(picture.RemoteHost));
            }
            yield return Menus.Item("拷贝图片地址", Glyph.Copy, () => Copier.Put(picture.Target));
            yield break;
        }

        if (!picture.IsInk) yield return Menus.Item("放大看", Glyph.Look, () => openPhoto(picture.Target));
        yield return Menus.Item("拷贝地址", Glyph.Copy, () => Copier.Put(picture.Target));

        if (!editor.IsLocked && link is not null)
        {
            yield return Menus.Sub("改宽度", Glyph.Image,
            [
                Menus.Toggle("小（240）", picture.RequestedWidth == 240, () => editor.SetImageWidth(link, 240)),
                Menus.Toggle("中（420）", picture.RequestedWidth == 420, () => editor.SetImageWidth(link, 420)),
                Menus.Toggle("大（640）", picture.RequestedWidth == 640, () => editor.SetImageWidth(link, 640)),
                Menus.Toggle("原始大小", picture.RequestedWidth is null, () => editor.SetImageWidth(link, null)),
                Menus.Split(),
                Menus.Item("自定义宽度…", Glyph.Edit, () => _ = editor.Model.Attempt(async () =>
                {
                    var cur = (picture.RequestedWidth ?? (int)Math.Round(picture.Width)).ToString(CultureInfo.InvariantCulture);
                    if (await Menus.AskName(hands.Root, "图片宽度（像素）", cur) is { } raw &&
                        int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var px) && px is >= 40 and <= 2400)
                    {
                        editor.SetImageWidth(link, px);
                    }
                    restoreFocus();
                })),
            ]);
            yield return Menus.Item("改说明和地址…", Glyph.Edit, () => _ = EditLinkDialog(hands.Root, editor, link, restoreFocus));
            yield return Menus.Item("换一张…", Glyph.Swap, () => _ = editor.Model.Attempt(async () =>
            {
                var picked = await Platform.PickImages(window);
                if (picked is [var first, ..])
                {
                    var data = await File.ReadAllBytesAsync(first);
                    var folder = editor.Card.Folder.Length == 0 ? "图片" : $"{editor.Card.Folder}/图片";
                    var attached = await editor.Model.Library.Attach(data, Path.GetFileName(first), folder, editor.Card.Place);
                    var rel = Links.Picture(attached, editor.Card.Path);
                    var relLink = Analysis.Analyze(rel).Links.FirstOrDefault();
                    editor.RewriteLink(link, link.Label ?? "", relLink?.Target ?? attached);
                    editor.RefreshPictures();
                }
                restoreFocus();
            }));
        }

        if (editor.Pictures.Find(picture.Target) is { } sight)
        {
            yield return Menus.Item("另存为…", Glyph.PutDown, () => _ = editor.Model.Attempt(async () =>
            {
                var ext = Path.GetExtension(sight.Path);
                if (ext.Length == 0) ext = ".png";
                var suggested = Path.GetFileName(sight.Path);
                if (suggested.Length == 0) suggested = "image" + ext;
                if (await Platform.PickSave(window, suggested, ext) is { } dest)
                {
                    await File.WriteAllBytesAsync(dest, sight.Data);
                    hands.Good($"已保存：{Path.GetFileName(dest)}");
                }
            }));
            if (!picture.Target.Contains("://", StringComparison.Ordinal))
            {
                yield return Menus.Item("在资源管理器里显示", Glyph.Folder, () => _ = hands.Reveal(new Where(editor.Card.Place, sight.Path)));
            }
        }
    }
}
