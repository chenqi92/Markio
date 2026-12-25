using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markio;

/// <summary>登录换来的。当密码交给 <see cref="ILibrary.AddRemote"/>、<see cref="ILibrary.Reconnect"/> 就行，不要显示、不要记下来。</summary>
public sealed class Grant
{
    /// <summary>存进密钥库的样子。</summary>
    /// <param name="Until">到什么时候，1970 年以来的秒数。没说的是空的。</param>
    /// <param name="Account">是谁登录的，对面给的编号。没说的是空的。</param>
    /// <param name="Site">单位的盘传内容、取内容要另外带的那一张。用不着的是空的。</param>
    internal sealed record Shape(string Service, string App, string Access, string? Refresh = null, long? Until = null, string? Account = null, Site? Site = null)
    {
        /// <summary>打印出来也看不见里面。</summary>
        public override string ToString() => "令牌";
    }

    /// <summary>只给一台 SharePoint 用的令牌。接口不认它，别的主机一律不给。</summary>
    /// <param name="Host">哪一台主机。有这一张，就是那里说过不带不行。</param>
    internal sealed record Site(string Host, string Access, long? Until = null)
    {
        public override string ToString() => "令牌";
    }

    private const string Mark = "{\"service\":";

    internal Grant(Shape inside) => Inside = inside;

    internal Shape Inside { get; }

    public string ServiceId => Inside.Service;

    /// <summary>交给库的那一份。</summary>
    public string Secret => JsonSerializer.Serialize(Inside, GrantShape.Default.Shape);

    /// <summary>不是登录换来的，是人自己填的密码、令牌，就是空的。</summary>
    internal static Grant? Of(string secret)
    {
        if (!secret.StartsWith(Mark, StringComparison.Ordinal)) return null;
        try
        {
            return JsonSerializer.Deserialize(secret, GrantShape.Default.Shape) is { } inside ? new Grant(inside) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public override string ToString() => "令牌";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Grant.Shape))]
internal sealed partial class GrantShape : JsonSerializerContext;
