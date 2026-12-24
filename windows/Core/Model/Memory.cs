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
}
