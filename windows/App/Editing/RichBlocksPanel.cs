using System.Globalization;
using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;

namespace Markio.Ui.Editing;

/// <summary>正文顶部的属性表就地编辑，以及文档里的三层嵌入（<c>![[甲#节]]</c>）与按属性查（<c>```查询</c> 表、清单、可拖列看板）。</summary>
internal sealed partial class RichBlocksPanel : StackPanel
{
    private readonly Editor editor;
    private readonly Hands hands;
    private readonly Border contextHolder = new();
    private readonly Border propsHolder = new();
    private readonly Border richHolder = new();
    private CancellationTokenSource? refreshing;
    private string lastRenderedSource = "";
    private bool propsExpanded = true;
    private bool didInitPropsExpand;
    private bool richExpanded = true;

    public RichBlocksPanel(Editor editor, Hands hands)
    {
        (this.editor, this.hands) = (editor, hands);
        Spacing = 0;
        Children.Add(contextHolder);
        Children.Add(propsHolder);
        Children.Add(richHolder);
        editor.Changed += ScheduleRefresh;
        editor.Model.Changed += ScheduleRefresh;
        RefreshNow();
    }

    public void Leave()
    {
        refreshing?.Cancel();
        editor.Changed -= ScheduleRefresh;
        editor.Model.Changed -= ScheduleRefresh;
    }

    private void ScheduleRefresh()
    {
        if (editor.IsClosed || editor.IsComposing) return;
        var text = editor.Draft.Text;
        if (text == lastRenderedSource) return;
        refreshing?.Cancel();
        var mine = refreshing = new CancellationTokenSource();
        _ = DebouncedRefresh(mine.Token);
    }

