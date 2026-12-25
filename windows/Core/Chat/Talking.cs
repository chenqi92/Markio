namespace Markio.Chat;

/// <summary>挑中的一个模型。</summary>
public sealed record Pick(string Provider, string Id, string Name, int? Context = null);

/// <summary>模型那一节记在这台设备上的。密钥不在这里，在系统的凭据里。</summary>
public sealed record Talking
{
    /// <summary>正用着的。</summary>
    public Pick? Now { get; init; }

    /// <summary>用过的，最近的在前，换模型时先列它们。</summary>
    public IReadOnlyList<Pick> Used { get; init; } = [];

    /// <summary>自己填的地址，按哪一家记。</summary>
    public IReadOnlyDictionary<string, string> Bases { get; init; } = new Dictionary<string, string>();

    /// <summary>问过人、点了“发”的地址。</summary>
    public IReadOnlyList<string> Allowed { get; init; } = [];

    /// <summary>上次翻译成哪种语言。</summary>
    public string? Language { get; init; }

    /// <summary>面板开着没有，多宽。</summary>
    public bool IsShown { get; init; }
    public double Width { get; init; } = 360;

    /// <summary>给别的软件用的那个口子：开着没有，在哪个端口。</summary>
    public bool Serves { get; init; }
    public int Port { get; init; } = 7317;

    /// <summary>意思相近也找：开着没有，用哪个模型。</summary>
    public Pick? Senses { get; init; }

    /// <summary>答应过把整个库发到哪个地址。和聊天答应过的不是一回事。</summary>
    public string? SensesAt { get; init; }

    /// <summary>人按了停。重开以后也停着，不自己接着传。</summary>
    public bool SensesPaused { get; init; }

    /// <summary>算意思的和聊天的不是同一家，就当没开：换了一家的人以为原来那一家收不到什么了。</summary>
    internal Talking Tidy() => Senses is null || Senses.Provider == Now?.Provider ? this : this with { Senses = null, SensesAt = null, SensesPaused = false };
}
