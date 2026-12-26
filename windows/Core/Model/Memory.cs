namespace Markio;

/// <summary>白天还是夜里。</summary>
public enum Shade { Auto, Light, Dark }

/// <summary>记在这台设备上的几个小选择。</summary>
public interface IMemory
{
    string Skin { get; set; }
    Shade Shade { get; set; }
    IReadOnlyDictionary<string, int> BookColors { get; set; }

    /// <summary>侧栏开着还是收着。</summary>
    bool ShowsSide { get; set; }

    /// <summary>新开的一篇默认用哪种看法。</summary>
    ViewMode OpensIn { get => ViewMode.Page; set { } }

    /// <summary>自己就会写进文件。关了的话要按 Ctrl+S 才写，平时只留底稿。</summary>
    bool SavesItself { get => true; set { } }

    /// <summary>文件树怎么排、显不显示附件、跟不跟着正开着的那一篇。</summary>
    TreeOrder TreeOrder { get => TreeOrder.Name; set { } }
    bool ShowsExtras { get => false; set { } }
    bool FollowsTab { get => true; set { } }

    /// <summary>源码那一面自动换行、看得见空格和制表符。</summary>
    bool WrapsLines { get => true; set { } }
    bool ShowsBlanks { get => false; set { } }

    /// <summary>字放大几倍；大纲那一栏开着没有；对照的时候左边占几成。</summary>
    double Zoom { get => 1; set { } }
    bool ShowsOutline { get => false; set { } }
    double Split { get => 0.5; set { } }

    /// <summary>用哪家的哪个模型，问过哪些地址。</summary>
    Chat.Talking Talking { get => new(); set { } }

    /// <summary>窗口上次多大、放在哪里：左、上、宽、高。</summary>
    IReadOnlyList<int>? Window { get; set; }

    /// <summary>排版视图打字自动转弯引号（默认关）。</summary>
    bool SmartQuotes { get => false; set { } }

    /// <summary>选中文字停一下浮出小格式条（默认开，设置里能关）。</summary>
    bool ShowsSelectionBar { get => true; set { } }

    /// <summary>是否在编辑器窗口顶部常驻显示 19 图标格式工具栏（默认关，靠选区气泡、右键、悬停把手与 / 命令排版）。</summary>
    bool ShowsTopFormatBar { get => false; set { } }

    /// <summary>托盘常驻（设置里开，默认关，关窗即退出）。</summary>
    bool TrayEnabled { get => false; set { } }

    /// <summary>全局随手记快捷键（默认不设，使用者自己定）。</summary>
    string GlobalHotkey { get => ""; set { } }

    /// <summary>允许直接加载外链图片的域名白名单。</summary>
    IReadOnlySet<string> AllowedImageDomains { get => new HashSet<string>(); set { } }

    /// <summary>日记所在的文件夹、文件名格式与默认模板。</summary>
    string DailyFolder { get => "日记"; set { } }
    string DailyFormat { get => "YYYY-MM-DD"; set { } }
    string DailyTemplate { get => "日记.md"; set { } }

    /// <summary>随手记小窗尚未落盘的草稿。</summary>
    string QuickNoteDraft { get => ""; set { } }

    /// <summary>待办本地通知：第一次写带几点几分的待办时才询问。</summary>
    bool TodoNotificationsAsked { get => false; set { } }
    bool TodoNotificationsEnabled { get => false; set { } }

    /// <summary>钉在这台设备搜索栏顶上的搜索条件。</summary>
    IReadOnlyList<string> SavedSearches { get => []; set { } }

    /// <summary>每本文集的排序方式（recent / name / custom）。</summary>
    IReadOnlyDictionary<string, string> BookSortModes { get => new Dictionary<string, string>(); set { } }

    /// <summary>书架是否切换为时间线看法。</summary>
    bool ShelfTimeline { get => false; set { } }

    /// <summary>是否开启浏览器剪藏扩展本机回环端口（127.0.0.1:27182–27186，默认关）。</summary>
    bool ClipLoopbackEnabled { get => false; set { } }

    /// <summary>当前用户是否登记了 markio:// 协议唤起（HKCU，默认关）。</summary>
    bool UrlProtocolEnabled { get => false; set { } }

    /// <summary>当前用户是否在资源管理器里登记了 .md / .markdown 打开方式关联（HKCU，默认关）。</summary>
    bool FileAssociationEnabled { get => false; set { } }
}