    private async Task DebouncedRefresh(CancellationToken token)
    {
        try
        {
            await Task.Delay(260, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!token.IsCancellationRequested && !editor.IsClosed) RefreshNow();
    }

    public void RefreshNow()
    {
        if (!editor.Card.IsDoc || editor.Mode == ViewMode.Source || editor.IsDim)
        {
            contextHolder.Child = null;
            propsHolder.Child = null;
            richHolder.Child = null;
            return;
        }
        var text = lastRenderedSource = editor.Draft.Text;
        var about = Analysis.Analyze(text);
        if (!didInitPropsExpand && about.Front is { Fields.Count: > 0 } initFront)
        {
            didInitPropsExpand = true;
            propsExpanded = initFront.Fields.Count <= 4;
        }
        contextHolder.Child = editor.Card.IsLoose ? null : BuildContextHeader(about.Front);
        propsHolder.Child = BuildPropsBar(about.Front);
        _ = BuildEmbedsAndQueries(text, about);
    }

    private UIElement BuildContextHeader(FrontMatter? front)
    {
        var card = editor.Card;
        var folder = System.IO.Path.GetDirectoryName(card.Path)?.Replace('\\', '/') ?? "";
        var folderDisplay = folder.Length > 0 ? folder.Replace("/", " / ", StringComparison.Ordinal) : (editor.Model.PlaceOf(card.Place)?.Name ?? "");
        var book = editor.Model.Books.FirstOrDefault(b => b.Place == card.Place && b.Folder == folder);

        UIElement? crumb = folderDisplay.Length > 0
            ? new Flat(
                Make.Row(4, Make.Icon(book is not null ? Glyph.Shelf : Glyph.Folder, 12, Use.Ink2), Make.Words(folderDisplay, Voice.Ui, 12, 500, Use.Ink2))
                    .With(r => r.Margin = new Thickness(7, 3, 7, 3)),
                $"回到 {folderDisplay}",
                () =>
                {
                    if (book is not null) hands.Go(new Section.OfBook(book.Id));
                    else
                    {
                        hands.Run(Does.Files);
                        var own = new Where(card.Place, card.Path);
                        editor.Model.Side.Tree.Expose(own.Above!);
                        editor.Model.Side.Tree.Reveal(own);
                    }
                })
            {
                CornerRadius = new CornerRadius(5), AllowFocusOnInteraction = false,
            }
            : null;

        var left = Make.Row(6, crumb, card.IsPinned ? Make.Icon(Glyph.Pin, 11.5, Use.Accent) : null, DocColorVisuals.Dot(card.Color));
        var right = Make.Row(6);

        if (!editor.IsLocked && (front is null || front.Fields.Count == 0))
        {
            right.Children.Add(Press.Quiet("+ 属性", () => _ = AddPropertyDialog()));
        }

        if (!editor.IsLocked && !hands.Memory.ShowsTopFormatBar)
        {
            var insertChip = Press.Chip("+ 插入", () => { });
            insertChip.Click += (_, _) =>
            {
                var items = new List<MenuFlyoutItemBase?>
                {
                    Menus.Item("表格…", Glyph.Table, () => TableGridFlyout.Show(insertChip, (r, c) => hands.InsertTable(r, c))),
                };
                foreach (var act in Acts.Headings.Take(3).Concat(Acts.Blocks).Concat(Acts.Extras).Concat(Acts.Inserts.Where(a => a.Name != "表格")))
                {
                    items.Add(Menus.Item(act.Name, act.Glyph, () => hands.Run(act), keys: act.Label));
                }
                Menus.Of([.. items]).ShowAt(insertChip, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
            };
            right.Children.Add(insertChip);
        }

        var hasServer = editor.Model.ServerSiteOf(card.Place) is not null;
        right.Children.Add(Press.Chip(hasServer ? "公开" : "发布", () => hands.Run(hasServer ? Does.ServerPublishNote : Does.PublishPreview)));

        var bar = Make.Line("*,Auto", 8, left, right);
        bar.Padding = new Thickness(16, 4, 16, 4);
        return new Border
        {
            Child = bar,
            Background = Worn.Brush(Use.Page),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(0, 0, 0, 0.5),
        };
    }

    // MARK: - 属性表（点一下就地改，支持折叠为单行摘要，用 Edits.SetField）

    private UIElement? BuildPropsBar(FrontMatter? front)
    {
        if (front is null || front.Fields.Count == 0) return null;
        var toggleHead = new Flat(
            Make.Row(5, SideRow.Arrow(propsExpanded, Use.Ink2, 11), Make.Words($"属性 ({front.Fields.Count})", Voice.Ui, 12, 600, Use.Ink2))
                .With(r => r.Margin = new Thickness(4, 2, 6, 2)),
            $"属性 ({front.Fields.Count})",
            () =>
            {
                propsExpanded = !propsExpanded;
                propsHolder.Child = BuildPropsBar(front);
            })
        {
            CornerRadius = new CornerRadius(5), AllowFocusOnInteraction = false,
        };

        var summaryRow = Make.Row(6);
        if (!propsExpanded)
        {
            foreach (var f in front.Fields.Take(5))
            {
                summaryRow.Children.Add(new Border
                {
                    Child = Make.Words($"{f.Key}: {FormatFrontScalar(f.Value)}", Voice.Ui, 11.5, use: Use.Ink2),
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = new CornerRadius(999),
                    Background = Worn.Brush(Use.Page),
                });
            }
        }

        Flat? addBtn = editor.IsLocked ? null : Flat.SmallIcon(Glyph.Add, "添加属性", () => _ = AddPropertyDialog(), 13);
        var headerLine = Make.Line("Auto,*,Auto", 6, toggleHead, summaryRow, addBtn);

        var rows = Make.Column(4, headerLine);
        if (propsExpanded)
        {
            foreach (var field in front.Fields)
            {
                rows.Children.Add(BuildFieldRow(field));
            }
        }
        return new Border
        {
            Child = rows,
            Background = Worn.Brush(Use.Sunk),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 5, 14, propsExpanded ? 8 : 5),
        };
    }

    private Grid BuildFieldRow(FrontField field)
    {
        var keyLabel = Make.Words(field.Key, Voice.Ui, 12.5, 600, Use.Ink2);
        var valueControl = BuildFieldValueEditor(field.Key, field.Value);
        Flat? deleteBtn = editor.IsLocked ? null : Flat.Icon(Glyph.Close, $"删除属性 {field.Key}", () => editor.RemoveFrontField(field.Key), 13, Use.Ink3)
            .With(b => (b.Width, b.Height, b.AllowFocusOnInteraction) = (22, 22, false));
        return Make.Line("96,*,Auto", 8, keyLabel, valueControl, deleteBtn);
    }

    private UIElement BuildFieldValueEditor(string key, FrontValue val)
    {
        var keyLower = key.ToLowerInvariant();
        if (keyLower == "color")
        {
            var curColor = val is FrontValue.Text(var cs) ? DocColorExtensions.ParseTag(cs) : null;
            var palette = Make.Row(6);
            foreach (var dc in Enum.GetValues<DocColor>())
            {
                var dot = new Ellipse
                {
                    Width = 14, Height = 14,
                    Fill = Worn.Brush(DocColorVisuals.ToneOf(dc)),
                    Stroke = Worn.Brush(curColor == dc ? Use.Ink : Use.Line),
                    StrokeThickness = curColor == dc ? 2 : 1,
                };
                palette.Children.Add(new Flat(dot.With(d => d.Margin = new Thickness(3)), dc.ToTag(), () =>
                {
                    if (editor.IsLocked) return;
                    if (curColor == dc) editor.RemoveFrontField(key);
                    else editor.SetFrontField(key, new FrontValue.Text(dc.ToTag()));
                }) { AllowFocusOnInteraction = false });
            }
            return palette;
        }

        if (val is FrontValue.Bool(var flag))
        {
            return new Flat(
                Make.Words(flag ? "是" : "否", Voice.Ui, 12.5, 600, flag ? Use.Accent : Use.Ink2).With(t => t.Margin = new Thickness(8, 2, 8, 2)),
                $"{key}：{(flag ? "是" : "否")}",
                () => { if (!editor.IsLocked) editor.SetFrontField(key, new FrontValue.Bool(!flag)); })
            {
                Background = Worn.Brush(Use.Raised), CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false,
            };
        }

        var textVal = FormatFrontScalar(val);
        if (CalendarDay.Parse(textVal) is { } parsedDay || keyLower is "date" or "日期" or "日子" or "due")
        {
            var day = CalendarDay.Parse(textVal) ?? AppModel.TodayCalendarDay();
            var picker = new CalendarDatePicker
            {
                Date = new DateTimeOffset(day.Year, day.Month, day.Day, 0, 0, 0, TimeSpan.Zero),
                DateFormat = "{year.full}-{month.integer(2)}-{day.integer(2)}",
                IsEnabled = !editor.IsLocked,
                MinHeight = 26,
                Padding = new Thickness(6, 2, 6, 2),
            };
            picker.DateChanged += (_, args) =>
            {
                if (args.NewDate is not { } picked) return;
                var next = new CalendarDay(picked.Year, picked.Month, picked.Day).Formatted;
                if (next != textVal) editor.SetFrontField(key, new FrontValue.Text(next));
            };
            return picker;
        }

        if (val is FrontValue.List(var items) || keyLower is "tags" or "tag" or "标签")
        {
            var list = val switch
            {
                FrontValue.List(var arr) => arr.ToList(),
                FrontValue.Text(var s) when s.Length > 0 => [s],
                _ => [],
            };
            var row = Make.Row(4);
            foreach (var item in list)
            {
                var chip = Make.Row(3,
                    Make.Words(item, Voice.Ui, 12, use: Use.WashInk),
                    editor.IsLocked ? null : Flat.Icon(Glyph.Close, $"去掉 {item}", () =>
                    {
                        var next = list.Where(x => x != item).ToList();
                        editor.SetFrontField(key, new FrontValue.List([.. next]));
                    }, 11, Use.WashInk).With(b => (b.Width, b.Height) = (16, 16)));
                row.Children.Add(new Border
                {
                    Child = chip, Background = Worn.Brush(Use.Wash), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 4, 2),
                });
            }
            if (!editor.IsLocked)
            {
                row.Children.Add(Flat.Icon(Glyph.Add, "加一项", () => _ = editor.Model.Attempt(async () =>
                {
                    if (await Menus.AskName(hands.Root, key, "") is { } added)
                    {
                        var next = list.ToList();
                        if (!next.Contains(added)) next.Add(added);
                        editor.SetFrontField(key, new FrontValue.List([.. next]));
                    }
                }), 13, Use.Ink2).With(b => (b.Width, b.Height) = (22, 22)));
            }
            return row;
        }

        return new Flat(
            Make.Words(textVal.Length == 0 ? "（空）" : textVal, Voice.Ui, 12.5, use: textVal.Length == 0 ? Use.Ink3 : Use.Ink).With(t => t.Margin = new Thickness(6, 2, 6, 2)),
            $"{key}：{textVal}",
            () =>
            {
                if (editor.IsLocked) return;
                _ = EditScalarFieldDialog(key, val, textVal);
            })
        {
            HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false,
        };
    }

