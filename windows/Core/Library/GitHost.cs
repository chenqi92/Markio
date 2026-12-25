namespace Markio;

/// <summary>粘贴来的仓库地址是哪一家的。</summary>
/// <param name="Name">给人看的名字，自己架的就是主机名。</param>
/// <param name="TokenPage">在哪里新建令牌。自己架的说不上来，是空的。</param>
/// <param name="Login">能直接登录的，照它去 <see cref="ILibrary.AskCode"/>、<see cref="ILibrary.SignIn(Service, string?, Func{Uri, Task}, CancellationToken)"/>。<see cref="Service.App"/> 空着的要先有应用编号。</param>
/// <param name="NeedsUser">光有令牌不够，还要填账号名。</param>
public sealed record GitHost(string Id, string Name, Uri? TokenPage, Service? Login, bool NeedsUser)
{
    private static readonly (string Host, string Id, string Name)[] Public =
    [
        ("github.com", "github", "GitHub"), ("gitlab.com", "gitlab", "GitLab"), ("gitee.com", "gitee", "Gitee"), ("bitbucket.org", "bitbucket", "Bitbucket"),
        ("codeberg.org", "codeberg", "Codeberg"), ("dev.azure.com", "azure", "Azure DevOps"),
    ];

    /// <summary>几家大的，证书不对就是真的有问题，不让人点过去。</summary>
    internal static bool IsPublic(string host) => Public.Any(one => one.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || host.EndsWith($".{one.Host}", StringComparison.OrdinalIgnoreCase));

    /// <summary>认不出是个地址的是空的。</summary>
    public static GitHost? Of(string address)
    {
        if (GitAddress.Read(address) is not { } read) return null;
        var host = new Uri(read.Address).Host.ToLowerInvariant();
        var known = Public.FirstOrDefault(one => one.Host == host);
        var login = Services.For(new Origin.Git(read.Address));
        if (known.Id is null) return new GitHost("own", host, null, login, NeedsUser: false);
        // 这两家的令牌不带账号名不认。
        return new GitHost(known.Id, known.Name, known.Id == "azure" ? new Uri("https://dev.azure.com/_usersSettings/tokens") : read.TokenPage, login, known.Id is "gitee" or "codeberg");
    }
}
