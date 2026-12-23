using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace Markio.Ui;

internal static partial class Platform
{
    /// <summary>另开一个窗口显示要印的样子，里面能挑打印机，也能存成 PDF。印完、取消了自己关上。</summary>
    public static async Task Print(Window window, string title, string page)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Markio");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Guid.NewGuid():N}.html");
        await File.WriteAllTextAsync(file, page);
        var view = new WebView2();
        var own = new Window { Title = title, Content = view };
        own.AppWindow.Resize(new SizeInt32(Math.Max(900, window.AppWindow.Size.Width * 4 / 5), Math.Max(700, window.AppWindow.Size.Height)));
        own.Closed += (_, _) =>
        {
            view.Close();
            File.Delete(file);
        };
        own.Activate();
        try
        {
            // 不放在程序旁边：装在哪里不一定写得进去。
            await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(Home, "web"), new CoreWebView2EnvironmentOptions()));
        }
        catch (Exception error) when (error is FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            own.Close();
            throw new Trouble(TroubleCode.Other, "这台电脑没装 WebView2，打印要用到它");
        }
        var web = view.CoreWebView2;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        await web.AddScriptToExecuteOnDocumentCreatedAsync("addEventListener('afterprint', () => chrome.webview.postMessage('done'))");
        web.WebMessageReceived += (_, _) => own.Close();
        web.NavigationCompleted += (_, _) => web.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
        // 点了里面的链接，用平常的浏览器打开。
        web.NavigationStarting += async (_, args) =>
        {
            if (args.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
            args.Cancel = true;
            await Windows.System.Launcher.LaunchUriAsync(new Uri(args.Uri));
        };
        web.Navigate(new Uri(file).AbsoluteUri);
    }
}
