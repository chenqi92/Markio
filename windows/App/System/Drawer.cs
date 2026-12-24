using System.Runtime.InteropServices.WindowsRuntime;
using Markio.Writing;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace Markio.Ui;

internal static partial class Platform
{
    /// <summary>画图表的。没装 WebView2 的机器上，头一张就知道画不了。</summary>
    public static IDiagramArtist Artist { get; } = new Drawer();

    /// <summary>
    /// 藏着的一个 WebView2，只用来把 mermaid 画成图，不摆在界面上。它要什么都由这里从内存里给，只有一页和一个程序，
    /// 别的地址一概不通：不连网络，也碰不到用户的文件。
    /// </summary>
    private sealed class Drawer : IDiagramArtist
    {
        /// <summary>系统里专门给看不见的窗口用的上级。</summary>
        private const long Nowhere = -3;

        /// <summary>这么久没有图要画，就把它收了，省下那几个进程占的内存。</summary>
        private static readonly TimeSpan Idle = TimeSpan.FromMinutes(2);

        private readonly Dictionary<int, TaskCompletionSource<DiagramDrawing?>> waiting = [];
        private Task<CoreWebView2Controller>? opening;
        private int count;

        public async Task<DiagramDrawing?> Draw(string source, string look, string lookDark, CancellationToken cancel)
        {
            var web = (await (opening ??= Open())).CoreWebView2;
            var id = ++count;
            var answer = waiting[id] = new TaskCompletionSource<DiagramDrawing?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = cancel.Register(() => answer.TrySetCanceled(cancel));
            await web.ExecuteScriptAsync($"{DiagramLook.Call(id, source, look, lookDark)}.then(it => chrome.webview.postMessage(it))");
            try
            {
                return await answer.Task;
            }
            finally
            {
                waiting.Remove(id);
                _ = Doze(id);
            }
        }

        private async Task Doze(int last)
        {
            await Task.Delay(Idle);
            if (count == last && waiting.Count == 0) Restart();
        }

        public void Restart()
        {
            var old = opening;
            opening = null;
            foreach (var answer in waiting.Values.ToList()) answer.TrySetCanceled();
            waiting.Clear();
            if (old is { IsCompletedSuccessfully: true }) old.Result.Close();
        }

        private async Task<CoreWebView2Controller> Open()
        {
            var options = new CoreWebView2EnvironmentOptions
            {
                // 看不见的页面系统会放慢，这里不许放慢；域名一个也不解析。
                AdditionalBrowserArguments = "--host-resolver-rules=\"MAP * ~NOTFOUND\" --no-proxy-server --disable-background-networking --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows",
            };
            CoreWebView2Environment environment;
            try
            {
                if (string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString())) throw new DiagramsMissing();
                // 和打印的那一个设置不一样，不能放在同一个文件夹里。
                environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(Home, "diagrams"), options);
            }
            catch (FileNotFoundException error)
            {
                throw new DiagramsMissing(error);
            }
            var program = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "design", "diagrams", DiagramLook.Program));
            var controller = await environment.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle(unchecked((ulong)Nowhere)));
            try
            {
                (controller.IsVisible, controller.Bounds) = (false, new Rect(0, 0, 760, 600));
                await Prepare(controller.CoreWebView2, environment, program);
                return controller;
            }
            catch
            {
                controller.Close();
                throw;
            }
        }

        private async Task Prepare(CoreWebView2 web, CoreWebView2Environment environment, byte[] program)
        {
            var settings = web.Settings;
            (settings.AreDevToolsEnabled, settings.AreDefaultContextMenusEnabled, settings.AreHostObjectsAllowed, settings.AreDefaultScriptDialogsEnabled) = (false, false, false, false);
            (settings.IsReputationCheckingRequired, settings.IsStatusBarEnabled, settings.IsBuiltInErrorPageEnabled) = (false, false, false);
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, args) =>
            {
                var (body, kind) = args.Request.Uri switch
                {
                    DiagramLook.Home => (System.Text.Encoding.UTF8.GetBytes(DiagramLook.Page), "text/html; charset=utf-8"),
                    DiagramLook.Home + DiagramLook.Program => (program, "text/javascript; charset=utf-8"),
                    _ => ([], ""),
                };
                args.Response = kind.Length > 0
                    ? environment.CreateWebResourceResponse(new MemoryStream(body).AsRandomAccessStream(), 200, "OK", $"Content-Type: {kind}")
                    : environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            };
            web.NavigationStarting += (_, args) => args.Cancel = args.Uri != DiagramLook.Home;
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.DownloadStarting += (_, args) => args.Cancel = true;
            web.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            web.ProcessFailed += (_, args) =>
            {
                // 画图、取数那几个小进程它自己会补上，页面、浏览器没了才要重来。
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) Restart();
            };
            web.WebMessageReceived += (_, args) =>
            {
                var (id, drawing) = DiagramLook.Read(args.WebMessageAsJson);
                if (waiting.TryGetValue(id, out var answer)) answer.TrySetResult(drawing);
            };
            await web.AddScriptToExecuteOnDocumentCreatedAsync(DiagramLook.Script);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess) ready.TrySetResult();
                else ready.TrySetException(new IOException($"画图表的那一页没打开：{args.WebErrorStatus}"));
            };
            web.Navigate(DiagramLook.Home);
            await ready.Task;
        }
    }
}
