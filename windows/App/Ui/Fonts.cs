namespace Markio.Ui;

/// <summary>主题里写的是一串候选字体，这台机器上有哪个用哪个。</summary>
/// <param name="installed">装着的字体叫什么。</param>
/// <param name="fallback">通用的类别用哪个：<c>serif</c>、<c>sans-serif</c>、<c>monospace</c>。</param>
internal sealed class Fonts(IEnumerable<string> installed, Func<string, string> fallback)
{
    private readonly HashSet<string> installed = new(installed, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<IReadOnlyList<string>, string> found = [];

    /// <param name="isFit">装着还不够，另外要合适的，比如真的等宽。</param>
    public string Find(IReadOnlyList<string> names, Func<string, bool>? isFit = null) =>
        found.TryGetValue(names, out var known) ? known : found[names] = names.SkipLast(1).FirstOrDefault(name => installed.Contains(name) && isFit?.Invoke(name) != false) ?? fallback(names[^1]);
}
