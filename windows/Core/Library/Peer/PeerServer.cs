using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>
/// 正本端双向 TLS（<see cref="TcpListener"/> + <see cref="SslStream"/>）直连服务：
/// <list type="bullet">
/// <item><description><c>/pair/commit</c>、<c>/pair/reveal</c>、<c>/pair/confirm</c>、<c>/pair/status</c>：六位数字短认证码承诺核对、两分钟一次性票据、连续三次不一致冷却一分钟。</description></item>
/// <item><description><c>/dav/</c>：仅对已配对客户端开放的 WebDAV（<c>OPTIONS</c>、<c>PROPFIND</c>、<c>GET</c>、<c>HEAD</c>、<c>PUT</c>、<c>DELETE</c>、<c>MKCOL</c>、<c>MOVE</c>）。</description></item>
/// <item><description><c>/api/v1/changes</c>：与 <c>docs/v2/服务端接口.md</c> 第 7 节一致的长轮询推送。</description></item>
/// </list>
/// </summary>
internal sealed class PeerServer : IDisposable
{
    private const int MaxBodySize = 256 * 1024 * 1024;

    private readonly string home;
    private readonly PlaceId placeId;
    private string placeName;
    private readonly string deviceName;
    private readonly Folder folder;
    private readonly DeviceIdentity identity;
    private readonly Action onChanged;

    private readonly Lock gate = new();
    private TcpListener? listener;
    private CancellationTokenSource? stopCts;
    private int boundPort;
    private Dictionary<string, PairedPeer> peers;

    // 配对门禁与三次失败冷却
    private bool acceptingPairing;
    private string? activeTicket;
    private DateTimeOffset? ticketUntil;
    private int failedStrikes;
    private DateTimeOffset? cooldownUntil;
    private PairingSlot? activeSlot;

    // /api/v1/changes 实时变更队列
    private readonly string changeEpoch = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
    private long changeSeq;
    private readonly List<(long Seq, string Path, string Client)> recentChanges = [];
    private readonly List<TaskCompletionSource<bool>> changeWaiters = [];

    private sealed class PairingSlot
    {
        public required string Id { get; init; }
        public required byte[] ClientSpki { get; init; }
        public required string ClientSpkiHex { get; init; }
        public required string ClientName { get; init; }
        public required string CommitHex { get; init; }
        public required byte[] ServerNonce { get; init; }
        public byte[]? ClientNonce { get; set; }
        public string? Code { get; set; }
        public bool? HostApproved { get; set; }
        public bool? ClientApproved { get; set; }
        public DateTimeOffset CreatedAt { get; init; }
    }

    public PeerServer(
        string home,
        PlaceId placeId,
        string placeName,
        string deviceName,
        Folder folder,
        DeviceIdentity identity,
        Action onChanged)
    {
        this.home = home;
        this.placeId = placeId;
        this.placeName = placeName;
        this.deviceName = deviceName;
        this.folder = folder;
        this.identity = identity;
        this.onChanged = onChanged;
        peers = LoadPeers(home, placeId);
    }

    public void Dispose() => Stop();

    public void Start(int requestedPort = 0)
    {
        lock (gate)
        {
            if (listener is not null) return;
            var tcp = new TcpListener(IPAddress.IPv6Any, requestedPort);
            tcp.Server.DualMode = true;
            tcp.Start();
            listener = tcp;
            boundPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
            var cts = new CancellationTokenSource();
            stopCts = cts;
            _ = Task.Run(() => AcceptLoop(tcp, cts.Token), CancellationToken.None);
        }
    }

    public void Stop()
    {
        TcpListener? oldListener;
        CancellationTokenSource? oldCts;
        List<TaskCompletionSource<bool>> waiters;
        lock (gate)
        {
            oldListener = listener;
            oldCts = stopCts;
            listener = null;
            stopCts = null;
            boundPort = 0;
            acceptingPairing = false;
            activeTicket = null;
            ticketUntil = null;
            activeSlot = null;
            waiters = [.. changeWaiters];
            changeWaiters.Clear();
        }
        oldCts?.Cancel();
        try
        {
            oldListener?.Stop();
        }
        catch (SocketException)
        {
        }
        oldCts?.Dispose();
        foreach (var w in waiters) w.TrySetResult(true);
    }

    public void UpdatePlaceName(string name)
    {
        lock (gate) placeName = name;
    }

    public PeerHostSnapshot OpenPairing()
    {
        lock (gate)
        {
            acceptingPairing = true;
            activeTicket = PeerSAS.Hex(RandomNumberGenerator.GetBytes(16));
            ticketUntil = DateTimeOffset.UtcNow.AddSeconds(120);
            if (activeSlot is { HostApproved: false } || activeSlot is { ClientApproved: false })
            {
                activeSlot = null;
            }
            return SnapshotLocked();
        }
    }

    public PeerHostSnapshot ClosePairing()
    {
        lock (gate)
        {
            acceptingPairing = false;
            activeTicket = null;
            ticketUntil = null;
            activeSlot = null;
            return SnapshotLocked();
        }
    }

    public PeerHostSnapshot ApprovePairing(string session, bool matched)
    {
        lock (gate)
        {
            if (activeSlot is not { } slot || slot.Id != session) return SnapshotLocked();
            if (!matched)
            {
                slot.HostApproved = false;
                RecordFailureLocked();
                activeSlot = null;
                return SnapshotLocked();
            }
            slot.HostApproved = true;
            FinalizeIfBothApprovedLocked(slot);
            return SnapshotLocked();
        }
    }

    public PeerHostSnapshot RemovePeer(string spki)
    {
        lock (gate)
        {
            peers.Remove(spki.ToLowerInvariant());
            SavePeers(home, placeId, peers);
            return SnapshotLocked();
        }
    }

    public PeerHostSnapshot Snapshot()
    {
        lock (gate) return SnapshotLocked();
    }

    public void NoteLocalChange(string path = "")
    {
        List<TaskCompletionSource<bool>> waiters;
        lock (gate)
        {
            RecordChangeLocked(path, client: "");
            waiters = [.. changeWaiters];
            changeWaiters.Clear();
        }
        foreach (var w in waiters) w.TrySetResult(true);
    }

    private void RecordChangeLocked(string path, string client)
    {
        changeSeq++;
        recentChanges.Add((changeSeq, path.Trim('/'), client));
        if (recentChanges.Count > 512)
        {
            recentChanges.RemoveRange(0, recentChanges.Count - 512);
        }
    }

