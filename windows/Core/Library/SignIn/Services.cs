using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markio;

/// <summary>要登录的一家。</summary>
/// <param name="App">应用编号，不是秘密。空的由人填自己登记的。</param>
/// <param name="Authorize">在网页上登录的地址。</param>
/// <param name="Device">显示几位字、到网页上去填的那种登录。</param>
/// <param name="Extra">要多带的几样。</param>
/// <param name="Redirects">各端登记时写的回来的地址。</param>
/// <param name="Register">去哪里登记。</param>
public sealed record Service(
    string Id, string Name, string App, string Token, string Scope, string Register, string? Authorize = null, string? Device = null,
    IReadOnlyDictionary<string, string>? Extra = null, Redirects? Redirects = null);

public sealed record Redirects(string Apple, string Android, string Windows);

/// <summary>几端共用的那份名单，编译的时候放进来的。</summary>
public static partial class Services
{
    internal sealed record Page(string About, IReadOnlyList<Service> Services);

    /// <summary>不认识的字段、少了的字段都算错：多半是名字写错了，不能装作没事。</summary>
    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(Page))]
    internal sealed partial class ServiceShape : JsonSerializerContext;

    private static readonly Lazy<IReadOnlyList<Service>> all = new(() =>
    {
        using var stream = typeof(Services).Assembly.GetManifestResourceStream("services.json")!;
        return JsonSerializer.Deserialize(stream, ServiceShape.Default.Page)!.Services;
    });

    public static IReadOnlyList<Service> All => all.Value;

    public static Service? Find(string? id) => id == China.Id ? China : All.FirstOrDefault(one => one.Id == id);

    /// <summary>世纪互联的 OneDrive：登录、接口的地址都是另外的，应用也要在那边另外登记，两边的令牌不通用。</summary>
    public static Service China { get; } = All.First(one => one.Id == "onedrive") with
    {
        Id = "onedrive-cn", Name = "OneDrive（世纪互联）", App = "", Register = "https://portal.azure.cn",
        Authorize = "https://login.chinacloudapi.cn/common/oauth2/v2.0/authorize", Token = "https://login.chinacloudapi.cn/common/oauth2/v2.0/token",
        // 不写明是哪一边的接口，会当成全球版的。
        Scope = "https://microsoftgraph.chinacloudapi.cn/Files.ReadWrite offline_access",
    };

    /// <summary>这个仓库所在的那一家能不能直接登录。不能的让人填令牌。</summary>
    public static Service? For(Origin.Git origin) => Uri.TryCreate(origin.Address, UriKind.Absolute, out var url)
        ? All.FirstOrDefault(one => (one.Id is "github" or "gitlab") && new Uri(one.Token).Host.Equals(url.Host, StringComparison.OrdinalIgnoreCase)) : null;
}
