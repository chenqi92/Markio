using System.Globalization;

namespace Markio;

/// <summary>PROPFIND 的回应。</summary>
internal sealed class DavXml : XmlWalk
{
    public sealed class Entry
    {
        public string Href { get; set; } = "";
        public bool IsFolder { get; set; }
        public long? Size { get; set; }
        public string? Tag { get; set; }
        public string? Modified { get; set; }

        /// <summary>对面单独给这一条的状态，没说就是正常。</summary>
        public int Status { get; set; } = 200;

        public bool IsFine => Status is >= 200 and < 300;
    }

    public static readonly byte[] Ask = """
        <?xml version="1.0" encoding="utf-8"?><propfind xmlns="DAV:"><prop><resourcetype/><getcontentlength/><getlastmodified/><getetag/></prop></propfind>
        """u8.ToArray();

    private readonly List<Entry> entries = [];
    private Entry entry = new();

    /// <summary>一组属性先收着，等看到这一组的状态是 200 才算数。</summary>
    private Entry props = new();

    /// <summary>只认写完整的 multistatus，读不懂就是空的。</summary>
    public static List<Entry>? Read(byte[] body)
    {
        var reader = new DavXml();
        return reader.Run(body, "multistatus") && reader.entries.Count > 0 ? reader.entries : null;
    }

    protected override string NameOf(string name, string space) => space == "DAV:" ? name : "?";

    protected override void Began(string name, string? parent)
    {
        if (name == "response") entry = new Entry();
        else if (name == "propstat") props = new Entry();
        else if (name == "collection" && parent == "resourcetype") props.IsFolder = true;
    }

    protected override void Ended(string name, string? parent, string text)
    {
        text = text.Trim();
        switch (name, parent)
        {
            case ("href", "response"): entry.Href = text; break;
            case ("status", "response"): entry.Status = Code(text); break;
            case ("status", "propstat"): props.Status = Code(text); break;
            case ("getcontentlength", "prop"): props.Size = Number(text); break;
            case ("getetag", "prop"): props.Tag = text.Length == 0 ? null : text; break;
            case ("getlastmodified", "prop"): props.Modified = text.Length == 0 ? null : text; break;
            case ("propstat", _) when props.IsFine:
                entry.IsFolder |= props.IsFolder;
                entry.Size ??= props.Size;
                entry.Tag ??= props.Tag;
                entry.Modified ??= props.Modified;
                break;
            case ("response", _): entries.Add(entry); break;
        }
    }

    private static long? Number(string text) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary><c>HTTP/1.1 200 OK</c> 里的那个数。</summary>
    private static int Code(string line) => (int)(line.Split(' ').Select(Number).FirstOrDefault(number => number is not null) ?? 0);
}
