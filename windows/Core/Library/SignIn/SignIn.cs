using System.Text;

namespace Markio;

/// <summary>到网页上去填的几位字。</summary>
/// <param name="Words">给人看的那几位，像 <c>WDJB-MJHT</c>。</param>
/// <param name="Page">去哪里填。</param>
/// <param name="Until">到什么时候作废。</param>
public sealed record DeviceCode(string Words, Uri Page, DateTimeOffset Until)
{
    internal Service Service { get; init; } = null!;
    internal string App { get; init; } = "";
    internal string Code { get; init; } = "";
    internal int Interval { get; init; } = 5;

    /// <summary>换令牌用的那一串不能印出来。</summary>
    public override string ToString() => Words;
}

/// <summary>登录：打开网页、等人点同意、换回令牌。</summary>
internal sealed class SignIn(ITransport transport)
{
    /// <summary>这么久没回来就不等了。</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(5);

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    public Func<TimeSpan, CancellationToken, Task> Rest { get; init; } = Task.Delay;

    /// <summary>名单里的编号空着的，要人填自己的。</summary>
    private static string App(Service service, string? app) => (service.App.Length > 0 ? service.App : app?.Trim()) is { Length: > 0 } id
        ? id : throw new Trouble(TroubleCode.BadCredentials, $"还没有填 {service.Name} 的应用编号");

    /// <param name="open">用系统浏览器打开。</param>
    public async Task<Grant> Browser(Service service, string? app, Func<Uri, Task> open, CancellationToken cancel)
    {
        var id = App(service, app);
        if (service is not { Authorize: not null, Redirects: { } redirects }) throw new Trouble(TroubleCode.Other, $"{service.Name} 不能在网页上登录");
        using var door = new Doorbell(redirects.Windows);
        var (verifier, state) = (Tokens.Random(), Tokens.Random());
        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        late.CancelAfter(Patience);
        if (Tokens.IsImplicit(service))
        {
            try
            {
                var waiting = door.WaitImplicit(state, () => Now().ToUnixTimeSeconds(), service, id, late.Token);
                try
                {
                    await open(Tokens.Page(service, id, door.Address, verifier, state));
                }
                catch
                {
                    late.Cancel();
                    await Crowd.Ended(waiting);
                    throw;
                }
                return await waiting;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new Trouble(TroubleCode.Slow, "等了五分钟，网页上没有登录");
            }
        }
        string code;
        try
        {
            // 先等着再打开，早就登录过的浏览器一眨眼就回来了。
            var waiting = door.Wait(state, late.Token);
            try
            {
                await open(Tokens.Page(service, id, door.Address, verifier, state));
            }
            catch
            {
                late.Cancel();
                await Crowd.Ended(waiting);
                throw;
            }
            code = await waiting;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new Trouble(TroubleCode.Slow, "等了五分钟，网页上没有登录");
        }
        var reply = await Ask(service.Token, Tokens.Exchange(id, code, door.Address, verifier), cancel);
        return Tokens.Read(reply, Now().ToUnixTimeSeconds(), service, id);
    }

    /// <summary>要几位字来。</summary>
    public async Task<DeviceCode> Code(Service service, string? app, CancellationToken cancel)
    {
        var id = App(service, app);
        if (service.Device is not { } address) throw new Trouble(TroubleCode.Other, $"{service.Name} 不能这样登录");
        var body = await Ask(address, service.Scope.Length > 0 ? Tokens.Form(("client_id", id), ("scope", service.Scope)) : Tokens.Form(("client_id", id)), cancel);
        return Tokens.Device(body, Now()) with { Service = service, App = id };
    }

    /// <summary>等人在网页上填好。</summary>
    public async Task<Grant> Wait(DeviceCode code, CancellationToken cancel)
    {
        var form = Tokens.Form(("client_id", code.App), ("device_code", code.Code), ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"));
        for (var pause = code.Interval; ;)
        {
            await Rest(TimeSpan.FromSeconds(pause), cancel);
            if (Now() >= code.Until) throw new Trouble(TroubleCode.Slow, "等太久，这几位字已经过期了，重新来一次");
            byte[] body;
            try
            {
                body = await Ask(code.Service.Token, form, cancel);
            }
            catch (Trouble trouble) when (trouble.Code is TroubleCode.Offline or TroubleCode.Slow or TroubleCode.BadServer)
            {
                // 断一下网不要紧，这几位字还没过期。
                continue;
            }
            if (Tokens.Pause(body, pause) is not { } next) return Tokens.Read(body, Now().ToUnixTimeSeconds(), code.Service, code.App);
            pause = next;
        }
    }

    /// <summary>拿续期令牌换一套新的。</summary>
    /// <param name="host">只要这一台 SharePoint 的。空的是换接口用的。</param>
    public async Task<Grant> Renew(Grant old, CancellationToken cancel, string? host = null)
    {
        var inside = old.Inside;
        if (Services.Find(inside.Service) is not { } service || inside.Refresh is not { } refresh) throw Tokens.Expired();
        var scope = host is not null ? Tokens.Site(host) : service.Id is "onedrive" or "onedrive-cn" ? service.Scope : null;
        var body = await Ask(service.Token, Tokens.Refresh(inside.App, refresh, scope), cancel);
        var now = Now().ToUnixTimeSeconds();
        return host is null ? Tokens.Read(body, now, service, inside.App, old) : Tokens.Site(body, now, host, old);
    }

    private async Task<byte[]> Ask(string address, string form, CancellationToken cancel)
    {
        var headers = HttpAsk.Table(("Accept", "application/json"), ("Content-Type", "application/x-www-form-urlencoded"), ("Accept-Encoding", "identity"));
        // 不跟着跳转：表单里有续期令牌，只能给说好的那一家。
        var reply = await transport.Send(new HttpAsk("POST", new Uri(address), headers, Encoding.ASCII.GetBytes(form)), cancel);
        return reply.Status switch
        {
            429 => throw new Trouble(TroubleCode.Offline, "问得太勤，登录的服务器让歇一会儿"),
            >= 500 or >= 300 and < 400 or 404 => throw new Trouble(TroubleCode.BadServer, $"登录的服务器出错了（{reply.Status}）"),
            _ => reply.Body,
        };
    }
}
