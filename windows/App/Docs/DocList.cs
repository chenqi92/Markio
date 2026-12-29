using Markio.Design;
using Markio.Ui.Side;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Markio.Ui;

/// <summary>一列文档：全部的，或者某个文集（按子文件夹分章、三种排序、拖放写 order）、来源、标签里的。</summary>
internal sealed partial class DocList : IPane
{
    private const string ChapterDragFormat = "Markio.BookOrderDoc";

    private readonly AppModel model;
    private readonly Section section;
    private readonly ListPane pane;
    private readonly Flat? syncSettings;
    private readonly Flat? attachmentsBtn;
    private readonly Flat? bookExportBtn;
    private readonly Flat? sortBtn;
    private readonly Flat add;
    private readonly HashSet<string> collapsedChapters = new(StringComparer.Ordinal);
    private DocId? on;

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public DocList(AppModel model, Section section, AddPlace? adder = null, MainWindow? window = null)
    {
        (this.model, this.section) = (model, section);
        syncSettings = adder is not null && section is Section.OfPlace
            ? Flat.SmallIcon(Glyph.Filter, "同步设置", () =>
            {
                if (section is Section.OfPlace p && model.PlaceOf(p.Id) is { Origin.IsRemote: true } place && pane?.XamlRoot is { } root)
                {
                    _ = adder.Settings(place, root);
                }
            })
            : null;
        attachmentsBtn = section is Section.OfPlace
            ? Flat.SmallIcon(Glyph.Paperclip, "附件", () =>
            {
                if (section is Section.OfPlace p && model.PlaceOf(p.Id) is { } place && pane?.XamlRoot is { } root)
                {
                    _ = model.Attempt(() => PlaceExtraDialogs.ShowAttachments(root, model, place));
                }
            })
            : null;
        if (section is Section.OfBook bookSec)
        {
            if (window is not null)
            {
                bookExportBtn = Flat.SmallIcon(Glyph.Share, "导出文集", () => { });
                bookExportBtn.Click += (_, _) =>
                {
                    if (model.BookOf(bookSec.Id) is not { } book || pane?.XamlRoot is not { } root) return;
                    Menus.Of(
                        model.ServerSiteOf(book.Place) is not null
                            ? Menus.Item("公开到网站…", Glyph.Globe, () => _ = model.Attempt(() => ServerBookPublishDialog.Show(window, root, model, book.Place, book.Folder)))
                            : null,
                        Menus.Item("导出整本电子书（.epub）…", Glyph.Shelf, () => _ = model.Attempt(() => Node5Exporters.ExportBookEpub(window, model, book))),
                        Menus.Item("导出为静态网站…", Glyph.Globe, () => _ = model.Attempt(() => StaticSiteExportDialog.Show(window, root, model, initialBook: book))))
                        .ShowAt(bookExportBtn);
                };
            }
            sortBtn = Flat.SmallIcon(Glyph.Sort, "排序", () => { });
            sortBtn.Click += (_, _) =>
            {
                var cur = model.GetBookSortMode(bookSec.Id);
                Menus.Of(
                    Menus.Toggle("最近改的", cur == BookSortMode.Recent, () => model.SetBookSortMode(bookSec.Id, BookSortMode.Recent)),
                    Menus.Toggle("按名字（章节号）", cur == BookSortMode.Name, () => model.SetBookSortMode(bookSec.Id, BookSortMode.Name)),
                    Menus.Toggle("自己排", cur == BookSortMode.Custom, () => model.SetBookSortMode(bookSec.Id, BookSortMode.Custom))).ShowAt(sortBtn);
            };
        }
        add = Press.Pill(Glyph.Add, "新建", Acts.One(Does.NewDoc).Tip, () => _ = model.Attempt(model.NewDoc)).With(it => it.Margin = new Thickness(5, 0, 0, 0));
        var barButtons = new UIElement?[] { attachmentsBtn, syncSettings, bookExportBtn, sortBtn, add }.OfType<UIElement>().ToArray();
        pane = new ListPane(new Bar("", barButtons));
        model.Changed += Build;
        model.Moved += Choose;
        Build();
    }

    public void Leave()
    {
        model.Changed -= Build;
        model.Moved -= Choose;
    }

    private void Choose()
    {
        if (on != model.Doc) Build();
    }