    private async Task EditScalarFieldDialog(string key, FrontValue original, string currentText)
    {
        var field = new TextBox { Text = currentText, MinWidth = Menus.Wide(hands.Root, 320) };
        var dialog = Menus.Dialog(hands.Root, key, field);
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("好", "取消");
        if (await Menus.Show(dialog) != ContentDialogResult.Primary) return;
        var raw = field.Text.Trim();
        FrontValue next = original is FrontValue.Number && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            ? new FrontValue.Number(num)
            : raw.Equals("true", StringComparison.OrdinalIgnoreCase) ? new FrontValue.Bool(true)
            : raw.Equals("false", StringComparison.OrdinalIgnoreCase) ? new FrontValue.Bool(false)
            : new FrontValue.Text(raw);
        editor.SetFrontField(key, next);
    }

    private async Task AddPropertyDialog()
    {
        var keyBox = new TextBox { Header = "名字", PlaceholderText = "status / date / pinned / color", MinWidth = Menus.Wide(hands.Root, 320) };
        var valBox = new TextBox { Header = "值", PlaceholderText = "进行中 / 2026-12-25 / true", MinWidth = Menus.Wide(hands.Root, 320) };
        var kindCombo = new ComboBox
        {
            Header = "类型",
            ItemsSource = new[] { "文字", "是否", "日子", "标签列表", "数字" },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var dialog = Menus.Dialog(hands.Root, "添加属性", Make.Column(10, keyBox, kindCombo, valBox));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("好", "取消");
        if (await Menus.Show(dialog) != ContentDialogResult.Primary) return;
        var k = keyBox.Text.Trim();
        if (k.Length == 0) return;
        var vRaw = valBox.Text.Trim();
        FrontValue val = kindCombo.SelectedIndex switch
        {
            1 => new FrontValue.Bool(vRaw is "是" or "true" or "1" or ""),
            2 => new FrontValue.Text(CalendarDay.Parse(vRaw)?.Formatted ?? AppModel.TodayCalendarDay().Formatted),
            3 => new FrontValue.List([.. vRaw.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]),
            4 when double.TryParse(vRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => new FrontValue.Number(n),
            _ => new FrontValue.Text(vRaw),
        };
        editor.SetFrontField(k, val);
    }

    private static string FormatFrontScalar(FrontValue val) => val switch
    {
        FrontValue.Bool(var b) => b ? "是" : "否",
        FrontValue.Number(var n) => n.ToString(CultureInfo.InvariantCulture),
        FrontValue.Text(var s) => s,
        FrontValue.Raw(var r) => r,
        FrontValue.List(var l) => string.Join(", ", l),
        _ => "",
    };

    // MARK: - 嵌入展开（最多三层，防自环）与 ```查询（表 / 清单 / 看板拖列改属性）

    private async Task BuildEmbedsAndQueries(string text, Analysis about)
    {
        var queryBlocks = ExtractQueryBlocks(text, about);
        var hasNoteEmbeds = about.Links.Any(l => l.Kind == LinkKind.Embed && !l.IsExternal && (l.Target.Length == 0 || Paths.IsDoc(l.Target) || !l.Target.Contains('.')));
        if (queryBlocks.Count == 0 && !hasNoteEmbeds)
        {
            richHolder.Child = null;
            return;
        }

        var cardsInPlace = editor.Model.Docs.Where(c => c.Place == editor.Card.Place).ToList();
        var catalog = new Catalog(cardsInPlace.Select(c => c.Path));
        var docTexts = new Dictionary<string, string>(StringComparer.Ordinal);

        if (hasNoteEmbeds)
        {
            foreach (var c in cardsInPlace)
            {
                if (editor.Model.EditorOf(c.Id) is { } openEd) docTexts[c.Path] = openEd.Draft.Text;
                else if (await editor.Model.Attempt(() => editor.Model.Library.Open(c.Id, isQuiet: true)) is { } opened) docTexts[c.Path] = opened.Text;
            }
        }

        if (editor.IsClosed || editor.Draft.Text != text) return;

        var embeds = hasNoteEmbeds
            ? EmbedResolver.ResolveEmbeds(text, editor.Card.Path, catalog, p => docTexts.GetValueOrDefault(p))
            : [];

        if (embeds.Count == 0 && queryBlocks.Count == 0)
        {
            richHolder.Child = null;
            return;
        }

        var deck = Make.Column(10);
        foreach (var (_, note) in embeds.OrderBy(kv => kv.Key.Start))
        {
            deck.Children.Add(RenderEmbeddedNote(note, 1));
        }

        if (queryBlocks.Count > 0)
        {
            var entries = editor.Model.Docs.Select(c => new PropQuery.DocEntry(c.Path, c.AllProps)).ToList();
            var today = AppModel.TodayCalendarDay().Formatted;
            foreach (var queryCode in queryBlocks)
            {
                var eval = PropQuery.Run(queryCode, entries, today);
                deck.Children.Add(RenderQueryEvaluation(eval));
            }
        }

        var totalCount = embeds.Count + queryBlocks.Count;
        var toggleBtn = new Flat(
            Make.Row(5, SideRow.Arrow(richExpanded, Use.Ink2, 11), Make.Words($"嵌入与查询 ({totalCount})", Voice.Ui, 12, 600, Use.Ink2))
                .With(r => r.Margin = new Thickness(4, 2, 6, 2)),
            $"嵌入与查询 ({totalCount})",
            () =>
            {
                richExpanded = !richExpanded;
                RefreshNow();
            })
        {
            HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(5), AllowFocusOnInteraction = false,
        };

        var outer = Make.Column(richExpanded ? 8 : 0, toggleBtn);
        if (richExpanded)
        {
            outer.Children.Add(Rows.Scroll(deck).With(s => s.MaxHeight = 220));
        }

        richHolder.Child = new Border
        {
            Child = outer,
            Background = Worn.Brush(Use.Page),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 5, 14, richExpanded ? 10 : 5),
        };
    }

    private static List<string> ExtractQueryBlocks(string text, Analysis about)
    {
        var list = new List<string>();
        foreach (var block in about.Blocks)
        {
            if (block.Kind != BlockKind.Code) continue;
            var raw = text[block.Range.Start..block.Range.End];
            var lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            if (lines.Length < 2) continue;
            var head = lines[0].TrimStart();
            if (!head.StartsWith("```", StringComparison.Ordinal) && !head.StartsWith("~~~", StringComparison.Ordinal)) continue;
            var lang = head.TrimStart('`', '~').Trim();
            if (lang is "查询" or "query")
            {
                var hasClose = lines[^1].Trim().StartsWith("```", StringComparison.Ordinal) || lines[^1].Trim().StartsWith("~~~", StringComparison.Ordinal);
                list.Add(string.Join("\n", lines.Skip(1).Take(lines.Length - (hasClose ? 2 : 1))));
            }
        }
        return list;
    }

    private Border RenderEmbeddedNote(EmbeddedNote note, int depth)
    {
        var heading = note.Anchor is { Length: > 0 } a ? $"{note.Title} · {a}" : note.Title;
        var titleBtn = new Flat(Make.Words(heading, Voice.Heading, 13.5, 600, Use.Link), heading, () =>
        {
            if (editor.Model.Docs.FirstOrDefault(c => c.Place == editor.Card.Place && c.Path == note.Path) is { } target)
            {
                editor.Model.Show(target.Id, note.Anchor);
            }
        }) { HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false };

        var snippet = note.Body.Length > 360 ? note.Body[..360] + "…" : note.Body;
        var col = Make.Column(4, titleBtn, Make.Words(snippet, Voice.Text, 13, use: Use.Ink, leading: 1.5, lines: 8));
        if (depth < EmbedResolver.MaxDepth)
        {
            foreach (var child in note.Nested) col.Children.Add(RenderEmbeddedNote(child, depth + 1));
        }
        return new Border
        {
            Child = col,
            BorderBrush = Worn.Brush(Use.Accent),
            BorderThickness = new Thickness(2.5, 0, 0, 0),
            Padding = new Thickness(12, 4, 8, 4),
            Margin = new Thickness(depth > 1 ? 8 : 0, 2, 0, 2),
        };
    }

    private Border RenderQueryEvaluation(PropQuery.Evaluation eval)
    {
        if (eval.ErrorLine is { } errLine)
        {
            return new Border
            {
                Child = Make.Words($"查询第 {errLine} 行写得不对", Voice.Ui, 12.5, use: Use.Bad),
                Background = Worn.Brush(Use.NeedWash),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
            };
        }

        var cardsByPath = editor.Model.Docs.GroupBy(c => c.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        UIElement body = eval.Layout switch
        {
            PropQuery.LayoutKind.Board when eval.GroupBy is { } groupField => RenderKanbanBoard(eval, groupField, cardsByPath),
            PropQuery.LayoutKind.List => RenderQueryList(eval, cardsByPath),
            _ => RenderQueryTable(eval, cardsByPath),
        };

        return new Border
        {
            Child = body,
            Background = Worn.Brush(Use.Sunk),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 8)),
            Padding = new Thickness(10, 8, 10, 8),
        };
    }

