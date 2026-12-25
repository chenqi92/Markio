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
}
