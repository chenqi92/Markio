using System.Text.Json;

namespace Markio;

/// <summary>存成一个 JSON 文件。丢了就回到刚装好的样子，不影响文档。</summary>
public sealed class SavedMemory : IMemory
{
    private sealed record Kept
    {
        public string Skin { get; init; } = Design.Skin.First;
        public Shade Shade { get; init; }
        public Dictionary<string, int> BookColors { get; init; } = [];
        public bool ShowsSide { get; init; } = true;
        public int[]? Window { get; init; }
        public ViewMode OpensIn { get; init; } = ViewMode.Page;
        public bool SavesItself { get; init; } = true;
        public TreeOrder TreeOrder { get; init; }
        public bool ShowsExtras { get; init; }
        public bool FollowsTab { get; init; } = true;
        public bool WrapsLines { get; init; } = true;
        public bool ShowsBlanks { get; init; }
        public double Zoom { get; init; } = 1;
        public bool ShowsOutline { get; init; }
        public double Split { get; init; } = 0.5;
        public Chat.Talking Talking { get; init; } = new();
        public bool SmartQuotes { get; init; }
        public bool ShowsSelectionBar { get; init; } = true;
        public bool ShowsTopFormatBar { get; init; }
        public bool TrayEnabled { get; init; }
        public string GlobalHotkey { get; init; } = "";
        public string[] AllowedImageDomains { get; init; } = [];
        public string DailyFolder { get; init; } = "日记";
        public string DailyFormat { get; init; } = "YYYY-MM-DD";
        public string DailyTemplate { get; init; } = "日记.md";
        public string QuickNoteDraft { get; init; } = "";
        public bool TodoNotificationsAsked { get; init; }
        public bool TodoNotificationsEnabled { get; init; }
        public string[] SavedSearches { get; init; } = [];
        public Dictionary<string, string> BookSortModes { get; init; } = [];
        public bool ShelfTimeline { get; init; }
        public bool ClipLoopbackEnabled { get; init; }
        public bool UrlProtocolEnabled { get; init; }
        public bool FileAssociationEnabled { get; init; }
    }

    private readonly string file;
    private Kept kept;

    public SavedMemory(string file)
    {
        this.file = file;
        try
        {
            kept = JsonSerializer.Deserialize<Kept>(File.ReadAllText(file)) ?? new Kept();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            kept = new Kept();
        }
    }

    public string Skin { get => kept.Skin; set => Keep(kept with { Skin = value }); }
    public Shade Shade { get => kept.Shade; set => Keep(kept with { Shade = value }); }
    public bool ShowsSide { get => kept.ShowsSide; set => Keep(kept with { ShowsSide = value }); }

    public ViewMode OpensIn { get => kept.OpensIn; set => Keep(kept with { OpensIn = value }); }
    public bool SavesItself { get => kept.SavesItself; set => Keep(kept with { SavesItself = value }); }
    public TreeOrder TreeOrder { get => kept.TreeOrder; set => Keep(kept with { TreeOrder = value }); }
    public bool ShowsExtras { get => kept.ShowsExtras; set => Keep(kept with { ShowsExtras = value }); }
    public bool FollowsTab { get => kept.FollowsTab; set => Keep(kept with { FollowsTab = value }); }
    public bool WrapsLines { get => kept.WrapsLines; set => Keep(kept with { WrapsLines = value }); }
    public bool ShowsBlanks { get => kept.ShowsBlanks; set => Keep(kept with { ShowsBlanks = value }); }
    public double Zoom { get => Markio.Zoom.Fit(kept.Zoom); set => Keep(kept with { Zoom = value }); }
    public bool ShowsOutline { get => kept.ShowsOutline; set => Keep(kept with { ShowsOutline = value }); }
    public double Split { get => Math.Clamp(kept.Split, 0.1, 0.9); set => Keep(kept with { Split = value }); }

    public Chat.Talking Talking { get => kept.Talking; set => Keep(kept with { Talking = value }); }

    public IReadOnlyDictionary<string, int> BookColors
    {
        get => kept.BookColors;
        set => Keep(kept with { BookColors = new Dictionary<string, int>(value) });
    }

    public IReadOnlyList<int>? Window { get => kept.Window; set => Keep(kept with { Window = value?.ToArray() }); }

    public bool SmartQuotes { get => kept.SmartQuotes; set => Keep(kept with { SmartQuotes = value }); }
    public bool ShowsSelectionBar { get => kept.ShowsSelectionBar; set => Keep(kept with { ShowsSelectionBar = value }); }
    public bool ShowsTopFormatBar { get => kept.ShowsTopFormatBar; set => Keep(kept with { ShowsTopFormatBar = value }); }
    public bool TrayEnabled { get => kept.TrayEnabled; set => Keep(kept with { TrayEnabled = value }); }
    public string GlobalHotkey { get => kept.GlobalHotkey ?? ""; set => Keep(kept with { GlobalHotkey = value }); }

    public IReadOnlySet<string> AllowedImageDomains
    {
        get => new HashSet<string>(kept.AllowedImageDomains ?? [], StringComparer.OrdinalIgnoreCase);
        set => Keep(kept with { AllowedImageDomains = [.. value.OrderBy(s => s, StringComparer.OrdinalIgnoreCase)] });
    }

    public string DailyFolder { get => string.IsNullOrWhiteSpace(kept.DailyFolder) ? "日记" : kept.DailyFolder; set => Keep(kept with { DailyFolder = value }); }
    public string DailyFormat { get => string.IsNullOrWhiteSpace(kept.DailyFormat) ? "YYYY-MM-DD" : kept.DailyFormat; set => Keep(kept with { DailyFormat = value }); }
    public string DailyTemplate { get => kept.DailyTemplate ?? "日记.md"; set => Keep(kept with { DailyTemplate = value }); }
    public string QuickNoteDraft { get => kept.QuickNoteDraft ?? ""; set => Keep(kept with { QuickNoteDraft = value }); }
    public bool TodoNotificationsAsked { get => kept.TodoNotificationsAsked; set => Keep(kept with { TodoNotificationsAsked = value }); }
    public bool TodoNotificationsEnabled { get => kept.TodoNotificationsEnabled; set => Keep(kept with { TodoNotificationsEnabled = value }); }

    public IReadOnlyList<string> SavedSearches
    {
        get => kept.SavedSearches ?? [];
        set => Keep(kept with { SavedSearches = [.. value] });
    }

    public IReadOnlyDictionary<string, string> BookSortModes
    {
        get => kept.BookSortModes ?? [];
        set => Keep(kept with { BookSortModes = new Dictionary<string, string>(value, StringComparer.Ordinal) });
    }

    public bool ShelfTimeline { get => kept.ShelfTimeline; set => Keep(kept with { ShelfTimeline = value }); }
    public bool ClipLoopbackEnabled { get => kept.ClipLoopbackEnabled; set => Keep(kept with { ClipLoopbackEnabled = value }); }
    public bool UrlProtocolEnabled { get => kept.UrlProtocolEnabled; set => Keep(kept with { UrlProtocolEnabled = value }); }
    public bool FileAssociationEnabled { get => kept.FileAssociationEnabled; set => Keep(kept with { FileAssociationEnabled = value }); }

    private void Keep(Kept next)
    {
        kept = next;
        try
        {
            if (Path.GetDirectoryName(file) is { } folder) Directory.CreateDirectory(folder);
            // 先写旁边再换，断电也不会只剩半个。
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(next));
            File.Move(file + ".new", file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 记不下来也不耽误用，下次照旧。
        }
    }
}
