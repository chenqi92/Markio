namespace Markio;

/// <summary>常见的几种 WebDAV，地址长什么样各有规矩。填个主机名就补全，连上以后再点着挑文件夹。</summary>
public sealed record DavKind(string Id, string Name)
{
    /// <summary>地址是固定的，不用填主机名。</summary>
    public string? Fixed { get; private init; }

    /// <summary>密码不是登录密码，要到这一页另外建一个。</summary>
    public Uri? PasswordPage { get; private init; }

    /// <summary>地址里要写账号名。</summary>
    public bool NeedsUser { get; private init; }

    private const string Dsm = "synology", Nut = "jianguoyun", Cloud = "nextcloud", Mine = "markio";

    public static IReadOnlyList<DavKind> All { get; } =
    [
        new(Dsm, "群晖"),
        new(Nut, "坚果云") { Fixed = "https://dav.jianguoyun.com/dav/", PasswordPage = new Uri("https://www.jianguoyun.com/#/account/security") },
        new(Cloud, "Nextcloud") { NeedsUser = true },
        new(Mine, "Markio 服务端"),
        new("other", "其他"),
    ];

    /// <summary>照填的主机名补全。填的已经是写全了的 WebDAV 地址，就照填的来。</summary>
    /// <param name="host">主机名、IP，带不带 <c>https://</c>、端口都行。</param>
    public string Address(string host, string user = "")
    {
        if (Fixed is not null) return Fixed;
        var text = host.Trim();
        if (text.Length == 0) throw new Trouble(TroubleCode.BadServer, "要填服务器的地址");
        // QuickConnect 只给群晖自己的应用用，填它连不上，先说清楚。
        if (Id == Dsm && (!text.Contains('.') && !text.Contains(':') || text.Contains("quickconnect", StringComparison.OrdinalIgnoreCase)))
        {
            throw new Trouble(TroubleCode.BadServer, "QuickConnect 的地址只能给群晖自己的应用用，这里要填 NAS 的 IP 或者域名");
        }
        if (!Uri.TryCreate(text.Contains("://") ? text : $"https://{text}", UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.Host.Length == 0)
        {
            throw new Trouble(TroubleCode.BadServer, "服务器的地址不对，像 nas.example.com 这样");
        }
        var (scheme, name, path) = (url.Scheme, url.HostNameType == UriHostNameType.IPv6 ? $"[{url.IdnHost.Trim('[', ']')}]" : url.Host, url.AbsolutePath.Trim('/'));
        var port = url.IsDefaultPort ? "" : $":{url.Port}";
        switch (Id)
        {
            case Dsm:
                // 填的多半是打开后台的那个端口，WebDAV 是另外两个。
                if (url.IsDefaultPort || url.Port is 5000 or 5001) port = scheme == "http" || url.Port == 5000 ? ":5005" : ":5006";
                if (port == ":5005") scheme = "http";
                return $"{scheme}://{name}{port}/{(path.Length == 0 ? "" : path + "/")}";
            case Cloud:
                var at = path.IndexOf("remote.php", StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && path[at..].Contains("/files/", StringComparison.OrdinalIgnoreCase)) return $"{scheme}://{name}{port}/{path}/";
                if (user.Trim().Length == 0) throw new Trouble(TroubleCode.BadServer, "地址里要写账号名，先填账号");
                var home = (at >= 0 ? path[..at] : path.Split("index.php")[0].Split("apps/")[0]).Trim('/');
                return $"{scheme}://{name}{port}/{(home.Length == 0 ? "" : home + "/")}remote.php/dav/files/{Percent.EncodeAll(user.Trim())}/";
            case Mine:
                return $"{scheme}://{name}{port}/{(path is "" or "desk" ? "dav" : path)}/";
            default:
                return $"{scheme}://{name}{port}/{(path.Length == 0 ? "" : path + "/")}";
        }
    }

    /// <summary>照地址认是哪一种，改地址的时候好先摆上。</summary>
    public static DavKind Of(string address)
    {
        var id = !Uri.TryCreate(address, UriKind.Absolute, out var url) ? "other" : url.Host.EndsWith("jianguoyun.com", StringComparison.OrdinalIgnoreCase) ? Nut : url.Port is 5005 or 5006 ? Dsm
            : url.AbsolutePath.Contains("/remote.php/", StringComparison.OrdinalIgnoreCase) ? Cloud : "other";
        return All.First(one => one.Id == id);
    }
}
