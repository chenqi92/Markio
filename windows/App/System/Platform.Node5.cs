using System.Text.Json;
using System.Text.Json.Nodes;
using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;

namespace Markio.Ui;

/// <summary>第五个节点的 Windows 原生能力：导入文件挑选、HTML 排版实时预览、可见 WebView2“看见了再剪”窗口与 HKCU markio:// 协议登记。</summary>
internal static partial class Platform
{
    private const string UrlProtocolRegistryPath = @"Software\Classes\markio";

    public static async Task<string?> PickImportFile(Window window)
    {
        var picker = new FileOpenPicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        foreach (var ext in new[] { ".zip", ".docx", ".enex", ".html", ".htm", ".json", ".opml", ".xml", ".md", ".markdown", ".txt", ".bear2bk", ".lakebook", "*" })
        {
            picker.FileTypeFilter.Add(ext);
        }
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>用于公众号主题与订阅全文阅读的安全只读 HTML 预览区（禁脚本、外链走系统浏览器；无 WebView2 时降级纯文本滚动区）。</summary>
    public static (FrameworkElement Element, Action<string> SetHtml) CreateHtmlPreview(double minHeight = 320)
    {
        var host = new Grid { MinHeight = minHeight };
        var fallbackText = Make.Words("", Voice.Text, 14, use: Use.Ink, leading: 1.65, lines: 400);
        var fallbackScroll = Rows.Scroll(new Border { Padding = new Thickness(12), Child = fallbackText });
        var webView = new WebView2 { MinHeight = minHeight };
        host.Children.Add(webView);

        var latestHtml = "<!doctype html><html><body></body></html>";
        var ready = false;
        var failed = false;

        async Task InitAsync()
        {
            try
            {
                var env = await CoreWebView2Environment.CreateWithOptionsAsync(
                    null, Path.Combine(Home, "web"), new CoreWebView2EnvironmentOptions());
                await webView.EnsureCoreWebView2Async(env);
                var core = webView.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsScriptEnabled = false;
                core.NavigationStarting += (sender, args) =>
                {
                    if (args.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                        args.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    args.Cancel = true;
                    if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var ext) && ext.Scheme is "http" or "https")
                    {
                        _ = Windows.System.Launcher.LaunchUriAsync(ext);
                    }
                };
                ready = true;
                core.NavigateToString(latestHtml);
            }
            catch
            {
                failed = true;
                host.Children.Clear();
                fallbackText.Text = StripTagsForFallback(latestHtml);
                host.Children.Add(fallbackScroll);
            }
        }

        host.Loaded += (_, _) =>
        {
            if (!ready && !failed) _ = InitAsync();
        };
        host.Unloaded += (_, _) =>
        {
            try { webView.Close(); } catch { }
        };

        void SetHtml(string html)
        {
            latestHtml = html;
            if (failed)
            {
                fallbackText.Text = StripTagsForFallback(html);
            }
            else if (ready && webView.CoreWebView2 is { } core)
            {
                core.NavigateToString(html);
            }
        }

        return (host, SetHtml);
    }

    private static string StripTagsForFallback(string html)
    {
        var dom = Markio.Text.HtmlPaste.MiniDom.Parse(html);
        return WebClipper.DomText(dom).Trim();
    }

