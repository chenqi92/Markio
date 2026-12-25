namespace Markio.Chat;

/// <summary>模型这一头的家底：用哪一家、密钥、名单、往外说话的口子、存着的对话。几个窗口共用一份，只在界面线程上用。</summary>
public sealed class Assistant
{
    private readonly ISecretStore secrets;
    private readonly IMemory memory;
    private readonly IStreams web;

    /// <summary>拉来的名单，按哪一家、哪个地址记。</summary>
    private readonly Dictionary<string, IReadOnlyList<ModelName>> names = [];

    internal Outlet Outlet { get; }
    public Chats Chats { get; }

    /// <summary>给别的软件用的那个口子。</summary>
    public Serving Serving { get; }

    /// <summary>意思相近也找得到的那一份。</summary>
    public Sensing Sensing { get; }

    /// <summary>换了模型、改了设置。</summary>
    public event Action? Changed;

    public Assistant(string home, ISecretStore secrets, IMemory memory) : this(home, secrets, memory, new Web())
    {
    }

    internal Assistant(string home, ISecretStore secrets, IMemory memory, IStreams web, Func<TimeSpan, CancellationToken, Task>? rest = null)
    {
        (this.secrets, this.memory, this.web, Chats) = (secrets, memory, web, new Chats(Path.Combine(home, "chats")));
        // 口子自己核对，不靠叫的人记得问。
        Outlet = new Outlet(web, door => memory.Talking.Allowed.Contains(door), door => memory.Talking.SensesAt == door) { Rest = rest ?? Task.Delay };
        (Serving, Sensing) = (new Serving(this, secrets), new Sensing(this, home));
        // 从前换过一家、那时候没有跟着停的，一读回来就停。
        if (memory.Talking.Tidy() is var tidy && tidy != memory.Talking) memory.Talking = tidy;
    }

    // 正开着的对话

    /// <summary>几个窗口看同一次的，拿到的是同一个。</summary>
    private readonly Dictionary<Guid, Conversation> open = [];

    internal Conversation New(ILibrary library)
    {
        // 新开了没说过话的不用留着。
        foreach (var (id, _) in open.Where(it => it.Value.Turns.Count == 0 && !it.Value.IsRunning).ToList()) open.Remove(id);
        var made = new Conversation(this, library);
        return open[made.Id] = made;
    }

    /// <summary>说过话了，从此留着。</summary>
    internal void Hold(Conversation one) => open.TryAdd(one.Id, one);

    internal async Task<Conversation?> Open(Guid id, ILibrary library)
    {
        if (open.TryGetValue(id, out var ready)) return ready;
        if (await Task.Run(() => Chats.Open(id)) is not { } file) return null;
        // 读的时候另一个窗口已经开好了。
        return open.TryGetValue(id, out ready) ? ready : open[id] = new Conversation(this, library, file);
    }

    /// <summary>以前的对话。</summary>
    public async Task<IReadOnlyList<ChatCard>> History(string words = "")
    {
        var unsaved = await Settle();
        return await Task.Run(() => Chats.All(words, [.. unsaved.Select(one => one.File)]));
    }

    /// <summary>都存一遍，返回还是没存进去的。</summary>
    private async Task<List<Conversation>> Settle()
    {
        await Task.WhenAll(open.Values.Select(one => one.Save()));
        return [.. open.Values.Where(one => one.Unsaved is not null)];
    }

    /// <summary>要走了，再存一遍：还没存进去、也没说过不要了的头一次对话。都好了是空的。</summary>
    public async Task<Conversation?> Unsaved() => (await Settle()).Find(one => !one.IsGivenUp);

    public async Task Rename(Guid id, string name, ILibrary library)
    {
        if (await Open(id, library) is { } one) await one.Rename(name);
    }

    /// <summary>删掉。看着它的窗口都会知道。</summary>
    public async Task Delete(Guid id)
    {
        if (open.Remove(id, out var one)) one.Forget();
        await Task.Run(() => Chats.Delete(id));
    }

    /// <summary>要退出了：正说着的停下，说过的都存好。</summary>
    public async Task Leave()
    {
        await Serving.Close();
        await Sensing.Leave();
        foreach (var one in open.Values) one.Stop();
        for (var wait = 0; wait < 50 && open.Values.Any(one => one.IsRunning); wait++) await Task.Delay(20);
        await Task.WhenAll(open.Values.Select(one => one.Save()));
    }

    // 设置

    public Talking Setup
    {
        get => memory.Talking;
        set
        {
            var isOn = memory.Talking.Senses is not null;
            memory.Talking = value.Tidy();
            // 换了一家、不用模型了，后台也马上停下。算好的留着，再打开要重新问。
            if (isOn && memory.Talking.Senses is null) Sensing.Halt();
            Changed?.Invoke();
        }
    }

    /// <summary>正用着的模型。空的是还没选。</summary>
    public Pick? Now => Setup.Now is { } pick && Shared.Provider(pick.Provider) is not null ? pick : null;

    /// <summary>改用这一个，记着。</summary>
    public void Use(Pick pick)
    {
        var used = Setup.Used.Where(one => (one.Provider, one.Id) != (pick.Provider, pick.Id)).Prepend(pick).Take(8);
        Setup = Setup with { Now = pick, Used = [.. used] };
    }

