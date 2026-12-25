using System.Globalization;

namespace Markio;

/// <summary>列目录的一页。</summary>
internal sealed class S3Page : XmlWalk
{
    public sealed class Item
    {
        public string Key { get; set; } = "";
        public string? Tag { get; set; }
        public long Size { get; set; } = -1;
        public DateTimeOffset? Modified { get; set; }
    }

    private readonly Dictionary<string, string> fields = [];
    private Item item = new();
    private int folders;

    /// <summary>只看一层的时候，里面有哪些文件夹。</summary>
    public List<string> Folders { get; } = [];

    public List<Item> Items { get; } = [];

    /// <summary>下一页从哪里起，没有了就是空的。</summary>
    public string? Next => fields.GetValueOrDefault("IsTruncated") == "true" ? fields.GetValueOrDefault("NextContinuationToken") : null;

    public static S3Page? Read(byte[] body)
    {
        var page = new S3Page();
        if (!page.Run(body, "ListBucketResult")) return null;
        if (!page.IsEncoded) return page;
        page.Items.ForEach(one => one.Key = Plain(one.Key));
        for (var at = 0; at < page.Folders.Count; at++) page.Folders[at] = Plain(page.Folders[at]);
        return page;
    }

    private bool IsEncoded => fields.GetValueOrDefault("EncodingType") == "url";

    /// <summary>这里的编码把空格写成加号。</summary>
    private static string Plain(string text)
    {
        var spaced = text.Replace('+', ' ');
        return Percent.Decode(spaced) ?? text;
    }

    /// <summary>问的就是这个桶、这个位置，而且一条不少。</summary>
    public bool IsWhole(string bucket, string prefix)
    {
        var there = fields.GetValueOrDefault("Prefix", "");
        if (fields.GetValueOrDefault("Name", bucket) != bucket || (IsEncoded ? Plain(there) : there) != prefix) return false;
        if (Items.Exists(one => one.Key.Length == 0 || one.Size < 0)) return false;
        if (int.TryParse(fields.GetValueOrDefault("KeyCount"), out var count) && count != Items.Count + folders) return false;
        return fields.GetValueOrDefault("IsTruncated") switch
        {
            "true" => fields.GetValueOrDefault("NextContinuationToken") is { Length: > 0 },
            "false" => true,
            _ => false,
        };
    }

    protected override void Began(string name, string? parent)
    {
        if (name == "Contents") item = new Item();
    }

    protected override void Ended(string name, string? parent, string text)
    {
        switch (name, parent)
        {
            case ("Key", "Contents"): item.Key = text; break;
            case ("ETag", "Contents"): item.Tag = text; break;
            case ("Size", "Contents"): item.Size = long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : -1; break;
            case ("LastModified", "Contents"):
                item.Modified = DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;
                break;
            case ("Contents", _): Items.Add(item); break;
            case ("Prefix", "CommonPrefixes"): Folders.Add(text); break;
            case ("CommonPrefixes", _): folders++; break;
            case (_, "ListBucketResult"): fields[name] = text; break;
        }
    }
}