    private void Build()
    {
        Bar.Title = section switch
        {
            Section.OfBook book => model.BookOf(book.Id)?.Name ?? "",
            Section.OfPlace place => model.PlaceOf(place.Id)?.Name ?? "",
            Section.OfTag tag => "#" + tag.Name,
            _ => "文档",
        };
        Bar.Badge = section is Section.OfBook b && model.BookOf(b.Id) is { } volume ? new CoverView(volume, 20) : null;
        if (syncSettings is not null)
        {
            syncSettings.Visibility = section is Section.OfPlace p && model.PlaceOf(p.Id) is { Origin.IsRemote: true }
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        add.Visibility = model.CanCreate(section) ? Visibility.Visible : Visibility.Collapsed;
        on = model.Doc;
        if (!model.IsReady(section)) return;

        if (section is Section.OfBook bookSection && model.BookOf(bookSection.Id) is { } targetBook)
        {
            BuildBookChapters(targetBook);
            return;
        }

        var cards = model.DocsOf(section);
        if (cards.Count == 0) pane.Show(Make.Empty(Glyph.Doc, "还没有文档"));
        else pane.Show([.. cards.Select((card, at) => DocRows.Item(model, card, card.Id == on, isFirst: at == 0))]);
    }

    private void BuildBookChapters(Book book)
    {
        var chapters = model.ChaptersOfBook(book);
        if (chapters.Count == 0 || chapters.All(c => c.Docs.Count == 0))
        {
            pane.Show(Make.Empty(Glyph.Doc, "还没有文档"));
            return;
        }

        var canReorder = model.CanWrite(book.Place);
        var sortMode = model.GetBookSortMode(book.Id);
        var items = new List<Rows.Item>();

        foreach (var chapter in chapters)
        {
            var isSubfolder = chapter.Subfolder.Length > 0;
            var isShut = isSubfolder && collapsedChapters.Contains(chapter.Subfolder);
            if (isSubfolder)
            {
                items.Add(new Rows.Item(("chapter", chapter.Subfolder, chapter.Docs.Count, isShut), () =>
                {
                    var headLine = Make.Line("Auto,*,Auto", 8,
                        SideRow.Arrow(!isShut, size: 14),
                        Make.Words(chapter.Subfolder, Voice.Heading, 14, 600, Use.Heading),
                        Make.Digits($"{chapter.Docs.Count} 篇", 12, Use.Ink3));
                    headLine.Padding = new Thickness(12, 10, 12, 6);
                    return new Flat(headLine, $"{chapter.Subfolder}，{chapter.Docs.Count} 篇", () =>
                    {
                        if (!collapsedChapters.Remove(chapter.Subfolder)) collapsedChapters.Add(chapter.Subfolder);
                        Build();
                    }) { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 0) };
                }));
            }
            if (isShut) continue;

            for (var at = 0; at < chapter.Docs.Count; at++)
            {
                var card = chapter.Docs[at];
                var targetIndex = at;
                var isFirst = at == 0 && !isSubfolder;
                var isOn = card.Id == on;
                var chapterDocs = chapter.Docs;
                items.Add(new Rows.Item((card with { Opened = null, Words = 0 }, card.Modified.Short(), isOn, isFirst, sortMode, targetIndex), () =>
                {
                    var cell = DocRows.Cell(model, card, isOn);
                    if (canReorder)
                    {
                        cell.CanDrag = true;
                        cell.DragStarting += (_, args) =>
                        {
                            args.Data.SetData(ChapterDragFormat, $"{chapter.Subfolder}\n{card.Id}");
                            args.Data.RequestedOperation = DataPackageOperation.Move;
                        };
                        cell.AllowDrop = true;
                        cell.DragOver += (_, args) =>
                        {
                            if (!args.DataView.Contains(ChapterDragFormat)) return;
                            args.AcceptedOperation = DataPackageOperation.Move;
                            args.Handled = true;
                        };
                        cell.Drop += async (_, args) =>
                        {
                            if (!args.DataView.Contains(ChapterDragFormat)) return;
                            args.Handled = true;
                            var wait = args.GetDeferral();
                            try
                            {
                                if (await args.DataView.GetDataAsync(ChapterDragFormat) is not string payload) return;
                                var parts = payload.Split('\n', 2);
                                if (parts.Length != 2 || parts[0] != chapter.Subfolder) return;
                                if (chapterDocs.FirstOrDefault(d => d.Id.ToString() == parts[1]) is { } moved && moved.Id != card.Id)
                                {
                                    await model.ReorderBookChapter(book.Id, chapterDocs, moved.Id, targetIndex);
                                }
                            }
                            finally
                            {
                                wait.Complete();
                            }
                        };
                    }
                    return ListPane.Row(cell, isFirst);
                }));
            }
        }
        pane.Show(items);
    }
}

/// <summary>列表那一页的样子，能滚。</summary>
internal sealed partial class ListPane : Grid
{
    private readonly Rows rows = new();
    private readonly ScrollViewer scroll;

    public Bar Bar { get; }

    /// <param name="bar">窗口最上面那一条里放什么。</param>
    public ListPane(Bar bar)
    {
        (Bar, Background) = (bar, Worn.Brush(Use.List));
        rows.View.Margin = new Thickness(8, 6, 8, 24);
        scroll = Rows.Scroll(rows.View);
        Children.Add(scroll);
    }

    /// <summary>换掉列表，滚到的地方不变。</summary>
    public void Show(IReadOnlyList<Rows.Item> items)
    {
        rows.Show(items);
        if (ReferenceEquals(scroll.Content, rows.View)) return;
        scroll.VerticalContentAlignment = VerticalAlignment.Top;
        scroll.Content = rows.View;
    }

    /// <summary>一篇都没有的时候，中间放一句话。</summary>
    public void Show(UIElement empty)
    {
        rows.Show([]);
        scroll.VerticalContentAlignment = VerticalAlignment.Center;
        scroll.Content = empty;
    }

    /// <summary>行和行之间画线的主题，线画在两行中间。</summary>
    public static UIElement Row(UIElement row, bool isFirst) => isFirst ? row : Make.Column(0, Make.Hairline(margin: new Thickness(12, 0, 12, 0)), row);
}