    private StackPanel RenderQueryList(PropQuery.Evaluation eval, IReadOnlyDictionary<string, DocCard> cardsByPath)
    {
        var col = Make.Column(3);
        if (eval.Paths.Count == 0)
        {
            col.Children.Add(Make.Words("没有符合条件的文档", Voice.Ui, 12.5, use: Use.Ink3));
            return col;
        }
        foreach (var path in eval.Paths)
        {
            var title = cardsByPath.TryGetValue(path, out var card) ? card.Name : Paths.Stem(path);
            col.Children.Add(new Flat(
                Make.Row(6, Make.Icon(Glyph.Doc, 14, Use.Ink2), Make.Words(title, Voice.Ui, 13, 500, Use.Link)).With(r => r.Margin = new Thickness(4, 3, 4, 3)),
                title,
                () => { if (cardsByPath.TryGetValue(path, out var c)) editor.Model.Show(c.Id); })
            {
                HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false,
            });
        }
        return col;
    }

    private StackPanel RenderQueryTable(PropQuery.Evaluation eval, IReadOnlyDictionary<string, DocCard> cardsByPath)
    {
        var cols = eval.Columns.Count > 0 ? eval.Columns : ["状态", "日期"];
        var widths = string.Join(',', new[] { "1.4*" }.Concat(cols.Select(_ => "*")));
        var stack = Make.Column(4);
        stack.Children.Add(Make.Line(widths, 8, [Make.Words("文档", Voice.Ui, 12, 600, Use.Ink2), .. cols.Select(c => Make.Words(c, Voice.Ui, 12, 600, Use.Ink2))]));
        stack.Children.Add(Make.Hairline());
        foreach (var path in eval.Paths)
        {
            cardsByPath.TryGetValue(path, out var card);
            var docBtn = new Flat(Make.Words(card?.Name ?? Paths.Stem(path), Voice.Ui, 12.5, 500, Use.Link), path, () =>
            {
                if (card is not null) editor.Model.Show(card.Id);
            }) { HorizontalAlignment = HorizontalAlignment.Left, AllowFocusOnInteraction = false };
            var cells = new List<UIElement?> { docBtn };
            foreach (var colName in cols)
            {
                var propText = card is not null && card.AllProps.TryGetValue(colName, out var fv) ? FormatFrontScalar(fv) : "—";
                cells.Add(Make.Words(propText, Voice.Ui, 12.5, use: Use.Ink2));
            }
            stack.Children.Add(Make.Line(widths, 8, [.. cells]));
        }
        return stack;
    }

