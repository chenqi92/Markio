using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>往外说话的唯一一个口子。</summary>
/// <param name="allowed">这个地址问过人了没有。</param>
/// <param name="sensed">人答应过把整个库发到这个地址没有。不说就是没有。</param>
internal sealed class Outlet(IStreams web, Func<string, bool> allowed, Func<string, bool>? sensed = null)
{
    /// <summary>想得久的模型、本机刚装模型的，头一个字要等好几分钟。人随时能停。</summary>
    public static TimeSpan Patience { get; } = TimeSpan.FromMinutes(5);

    /// <summary>等的时候用哪只钟。测试里换成不用等的。</summary>
    internal Func<TimeSpan, CancellationToken, Task> Rest { get; init; } = Task.Delay;

    /// <summary>
    /// 说一次，一边听一边给出来，最后一样一定是 <see cref="Heard.End"/>。没出来过字的，连不上、对面忙，自己再试，最多两次。
    /// 停下来就抛 <see cref="OperationCanceledException"/>，已经给出来的都算数。
    /// </summary>
    /// <remarks>只收 <see cref="Speech"/>，里面人写的字都是 <see cref="Cleaned"/>。没问过人的地址一个字也不发。</remarks>
    public async IAsyncEnumerable<Heard> Say(Route route, Speech speech, [EnumeratorCancellation] CancellationToken cancel)
    {
        if (!allowed(route.Door)) throw new InvalidOperationException("这个地址还没问过");
        await foreach (var one in Send(route, Phrasing.Of(route, speech), cancel).ConfigureAwait(false)) yield return one;
    }

    /// <summary>试一下通不通，发的是写死的一句，没有人的东西，不用先问。</summary>
    public async Task<string?> Try(Route route, CancellationToken cancel)
    {
        var hello = new Speech(null, [new Line.Asked(Cleaned.Of("只回一个字：好"))]);
        await foreach (var one in Send(route, Phrasing.Of(route, hello), cancel).ConfigureAwait(false))
        {
            if (one is not Heard.End end) continue;
            return end.Kind is EndKind.Failed or EndKind.Cut ? end.Message ?? "连接断了" : null;
        }
        return null;
    }

    /// <summary>对面嫌一次给得太多，或者不认得。</summary>
    /// <param name="more">对面的原话。</param>
    internal sealed class TooMany(string message, string? more) : Exception(message)
    {
        public string? More => more;
    }

