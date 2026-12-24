using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui;

/// <summary>要把键盘交到别处去的按键。</summary>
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

    /// <summary>点了按钮做什么。是用键盘按的，也等这一下走完：按钮常常跟着就没了，键盘会跳到正文里去。</summary>
    public static void Runs(this ButtonBase button, Action act) => button.Click += (_, _) =>
    {
        if (button.FocusState is FocusState.Keyboard or FocusState.Programmatic) button.After(act);
        else act();
    };
}
