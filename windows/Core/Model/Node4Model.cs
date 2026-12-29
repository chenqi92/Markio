using System.Globalization;
using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>第四个节点：可配置日记、模板、剪贴板新建、随手记、存下来的搜索、外链图片白名单、文集分章排序、文档颜色与置顶、标签合并与未连接提及。</summary>
public sealed partial class AppModel
{
    public IMemory Memory => memory;

    public bool SmartQuotes { get => memory.SmartQuotes; set => memory.SmartQuotes = value; }
    public bool ShowsSelectionBar { get => memory.ShowsSelectionBar; set => memory.ShowsSelectionBar = value; }
    public bool ShowsTopFormatBar
    {
        get => memory.ShowsTopFormatBar;
        set
        {
            if (memory.ShowsTopFormatBar == value) return;
            memory.ShowsTopFormatBar = value;
            Changed?.Invoke();
        }
    }
    public bool TrayEnabled { get => memory.TrayEnabled; set => memory.TrayEnabled = value; }
    public string GlobalHotkey { get => memory.GlobalHotkey; set => memory.GlobalHotkey = value; }
    public string QuickNoteDraft { get => memory.QuickNoteDraft; set => memory.QuickNoteDraft = value; }
    public bool ShelfTimeline
    {
        get => memory.ShelfTimeline;
        set
        {
            if (memory.ShelfTimeline == value) return;
            memory.ShelfTimeline = value;
            Changed?.Invoke();
        }
    }

    public event Action? RemoteImagesChanged;

    // MARK: - 外链图片域名白名单

