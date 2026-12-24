using System.Globalization;
using System.Text;

namespace Markio;

/// <summary>太长的密码拆开放。Windows 的凭据管理器一条只放得下 2560 个字节，有的令牌比这长。</summary>
internal sealed class Vault(ISecretStore store)
{
    private const string Mark = "markio-parts:";

    /// <summary>一条放这么多，比限制小一点。</summary>
    private const int Most = 2_400;

    public string? Secret(string name)
    {
        var text = store.Secret(name);
        if (Parts(text, name) is not { Count: > 0 } parts) return text;
        var all = parts.Select(store.Secret).ToList();
        // 少了一段的拼不出来，当成没有，重新填一次。
        return all.Contains(null) ? null : Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(all)));
    }

    /// <summary>先放好新的几段，再把名字指过去，最后才清旧的。断在哪一步都还读得出一份完整的。</summary>
    public void Set(string name, string? secret)
    {
        var old = Parts(Quietly(name), name);
        if (secret is null || Encoding.UTF8.GetByteCount(secret) <= Most) store.Set(name, secret);
        else
        {
            var text = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
            var fresh = $"{Mark}{Guid.NewGuid():N}:{(text.Length + Most - 1) / Most}";
            foreach (var (part, at) in Parts(fresh, name).Select((part, at) => (part, at))) store.Set(part, text.Substring(at * Most, Math.Min(Most, text.Length - at * Most)));
            store.Set(name, fresh);
        }
        foreach (var part in old) store.Set(part, null);
    }

    /// <summary>原来那一份打不开的，也要换得进新的。</summary>
    private string? Quietly(string name)
    {
        try
        {
            return store.Secret(name);
        }
        catch (Trouble)
        {
            return null;
        }
    }

    private static List<string> Parts(string? text, string name)
    {
        if (text?.StartsWith(Mark, StringComparison.Ordinal) != true || text[Mark.Length..].Split(':') is not [var mark, var count]) return [];
        return int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var all) && all is > 0 and < 100 ? [.. Enumerable.Range(0, all).Select(at => $"{name}/{mark}-{at}")] : [];
    }
}
