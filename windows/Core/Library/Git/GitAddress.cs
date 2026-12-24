namespace Markio;

/// <summary>粘贴来的一个仓库：网页的地址、<c>git@</c> 开头的，都换成走 https 的那一种。</summary>
/// <param name="Branch">地址里写明了的分支，没写是空的。</param>
/// <param name="Folder">地址里写明了的文件夹。</param>
/// <param name="Token">写在地址里的密码。不能留在地址上，单独交给密钥库。</param>
public sealed record GitAddress(string Address, string Branch = "", string Folder = "", string User = "", string Token = "")
{
    public override string ToString() => Address;

    /// <summary>看不懂就是空的。</summary>
    public static GitAddress? Read(string text)
    {
        text = text.Trim();
        // 没有协议的 git@主机:路径。
        if (!text.Contains("://") && text.IndexOf(':') is > 0 and var colon && text.IndexOf('/') is var slash && (slash < 0 || slash > colon) && text[..colon].Contains('@'))
        {
            text = $"ssh://{text[..colon]}/{text[(colon + 1)..].TrimStart('/')}";
        }
        else if (!text.Contains("://")) text = $"https://{text}";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https" or "ssh" or "git")) return null;
        // 随便写的几个字也能当主机名，要像个地址才认。
        if (url.Host.Length == 0 || !url.Host.Contains('.') && !url.Host.Contains(':') && url.Host != "localhost") return null;
        var isWeb = url.Scheme is "http" or "https";
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        var (branch, folder) = isWeb ? Rest(parts) : ("", "");
        if (parts.Count == 0) return null;
        var path = string.Join('/', parts);
        // Azure 的仓库不带这个尾巴，加上反而找不到。
        if (!path.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && !parts.Contains("_git")) path += ".git";
        var host = isWeb ? $"{url.Scheme}://{url.Authority}" : $"https://{url.IdnHost}";
        var who = url.UserInfo.Split(':', 2);
        return new GitAddress($"{host}/{path}", branch, folder, isWeb ? Plain(who[0]) : "", isWeb && who.Length > 1 ? Plain(who[1]) : "");
    }

    private static string Plain(string text) => Percent.Decode(text) ?? text;

    /// <summary>仓库后面写着哪条分支、哪个文件夹的，拿下来。各家写法不同。</summary>
    private static (string Branch, string Folder) Rest(List<string> parts)
    {
        var (mark, skip) = parts.IndexOf("-") is > 1 and var dash ? (dash, 2)
            : parts.FindIndex(Math.Min(2, parts.Count), part => part is "tree" or "blob" or "src") is > 1 and var word
                ? (word, parts[word] == "src" && word + 1 < parts.Count && parts[word + 1] == "branch" ? 2 : 1) : (-1, 0);
        if (mark < 0) return ("", "");
        var rest = parts.Skip(mark + skip).Select(Plain).ToList();
        // 指着一个文件的，要的是它所在的文件夹。
        if (parts.Skip(mark).Take(skip).Contains("blob") && rest.Count > 1) rest.RemoveAt(rest.Count - 1);
        parts.RemoveRange(mark, parts.Count - mark);
        return rest.Count == 0 ? ("", "") : (rest[0], string.Join('/', rest.Skip(1)));
    }

    /// <summary>打招呼的地址末尾这一段。</summary>
    internal const string Tail = "/info/refs";

    /// <summary>连 <paramref name="from"/> 的时候让转到 <paramref name="to"/>。</summary>
    /// <returns>跟不跟过去；跟过去以后密码能不能带：换了主机、换了端口的都不带，从不加密的升到加密的能带。</returns>
    internal static (bool Follows, bool KeepsKey) Hop(Uri from, Uri to)
    {
        if (to.Scheme is not ("http" or "https") || from.Scheme == "https" && to.Scheme != "https") return (false, false);
        var isSame = to.Host.Equals(from.Host, StringComparison.OrdinalIgnoreCase) && (to.Scheme == from.Scheme ? to.Port == from.Port : to.IsDefaultPort);
        // 去的不是一个仓库，多半是登录页。
        return to.AbsolutePath.EndsWith(Tail, StringComparison.Ordinal) ? (true, isSame) : (false, isSame);
    }

    /// <summary>这个仓库在哪里新建令牌。认不出是哪一家就是空的。</summary>
    public Uri? TokenPage => new Uri(Address).Host.ToLowerInvariant() switch
    {
        "github.com" => new Uri("https://github.com/settings/personal-access-tokens/new"),
        "gitlab.com" => new Uri("https://gitlab.com/-/user_settings/personal_access_tokens"),
        "gitee.com" => new Uri("https://gitee.com/profile/personal_access_tokens/new"),
        "bitbucket.org" => new Uri("https://id.atlassian.com/manage-profile/security/api-tokens"),
        "codeberg.org" => new Uri("https://codeberg.org/user/settings/applications"),
        _ => null,
    };

    /// <summary>账号名写什么。各家认的不一样，没填的照这个来。</summary>
    internal static string UserFor(string host, string user, bool isGrant) => host.ToLowerInvariant() switch
    {
        "github.com" when isGrant || user.Length == 0 => "x-access-token",
        "gitlab.com" when isGrant || user.Length == 0 => "oauth2",
        "bitbucket.org" when user.Length == 0 => "x-bitbucket-api-token-auth",
        _ => user.Length == 0 ? "git" : user,
    };
}

/// <summary>提交时说的那一句。</summary>
internal static class GitMessage
{
    public static string Of(IReadOnlyCollection<string> put, IReadOnlyCollection<string> fresh, IReadOnlyCollection<string> gone)
    {
        if (put.Count + fresh.Count + gone.Count is var all && all != 1) return $"更新 {all} 个文件";
        var (what, path) = put.Count == 1 ? ("更新", put.First()) : fresh.Count == 1 ? ("新建", fresh.First()) : ("删除", gone.First());
        return $"{what} {(Paths.IsDoc(path) ? Paths.Stem(path) : Paths.Name(path))}";
    }
}
