namespace Markio;

/// <summary>这台设备现在用的网。由各个平台自己告诉。</summary>
public interface INetwork
{
    /// <summary>按流量算钱：手机热点、随身网卡，或者人在系统里这样设过。</summary>
    bool IsMetered { get; }

    /// <summary>换了网，或者算不算钱变了。哪个线程上叫都行。</summary>
    event Action? Changed;
}

/// <summary>说不清是什么网的，都当成不算钱的。</summary>
public sealed class PlainNetwork : INetwork
{
    public bool IsMetered => false;

    public event Action? Changed
    {
        add { }
        remove { }
    }
}

/// <summary>每处来源一根自己的线：认过的证书、断过的连接都不串到别处去。</summary>
/// <param name="only">给了就都走它，测试用的。</param>
internal sealed class Wires(ITransport? only, Vouched vouched, string? home = null) : IDisposable
{
    private readonly Dictionary<PlaceId, ITransport> all = [];
    private readonly Lock identityGate = new();
    private DeviceIdentity? identity;

    /// <summary>登录走的这一根。几家的地址都是固定的，证书不对绝不放行。</summary>
    public ITransport Plain { get; } = only ?? new Web();

    public DeviceIdentity DeviceIdentity()
    {
        lock (identityGate)
        {
            return identity ??= Markio.DeviceIdentity.LoadOrCreate(home ?? Path.Combine(Path.GetTempPath(), "markio-ephemeral-peer"));
        }
    }

    public Web MakePeerPairingWire(string? expectedSpki, Action<byte[]> spkiRecorder) =>
        new(
            patience: TimeSpan.FromSeconds(15),
            vouched: null,
            peerClient: DeviceIdentity(),
            pinnedServerSpki: expectedSpki,
            serverSpkiRecorder: spkiRecorder);

    /// <summary>还没定下是哪一处的时候先用的。用完关掉，或者交给 <see cref="Adopt"/>。</summary>
    public ITransport Make(Origin origin) => only ?? (origin is Origin.Peer peer
        ? new Web(vouched: null, peerClient: DeviceIdentity(), pinnedServerSpki: peer.Spki)
        : new Web(vouched: Vouched.MayAsk(origin) ? vouched : null));

    public ITransport For(PlaceId place, Origin origin) => all.TryGetValue(place, out var ready) ? ready : all[place] = Make(origin);

    public void Adopt(PlaceId place, ITransport wire)
    {
        Drop(place);
        all[place] = wire;
    }

    /// <summary>已经是哪一处的了。</summary>
    public bool Holds(ITransport wire) => all.ContainsValue(wire);

    public void Drop(PlaceId place)
    {
        if (all.Remove(place, out var wire)) Close(wire);
    }

    public void Close(ITransport wire)
    {
        if (wire != only) (wire as IDisposable)?.Dispose();
    }

    public void Dispose()
    {
        foreach (var wire in all.Values) Close(wire);
        all.Clear();
        (Plain as IDisposable)?.Dispose();
        lock (identityGate)
        {
            identity?.Dispose();
            identity = null;
        }
    }
}
