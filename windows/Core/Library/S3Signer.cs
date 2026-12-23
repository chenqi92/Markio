using System.Globalization;
using System.Text;

namespace Markio;

/// <summary>按 AWS 第四版的办法给请求签名。</summary>
internal sealed record S3Signer(Uri Endpoint, string Region, string Bucket, string KeyId, string Secret)
{
    /// <summary>桶名本来就写在主机名里了。</summary>
    public bool IsHosted => Endpoint.Host.StartsWith(Bucket + ".", StringComparison.OrdinalIgnoreCase);

    /// <param name="isHostStyle">桶名放在主机名里，还是放在路径里。</param>
    /// <param name="now">对面的钟这会儿几点。差太多对面不认。</param>
    public HttpAsk Sign(string method, string key, IReadOnlyDictionary<string, string> query, IReadOnlyDictionary<string, string> headers, byte[]? body, bool isHostStyle, DateTimeOffset now)
    {
        var host = isHostStyle && !IsHosted ? $"{Bucket}.{Endpoint.Host}" : Endpoint.Host;
        if (!Endpoint.IsDefaultPort) host += $":{Endpoint.Port}";
        var path = (isHostStyle ? "/" : $"/{Percent.Encode(Bucket)}/") + Percent.Encode(key);
        var tail = string.Join('&', query.Select(one => (Name: Percent.EncodeAll(one.Key), Value: Percent.EncodeAll(one.Value)))
            .OrderBy(one => one.Name, StringComparer.Ordinal).Select(one => $"{one.Name}={one.Value}"));
        var url = Percent.Exact($"{Endpoint.Scheme}://{host}{path}{(tail.Length == 0 ? "" : "?" + tail)}") ?? throw new Trouble(TroubleCode.BadServer, "S3 的地址不对");
        var time = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var (day, hash) = (time[..8], Digest.Version(body ?? []));

        var all = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = host, ["x-amz-content-sha256"] = hash, ["x-amz-date"] = time };
        foreach (var (name, value) in headers) all[name.ToLowerInvariant()] = value;
        var names = string.Join(';', all.Keys);
        var lines = string.Concat(all.Select(one => $"{one.Key}:{one.Value}\n"));
        var scope = $"{day}/{Region}/s3/aws4_request";
        var what = $"AWS4-HMAC-SHA256\n{time}\n{scope}\n{Digest.Hex(string.Join('\n', method, path, tail, lines, names, hash))}";
        var secret = ((string[])[day, Region, "s3", "aws4_request"]).Aggregate(Encoding.UTF8.GetBytes("AWS4" + Secret), Digest.Sign);
        var signature = Convert.ToHexStringLower(Digest.Sign(secret, what));

        all["authorization"] = $"AWS4-HMAC-SHA256 Credential={KeyId}/{scope}, SignedHeaders={names}, Signature={signature}";
        all.Remove("host");
        all["accept-encoding"] = "identity";
        return new HttpAsk(method, url, new Dictionary<string, string>(all, StringComparer.OrdinalIgnoreCase), body);
    }
}
