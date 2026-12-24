using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Markio.Chat;

/// <summary>往外说话的唯一一个口子。</summary>
/// <param name="allowed">这个地址问过人了没有。</param>
internal sealed class Outlet(IStreams web, Func<string, bool> allowed)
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
    internal sealed class TooMany(string message) : Exception(message);

    /// <summary>每一段的意思算成一串数，照给的先后。</summary>
    /// <param name="isPatient">在后台慢慢算的，对面嫌快就多等几回；人正等着的不等。</param>
    /// <exception cref="TooMany">给少一点也许就行。</exception>
    public async Task<IReadOnlyList<float[]>> Vectors(Route route, IReadOnlyList<Cleaned> words, CancellationToken cancel, bool isPatient = true)
    {
        if (!allowed(route.Door)) throw new InvalidOperationException("这个地址还没问过");
        if (route.Provider.Wire != Wire.Completions) throw new Trouble(TroubleCode.Other, "这一家不会算这个");
        var body = new JsonObject { ["model"] = route.Model, ["input"] = new JsonArray([.. words.Select(one => (JsonNode)one.Text)]) };
        var ask = new HttpAsk("POST", Phrasing.Link(route, "/embeddings"), Phrasing.Headers(route, true), System.Text.Encoding.UTF8.GetBytes(body.ToJsonString(Phrasing.Plain)));
        for (var tries = 0; ; tries++)
        {
            Mishap wrong;
            var (status, said) = (0, "");
            try
            {
                await using var flow = await web.Open(ask, Patience, cancel).ConfigureAwait(false);
                (status, said) = (flow.Status, await flow.Text(64 << 20, cancel).ConfigureAwait(false));
                if (status is >= 200 and < 300) return Read(said, words.Count);
                wrong = Mishap.Of(status, said, flow.Header("Retry-After"), tries);
            }
            catch (Trouble trouble) when (status is not (>= 200 and < 300))
            {
                wrong = trouble.Code is TroubleCode.Offline or TroubleCode.Slow ? Mishap.Of(0, "", null, tries) : new Mishap(trouble.Message);
            }
            if (status is 400 or 413 or 422) throw new TooMany(wrong.Words);
            // 名额是一分钟一分钟给的，几千段要等上好几回。
            var wait = wrong.Wait ?? (status is 429 or 503 or 529 && isPatient && tries < 10 ? TimeSpan.FromSeconds(20) : null);
            if (wait is null || !isPatient) throw new Trouble(TroubleCode.BadServer, wrong.Words);
            await Rest(wait.Value, cancel).ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<float[]> Read(string body, int count)
    {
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
                wrong = Mishap.Of(0, "", null, tries);
                // 证书不对、地址写错的，再试也一样。
                if (trouble.Code is not (TroubleCode.Offline or TroubleCode.Slow)) wrong = new Mishap(trouble.Message);
            }
            if (flow is not null)
            {
                await using var _ = flow;
                if (flow.Status is >= 200 and < 300)
                {
                    var (chunk, isOpen) = (new byte[16_384], true);
                    while (isOpen && !hearing.IsOver)
                    {
                        var size = 0;
                        try
                        {
                            size = await flow.Read(chunk, cancel).ConfigureAwait(false);
                        }
                        catch (Trouble)
                        {
                            // 半路断了，照没说完收尾。
                        }
                        isOpen = size > 0;
                        foreach (var one in (isOpen ? hearing.Feed(chunk.AsSpan(0, size)) : hearing.Close()).ToList())
                        {
                            if (one is not Heard.End { Kind: EndKind.Failed or EndKind.Cut } end)
                            {
                                yield return one;
                                continue;
                            }
                            wrong = end.Kind == EndKind.Cut ? new Mishap("连接断了", null, tries < 2 ? TimeSpan.FromSeconds(1) : null) : Mishap.Of(end.Code ?? "", end.Message ?? "", tries);
                            // 出来过字的一次都不重试，不然人看见的会忽然没了又重来。
                            if (hearing.HasSpoken || wrong.Wait is null)
                            {
                                yield return end with { Message = wrong.Words };
                                yield break;
                            }
                        }
                    }
                    if (wrong is null) yield break;
                }
                else wrong = Mishap.Of(flow.Status, await flow.Text(1 << 16, cancel).ConfigureAwait(false), flow.Header("Retry-After"), tries);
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