    private const string KanbanDragDocFormat = "Markio.KanbanDocPath";

    private ScrollViewer RenderKanbanBoard(PropQuery.Evaluation eval, string groupBy, IReadOnlyDictionary<string, DocCard> cardsByPath)
    {
        var boardRow = Make.Row(10);
        var allColumnKeys = eval.Groups.Select(g => g.Key).ToList();

        foreach (var group in eval.Groups)
        {
            var colStack = Make.Column(6);
            var colTitle = group.Key.Length == 0 ? "未填" : group.Key;
            colStack.Children.Add(Make.Line("*,Auto", 6,
                Make.Words(colTitle, Voice.Ui, 12.5, 600, Use.Ink),
                Make.Digits($"{group.Paths.Count}", 11.5, Use.Ink3)));

            foreach (var path in group.Paths)
            {
                cardsByPath.TryGetValue(path, out var card);
                var cardTitle = card?.Name ?? Paths.Stem(path);
                var cardBtn = new Flat(
                    Make.Words(cardTitle, Voice.Ui, 13, 500, lines: 2).With(t => t.Margin = new Thickness(8, 6, 8, 6)),
                    cardTitle,
                    () => { if (card is not null) editor.Model.Show(card.Id); })
                {
                    Background = Worn.Brush(Use.Raised),
                    BorderBrush = Worn.Brush(Use.Line),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    AllowFocusOnInteraction = false,
                    CanDrag = card is not null && editor.Model.CanWrite(card),
                };
                if (card is not null && editor.Model.CanWrite(card))
                {
                    cardBtn.DragStarting += (_, args) =>
                    {
                        args.Data.SetData(KanbanDragDocFormat, path);
                        args.Data.RequestedOperation = DataPackageOperation.Move;
                    };
                    var otherCols = allColumnKeys.Where(k => k != group.Key).ToList();
                    if (otherCols.Count > 0)
                    {
                        Menus.Context(cardBtn, () => Menus.Of([.. otherCols.Select(destKey =>
                            Menus.Item($"移到“{(destKey.Length == 0 ? "未填" : destKey)}”", Glyph.Move, () =>
                            {
                                _ = editor.Model.SetDocField(card.Id, groupBy, destKey.Length == 0 ? null : new FrontValue.Text(destKey));
                            }))]));
                    }
                }
                colStack.Children.Add(cardBtn);
            }

            var columnBox = new Border
            {
                Width = 186,
                Child = colStack,
                Background = Worn.Brush(Use.Page),
                BorderBrush = Worn.Brush(Use.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 8, 8, 8),
                AllowDrop = true,
            };
            var targetColKey = group.Key;
            columnBox.DragOver += (_, args) =>
            {
                if (!args.DataView.Contains(KanbanDragDocFormat)) return;
                args.AcceptedOperation = DataPackageOperation.Move;
                args.Handled = true;
            };
            columnBox.Drop += async (_, args) =>
            {
                if (!args.DataView.Contains(KanbanDragDocFormat)) return;
                args.Handled = true;
                var wait = args.GetDeferral();
                try
                {
                    if (await args.DataView.GetDataAsync(KanbanDragDocFormat) is string draggedPath &&
                        cardsByPath.TryGetValue(draggedPath, out var draggedCard))
                    {
                        await editor.Model.SetDocField(draggedCard.Id, groupBy, targetColKey.Length == 0 ? null : new FrontValue.Text(targetColKey));
                    }
                }
                finally
                {
                    wait.Complete();
                }
            };
            boardRow.Children.Add(columnBox);
        }

        return new ScrollViewer
        {
            Content = boardRow,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            IsTabStop = false,
        };
    }
}

