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

    /// <summary>窗口上次多大、放在哪里：左、上、宽、高。</summary>
    IReadOnlyList<int>? Window { get; set; }
}
