using System.Text;
using System.Xml;

namespace Markio;

/// <summary>
/// 从头到尾走一遍服务器给的 XML。每收完一个元素就叫一次 <see cref="Ended"/>，带着它里面的文字。
/// </summary>
internal abstract class XmlWalk
{
    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CloseInput = true };

    /// <summary>从最外面到当前元素的名字。</summary>
    private readonly List<string> path = [];

    /// <summary>不认得的命名空间里的，换个不会撞上的名字。</summary>
    protected virtual string NameOf(string name, string space) => name;

    protected abstract void Began(string name, string? parent);

    protected abstract void Ended(string name, string? parent, string text);

    /// <summary>
    /// 读通了才是真。最外面要是 <paramref name="root"/>，而且收了尾：登录页、断在半路的、空的都是读不通。
    /// </summary>
    protected bool Run(byte[] body, string root)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(body), Settings);
            var text = new StringBuilder();
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var name = NameOf(reader.LocalName, reader.NamespaceURI);
                        if (path.Count == 0 && name != root) return false;
                        var isEmpty = reader.IsEmptyElement;
                        Began(name, path.LastOrDefault());
                        path.Add(name);
                        text.Clear();
                        if (isEmpty) End(text);
                        break;
                    case XmlNodeType.EndElement:
                        End(text);
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        text.Append(reader.Value);
                        break;
                }
            }
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private void End(StringBuilder text)
    {
        var name = path[^1];
        path.RemoveAt(path.Count - 1);
        Ended(name, path.LastOrDefault(), text.ToString());
        text.Clear();
    }
}
