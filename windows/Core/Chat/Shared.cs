using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Markio.Chat;

/// <summary>说话的方式。</summary>
public enum Wire
{
    /// <summary>发到 <c>/v1/messages</c>。</summary>
    [JsonStringEnumMemberName("anthropic")] Messages,

    /// <summary>发到 <c>/chat/completions</c>。</summary>
    [JsonStringEnumMemberName("openai")] Completions,
}

/// <summary>能接的一家。</summary>
/// <param name="Base">地址，后面接着写路径。空的要人自己填。</param>
/// <param name="Keys">去哪里拿密钥。</param>
/// <param name="Cn">大陆能直接用。</param>
/// <param name="LimitKey">上限写在哪个名字里。</param>
/// <param name="Usage">能不能要用量。</param>
/// <param name="Keyless">可以不填密钥。</param>
/// <param name="Local">在本机或者家里，允许不加密。</param>
public sealed record Provider(
    string Id, string Name, Wire Wire, string Base, string? Keys = null, bool Cn = false, string LimitKey = "max_tokens", bool Usage = true, bool Keyless = false, bool Local = false);

/// <summary>给它看什么。</summary>
public enum TaskOn
{
    /// <summary>选中的，没选就是光标所在的一段。</summary>
    [JsonStringEnumMemberName("selection")] Selection,
    [JsonStringEnumMemberName("page")] Page,

    /// <summary>光标前面的。</summary>
    [JsonStringEnumMemberName("before")] Before,
}

/// <summary>结果怎么放。</summary>
public enum TaskPut
{
    [JsonStringEnumMemberName("replace")] Replace,
    [JsonStringEnumMemberName("after")] After,
    [JsonStringEnumMemberName("show")] Show,
}

/// <summary>能替人做的一件事。</summary>
/// <param name="Keys">用拼音、英文也找得到。</param>
/// <param name="Say">对模型说的话。</param>
public sealed record ChatTask(string Id, string Name, string Keys, TaskOn On, TaskPut Put, string Say)
{
    /// <summary>要先挑一种语言。</summary>
    public bool NeedsLanguage => Say.Contains("{language}", StringComparison.Ordinal);

    /// <summary>要人先说怎么改。</summary>
    public bool NeedsWords => Say.Contains("{ask}", StringComparison.Ordinal);

    public string Told(string? language, string? words) => Say.Replace("{language}", language).Replace("{ask}", words);
}

/// <summary>让模型自己翻笔记时给它的一样工具。</summary>
/// <param name="Input">参数的样子，原样给出去。</param>
/// <param name="Writes">只是提议，要人点了才写。</param>
public sealed record Tool(string Name, string Description, JsonObject Input, bool Writes = false);

/// <summary>像密钥的一种样子。</summary>
/// <param name="Hide">换掉的是第几组，0 是整个。</param>
/// <param name="Stop">后面紧跟着这些字符的不算。</param>
internal sealed record SecretRule(string Name, string Pattern, int Hide, SecretNeeds? Needs = null, string Stop = "");

/// <summary>换掉的字里至少要有几个数字、大写、小写。</summary>
internal sealed record SecretNeeds(int Digit = 0, int Upper = 0, int Lower = 0);

/// <param name="Columns">表格里名字带着这些字的列，整列换掉。</param>
internal sealed record SecretFile(string About, IReadOnlyList<SecretRule> Rules, IReadOnlyList<string> Columns);

/// <summary>几端共用的那几份名单，编译的时候放进来的。</summary>
public static class Shared
{
    private sealed record ProviderFile(string About, IReadOnlyList<Provider> Providers, IReadOnlyList<string> Hides);

    private sealed record TaskFile(string About, string System, IReadOnlyList<string> Languages, IReadOnlyList<ChatTask> Tasks);

    private sealed record ToolFile(string About, string System, IReadOnlyList<Tool> Tools);

    /// <summary>不认识的字段、少了的字段都算错：多半是名字写错了，不能装作没事。</summary>
    internal static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, Converters = { new JsonStringEnumConverter() },
    };

    private static readonly Lazy<ProviderFile> providers = new(() => Read<ProviderFile>("providers.json"));
    private static readonly Lazy<TaskFile> tasks = new(() => Read<TaskFile>("tasks.json"));
    private static readonly Lazy<ToolFile> tools = new(() => Read<ToolFile>("tools.json"));
    private static readonly Lazy<SecretFile> secrets = new(() => Read<SecretFile>("secrets.json"));

#if CN_ONLY
    public static IReadOnlyList<Provider> Providers { get; } = [.. providers.Value.Providers.Where(one => one.Cn)];
#else
    public static IReadOnlyList<Provider> Providers => providers.Value.Providers;
#endif

    /// <summary>名字里有这些的不是拿来聊天的。</summary>
    public static IReadOnlyList<string> Hides => providers.Value.Hides;

    public static IReadOnlyList<ChatTask> Tasks => tasks.Value.Tasks;
    public static IReadOnlyList<string> Languages => tasks.Value.Languages;
    public static IReadOnlyList<Tool> Tools => tools.Value.Tools;

    /// <summary>做一件事时先交代的，和让它自己翻笔记时先交代的。</summary>
    public static string TaskSystem => tasks.Value.System;
    public static string ToolSystem => tools.Value.System;

    /// <summary>什么算密钥。</summary>
    internal static SecretFile Secrets => secrets.Value;

    public static Provider? Provider(string? id) => Providers.FirstOrDefault(one => one.Id == id);

    private static T Read<T>(string name)
    {
        using var stream = typeof(Shared).Assembly.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<T>(stream, Strict)!;
    }
}