    /// <summary>这一家的地址，人改过的照改过的。</summary>
    public string BaseOf(Provider provider) => Setup.Bases.TryGetValue(provider.Id, out var own) && own.Length > 0 ? own : provider.Base;

    public void SetBase(Provider provider, string address)
    {
        var all = new Dictionary<string, string>(Setup.Bases);
        if (address.Trim() is { Length: > 0 } own && own.TrimEnd('/') != provider.Base) all[provider.Id] = own;
        else all.Remove(provider.Id);
        Setup = Setup with { Bases = all };
    }

    // 密钥

    /// <summary>密钥跟着地址走：地址改到别处的，另外记一份。换回来还认得，只改了路径的不算换。</summary>
    private string NameOf(string provider) =>
        Shared.Provider(provider) is { } one && Chat.Route.DoorOf(BaseOf(one)) is var door && door != Chat.Route.DoorOf(one.Base) ? $"ai:{provider} {door}" : $"ai:{provider}";

    /// <summary>系统的凭据可能要等一下，不占着界面。</summary>
    private Task<string> Key(string provider)
    {
        // 名字照这会儿的地址定下来，等的时候改了地址也不会拿错。
        var name = NameOf(provider);
        return Task.Run(() => secrets.Secret(name) ?? "");
    }

    public async Task<bool> HasKey(string provider) => (await Key(provider)).Length > 0;

    /// <summary>空的就是删掉。</summary>
    public async Task SetKey(string provider, string? key)
    {
        var (name, door) = (NameOf(provider), DoorOf(provider));
        await Task.Run(() => secrets.Set(name, key?.Trim() is { Length: > 0 } own ? own : null));
        names.Remove(door);
        Changed?.Invoke();
    }

    /// <summary>不用模型了：回到什么都不发的样子，后台算意思的也停下。密钥、用过哪几个都还在。</summary>
    public void Rest() => Setup = Setup with { Now = null };

    /// <summary>密钥删掉。没有它就用不了的那一家，正用着的、用过的也一起忘掉。</summary>
    public async Task DropKey(Provider provider)
    {
        await SetKey(provider.Id, null);
        if (provider.Keyless) return;
        Setup = Setup with { Now = Setup.Now?.Provider == provider.Id ? null : Setup.Now, Used = [.. Setup.Used.Where(one => one.Provider != provider.Id)] };
    }

    // 往哪里发

    private string DoorOf(string provider) => Shared.Provider(provider) is { } one ? $"{provider} {BaseOf(one)}" : provider;

    /// <param name="pick">不说就是正用着的。</param>
    /// <exception cref="Trouble">还没选、地址不对、没填密钥。</exception>
    public async Task<Route> Route(Pick? pick = null)
    {
        if ((pick ?? Now) is not { } own || Shared.Provider(own.Provider) is not { } provider) throw new Trouble(TroubleCode.Other, "先选一个模型");
        var (address, key) = (BaseOf(provider), await Key(provider.Id));
        if (key.Length == 0 && !provider.Keyless) throw new Trouble(TroubleCode.BadCredentials, $"先填 {provider.Name} 的密钥");
        var route = new Route(provider, own.Id, address, key);
        return route.Fault is { } fault ? throw new Trouble(TroubleCode.Other, fault) : route;
    }

    /// <summary>这个地址还没问过人。</summary>
    public bool NeedsAsking(Route route) => !Setup.Allowed.Contains(route.Door);

    public void Allow(Route route)
    {
        if (NeedsAsking(route)) Setup = Setup with { Allowed = [.. Setup.Allowed, route.Door] };
    }

    // 名单

    /// <summary>这一家有哪些模型。拉过一次就记着，<paramref name="isAgain"/> 是重新拉。</summary>
    public async Task<IReadOnlyList<ModelName>> Names(Provider provider, bool isAgain = false, CancellationToken cancel = default)
    {
        var door = DoorOf(provider.Id);
        if (!isAgain && names.TryGetValue(door, out var ready)) return ready;
        var route = await Route(new Pick(provider.Id, "", ""));
        return names[door] = await Task.Run(() => ModelNames.All(route, web, cancel), cancel);
    }

    /// <summary>这一家有哪些能算意思的模型。</summary>
    public async Task<IReadOnlyList<ModelName>> Senses(Provider provider, CancellationToken cancel = default)
    {
        var route = await Route(new Pick(provider.Id, "", ""));
        return await Task.Run(() => ModelNames.All(route, web, cancel, areVectors: true), cancel);
    }

    /// <summary>拉过的名单，没拉过是空的。</summary>
    public IReadOnlyList<ModelName>? Known(Provider provider) => names.GetValueOrDefault(DoorOf(provider.Id));

    /// <summary>试一下通不通。空的是通了，不然是为什么。发的是写死的一句。</summary>
    public async Task<string?> Try(CancellationToken cancel = default)
    {
        try
        {
            var route = await Route();
            return await Task.Run(() => Outlet.Try(route, cancel), cancel);
        }
        catch (Trouble trouble)
        {
            return trouble.Message;
        }
    }
}