    /// <summary>“看见了再剪”：打开使用者自己操作的可见 WebView2 浏览器窗口（不绕过任何验证码或登录墙），点“剪下这一页”取当前 DOM。</summary>
    public static async Task<(string Url, string Title, string Html)?> CaptureLiveWebPage(Window owner, string initialUrl)
    {
        var startUrl = initialUrl.Trim();
        if (startUrl.Length == 0) startUrl = "https://";
        else if (!startUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                 !startUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            startUrl = "https://" + startUrl;
        }

        var tcs = new TaskCompletionSource<(string Url, string Title, string Html)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var addressBox = new TextBox { Text = startUrl, PlaceholderText = "https://..." };
        var goBtn = new Button { Content = "前往" };
        var captureBtn = new Button { Content = "剪下这一页", IsEnabled = false };
        var cancelBtn = new Button { Content = "取消" };
        var topBar = Make.Line("*,Auto,Auto,Auto", 8, addressBox, goBtn, captureBtn, cancelBtn);
        topBar.Padding = new Thickness(12, 10, 12, 10);

        var webView = new WebView2();
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(topBar, 0);
        Grid.SetRow(webView, 1);
        layout.Children.Add(topBar);
        layout.Children.Add(webView);

        var win = new Window { Title = "看见了再剪 — Markio", Content = layout };
        win.AppWindow.Resize(new SizeInt32(
            Math.Max(960, owner.AppWindow.Size.Width * 4 / 5),
            Math.Max(720, owner.AppWindow.Size.Height * 4 / 5)));

        win.Closed += (_, _) =>
        {
            try { webView.Close(); } catch { }
            tcs.TrySetResult(null);
        };
        cancelBtn.Click += (_, _) => win.Close();
        win.Activate();

        try
        {
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(
                null, Path.Combine(Home, "clipper-web"), new CoreWebView2EnvironmentOptions());
            await webView.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            win.Close();
            throw new Trouble(TroubleCode.Other, "这台电脑没装 WebView2，无法打开内置网页窗口");
        }

        var core = webView.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.NavigationCompleted += (_, _) =>
        {
            addressBox.Text = core.Source ?? addressBox.Text;
            captureBtn.IsEnabled = true;
        };

        void NavigateToInput()
        {
            var target = addressBox.Text.Trim();
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            if (WebClipper.IsPrivateOrLoopbackHost(uri.Host)) return;
            core.Navigate(uri.AbsoluteUri);
        }

        goBtn.Click += (_, _) => NavigateToInput();
        captureBtn.Click += async (_, _) =>
        {
            captureBtn.IsEnabled = false;
            try
            {
                const string script =
                    "JSON.stringify({ url: location.href, title: document.title || '', html: document.documentElement ? document.documentElement.outerHTML : '' })";
                var rawResult = await core.ExecuteScriptAsync(script);
                var jsonStr = JsonSerializer.Deserialize<string>(rawResult);
                if (!string.IsNullOrEmpty(jsonStr) && JsonNode.Parse(jsonStr) is JsonObject obj)
                {
                    var u = obj["url"]?.GetValue<string>() ?? core.Source ?? startUrl;
                    var t = obj["title"]?.GetValue<string>() ?? "";
                    var h = obj["html"]?.GetValue<string>() ?? "";
                    tcs.TrySetResult((u, t, h));
                    win.Close();
                    return;
                }
            }
            catch
            {
            }
            captureBtn.IsEnabled = true;
        };

        NavigateToInput();
        return await tcs.Task;
    }

    // MARK: - HKCU markio:// 协议登记与 .md / .markdown 打开方式关联（仅使用者在设置里主动开关时写入当前账户，绝不碰 HKLM）

    private const string MarkdownProgId = "Markio.Markdown";
    private const string MarkdownProgIdPath = @"Software\Classes\Markio.Markdown";

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static bool IsMarkdownFileAssociationRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(MarkdownProgIdPath);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetMarkdownFileAssociationRegistered(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                Registry.CurrentUser.DeleteSubKeyTree(MarkdownProgIdPath, throwOnMissingSubKey: false);
                foreach (var ext in new[] { ".md", ".markdown" })
                {
                    using var owp = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true);
                    owp?.DeleteValue(MarkdownProgId, throwOnMissingValue: false);
                }
                SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
                return false;
            }

            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            using (var progKey = Registry.CurrentUser.CreateSubKey(MarkdownProgIdPath))
            {
                progKey.SetValue("", "Markdown 文档");
                using var iconKey = progKey.CreateSubKey("DefaultIcon");
                iconKey.SetValue("", $"\"{exePath}\",0");
                using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
                cmdKey.SetValue("", $"\"{exePath}\" \"%1\"");
            }

            foreach (var ext in new[] { ".md", ".markdown" })
            {
                using var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}");
                if (string.IsNullOrEmpty(extKey.GetValue("") as string))
                {
                    extKey.SetValue("", MarkdownProgId);
                }
                using var owp = extKey.CreateSubKey("OpenWithProgids");
                owp.SetValue(MarkdownProgId, "");
            }

            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
            return true;
        }
        catch
        {
            return IsMarkdownFileAssociationRegistered();
        }
    }

    public static bool IsUrlProtocolRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UrlProtocolRegistryPath);
            return key?.GetValue("URL Protocol") is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetUrlProtocolRegistered(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                Registry.CurrentUser.DeleteSubKeyTree(UrlProtocolRegistryPath, throwOnMissingSubKey: false);
                return false;
            }
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            using var rootKey = Registry.CurrentUser.CreateSubKey(UrlProtocolRegistryPath);
            rootKey.SetValue("", "URL:Markio Protocol");
            rootKey.SetValue("URL Protocol", "");
            using var iconKey = rootKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue("", $"\"{exePath}\",0");
            using var cmdKey = rootKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue("", $"\"{exePath}\" \"%1\"");
            return true;
        }
        catch
        {
            return IsUrlProtocolRegistered();
        }
    }
}
