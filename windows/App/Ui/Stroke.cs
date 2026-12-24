using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Markio.Ui;

/// <summary>要把键盘交给正文的回车。</summary>
internal static class Stroke
{
    /// <summary>
    /// 等这一下按键走完再做。按下去的半路就把焦点交出去的话，同一下回车接着落进正文，把选着的字换成空行。
    /// </summary>
    /// <returns>总是真的，直接当“这一下我接了”。</returns>
    public static bool After(this FrameworkElement at, Action act)
    {
        at.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => act());
        return true;
    }
}