    public static string? ExtractRemoteHost(string target) =>
        Uri.TryCreate(target.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? uri.Host.ToLowerInvariant()
            : null;

    public bool IsImageDomainAllowed(string target) =>
        ExtractRemoteHost(target) is { } host && memory.AllowedImageDomains.Contains(host);

    public void AllowImageDomain(string host)
    {
        var clean = host.Trim().ToLowerInvariant();
        if (clean.Length == 0) return;
        var next = new HashSet<string>(memory.AllowedImageDomains, StringComparer.OrdinalIgnoreCase) { clean };
        memory.AllowedImageDomains = next;
        RemoteImagesChanged?.Invoke();
    }

    public void ClearAllowedImageDomains()
    {
        memory.AllowedImageDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RemoteImagesChanged?.Invoke();
    }

    // MARK: - 日记与模板

    public static CalendarDay TodayCalendarDay()
    {
        var now = DateTime.Now;
        return new CalendarDay(now.Year, now.Month, now.Day);
    }

    public static Templates.Moment CurrentMoment() => Templates.Moment.From(DateTimeOffset.Now);

    public IReadOnlySet<CalendarDay> WrittenDailyDays()
    {
        var folder = NormalizeFolder(memory.DailyFolder);
        var prefix = folder.Length == 0 ? "" : folder + "/";
        var found = new HashSet<CalendarDay>();
        foreach (var card in Docs)
        {
            if (prefix.Length > 0 && !card.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var stem = card.Stem;
            if (CalendarDay.Parse(stem) is { } direct)
            {
                found.Add(direct);
            }
            else if (stem.Length >= 10 && CalendarDay.Parse(stem[..10]) is { } head)
            {
                found.Add(head);
            }
        }
        return found;
    }

    public async Task OpenDaily(CalendarDay day)
    {
        if (Writable.FirstOrDefault() is not { } place)
        {
            Nowhere();
            return;
        }
        var folder = NormalizeFolder(memory.DailyFolder);
        var format = string.IsNullOrWhiteSpace(memory.DailyFormat) ? "YYYY-MM-DD" : memory.DailyFormat.Trim();
        var now = DateTimeOffset.Now;
        var moment = new Templates.Moment(day, now.Hour, now.Minute, now.Second);
        var stem = FormatDailyStem(moment, format);
        var relPath = folder.Length == 0 ? $"{stem}.md" : $"{folder}/{stem}.md";

        if (Docs.FirstOrDefault(it => it.Place == place.Id && it.Path.Equals(relPath, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            Show(existing.Id, End);
            return;
        }

        var templateText = await ReadDailyTemplate(place.Id);
        int? cursor = null;
        string initialText;
        if (templateText is not null)
        {
            var expanded = Templates.Expand(templateText, stem, folder, moment);
            initialText = expanded.Text;
            cursor = expanded.Cursor;
        }
        else
        {
            var dateOnly = new DateOnly(day.Year, day.Month, day.Day);
            initialText = $"# {dateOnly.Heading()}\n\n";
        }

        var created = await Attempt(() => Library.Create(place.Id, folder, stem, initialText));
        await Refresh();
        if (created is not null) Show(created.Id, cursor is { } pos ? Span.At(pos) : End);
    }

    private static string FormatDailyStem(Templates.Moment moment, string format)
    {
        var normalized = format
            .Replace("yyyy", "YYYY", StringComparison.Ordinal)
            .Replace("dd", "DD", StringComparison.Ordinal);
        var raw = Templates.FormatMoment(moment, normalized).Trim();
        foreach (var bad in Path.GetInvalidFileNameChars()) raw = raw.Replace(bad, '-');
        return raw.Length == 0 ? moment.Day.Formatted : raw;
    }

    private static string NormalizeFolder(string raw) =>
        string.Join('/', raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private async Task<string?> ReadDailyTemplate(PlaceId preferredPlace)
    {
        var wanted = string.IsNullOrWhiteSpace(memory.DailyTemplate) ? "日记.md" : memory.DailyTemplate.Trim();
        var wantedName = wanted.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? wanted : wanted + ".md";
        var candidates = ListTemplates();
        var picked = candidates.FirstOrDefault(c => c.Place == preferredPlace && c.File.Equals(wantedName, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(c => c.File.Equals(wantedName, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(c => c.File.Equals("日记.md", StringComparison.OrdinalIgnoreCase));
        if (picked is null) return null;
        return (await Attempt(() => Library.Open(picked.Id, isQuiet: true)))?.Text;
    }

    /// <summary>来源里名叫“模板”的文件夹里的全部 Markdown 文档。</summary>
    public IReadOnlyList<DocCard> ListTemplates() =>
    [
        .. Docs.Where(card =>
        {
            if (!card.IsDoc) return false;
            var segments = card.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Any(s => s.Equals("模板", StringComparison.OrdinalIgnoreCase) || s.Equals("Templates", StringComparison.OrdinalIgnoreCase));
        }).OrderBy(c => c.Name, Comparer<string>.Create(Natural.Compare)),
    ];

    public async Task NewDocWithTemplate(DocCard templateCard, string? customTitle = null)
    {
        if ((Room(section) ?? Room(Section.Shelf.It)) is not { } room)
        {
            Nowhere();
            return;
        }
        if (await Attempt(() => Library.Open(templateCard.Id, isQuiet: true)) is not { } opened) return;
        var title = string.IsNullOrWhiteSpace(customTitle) ? "未命名" : customTitle.Trim();
        var expanded = Templates.Expand(opened.Text, title, room.Folder, CurrentMoment());
        var card = await Attempt(() => Library.Create(room.Place, room.Folder, title, expanded.Text));
        await Refresh();
        if (card is not null) Show(card.Id, expanded.Cursor is { } pos ? Span.At(pos) : End);
    }

    // MARK: - 剪贴板新建（含单网址新建链接笔记）与随手记保存

    public async Task NewDocFromClipboard(string? rawClipboard)
    {
        var text = (rawClipboard ?? "").Trim();
        if (text.Length == 0)
        {
            Say("剪贴板里没有文字");
            return;
        }
        if ((Room(section) ?? Room(Section.Shelf.It)) is not { } room)
        {
            Nowhere();
            return;
        }

        if (!text.Contains('\n') && !text.Any(char.IsWhiteSpace) &&
            Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var hostTitle = DeriveUrlTitle(uri);
            var body = $"---\nsource: {uri.AbsoluteUri}\ndate: {TodayCalendarDay().Formatted}\n---\n\n# {hostTitle}\n\n<{uri.AbsoluteUri}>\n\n";
            var linkCard = await Attempt(() => Library.Create(room.Place, room.Folder, hostTitle, body));
            await Refresh();
            if (linkCard is not null) Show(linkCard.Id, End);
            return;
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var firstLine = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim().TrimStart('#').Trim() ?? "";
        var stem = SanitizeStem(firstLine.Length > 0 ? firstLine : "剪贴板笔记");
        var created = await Attempt(() => Library.Create(room.Place, room.Folder, stem, normalized.EndsWith('\n') ? normalized : normalized + "\n"));
        await Refresh();
        if (created is not null) Show(created.Id, End);
    }

    public async Task<DocCard?> SaveQuickNoteAsDoc()
    {
        var draft = memory.QuickNoteDraft.Trim();
        if (draft.Length == 0) return null;
        if ((Room(section) ?? Room(Section.Shelf.It)) is not { } room)
        {
            Nowhere();
            return null;
        }
        var normalized = draft.Replace("\r\n", "\n", StringComparison.Ordinal);
        var firstLine = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim().TrimStart('#').Trim() ?? "";
        var stem = SanitizeStem(firstLine.Length > 0 ? firstLine : $"随手记 {DateTime.Now:MM-dd HHmm}");
        var card = await Attempt(() => Library.Create(room.Place, room.Folder, stem, normalized.EndsWith('\n') ? normalized : normalized + "\n"));
        if (card is null) return null;
        memory.QuickNoteDraft = "";
        await Refresh();
        return card;
    }

    private static string DeriveUrlTitle(Uri uri)
    {
        var seg = uri.Segments.Select(s => Uri.UnescapeDataString(s.Trim('/'))).LastOrDefault(s => s.Length > 0);
        if (!string.IsNullOrEmpty(seg))
        {
            var dot = seg.LastIndexOf('.');
            var stem = dot > 0 ? seg[..dot] : seg;
            var clean = SanitizeStem(stem.Replace('-', ' ').Replace('_', ' '));
            if (clean.Length >= 2) return clean;
        }
        return SanitizeStem(uri.Host);
    }

    private static string SanitizeStem(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim())
        {
            if (Path.GetInvalidFileNameChars().Contains(ch) || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|') continue;
            sb.Append(ch);
            if (sb.Length >= 40) break;
        }
        var outStr = sb.ToString().Trim().Trim('.');
        return outStr.Length == 0 ? "未命名" : outStr;
    }

    // MARK: - 存下来的搜索

    public IReadOnlyList<string> SavedSearches => memory.SavedSearches;

    public bool IsSearchSaved(string spec) => memory.SavedSearches.Contains(spec.Trim(), StringComparer.Ordinal);

    public void ToggleSavedSearch(string spec)
    {
        var clean = spec.Trim();
        if (clean.Length == 0) return;
        var list = memory.SavedSearches.ToList();
        if (!list.Remove(clean)) list.Insert(0, clean);
        memory.SavedSearches = list;
        Changed?.Invoke();
    }

    // MARK: - 文集分章、排序、拖放重排、置顶与颜色

    public BookSortMode GetBookSortMode(string bookId) =>
        memory.BookSortModes.TryGetValue(bookId, out var code) ? code switch
        {
            "name" => BookSortMode.Name,
            "custom" => BookSortMode.Custom,
            _ => BookSortMode.Recent,
        } : BookSortMode.Recent;

    public void SetBookSortMode(string bookId, BookSortMode mode)
    {
        var map = new Dictionary<string, string>(memory.BookSortModes, StringComparer.Ordinal)
        {
            [bookId] = mode switch
            {
                BookSortMode.Name => "name",
                BookSortMode.Custom => "custom",
                _ => "recent",
            },
        };
        memory.BookSortModes = map;
        Changed?.Invoke();
    }

    public IReadOnlyList<BookChapter> ChaptersOfBook(Book book)
    {
        var cards = DocsOf(new Section.OfBook(book.Id));
        return ChapterOrder.Chapters(cards, book.Folder, GetBookSortMode(book.Id));
    }

    public async Task ReorderBookChapter(string bookId, IReadOnlyList<DocCard> chapterDocs, DocId movedId, int toIndex)
    {
        var updates = ChapterOrder.MinimalOrderUpdates(chapterDocs, movedId, toIndex);
        SetBookSortMode(bookId, BookSortMode.Custom);
        if (updates.Count == 0) return;
        await SaveAll(Patience);
        foreach (var (docId, order) in updates)
        {
            await SetDocFieldCore(docId, "order", new FrontValue.Number(order));
        }
        await Refresh();
    }

    public Task ToggleDocPin(DocCard card) =>
        RunDocField(card.Id, "pinned", card.IsPinned ? null : new FrontValue.Bool(true));

    public Task SetDocColor(DocCard card, DocColor? color) =>
        RunDocField(card.Id, "color", color is { } c ? new FrontValue.Text(c.ToTag()) : null);

    public Task SetDocField(DocId id, string key, FrontValue? value) =>
        RunDocField(id, key, value);

    private async Task RunDocField(DocId id, string key, FrontValue? value)
    {
        await Attempt(async () =>
        {
            await SaveAll(Patience);
            await SetDocFieldCore(id, key, value);
        });
        await Refresh();
    }

    private async Task SetDocFieldCore(DocId id, string key, FrontValue? value)
    {
        if (Known(id) is { } card && !CanWrite(card)) return;
        if (EditorOf(id) is { } openEditor)
        {
            await openEditor.Save();
            var oldText = openEditor.Draft.Text;
            var edits = value is null ? Edits.RemoveField(key, oldText) : Edits.SetField(key, value, oldText);
            if (edits.Count == 0) return;
            openEditor.Replace(Edits.Apply(edits, oldText));
            await openEditor.Save();
            return;
        }
        var opened = await Library.Open(id, isQuiet: true);
        var fileEdits = value is null ? Edits.RemoveField(key, opened.Text) : Edits.SetField(key, value, opened.Text);
        if (fileEdits.Count == 0) return;
        var updated = Edits.Apply(fileEdits, opened.Text);
        if (await Library.Save(id, updated, opened.Version, opened.Coding) is SaveResult.Written) Tell(id);
    }

    // MARK: - 多选批量加标签

    public async Task<int> BatchAddTag(IReadOnlyCollection<Where> files, string rawTag)
    {
        var clean = rawTag.Trim().TrimStart('#').Trim();
        if (clean.Length == 0 || files.Count == 0) return 0;
        await SaveAll(Patience);
        var touched = 0;
        foreach (var own in files.Where(f => CanWrite(f.Place) && Paths.IsDoc(f.Path)))
        {
            DocId? resolvedId = null;
            if (!await Attempt(async () => { resolvedId = await Library.IdOf(own.Path, own.Place); }) || resolvedId is not { } docId) continue;
            var opened = await Attempt(() => Library.Open(docId, isQuiet: true));
            if (opened is null) continue;
            var about = Analysis.Analyze(opened.Text);
            if (about.Tags.Any(t => t.Name.Equals(clean, StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith(clean + "/", StringComparison.OrdinalIgnoreCase)))
                continue;
            FrontValue nextTags;
            if (about.Front is { } front && front.Fields.FirstOrDefault(f => f.Key.Equals("tags", StringComparison.OrdinalIgnoreCase)) is { Value: var existing })
            {
                var items = existing switch
                {
                    FrontValue.List(var arr) => arr.ToList(),
                    FrontValue.Text(var s) when s.Length > 0 => [s],
                    _ => [],
                };
                if (!items.Contains(clean, StringComparer.OrdinalIgnoreCase)) items.Add(clean);
                nextTags = new FrontValue.List([.. items]);
            }
            else
            {
                nextTags = new FrontValue.List([clean]);
            }
            await SetDocFieldCore(docId, "tags", nextTags);
            touched++;
        }
        if (touched > 0) await Refresh();
        return touched;
    }

    // MARK: - 未连接的提及（逐处连接或全部连上，走 Proposal + Undo）

    public sealed record UnlinkedMentionItem(DocCard Card, int HitIndex, Mentions.Hit Hit, IReadOnlyList<string> Aliases);

    public async Task<IReadOnlyList<UnlinkedMentionItem>> FindUnlinkedMentions(DocId targetId)
    {
        if (Known(targetId) is not { IsDoc: true } targetCard) return [];
        var targetTitle = targetCard.Stem;
        var aliases = ExtractAliases(targetCard.AllProps, targetCard.Name, targetTitle);
        var results = new List<UnlinkedMentionItem>();

        foreach (var candidate in Docs)
        {
            if (candidate.Id == targetId || !candidate.IsDoc) continue;
            string? text = EditorOf(candidate.Id)?.Draft.Text;
            if (text is null)
            {
                var opened = await Attempt(() => Library.Open(candidate.Id, isQuiet: true));
                text = opened?.Text;
            }
            if (string.IsNullOrEmpty(text)) continue;
            var hits = Mentions.Find(text, targetTitle, aliases);
            for (var i = 0; i < hits.Count; i++)
            {
                results.Add(new UnlinkedMentionItem(candidate, i, hits[i], aliases));
            }
        }
        return results;
    }

    public async Task<ReplaceReport?> LinkSingleMention(UnlinkedMentionItem item, string targetStem)
    {
        await SaveAll(Patience);
        var opened = await Attempt(() => Library.Open(item.Card.Id, isQuiet: true));
        if (opened is null) return null;
        if (Mentions.Link(opened.Text, item.HitIndex, targetStem, item.Aliases) is not { } updated) return null;
        var proposal = new Proposal(Guid.NewGuid(), ProposalKind.Edit, item.Card.Place, item.Card.Path, opened.Text, updated);
        var report = await Side.Sweep.Apply([proposal]);
        if (report is { Files.Count: > 0 }) Tell(item.Card.Id);
        return report;
    }

    public async Task<ReplaceReport?> LinkAllMentions(IReadOnlyList<UnlinkedMentionItem> items, string targetStem)
    {
        if (items.Count == 0) return null;
        await SaveAll(Patience);
        var proposals = new List<Proposal>();
        foreach (var group in items.GroupBy(i => i.Card.Id))
        {
            var first = group.First();
            if (!CanWrite(first.Card)) continue;
            var opened = await Attempt(() => Library.Open(first.Card.Id, isQuiet: true));
            if (opened is null) continue;
            if (Mentions.LinkAll(opened.Text, targetStem, first.Aliases) is not { } updated || updated == opened.Text) continue;
            proposals.Add(new Proposal(Guid.NewGuid(), ProposalKind.Edit, first.Card.Place, first.Card.Path, opened.Text, updated));
        }
        if (proposals.Count == 0) return null;
        var report = await Side.Sweep.Apply(proposals);
        if (report is not null)
        {
            foreach (var docId in items.Select(i => i.Card.Id).Distinct()) Tell(docId);
        }
        return report;
    }

    private static IReadOnlyList<string> ExtractAliases(IReadOnlyDictionary<string, FrontValue> props, string cardName, string stem)
    {
        var list = new List<string>();
        if (!string.Equals(cardName, stem, StringComparison.OrdinalIgnoreCase) && cardName.Length > 0) list.Add(cardName);
        foreach (var key in (string[])["aliases", "alias", "别名"])
        {
            if (!props.TryGetValue(key, out var val)) continue;
            switch (val)
            {
                case FrontValue.List(var items):
                    list.AddRange(items.Where(s => s.Trim().Length > 0));
                    break;
                case FrontValue.Text(var s) when s.Trim().Length > 0:
                    list.AddRange(s.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
            }
        }
        return list;
    }

    // MARK: - 盘点当前打开的所有未落盘草稿（供附件盘点使用）

    public IReadOnlyDictionary<DocId, string> OpenDraftTexts()
    {
        var map = new Dictionary<DocId, string>();
        foreach (var ed in editors)
        {
            if (!ed.IsClosed) map[ed.Doc] = ed.Draft.Text;
        }
        return map;
    }
}