    /// <summary>每一段的意思算成一串数，照给的先后。</summary>
    /// <param name="isPatient">在后台慢慢算的，对面嫌快就多等几回；人正等着的不等。</param>
    /// <exception cref="TooMany">给少一点也许就行。</exception>
    /// <exception cref="Trouble">连不上、对面忙的是 <see cref="TroubleCode.Busy"/>，过一会儿再来就行。</exception>
    public async Task<IReadOnlyList<float[]>> Vectors(Route route, IReadOnlyList<Cleaned> words, CancellationToken cancel, bool isPatient = true)
    {
        if (sensed?.Invoke(route.Door) != true) throw new InvalidOperationException("没答应过把整个库发到这个地址");
        if (route.Provider.Wire != Wire.Completions) throw new Trouble(TroubleCode.Other, "这一家不会算这个");
        var body = new JsonObject { ["model"] = route.Model, ["input"] = new JsonArray([.. words.Select(one => (JsonNode)one.Text)]) };
        var ask = new HttpAsk("POST", Phrasing.Link(route, "/embeddings"), Phrasing.Headers(route, true), System.Text.Encoding.UTF8.GetBytes(body.ToJsonString(Phrasing.Plain)));
        for (var tries = 0; ; tries++)
        {
            Mishap wrong;
            var (status, isAway) = (0, false);
            try
            {
                await using var flow = await web.Open(ask, Patience, cancel).ConfigureAwait(false);
                status = flow.Status;
                if (status is >= 200 and < 300) return Read(await flow.Text(64 << 20, cancel).ConfigureAwait(false), words.Count);
                wrong = Mishap.Of(status, await Words(flow, cancel).ConfigureAwait(false), flow.Header("Retry-After"), tries);
            }
            catch (Trouble trouble) when (status == 0 || trouble.IsAway)
            {
                (wrong, isAway) = (status == 0 ? Mishap.Of(trouble, tries) : Mishap.Lost(trouble), trouble.IsAway);
            }
            // 账户的事，给得再少也不行。
            if (status is 400 or 413 or 422 && !wrong.IsBroke) throw new TooMany(wrong.Words, wrong.More);
            // 名额是一分钟一分钟给的，几千段要等上好几回。
            var wait = wrong.Wait ?? (status is 429 or 503 or 529 && isPatient && tries < 10 ? TimeSpan.FromSeconds(20) : null);
            // 连不上的、对面忙的，过一会儿自己会好，和密钥、余额这些分得开。
            if (wait is null || !isPatient) throw new Trouble(isAway || status is 408 or 429 or >= 500 && !wrong.IsBroke ? TroubleCode.Busy : TroubleCode.BadServer, wrong.Words);
            await Rest(wait.Value, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>没成的原话。说到一半断了的，就当没说。</summary>
    private static async Task<string> Words(HttpFlow flow, CancellationToken cancel)
    {
        try
        {
            return await flow.Text(1 << 16, cancel).ConfigureAwait(false);
        }
        catch (Trouble)
        {
            return "";
        }
    }

    /// <summary>该是一张表的地方，回来的是一张网页。</summary>
    internal static bool IsPage(string body) => body.AsSpan().TrimStart("\uFEFF \r\n\t") is ['<', ..];

    private static IReadOnlyList<float[]> Read(string body, int count)
    {
        if (IsPage(body)) throw new Trouble(TroubleCode.BadServer, Mishap.Of(Hearing.WebPage, "").Words);
        try
        {
            using var node = JsonDocument.Parse(body);
            var all = new float[count][];
            foreach (var (at, one) in node.RootElement.GetProperty("data").EnumerateArray().Index())
            {
                all[one.TryGetProperty("index", out var own) ? own.GetInt32() : at] = [.. one.GetProperty("embedding").EnumerateArray().Select(number => number.GetSingle())];
            }
            if (all.All(one => one is { Length: > 0 })) return all;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            // 下面一起说。
        }
        throw new Trouble(TroubleCode.BadServer, "它回的不是一串数，换一个模型");
    }

    private async IAsyncEnumerable<Heard> Send(Route route, HttpAsk ask, [EnumeratorCancellation] CancellationToken cancel)
    {
        for (var tries = 0; ; tries++)
        {
            var (hearing, wrong) = (new Hearing(route.Provider.Wire), (Mishap?)null);
            HttpFlow? flow = null;
            try
            {
                flow = await web.Open(ask, Patience, cancel).ConfigureAwait(false);
            }
            catch (Trouble trouble)
            {
                wrong = Mishap.Of(trouble, tries);
            }
            if (flow is not null)
            {
                await using var _ = flow;
                if (flow.Status is >= 200 and < 300)
                {
                    var (chunk, isOpen, lost) = (new byte[16_384], true, (Trouble?)null);
                    while (isOpen && !hearing.IsOver)
                    {
                        var size = 0;
                        try
                        {
                            size = await flow.Read(chunk, cancel).ConfigureAwait(false);
                        }
                        catch (Trouble trouble)
                        {
                            // 半路断了，照没说完收尾。
                            lost = trouble;
                        }
                        isOpen = size > 0;
                        List<Heard> fresh = [.. isOpen ? hearing.Feed(chunk.AsSpan(0, size)) : hearing.Close()];
                        if (fresh is [.., Heard.End { Kind: EndKind.Failed or EndKind.Cut } end])
                        {
                            wrong = end.Kind == EndKind.Cut ? Mishap.Lost(lost) : Mishap.Of(end.Code ?? "", end.Message ?? "", tries);
                            // 出来过字的一次都不重试，不然人看见的会忽然没了又重来。
                            if (hearing.HasSpoken) wrong = wrong with { Wait = null };
                            // 还要再试的，这一次的全扔掉。
                            if (wrong.Wait is null) fresh[^1] = end with { Message = wrong.Words };
                            else fresh.Clear();
                        }
                        foreach (var one in fresh) yield return one;
                    }
                    if (wrong?.Wait is null) yield break;
                }
                else wrong = Mishap.Of(flow.Status, await Words(flow, cancel).ConfigureAwait(false), flow.Header("Retry-After"), tries);
            }
            if (wrong!.Wait is not { } wait)
            {
                yield return new Heard.End(EndKind.Failed, null, wrong.Words);
                yield break;
            }
            await Rest(wait, cancel).ConfigureAwait(false);
        }
    }
}
