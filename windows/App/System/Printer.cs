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
        web.NavigationStarting += (sender, args) =>
        {
            if (args.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
            args.Cancel = true;
            // 打不开就算了，这个窗口里没有地方说。
            if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var link) && link.Scheme is "http" or "https" or "mailto") _ = Windows.System.Launcher.LaunchUriAsync(link);
        };
        web.Navigate(new Uri(file).AbsoluteUri);
    }

    /// <summary>直接出 PDF 文件，不经过打印框；优先走 CDP A4 矢量标签大纲输出并经 PdfTailPatcher 修正部首字映射与书签。</summary>
    public static async Task ExportPdf(
        Window window,
        string page,
        string outputFile,
        string? docTitle = null,
        IReadOnlyList<PdfOutlineHeading>? headings = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Markio");
        Directory.CreateDirectory(folder);
        var htmlFile = Path.Combine(folder, $"{Guid.NewGuid():N}.html");
        await File.WriteAllTextAsync(htmlFile, page);
        var view = new WebView2 { Width = 900, Height = 1200, Opacity = 0, IsHitTestVisible = false };
        var hostGrid = window.Content as Grid;
        hostGrid?.Children.Add(view);
        try
        {
            await view.EnsureCoreWebView2Async(
                await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(Home, "web"), new CoreWebView2EnvironmentOptions()));
            var web = view.CoreWebView2;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationCompleted += (_, args) => ready.TrySetResult(args.IsSuccess);
            web.Navigate(new Uri(htmlFile).AbsoluteUri);
            var ok = await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (!ok) throw new Trouble(TroubleCode.Other, "生成 PDF 页面失败");

            byte[]? rawPdf = null;
            try
            {
                const string cdpParams =
                    "{\"landscape\":false,\"displayHeaderFooter\":false,\"printBackground\":true," +
                    "\"paperWidth\":8.27,\"paperHeight\":11.69,\"marginTop\":0.55,\"marginBottom\":0.55," +
                    "\"marginLeft\":0.6,\"marginRight\":0.6,\"preferCSSPageSize\":true," +
                    "\"generateTaggedPDF\":true,\"generateDocumentOutline\":true}";
                var cdpJson = await web.CallDevToolsProtocolMethodAsync("Page.printToPDF", cdpParams);
                if (System.Text.Json.Nodes.JsonNode.Parse(cdpJson) is System.Text.Json.Nodes.JsonObject obj &&
                    obj["data"]?.GetValue<string>() is { Length: > 0 } b64)
                {
                    rawPdf = Convert.FromBase64String(b64);
                }
            }
            catch
            {
                // 低版本 WebView2 不支持 CDP 参数时回退 PrintToPdfAsync。
            }

            if (rawPdf is { Length: > 0 })
            {
                var patched = PdfTailPatcher.Patch(rawPdf, docTitle, headings);
                await File.WriteAllBytesAsync(outputFile, patched);
            }
            else
            {
                var printSettings = web.Environment.CreatePrintSettings();
                printSettings.ShouldPrintBackgrounds = true;
                printSettings.ShouldPrintHeaderAndFooter = false;
                var printed = await web.PrintToPdfAsync(outputFile, printSettings);
                if (!printed) throw new Trouble(TroubleCode.Other, "导出 PDF 文件失败");
                var existingBytes = await File.ReadAllBytesAsync(outputFile);
                var patched = PdfTailPatcher.Patch(existingBytes, docTitle, headings);
                await File.WriteAllBytesAsync(outputFile, patched);
            }
        }
        catch (Exception error) when (error is FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            throw new Trouble(TroubleCode.Other, "这台电脑没装 WebView2，导出 PDF 要用到它");
        }
        finally
        {
            hostGrid?.Children.Remove(view);
            view.Close();
            try { File.Delete(htmlFile); } catch { }
        }
    }
}
