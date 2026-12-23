using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;

namespace Markio.Ui;

/// <summary>只开一个：两个会抢着写同一个目录库、抢着同步。</summary>
public static class Program
{
    /// <summary>开着的那个一直不答应，最多等这么久。它退的时候最多用 5 秒。</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [STAThread]
    public static void Main(string[] words)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        // 刚点了图标的是这个，能不能到前面来由它说了算，先让给开着的那个。
        AllowSetForegroundWindow(Anyone);
        if (HandOver()) return;
        // 系统那一套靠不住的时候，还有这一道。换个地方又装了一份的，也由它拦住。
        using var only = OnlyOne.Enter(Platform.Home, words, _ => MarkioApp.Call(), Patience).GetAwaiter().GetResult();
        if (only is null) return;
        Application.Start(args =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new MarkioApp();
        });
    }

    /// <summary>已经开着一个，就把这一次交给它。返回交过去了没有。</summary>
    private static bool HandOver()
    {
        try
        {
            var first = AppInstance.FindOrRegisterForKey("Markio");
            if (first.IsCurrent)
            {
                first.Activated += (_, _) => MarkioApp.Call();
                MarkioApp.Leaving = first.UnregisterKey;
                return false;
            }
            var now = AppInstance.GetCurrent().GetActivatedEventArgs();
            // 这个线程不能停在界面的调用上等，换一个线程去说。
            return Task.Run(() => first.RedirectActivationToAsync(now).AsTask()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception error)
        {
            MarkioApp.Faults.Note(error);
            return false;
        }
    }

    private const uint Anyone = 0xFFFFFFFF;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint process);
}

/// <summary>没有 XAML 就没有替我们生成的类型表，系统控件的由它自己报上来。</summary>
public sealed partial class MarkioApp : IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider types = new();

    public IXamlType GetXamlType(Type type) => types.GetXamlType(type);

    public IXamlType GetXamlType(string fullName) => types.GetXamlType(fullName);

    public XmlnsDefinition[] GetXmlnsDefinitions() => types.GetXmlnsDefinitions();
}
