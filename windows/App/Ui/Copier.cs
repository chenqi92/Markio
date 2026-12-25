using Markio.Text;
using Markio.Writing;
using Windows.ApplicationModel.DataTransfer;

namespace Markio.Ui;

/// <summary>放到剪贴板上的字。系统的习惯是 CRLF 换行。</summary>
internal static class Copier
{
    /// <param name="isSecret">里面有口令：不进剪贴板的历史，也不跟着到别的机器上去。</param>
    public static void Put(string words, bool isSecret = false)
    {
        if (words.Length == 0) return;
        var parcel = new DataPackage();
        parcel.SetText(words.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        if (isSecret) Clipboard.SetContentWithOptions(parcel, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        else Clipboard.SetContent(parcel);
    }

    /// <summary>本应用内部拷贝：带上原文标记，贴回本应用时原封不动还原。</summary>
    public static void PutIntraApp(string rawMarkdown)
    {
        if (rawMarkdown.Length == 0) return;
        var parcel = new DataPackage();
        parcel.SetText(rawMarkdown.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        parcel.SetData(Editor.IntraAppRawFormat, rawMarkdown);
        Clipboard.SetContent(parcel);
    }

    /// <summary>写入微信公众号专用内联样式 HTML（CF_HTML UTF-8 字节偏移，不放 RTF 免得微信后台误吃丢失样式）。</summary>
    public static void PutWeChatHtml(string wechatHtml, string plainFallback)
    {
        if (wechatHtml.Length == 0) return;
        var parcel = new DataPackage();
        parcel.SetHtmlFormat(CfHtmlFormatter.CreateHtmlFormat(wechatHtml));
        if (plainFallback.Length > 0)
        {
            parcel.SetText(plainFallback.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        }
        Clipboard.SetContent(parcel);
        try { Clipboard.Flush(); } catch { }
    }

    /// <summary>按五种拷贝格式写入系统剪贴板（带样式与微信公众号同时放 CF_HTML 剪贴板片段）。</summary>
    public static void PutFormatted(CopyFormat format, string markdown)
    {
        if (markdown.Length == 0) return;
        if (format == CopyFormat.WeChat)
        {
            var article = NotePublisher.PrepareWeChat(markdown);
            var plain = CopyFormatRenderer.Render(CopyFormat.PlainText, markdown);
            PutWeChatHtml(article.Html, plain);
            return;
        }
        var rendered = CopyFormatRenderer.Render(format, markdown);
        var parcel = new DataPackage();
        switch (format)
        {
            case CopyFormat.RichText:
                parcel.SetHtmlFormat(CfHtmlFormatter.CreateHtmlFormat(rendered));
                parcel.SetText(CopyFormatRenderer.Render(CopyFormat.PlainText, markdown).Replace("\n", "\r\n"));
                break;
            case CopyFormat.Markdown:
                parcel.SetText(rendered.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                parcel.SetData(Editor.IntraAppRawFormat, markdown);
                break;
            default:
                parcel.SetText(rendered.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                break;
        }
        Clipboard.SetContent(parcel);
    }

    public static async Task<string?> Get()
    {
        try
        {
            var content = Clipboard.GetContent();
            return content is not null && content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>解析 Windows CF_HTML 剪贴板格式，取出真正的 HTML 片段。</summary>
    public static string ExtractHtmlFragment(string cfHtml)
    {
        const string startMarker = "<!--StartFragment-->";
        const string endMarker = "<!--EndFragment-->";
        var s = cfHtml.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        var e = cfHtml.IndexOf(endMarker, StringComparison.OrdinalIgnoreCase);
        if (s >= 0 && e > s)
        {
            return cfHtml[(s + startMarker.Length)..e];
        }
        var htmlStart = cfHtml.IndexOf('<');
        return htmlStart >= 0 ? cfHtml[htmlStart..] : cfHtml;
    }
}