/// <summary>“插入 -> 查询”可视化条件构造框，不用记语法。</summary>
internal static class QueryBuilderDialog
{
    public static async Task Show(XamlRoot root, Editor editor, Action restoreFocus)
    {
        var allPropKeys = editor.Model.Docs.SelectMany(d => d.AllProps.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var layoutCombo = new ComboBox { Header = "排法", ItemsSource = new[] { "表", "清单", "看板" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var groupBox = new TextBox { Header = "看板分组属性", PlaceholderText = allPropKeys.FirstOrDefault() ?? "状态", Visibility = Visibility.Collapsed };
        var folderBox = new TextBox { Header = "来自文件夹", PlaceholderText = "留空查全部" };
        var fieldBox = new TextBox { Header = "属性名", PlaceholderText = allPropKeys.FirstOrDefault() ?? "状态" };
        var opCombo = new ComboBox { Header = "条件", ItemsSource = new[] { "不限", "=", "!=", "包含", ">=", "<=", "有此属性", "没有此属性" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var valBox = new TextBox { Header = "对比值", PlaceholderText = "进行中 / 今天" };
        var colsBox = new TextBox { Header = "显示列（空格隔开）", PlaceholderText = "状态 日期" };
        var sortBox = new TextBox { Header = "按哪个属性排序", PlaceholderText = "日期" };
        var descCheck = new CheckBox { Content = "倒序" };
        var previewLabel = Make.Digits("", 12.5, Use.Ink2);

        string ComposeQuery()
        {
            var lines = new List<string>();
            switch (layoutCombo.SelectedIndex)
            {
                case 1: lines.Add("清单"); break;
                case 2:
                    var gb = groupBox.Text.Trim();
                    lines.Add($"看板 {(gb.Length == 0 ? "状态" : gb)}");
                    break;
                default:
                    var cols = colsBox.Text.Trim();
                    lines.Add(cols.Length > 0 ? $"列 {cols}" : "表");
                    break;
            }
            if (folderBox.Text.Trim() is { Length: > 0 } folder) lines.Add($"来自 {folder}");
            if (fieldBox.Text.Trim() is { Length: > 0 } key && opCombo.SelectedIndex > 0)
            {
                var rhs = valBox.Text.Trim();
                var quoted = rhs.Contains(' ') ? $"\"{rhs}\"" : rhs;
                switch (opCombo.SelectedIndex)
                {
                    case 1 when rhs.Length > 0: lines.Add($"{key} = {quoted}"); break;
                    case 2 when rhs.Length > 0: lines.Add($"{key} != {quoted}"); break;
                    case 3 when rhs.Length > 0: lines.Add($"{key} 包含 {quoted}"); break;
                    case 4 when rhs.Length > 0: lines.Add($"{key} >= {quoted}"); break;
                    case 5 when rhs.Length > 0: lines.Add($"{key} <= {quoted}"); break;
                    case 6: lines.Add(key); break;
                    case 7: lines.Add($"没有 {key}"); break;
                }
            }
            if (sortBox.Text.Trim() is { Length: > 0 } sortKey)
            {
                lines.Add(descCheck.IsChecked == true ? $"排序 {sortKey} 倒" : $"排序 {sortKey}");
            }
            return string.Join("\n", lines);
        }

        void RefreshPreview()
        {
            groupBox.Visibility = layoutCombo.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            colsBox.Visibility = layoutCombo.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            var entries = editor.Model.Docs.Select(c => new PropQuery.DocEntry(c.Path, c.AllProps)).ToList();
            var eval = PropQuery.Run(ComposeQuery(), entries, AppModel.TodayCalendarDay().Formatted);
            previewLabel.Text = eval.ErrorLine is { } err ? $"第 {err} 行有误" : $"命中 {eval.Paths.Count} 篇";
        }

        layoutCombo.SelectionChanged += (_, _) => RefreshPreview();
        opCombo.SelectionChanged += (_, _) => RefreshPreview();
        descCheck.Checked += (_, _) => RefreshPreview();
        descCheck.Unchecked += (_, _) => RefreshPreview();
        foreach (var tb in (TextBox[])[groupBox, folderBox, fieldBox, valBox, colsBox, sortBox]) tb.TextChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        var form = Make.Column(10,
            layoutCombo, groupBox, colsBox, folderBox,
            Make.Line("*,110,*", 8, fieldBox, opCombo, valBox),
            Make.Line("*,Auto", 10, sortBox, descCheck.With(c => c.VerticalAlignment = VerticalAlignment.Bottom)),
            previewLabel);
        form.MinWidth = Menus.Wide(root, 420);

        var dialog = Menus.Dialog(root, "插入查询", Rows.Scroll(form));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("插入", "取消");
        if (await Menus.Show(dialog) == ContentDialogResult.Primary)
        {
            var block = $"```查询\n{ComposeQuery()}\n```\n";
            editor.Insert(block);
        }
        restoreFocus();
    }
}