    private void WakeWaitersLocked()
    {
        var waiters = changeWaiters.ToList();
        changeWaiters.Clear();
        foreach (var w in waiters) w.TrySetResult(true);
    }

    private PeerHostSnapshot SnapshotLocked()
    {
        var now = DateTimeOffset.UtcNow;
        var cool = cooldownUntil is { } until && until > now
            ? Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds))
            : 0;
        if (cool == 0 && cooldownUntil is not null)
        {
            cooldownUntil = null;
            failedStrikes = 0;
        }
        var running = listener is not null && boundPort > 0;
        var addrs = running ? LanAddresses(boundPort) : [];
        string? qr = null;
        if (running && acceptingPairing && activeTicket is { Length: > 0 } t && ticketUntil is { } tu && tu > now)
        {
            var primary = addrs.FirstOrDefault() ?? $"127.0.0.1:{boundPort}";
            qr = new ConnectLink.Peer(primary, identity.SpkiHex, t).UrlString;
        }
        var slot = activeSlot is { HostApproved: not false, ClientApproved: not false } s ? s : null;
        var sortedPeers = peers.Values.OrderByDescending(p => p.Added).ToList();
        return new PeerHostSnapshot(
            IsRunning: running,
            Port: boundPort,
            Spki: identity.SpkiHex,
            Addresses: addrs,
            QrLink: qr,
            IsAcceptingPairing: acceptingPairing && running,
            PendingSession: slot?.Code is not null ? slot.Id : null,
            PendingCode: slot?.Code,
            PendingPeerName: slot?.Code is not null ? slot.ClientName : null,
            CooldownSeconds: cool,
            Peers: sortedPeers);
    }

    private void RecordFailureLocked()
    {
        failedStrikes++;
        if (failedStrikes >= 3)
        {
            cooldownUntil = DateTimeOffset.UtcNow.AddSeconds(60);
            failedStrikes = 0;
            acceptingPairing = false;
            activeTicket = null;
            ticketUntil = null;
        }
    }

    private void FinalizeIfBothApprovedLocked(PairingSlot slot)
    {
        if (slot.HostApproved == true && slot.ClientApproved == true)
        {
            var peer = new PairedPeer(
                Spki: slot.ClientSpkiHex,
                Name: string.IsNullOrWhiteSpace(slot.ClientName) ? "另一台设备" : slot.ClientName,
                Added: DateTimeOffset.UtcNow);
            peers[peer.Spki] = peer;
            SavePeers(home, placeId, peers);
            failedStrikes = 0;
            cooldownUntil = null;
            acceptingPairing = false;
            activeTicket = null;
            ticketUntil = null;
            activeSlot = null;
        }
    }

    private async Task AcceptLoop(TcpListener tcp, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await tcp.AcceptTcpClientAsync(stop).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                if (stop.IsCancellationRequested) break;
                continue;
            }
            _ = Task.Run(() => HandleConnection(client, stop), CancellationToken.None);
        }
    }

    private async Task HandleConnection(TcpClient tcp, CancellationToken stop)
    {
        using (tcp)
        {
            try
            {
                tcp.NoDelay = true;
                await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
                using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    hsCts.CancelAfter(TimeSpan.FromSeconds(15));
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = identity.Certificate,
                        ClientCertificateRequired = true,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                        {
                            if (certificate is null) return false;
                            using var copy = new X509Certificate2(certificate);
                            return copy.PublicKey.ExportSubjectPublicKeyInfo().Length > 0;
                        },
                    }, hsCts.Token).ConfigureAwait(false);
                }

                if (ssl.RemoteCertificate is not { } remoteCert) return;
                byte[] clientSpki;
                using (var copy = new X509Certificate2(remoteCert))
                {
                    clientSpki = copy.PublicKey.ExportSubjectPublicKeyInfo();
                }
                if (clientSpki.Length == 0) return;
                var clientSpkiHex = PeerSAS.SpkiFingerprint(clientSpki);

                var reader = new WireReader(ssl);
                while (!stop.IsCancellationRequested)
                {
                    var req = await ReadRequest(reader, stop).ConfigureAwait(false);
                    if (req is null) break;
                    var resp = await Dispatch(req, clientSpki, clientSpkiHex, stop).ConfigureAwait(false);
                    var wantClose = req.Headers.GetValueOrDefault("connection")?.Equals("close", StringComparison.OrdinalIgnoreCase) == true;
                    await WriteResponse(ssl, resp, wantClose, stop).ConfigureAwait(false);
                    if (wantClose) break;
                }
            }
            catch (Exception)
            {
                // 客户端断开、未交客户端证书或超时均安静收起连接。
            }
        }
    }

    private sealed record RawHttpRequest(
        string Method,
        string Target,
        string RawPath,
        string RawQuery,
        Dictionary<string, string> Headers,
        byte[] Body);

    private sealed record RawHttpResponse(
        int Status,
        string Reason,
        Dictionary<string, string> Headers,
        byte[] Body);

    private sealed class WireReader(Stream stream)
    {
        private readonly byte[] buf = new byte[16_384];
        private int pos;
        private int lim;

        public async ValueTask<int> ReadByteAsync(CancellationToken cancel)
        {
            if (pos >= lim)
            {
                lim = await stream.ReadAsync(buf, cancel).ConfigureAwait(false);
                pos = 0;
                if (lim <= 0) return -1;
            }
            return buf[pos++];
        }

        public async Task<string?> ReadLineAsync(int maxBytes, CancellationToken cancel)
        {
            using var line = new MemoryStream(128);
            var gotAny = false;
            while (true)
            {
                var b = await ReadByteAsync(cancel).ConfigureAwait(false);
                if (b < 0) return gotAny ? Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length) : null;
                gotAny = true;
                if (b == '\n')
                {
                    var len = (int)line.Length;
                    if (len > 0 && line.GetBuffer()[len - 1] == '\r') len--;
                    return Encoding.UTF8.GetString(line.GetBuffer(), 0, len);
                }
                line.WriteByte((byte)b);
                if (line.Length > maxBytes) throw new IOException("Header line too long");
            }
        }

        public async Task<byte[]> ReadExactAsync(int count, CancellationToken cancel)
        {
            if (count == 0) return [];
            var outBuf = new byte[count];
            var off = 0;
            while (off < count)
            {
                if (pos < lim)
                {
                    var n = Math.Min(count - off, lim - pos);
                    Buffer.BlockCopy(buf, pos, outBuf, off, n);
                    pos += n;
                    off += n;
                }
                else
                {
                    var n = await stream.ReadAsync(outBuf.AsMemory(off, count - off), cancel).ConfigureAwait(false);
                    if (n <= 0) throw new EndOfStreamException();
                    off += n;
                }
            }
            return outBuf;
        }
    }

    private static async Task<RawHttpRequest?> ReadRequest(WireReader reader, CancellationToken stop)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
        idle.CancelAfter(TimeSpan.FromSeconds(65));
        var reqLine = await reader.ReadLineAsync(16_384, idle.Token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(reqLine)) return null;
        var parts = reqLine.Split(' ');
        if (parts.Length < 2) return null;
        var method = parts[0].Trim().ToUpperInvariant();
        var target = parts[1].Trim();

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var headerCount = 0;
        while (true)
        {
            var line = await reader.ReadLineAsync(16_384, idle.Token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(line)) break;
            if (++headerCount > 128) throw new IOException("Too many headers");
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        byte[] body;
        var te = headers.GetValueOrDefault("transfer-encoding") ?? "";
        if (te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            using var chunked = new MemoryStream();
            while (true)
            {
                var sizeLine = await reader.ReadLineAsync(256, stop).ConfigureAwait(false) ?? throw new EndOfStreamException();
                var semi = sizeLine.IndexOf(';');
                var hexPart = (semi >= 0 ? sizeLine[..semi] : sizeLine).Trim();
                if (!int.TryParse(hexPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var chunkSize) || chunkSize < 0)
                {
                    throw new IOException("Invalid chunk size");
                }
                if (chunkSize == 0)
                {
                    while (true)
                    {
                        var trailer = await reader.ReadLineAsync(16_384, stop).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(trailer)) break;
                    }
                    break;
                }
                if (chunked.Length + chunkSize > MaxBodySize) throw new IOException("Payload too large");
                var chunk = await reader.ReadExactAsync(chunkSize, stop).ConfigureAwait(false);
                chunked.Write(chunk, 0, chunk.Length);
                _ = await reader.ReadLineAsync(16, stop).ConfigureAwait(false);
            }
            body = chunked.ToArray();
        }
        else
        {
            var cl = long.TryParse(headers.GetValueOrDefault("content-length"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0L;
            if (cl < 0 || cl > MaxBodySize) throw new IOException("Invalid content-length");
            body = cl > 0 ? await reader.ReadExactAsync((int)cl, stop).ConfigureAwait(false) : [];
        }

        string pathAndQuery;
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            pathAndQuery = Uri.TryCreate(target, UriKind.Absolute, out var u) ? u.PathAndQuery : target;
        }
        else
        {
            pathAndQuery = target;
        }
        var qIdx = pathAndQuery.IndexOf('?');
        var rawPath = qIdx >= 0 ? pathAndQuery[..qIdx] : pathAndQuery;
        var rawQuery = qIdx >= 0 ? pathAndQuery[(qIdx + 1)..] : "";
        return new RawHttpRequest(method, target, rawPath, rawQuery, headers, body);
    }

    private static async Task WriteResponse(Stream outStream, RawHttpResponse resp, bool closeConn, CancellationToken cancel)
    {
        var sb = new StringBuilder(256);
        sb.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {resp.Status} {resp.Reason}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Date: {HttpDate.Write(DateTimeOffset.UtcNow)}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Content-Length: {resp.Body.Length}\r\n");
        sb.Append(closeConn ? "Connection: close\r\n" : "Connection: keep-alive\r\n");
        foreach (var (k, v) in resp.Headers)
        {
            if (k.Equals("content-length", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("connection", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("date", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            sb.Append(k).Append(": ").Append(v).Append("\r\n");
        }
        sb.Append("\r\n");
        var headBytes = Encoding.UTF8.GetBytes(sb.ToString());
        await outStream.WriteAsync(headBytes, cancel).ConfigureAwait(false);
        if (resp.Body.Length > 0) await outStream.WriteAsync(resp.Body, cancel).ConfigureAwait(false);
        await outStream.FlushAsync(cancel).ConfigureAwait(false);
    }

    private static RawHttpResponse JsonReply(int status, string body, Dictionary<string, string>? extraHeaders = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "application/json; charset=utf-8",
        };
        if (extraHeaders is not null) foreach (var (k, v) in extraHeaders) headers[k] = v;
        return new RawHttpResponse(status, ReasonPhrase(status), headers, Encoding.UTF8.GetBytes(body));
    }

    private static RawHttpResponse EmptyReply(int status, Dictionary<string, string>? headers = null) =>
        new(status, ReasonPhrase(status), headers ?? [], []);

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        204 => "No Content",
        207 => "Multi-Status",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        412 => "Precondition Failed",
        413 => "Payload Too Large",
        429 => "Too Many Requests",
        _ => "Server Error",
    };

    private async Task<RawHttpResponse> Dispatch(RawHttpRequest req, byte[] clientSpki, string clientSpkiHex, CancellationToken stop)
    {
        if (req.RawPath.StartsWith("/pair/", StringComparison.Ordinal))
        {
            return HandlePair(req, clientSpki, clientSpkiHex);
        }
        bool isPaired;
        lock (gate) isPaired = peers.ContainsKey(clientSpkiHex);
        if (!isPaired)
        {
            return JsonReply(403, """{"error":"unpaired_device"}""");
        }
        if (req.RawPath == "/api/v1/changes")
        {
            return await HandleChanges(req, stop).ConfigureAwait(false);
        }
        if (req.RawPath == "/dav" || req.RawPath.StartsWith("/dav/", StringComparison.Ordinal))
        {
            return HandleDav(req);
        }
        return EmptyReply(404);
    }

    // ---------- 六位码承诺配对协议 ----------

    private RawHttpResponse HandlePair(RawHttpRequest req, byte[] clientSpki, string clientSpkiHex)
    {
        var now = DateTimeOffset.UtcNow;
        lock (gate)
        {
            if (cooldownUntil is { } until)
            {
                if (until > now)
                {
                    var left = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
                    return JsonReply(
                        429,
                        $"{{\"error\":\"cooldown\",\"retry_after\":{left}}}",
                        new Dictionary<string, string> { ["Retry-After"] = left.ToString(CultureInfo.InvariantCulture) });
                }
                cooldownUntil = null;
                failedStrikes = 0;
            }

            switch ((req.Method, req.RawPath))
            {
                case ("POST", "/pair/commit"):
                {
                    if (!acceptingPairing) return JsonReply(403, """{"error":"pairing_closed"}""");
                    if (Json.Maybe(req.Body) is not { } obj) return JsonReply(400, """{"error":"bad_json"}""");
                    var commitHex = obj.Text("commit")?.Trim().ToLowerInvariant() ?? "";
                    if (commitHex.Length != 64 || PeerSAS.FromHex(commitHex) is not { Length: 32 })
                    {
                        return JsonReply(400, """{"error":"bad_commit"}""");
                    }
                    var ticket = obj.Text("ticket") ?? "";
                    if (ticket.Length > 0 && activeTicket is { Length: > 0 } expectedTicket)
                    {
                        if (ticketUntil is not { } tu || tu <= now || !PeerSAS.ConstantTimeEquals(ticket, expectedTicket))
                        {
                            return JsonReply(403, """{"error":"ticket_expired"}""");
                        }
                        // 一次性票据用过即废
                        activeTicket = null;
                        ticketUntil = null;
                    }
                    var cName = obj.Text("device")?.Trim();
                    var clientName = string.IsNullOrEmpty(cName) ? "另一台设备" : cName;
                    var serverNonce = PeerSAS.RandomNonce();
                    var sid = PeerSAS.Hex(RandomNumberGenerator.GetBytes(16));
                    activeSlot = new PairingSlot
                    {
                        Id = sid,
                        ClientSpki = clientSpki,
                        ClientSpkiHex = clientSpkiHex,
                        ClientName = clientName,
                        CommitHex = commitHex,
                        ServerNonce = serverNonce,
                        CreatedAt = now,
                    };
                    var resp = $"{{\"session\":{Json.Quote(sid)},\"serverNonce\":{Json.Quote(PeerSAS.Hex(serverNonce))},\"device\":{Json.Quote(deviceName)},\"place\":{Json.Quote(placeName)}}}";
                    return JsonReply(200, resp);
                }

                case ("POST", "/pair/reveal"):
                {
                    if (Json.Maybe(req.Body) is not { } obj) return JsonReply(400, """{"error":"bad_json"}""");
                    var sid = obj.Text("session") ?? "";
                    var nbHex = obj.Text("clientNonce")?.Trim().ToLowerInvariant() ?? "";
                    if (PeerSAS.FromHex(nbHex) is not { Length: 32 } nb)
                    {
                        return JsonReply(400, """{"error":"bad_nonce"}""");
                    }
                    if (activeSlot is not { } slot || slot.Id != sid || slot.ClientSpkiHex != clientSpkiHex || (now - slot.CreatedAt).TotalSeconds > 180)
                    {
                        return JsonReply(404, """{"error":"no_session"}""");
                    }
                    var expectedCommit = PeerSAS.Commit(clientSpki, identity.SpkiBytes, nb);
                    if (!PeerSAS.ConstantTimeEquals(expectedCommit, slot.CommitHex))
                    {
                        RecordFailureLocked();
                        activeSlot = null;
                        return JsonReply(403, """{"error":"commit_mismatch"}""");
                    }
                    var code = PeerSAS.Code(identity.SpkiBytes, clientSpki, slot.ServerNonce, nb);
                    slot.ClientNonce = nb;
                    slot.Code = code;
                    return JsonReply(200, $"{{\"ok\":true,\"code\":{Json.Quote(code)}}}");
                }

                case ("POST", "/pair/confirm"):
                {
                    if (Json.Maybe(req.Body) is not { } obj) return JsonReply(400, """{"error":"bad_json"}""");
                    var sid = obj.Text("session") ?? "";
                    var matched = obj.Flag("matched") ?? false;
                    if (peers.ContainsKey(clientSpkiHex) && matched)
                    {
                        return JsonReply(200, """{"status":"paired"}""");
                    }
                    if (activeSlot is not { } slot || slot.Id != sid || slot.ClientSpkiHex != clientSpkiHex || slot.Code is null)
                    {
                        return JsonReply(404, """{"error":"no_session"}""");
                    }
                    if (!matched)
                    {
                        slot.ClientApproved = false;
                        RecordFailureLocked();
                        activeSlot = null;
                        return JsonReply(200, """{"status":"rejected"}""");
                    }
                    slot.ClientApproved = true;
                    if (slot.HostApproved == false)
                    {
                        activeSlot = null;
                        return JsonReply(200, """{"status":"rejected"}""");
                    }
                    FinalizeIfBothApprovedLocked(slot);
                    var st = peers.ContainsKey(clientSpkiHex) ? "paired" : "waiting";
                    return JsonReply(200, $"{{\"status\":{Json.Quote(st)}}}");
                }

                case ("GET", "/pair/status"):
                {
                    var q = ParseQuery(req.RawQuery);
                    var sid = q.GetValueOrDefault("session") ?? "";
                    if (peers.ContainsKey(clientSpkiHex)) return JsonReply(200, """{"status":"paired"}""");
                    if (activeSlot is not { } slot || slot.Id != sid || slot.ClientSpkiHex != clientSpkiHex)
                    {
                        return JsonReply(200, """{"status":"rejected"}""");
                    }
                    var st = slot.HostApproved == false ? "rejected" : "waiting";
                    return JsonReply(200, $"{{\"status\":{Json.Quote(st)}}}");
                }

                default:
                    return EmptyReply(404);
            }
        }
    }

    // ---------- /api/v1/changes 长轮询推送 ----------

    private async Task<RawHttpResponse> HandleChanges(RawHttpRequest req, CancellationToken stop)
    {
        if (req.Method != "GET") return EmptyReply(405);
        var q = ParseQuery(req.RawQuery);
        var since = q.GetValueOrDefault("since") ?? "";
        var waitSec = Math.Clamp(int.TryParse(q.GetValueOrDefault("wait"), NumberStyles.None, CultureInfo.InvariantCulture, out var w) ? w : 0, 0, 55);
        var callerClient = req.Headers.GetValueOrDefault("markio-client") ?? "";

        if (string.IsNullOrEmpty(since))
        {
            string mark;
            lock (gate) mark = $"{changeEpoch}-{changeSeq}";
            return JsonReply(200, $"{{\"mark\":{Json.Quote(mark)},\"all\":false,\"paths\":[]}}");
        }

        long? parsedSeq = null;
        var dash = since.IndexOf('-');
        if (dash > 0 && since[..dash] == changeEpoch && long.TryParse(since.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var seq) && seq >= 0)
        {
            parsedSeq = seq;
        }
        if (parsedSeq is not { } sinceSeq)
        {
            string mark;
            lock (gate) mark = $"{changeEpoch}-{changeSeq}";
            return JsonReply(200, $"{{\"mark\":{Json.Quote(mark)},\"all\":true,\"paths\":[]}}");
        }

        var deadlineTicks = Stopwatch.GetTimestamp() + (long)(waitSec * Stopwatch.Frequency);
        while (true)
        {
            TaskCompletionSource<bool>? waiter = null;
            string? immediateJson = null;
            lock (gate)
            {
                if (recentChanges.Count > 0 && sinceSeq < recentChanges[0].Seq - 1)
                {
                    immediateJson = $"{{\"mark\":{Json.Quote($"{changeEpoch}-{changeSeq}")},\"all\":true,\"paths\":[]}}";
                }
                else
                {
                    var changed = recentChanges
                        .Where(c => c.Seq > sinceSeq && (string.IsNullOrEmpty(callerClient) || c.Client != callerClient))
                        .ToList();
                    if (changed.Count > 0)
                    {
                        if (changed.Exists(c => string.IsNullOrEmpty(c.Path)))
                        {
                            immediateJson = $"{{\"mark\":{Json.Quote($"{changeEpoch}-{changeSeq}")},\"all\":true,\"paths\":[]}}";
                        }
                        else
                        {
                            var pathsJson = string.Join(',', changed.Select(c => c.Path).Distinct().Select(p => Json.Quote(p)));
                            immediateJson = $"{{\"mark\":{Json.Quote($"{changeEpoch}-{changeSeq}")},\"all\":false,\"paths\":[{pathsJson}]}}";
                        }
                    }
                    else if (waitSec <= 0 || Stopwatch.GetTimestamp() >= deadlineTicks)
                    {
                        immediateJson = $"{{\"mark\":{Json.Quote($"{changeEpoch}-{changeSeq}")},\"all\":false,\"paths\":[]}}";
                    }
                    else
                    {
                        waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        changeWaiters.Add(waiter);
                    }
                }
            }
            if (immediateJson is not null) return JsonReply(200, immediateJson);

            var remainingTicks = deadlineTicks - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                lock (gate) if (waiter is not null) changeWaiters.Remove(waiter);
                continue;
            }
            var delayMs = Math.Max(1, (int)(remainingTicks * 1000 / Stopwatch.Frequency));
            try
            {
                await waiter!.Task.WaitAsync(TimeSpan.FromMilliseconds(delayMs), stop).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
            finally
            {
                lock (gate) if (waiter is not null) changeWaiters.Remove(waiter);
            }
        }
    }

    // ---------- WebDAV (/dav/*) ----------

    private RawHttpResponse HandleDav(RawHttpRequest req)
    {
        if (ResolveDavPath(req.RawPath) is not { } rel)
        {
            return JsonReply(400, """{"error":"invalid_path"}""");
        }
        var callerClient = req.Headers.GetValueOrDefault("markio-client") ?? "";
        try
        {
            return req.Method switch
            {
                "OPTIONS" => EmptyReply(200, new Dictionary<string, string>
                {
                    ["DAV"] = "1",
                    ["Allow"] = "OPTIONS, PROPFIND, GET, HEAD, PUT, DELETE, MKCOL, MOVE",
                }),
                "PROPFIND" => DavPropfind(rel, req.Headers.GetValueOrDefault("depth") ?? "1"),
                "GET" => DavGet(rel, headOnly: false),
                "HEAD" => DavGet(rel, headOnly: true),
                "MKCOL" => DavMkcol(rel, callerClient),
                "PUT" => DavPut(rel, req.Body, req.Headers, callerClient),
                "DELETE" => DavDelete(rel, req.Headers, callerClient),
                "MOVE" => DavMove(rel, req.Headers, callerClient),
                _ => EmptyReply(405),
            };
        }
        catch (Trouble trouble)
        {
            var code = trouble.Code switch
            {
                TroubleCode.NotFound => 404,
                TroubleCode.Exists => 405,
                TroubleCode.InvalidName => 400,
                TroubleCode.NoPermission or TroubleCode.ReadOnly => 403,
                TroubleCode.Full => 507,
                _ => 500,
            };
            return JsonReply(code, $"{{\"error\":{Json.Quote(trouble.Message)}}}");
        }
    }

    private static string? ResolveDavPath(string rawPath)
    {
        string tail;
        if (rawPath is "/dav" or "/dav/") tail = "";
        else if (rawPath.StartsWith("/dav/", StringComparison.Ordinal)) tail = rawPath["/dav/".Length..];
        else return null;

        var trimmed = tail.Trim('/');
        if (trimmed.Length == 0) return "";
        var decodedSegments = new List<string>();
        foreach (var seg in trimmed.Split('/'))
        {
            if (seg.Length == 0) continue;
            if (Percent.Decode(seg) is not { } dec || dec is "." or ".." || dec.Contains('/') || dec.Contains('\\') || dec.Contains('\0'))
            {
                return null;
            }
            decodedSegments.Add(dec);
        }
        var joined = string.Join('/', decodedSegments);
        if (joined.Length == 0) return "";
        if (joined == ".markio" || joined.StartsWith(".markio/", StringComparison.Ordinal)) return null;
        var baseName = Paths.Name(joined);
        if (baseName.StartsWith(WebDav.Draft, StringComparison.Ordinal))
        {
            var parent = Paths.Folder(joined);
            return parent.Length == 0 || Paths.IsSound(parent) ? joined : null;
        }
        return Paths.IsSound(joined) ? joined : null;
    }

    private static string EtagOf(Folder.Item item) => $"\"{item.Stamp}\"";

    private static string CleanTag(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith("W/", StringComparison.Ordinal)) t = t[2..].Trim();
        return t;
    }

    private RawHttpResponse DavPropfind(string rel, string depthHeader)
    {
        var depth = depthHeader.Trim() == "0" ? 0 : 1;
        var isDir = rel.Length == 0 || folder.IsFolder(rel);
        var item = isDir ? null : folder.Find(rel);
        if (!isDir && item is null) return EmptyReply(404);

        var sb = new StringBuilder(512);
        sb.Append("""<?xml version="1.0" encoding="utf-8"?><D:multistatus xmlns:D="DAV:">""");
        if (isDir)
        {
            var dirHref = rel.Length == 0 ? "/dav/" : $"/dav/{Percent.Encode(rel)}/";
            AppendDavFolderXml(sb, dirHref);
            if (depth >= 1)
            {
                foreach (var name in folder.Names(rel).Order(StringComparer.Ordinal))
                {
                    if (name.StartsWith(".markio", StringComparison.Ordinal) || Skipped.Hides(name)) continue;
                    var childRel = Paths.Join(rel, name);
                    if (folder.IsFolder(childRel))
                    {
                        AppendDavFolderXml(sb, $"/dav/{Percent.Encode(childRel)}/");
                    }
                    else if (folder.Find(childRel) is { } childItem)
                    {
                        AppendDavFileXml(sb, $"/dav/{Percent.Encode(childRel)}", childItem);
                    }
                }
            }
        }
        else if (item is not null)
        {
            AppendDavFileXml(sb, $"/dav/{Percent.Encode(rel)}", item);
        }
        sb.Append("</D:multistatus>");
        return new RawHttpResponse(
            207,
            "Multi-Status",
            new Dictionary<string, string> { ["Content-Type"] = "application/xml; charset=utf-8" },
            Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static void AppendDavFolderXml(StringBuilder sb, string href)
    {
        sb.Append("<D:response><D:href>").Append(XmlEscape(href)).Append("</D:href>")
            .Append("<D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop>")
            .Append("<D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    private static void AppendDavFileXml(StringBuilder sb, string href, Folder.Item item)
    {
        var etag = EtagOf(item);
        var mtime = HttpDate.Write(item.Modified);
        sb.Append("<D:response><D:href>").Append(XmlEscape(href)).Append("</D:href><D:propstat><D:prop>")
            .Append("<D:resourcetype/>")
            .Append("<D:getcontentlength>").Append(item.Size.ToString(CultureInfo.InvariantCulture)).Append("</D:getcontentlength>")
            .Append("<D:getetag>").Append(XmlEscape(etag)).Append("</D:getetag>")
            .Append("<D:getlastmodified>").Append(XmlEscape(mtime)).Append("</D:getlastmodified>")
            .Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    private static string XmlEscape(string s) => s
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    private RawHttpResponse DavGet(string rel, bool headOnly)
    {
        if (rel.Length == 0 || folder.IsFolder(rel)) return EmptyReply(404);
        if (folder.Find(rel) is not { } item) return EmptyReply(404);
        var data = headOnly ? [] : folder.Read(rel);
        var headers = new Dictionary<string, string>
        {
            ["ETag"] = EtagOf(item),
            ["Last-Modified"] = HttpDate.Write(item.Modified),
            ["Content-Type"] = "application/octet-stream",
        };
        if (headOnly) return new RawHttpResponse(200, "OK", headers, []);
        return new RawHttpResponse(200, "OK", headers, data);
    }

    private RawHttpResponse DavMkcol(string rel, string client)
    {
        if (rel.Length == 0 || folder.IsFolder(rel) || folder.Find(rel) is not null) return EmptyReply(405);
        var parent = Paths.Folder(rel);
        if (parent.Length > 0 && !folder.IsFolder(parent)) return EmptyReply(409);
        try
        {
            folder.MakeFolder(rel);
        }
        catch (Folder.Changed)
        {
            return EmptyReply(405);
        }
        NotifyPeerWrite(rel, client);
        return EmptyReply(201);
    }

    private RawHttpResponse DavPut(string rel, byte[] body, Dictionary<string, string> headers, string client)
    {
        if (rel.Length == 0 || folder.IsFolder(rel)) return EmptyReply(405);
        var parent = Paths.Folder(rel);
        if (parent.Length > 0 && !folder.IsFolder(parent)) return EmptyReply(409);

        var current = folder.Find(rel);
        if (headers.GetValueOrDefault("if-none-match")?.Trim() == "*" && current is not null)
        {
            return EmptyReply(412);
        }
        if (headers.GetValueOrDefault("if-match") is { Length: > 0 } ifMatch)
        {
            if (current is null) return EmptyReply(412);
            if (CleanTag(ifMatch) != CleanTag(EtagOf(current))) return EmptyReply(412);
        }

        var existed = current is not null;
        folder.Overwrite(body, rel);
        var updated = folder.Find(rel);
        var respHeaders = new Dictionary<string, string>();
        if (updated is not null)
        {
            respHeaders["ETag"] = EtagOf(updated);
            respHeaders["Last-Modified"] = HttpDate.Write(updated.Modified);
        }
        if (!Paths.Name(rel).StartsWith(WebDav.Draft, StringComparison.Ordinal))
        {
            NotifyPeerWrite(rel, client);
        }
        return EmptyReply(existed ? 204 : 201, respHeaders);
    }

    private RawHttpResponse DavDelete(string rel, Dictionary<string, string> headers, string client)
    {
        if (rel.Length == 0) return EmptyReply(403);
        if (folder.IsFolder(rel))
        {
            folder.Sweep(rel);
            NotifyPeerWrite(rel, client);
            return EmptyReply(204);
        }
        if (folder.Find(rel) is not { } current) return EmptyReply(404);
        if (headers.GetValueOrDefault("if-match") is { Length: > 0 } ifMatch && CleanTag(ifMatch) != CleanTag(EtagOf(current)))
        {
            return EmptyReply(412);
        }
        var full = folder.Full(rel);
        Disk.Drop(full);
        folder.Tidy(Paths.Folder(rel));
        if (!Paths.Name(rel).StartsWith(WebDav.Draft, StringComparison.Ordinal))
        {
            NotifyPeerWrite(rel, client);
        }
        return EmptyReply(204);
    }

    private RawHttpResponse DavMove(string rel, Dictionary<string, string> headers, string client)
    {
        if (rel.Length == 0) return EmptyReply(400);
        if (headers.GetValueOrDefault("destination") is not { Length: > 0 } destHeader) return EmptyReply(400);
        var destRawPath = Uri.TryCreate(destHeader, UriKind.Absolute, out var u) ? u.AbsolutePath : destHeader;
        if (ResolveDavPath(destRawPath) is not { Length: > 0 } destRel) return EmptyReply(400);

        var destParent = Paths.Folder(destRel);
        if (destParent.Length > 0 && !folder.IsFolder(destParent)) return EmptyReply(409);

        var overwrite = !string.Equals(headers.GetValueOrDefault("overwrite")?.Trim(), "F", StringComparison.OrdinalIgnoreCase);
        var destExisting = folder.Find(destRel);
        var destIsDir = folder.IsFolder(destRel);

        if (headers.GetValueOrDefault("if") is { Length: > 0 } ifHeader)
        {
            var lb = ifHeader.IndexOf('[');
            var rb = lb >= 0 ? ifHeader.IndexOf(']', lb + 1) : -1;
            if (lb >= 0 && rb > lb)
            {
                var condTag = CleanTag(ifHeader[(lb + 1)..rb]);
                if (destExisting is null || CleanTag(EtagOf(destExisting)) != condTag) return EmptyReply(412);
            }
        }

        if (!overwrite && (destExisting is not null || destIsDir)) return EmptyReply(412);

        var srcIsDir = folder.IsFolder(rel);
        var srcItem = srcIsDir ? null : folder.Find(rel);
        if (!srcIsDir && srcItem is null) return EmptyReply(404);

        var replaced = destExisting is not null || destIsDir;
        if (srcIsDir)
        {
            if (destIsDir && overwrite) folder.Sweep(destRel);
            try
            {
                folder.MoveFolder(rel, destRel);
            }
            catch (Folder.Changed)
            {
                return EmptyReply(412);
            }
        }
        else
        {
            var bytes = folder.Read(rel);
            folder.Overwrite(bytes, destRel);
            Disk.Drop(folder.Full(rel));
            folder.Tidy(Paths.Folder(rel));
        }

        if (!Paths.Name(rel).StartsWith(WebDav.Draft, StringComparison.Ordinal)) NotifyPeerWrite(rel, client);
        NotifyPeerWrite(destRel, client);
        return EmptyReply(replaced ? 204 : 201);
    }

    private void NotifyPeerWrite(string path, string client)
    {
        lock (gate)
        {
            RecordChangeLocked(path, client);
            WakeWaitersLocked();
        }
        onChanged();
    }

    private static Dictionary<string, string> ParseQuery(string rawQuery)
    {
        var outMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(rawQuery)) return outMap;
        foreach (var part in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && Percent.Decode(part[..eq]) is { } k && Percent.Decode(part[(eq + 1)..]) is { } v)
            {
                outMap[k] = v;
            }
        }
        return outMap;
    }

    // ---------- 已配对名单持久化与局域网地址枚举 ----------

    private static string PeersDir(string home) => Path.Combine(home, "peer");

    private static string PeersFileName(PlaceId place) => $"peers-{place.ToString().ToLowerInvariant()}.json";

    public static Dictionary<string, PairedPeer> LoadPeers(string home, PlaceId place)
    {
        var file = Path.Combine(PeersDir(home), PeersFileName(place));
        if (!File.Exists(file)) return [];
        try
        {
            var list = JsonSerializer.Deserialize(File.ReadAllBytes(file), Shapes.Default.ListPairedPeer) ?? [];
            var map = new Dictionary<string, PairedPeer>(StringComparer.Ordinal);
            foreach (var p in list)
            {
                var k = p.Spki.ToLowerInvariant();
                if (k.Length == 64) map[k] = p with { Spki = k };
            }
            return map;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void SavePeers(string home, PlaceId place, Dictionary<string, PairedPeer> peers)
    {
        try
        {
            var dir = PeersDir(home);
            Directory.CreateDirectory(dir);
            var list = peers.Values.OrderBy(p => p.Added).ToList();
            var raw = JsonSerializer.SerializeToUtf8Bytes(list, Shapes.Default.ListPairedPeer);
            new Folder(dir, hasWindowsRules: false).Overwrite(raw, PeersFileName(place));
        }
        catch (Trouble)
        {
        }
    }

    public static List<string> LanAddresses(int port)
    {
        var ipv4 = new List<string>();
        var ipv6 = new List<string>();
        try
        {
            foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (iface.OperationalStatus != OperationalStatus.Up || iface.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var uni in iface.GetIPProperties().UnicastAddresses)
                {
                    var addr = uni.Address;
                    if (IPAddress.IsLoopback(addr)) continue;
                    if (addr.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var text = $"{addr}:{port}";
                        if (!ipv4.Contains(text)) ipv4.Add(text);
                    }
                    else if (addr.AddressFamily == AddressFamily.InterNetworkV6 && !addr.IsIPv6LinkLocal)
                    {
                        var clean = addr.ToString().Split('%')[0];
                        var text = $"[{clean}]:{port}";
                        if (!ipv6.Contains(text)) ipv6.Add(text);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        var all = new List<string>(ipv4.Count + ipv6.Count + 1);
        all.AddRange(ipv4);
        all.AddRange(ipv6);
        if (all.Count == 0) all.Add($"127.0.0.1:{port}");
        return all;
    }
}

/// <summary>连接端向正本端发起六位短码承诺配对的客户端流程。</summary>
internal static class PeerClient
{
    public static string BaseUrl(string rawHost)
    {
        var trimmed = rawHost.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed)) throw new Trouble(TroubleCode.BadServer, "要填对面设备的地址和端口");
        var withScheme = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : $"https://{trimmed}";
        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host.Length == 0)
        {
            throw new Trouble(TroubleCode.BadServer, "设备地址不对，像 192.168.1.18:48721");
        }
        return uri.GetLeftPart(UriPartial.Authority);
    }

    public static async Task<PeerPairingSession> BeginPairing(
        string host,
        string? expectedSpki,
        string ticket,
        string myDeviceName,
        Wires wires,
        CancellationToken cancel)
    {
        var baseUrl = BaseUrl(host);
        var identity = wires.DeviceIdentity();
        var clientNonce = PeerSAS.RandomNonce();
        byte[]? observedServerSpki = null;
        var spkiGate = new Lock();

        using var probeWire = wires.MakePeerPairingWire(expectedSpki, spki =>
        {
            lock (spkiGate) observedServerSpki = spki;
        });

        // 若还没有正本端 SPKI（手工输入 IP:端口），先走一次 mTLS 握手拿到真实服务端 SPKI DER。
        try
        {
            _ = await probeWire.Send(
                new HttpAsk("GET", new Uri($"{baseUrl}/pair/status?session=probe"), HttpAsk.Table(("Accept", "application/json"))),
                cancel).ConfigureAwait(false);
        }
        catch (Trouble)
        {
            byte[]? seen;
            lock (spkiGate) seen = observedServerSpki;
            if (seen is null) throw;
        }

        byte[]? serverSpki;
        lock (spkiGate) serverSpki = observedServerSpki;
        if (serverSpki is null || serverSpki.Length == 0)
        {
            throw new Trouble(TroubleCode.BadServer, "没拿到对面设备的身份公钥");
        }
        var serverSpkiHex = PeerSAS.SpkiFingerprint(serverSpki);
        if (!string.IsNullOrEmpty(expectedSpki) && !PeerSAS.ConstantTimeEquals(serverSpkiHex, expectedSpki))
        {
            throw new Trouble(TroubleCode.Untrusted, "对面设备的公钥指纹与二维码里的不一致，已断开");
        }

        var commitHex = PeerSAS.Commit(identity.SpkiBytes, serverSpki, clientNonce);
        var commitBody = $"{{\"commit\":{Json.Quote(commitHex)},\"device\":{Json.Quote(myDeviceName)},\"ticket\":{Json.Quote(ticket)}}}";
        var commitReply = await probeWire.Send(
            new HttpAsk(
                "POST",
                new Uri($"{baseUrl}/pair/commit"),
                HttpAsk.Table(("Content-Type", "application/json"), ("Accept", "application/json")),
                Encoding.UTF8.GetBytes(commitBody)),
            cancel).ConfigureAwait(false);
        CheckPairReply(commitReply);
        var commitObj = Json.Read(commitReply.Body);
        var session = commitObj.Text("session") ?? throw Json.Broken();
        var naHex = commitObj.Text("serverNonce") ?? throw Json.Broken();
        if (PeerSAS.FromHex(naHex) is not { Length: 32 } serverNonce) throw Json.Broken();
        var serverDevice = commitObj.Text("device") ?? "另一台设备";
        var remotePlace = commitObj.Text("place") ?? "远端笔记";

        var revealBody = $"{{\"session\":{Json.Quote(session)},\"clientNonce\":{Json.Quote(PeerSAS.Hex(clientNonce))}}}";
        var revealReply = await probeWire.Send(
            new HttpAsk(
                "POST",
                new Uri($"{baseUrl}/pair/reveal"),
                HttpAsk.Table(("Content-Type", "application/json"), ("Accept", "application/json")),
                Encoding.UTF8.GetBytes(revealBody)),
            cancel).ConfigureAwait(false);
        CheckPairReply(revealReply);

        var localCode = PeerSAS.Code(serverSpki, identity.SpkiBytes, serverNonce, clientNonce);
        var hostAddr = baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? baseUrl["https://".Length..] : baseUrl;
        return new PeerPairingSession(
            Session: session,
            Host: hostAddr,
            ServerSpki: serverSpkiHex,
            ServerName: serverDevice,
            PlaceName: remotePlace,
            Code: localCode);
    }

    public static async Task<Origin.Peer?> ConfirmPairing(
        PeerPairingSession pairing,
        bool matched,
        Wires wires,
        CancellationToken cancel)
    {
        var baseUrl = BaseUrl(pairing.Host);
        using var wire = wires.MakePeerPairingWire(pairing.ServerSpki, _ => { });
        var body = $"{{\"session\":{Json.Quote(pairing.Session)},\"matched\":{(matched ? "true" : "false")}}}";
        var reply = await wire.Send(
            new HttpAsk(
                "POST",
                new Uri($"{baseUrl}/pair/confirm"),
                HttpAsk.Table(("Content-Type", "application/json"), ("Accept", "application/json")),
                Encoding.UTF8.GetBytes(body)),
            cancel).ConfigureAwait(false);
        if (!matched) return null;
        CheckPairReply(reply);

        var status = Json.Read(reply.Body).Text("status") ?? "";
        if (status == "paired")
        {
            return new Origin.Peer(pairing.Host, pairing.ServerSpki, pairing.ServerName);
        }
        if (status == "rejected")
        {
            throw new Trouble(TroubleCode.Cancelled, "对面设备点了数字不一致，配对已取消");
        }

        // 等正本端用户在屏幕上点“两边数字一样”（最多 90 秒）
        for (var i = 0; i < 180; i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancel).ConfigureAwait(false);
            var poll = await wire.Send(
                new HttpAsk(
                    "GET",
                    new Uri($"{baseUrl}/pair/status?session={Percent.EncodeAll(pairing.Session)}"),
                    HttpAsk.Table(("Accept", "application/json"))),
                cancel).ConfigureAwait(false);
            CheckPairReply(poll);
            switch (Json.Read(poll.Body).Text("status"))
            {
                case "paired":
                    return new Origin.Peer(pairing.Host, pairing.ServerSpki, pairing.ServerName);
                case "rejected":
                    throw new Trouble(TroubleCode.Cancelled, "对面设备取消了这次配对");
            }
        }
        throw new Trouble(TroubleCode.Slow, "等太久，对面设备还没有确认六位数字");
    }

    private static void CheckPairReply(HttpReply reply)
    {
        if (reply.IsDone) return;
        var err = Json.Maybe(reply.Body)?.Text("error");
        if (reply.Status == 429 || err == "cooldown")
        {
            var secs = Json.Maybe(reply.Body)?.Number("retry_after") ?? 60;
            throw new Trouble(TroubleCode.Busy, $"配对连续不一致，对面正在冷却，过 {secs} 秒再试")
            {
                Wait = TimeSpan.FromSeconds(secs),
            };
        }
        if (reply.Status == 403 && err == "pairing_closed")
        {
            throw new Trouble(TroubleCode.NoPermission, "对面设备还没打开“让别的设备连这处”配对页");
        }
        if (reply.Status == 403 && err == "ticket_expired")
        {
            throw new Trouble(TroubleCode.BadCredentials, "二维码已经过期或用过了，请在对面重新打开配对页");
        }
        if (reply.Status == 403 && err == "commit_mismatch")
        {
            throw new Trouble(TroubleCode.Untrusted, "配对承诺校验不一致，连接已断开");
        }
        throw new Trouble(TroubleCode.BadServer, $"配对失败（{reply.Status}）");
    }
}
