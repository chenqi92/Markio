using Windows.ApplicationModel.DataTransfer;

namespace Markio.Ui;

/// <summary>放到剪贴板上的字。系统的习惯是 CRLF 换行。</summary>
internal static class Copier
{
    public static void Put(string words)
    {
        if (words.Length == 0) return;
        var parcel = new DataPackage();
        parcel.SetText(words.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        Clipboard.SetContent(parcel);
    }
}
