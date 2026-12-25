using System.Globalization;
using System.Runtime.InteropServices;
using Markio.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Data.Xml.Dom;
using Windows.Graphics;
using Windows.UI.Notifications;
using Windows.UI.StartScreen;

namespace Markio.Ui;

/// <summary>第四个节点的 Windows 原生能力：任务栏跳转列表、全局快捷键、可选托盘常驻、置顶待办小窗、本地待办提醒通知与发邮件。</summary>
internal static partial class Platform
{
    private const int HotkeyId = 0x4D4B;
    private const uint TrayUid = 0x4D4B01;
    private const uint WmHotkey = 0x0312;
    private const uint WmCommand = 0x0111;
    private const uint WmTray = 0x8000 + 42;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData);

    private static SubclassProc? subclassDelegate;
    private static IntPtr hookedHwnd;
    private static bool hotkeyRegistered;
    private static bool trayInstalled;
    private static IntPtr trayIconHandle;
    private static Action? hotkeyCallback;
    private static TrayCallbacks? trayCallbacks;

    private sealed record TrayCallbacks(
        Action OnOpen,
        Action OnQuickNote,
        Action OnToday,
        Func<IReadOnlyList<(string Name, Action Open)>> RecentProvider,
        Action OnSync,
        Action OnQuit);

    // MARK: - 任务栏跳转列表（JumpList）

    public static async Task ConfigureJumpList()
    {
        try
        {
            if (!JumpList.IsSupported()) return;
            var list = await JumpList.LoadCurrentAsync();
            list.Items.Clear();
            list.Items.Add(JumpListItem.CreateWithArguments("markio:jump-today", "今日笔记"));
            list.Items.Add(JumpListItem.CreateWithArguments("markio:jump-quick", "随手记"));
            list.Items.Add(JumpListItem.CreateWithArguments("markio:jump-new", "新建文档"));
            await list.SaveAsync();
        }
        catch
        {
            // 未打包桌面进程在某些系统策略下不允许改 JumpList，不耽误使用。
        }
    }

    // MARK: - 窗口总在最前（钉在角上的待办、随手记小窗）

    public static void SetAlwaysOnTop(Window window, bool alwaysOnTop, int width, int height)
    {
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = !alwaysOnTop;
        }
        var scale = (window.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0;
        window.AppWindow.Resize(new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
    }

    // MARK: - 发邮件

    public static async Task SendMail(string subject, string body)
    {
        var clippedBody = body.Length > 16000 ? body[..16000] : body;
        var mailto = $"mailto:?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(clippedBody)}";
        if (Uri.TryCreate(mailto, UriKind.Absolute, out var uri))
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    // MARK: - 待办本地通知调度

    public static void SyncTodoNotifications(IReadOnlyList<Todo> todos, bool enabled)
    {
        try
        {
            var notifier = ToastNotificationManager.CreateToastNotifier("Markio");
            foreach (var existing in notifier.GetScheduledToastNotifications().ToList())
            {
                notifier.RemoveFromSchedule(existing);
            }
            if (!enabled) return;

            var now = DateTimeOffset.Now;
            var scheduled = 0;
            foreach (var todo in todos)
            {
                var parsed = TaskDates.Parse(todo.Text);
                if (parsed.Day is not { } day || parsed.At is not { } at) continue;
                var parts = at.Split(':');
                if (parts.Length != 2 ||
                    !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hh) ||
                    !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mm))
                {
                    continue;
                }
                DateTimeOffset due;
                try
                {
                    due = new DateTimeOffset(day.Year, day.Month, day.Day, hh, mm, 0, now.Offset);
                }
                catch
                {
                    continue;
                }
                if (due <= now.AddSeconds(5)) continue;

                var arg = $"markio:complete-todo:{todo.Card.Id}:{todo.Mark}";
                var xml = new XmlDocument();
                xml.LoadXml(
                    $"<toast launch=\"{EscapeXml(arg)}\">" +
                    "<visual><binding template=\"ToastGeneric\">" +
                    $"<text>{EscapeXml(parsed.Show.Length > 0 ? parsed.Show : todo.Card.Name)}</text>" +
                    $"<text>{EscapeXml(todo.Card.Name)} · {EscapeXml(at)}</text>" +
                    "</binding></visual>" +
                    "<actions>" +
                    $"<action content=\"做完了\" arguments=\"{EscapeXml(arg)}\" activationType=\"foreground\"/>" +
                    "</actions>" +
                    "</toast>");
                notifier.AddToSchedule(new ScheduledToastNotification(xml, due));
                if (++scheduled >= 48) break;
            }
        }
        catch
        {
            // 未注册 AUMID 时静默降级，不阻塞待办编辑。
        }
    }

    private static string EscapeXml(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);

    // MARK: - 全局快捷键（RegisterHotKey）

    public static bool RegisterGlobalHotkey(Window window, string hotkeySpec, Action onTriggered)
    {
        UnregisterGlobalHotkey(window);
        var clean = hotkeySpec.Trim();
        if (clean.Length == 0 || !TryParseWin32Hotkey(clean, out var mods, out var vk)) return false;
        var hwnd = EnsureSubclass(window);
        if (hwnd == IntPtr.Zero) return false;
        hotkeyCallback = onTriggered;
        hotkeyRegistered = RegisterHotKey(hwnd, HotkeyId, mods | 0x4000 /* MOD_NOREPEAT */, vk);
        return hotkeyRegistered;
    }

    public static void UnregisterGlobalHotkey(Window window)
    {
        hotkeyCallback = null;
        if (!hotkeyRegistered) return;
        var hwnd = hookedHwnd != IntPtr.Zero ? hookedHwnd : WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (hwnd != IntPtr.Zero) _ = UnregisterHotKey(hwnd, HotkeyId);
        hotkeyRegistered = false;
    }

    private static bool TryParseWin32Hotkey(string spec, out uint mods, out uint vk)
    {
        (mods, vk) = (0, 0);
        foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= 0x0002; break;
                case "alt": mods |= 0x0001; break;
                case "shift": mods |= 0x0004; break;
                case "win" or "windows": mods |= 0x0008; break;
                default:
                    if (raw.Length == 1 && char.IsAsciiLetterOrDigit(raw[0]))
                    {
                        vk = char.ToUpperInvariant(raw[0]);
                    }
                    else if (raw.StartsWith('F') || raw.StartsWith('f'))
                    {
                        if (int.TryParse(raw.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var fn) && fn is >= 1 and <= 12)
                            vk = (uint)(0x70 + fn - 1);
                    }
                    else if (raw.Equals("Space", StringComparison.OrdinalIgnoreCase))
                    {
                        vk = 0x20;
                    }
                    break;
            }
        }
        return mods != 0 && vk != 0;
    }

    // MARK: - 可选系统托盘图标（Shell_NotifyIconW，默认关）

    public static void ConfigureTray(
        Window window,
        bool enabled,
        Action onOpen,
        Action onQuickNote,
        Action onToday,
        Func<IReadOnlyList<(string Name, Action Open)>> recentProvider,
        Action onSync,
        Action onQuit)
    {
        if (!enabled)
        {
            RemoveTray();
            return;
        }
        var hwnd = EnsureSubclass(window);
        if (hwnd == IntPtr.Zero) return;
        trayCallbacks = new TrayCallbacks(onOpen, onQuickNote, onToday, recentProvider, onSync, onQuit);
        if (trayInstalled) return;

        if (trayIconHandle == IntPtr.Zero)
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Markio.ico");
            if (File.Exists(icoPath)) trayIconHandle = LoadImageW(IntPtr.Zero, icoPath, 1 /* IMAGE_ICON */, 32, 32, 0x0010 /* LR_LOADFROMFILE */);
        }

        var data = new NotifyIconDataW
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
            hWnd = hwnd,
            uID = TrayUid,
            uFlags = 0x0001 | 0x0002 | 0x0004, // NIF_MESSAGE | NIF_ICON | NIF_TIP
            uCallbackMessage = WmTray,
            hIcon = trayIconHandle,
            szTip = "Markio",
        };
        trayInstalled = Shell_NotifyIconW(0x00000000 /* NIM_ADD */, ref data);
    }

    private static void RemoveTray()
    {
        trayCallbacks = null;
        if (!trayInstalled || hookedHwnd == IntPtr.Zero) return;
        var data = new NotifyIconDataW
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
            hWnd = hookedHwnd,
            uID = TrayUid,
        };
        _ = Shell_NotifyIconW(0x00000002 /* NIM_DELETE */, ref data);
        trayInstalled = false;
    }

    private static IntPtr EnsureSubclass(Window window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        if (hookedHwnd == hwnd && subclassDelegate is not null) return hwnd;
        subclassDelegate = WndProc;
        if (SetWindowSubclass(hwnd, subclassDelegate, 1, 0)) hookedHwnd = hwnd;
        return hwnd;
    }

    private static IntPtr WndProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (uMsg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            hotkeyCallback?.Invoke();
            return IntPtr.Zero;
        }
        if (uMsg == WmTray && trayCallbacks is { } cb)
        {
            var mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WmLButtonUp)
            {
                cb.OnOpen();
                return IntPtr.Zero;
            }
            if (mouseMsg is WmRButtonUp or WmContextMenu)
            {
                ShowTrayPopupMenu(hWnd, cb);
                return IntPtr.Zero;
            }
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private static void ShowTrayPopupMenu(IntPtr hWnd, TrayCallbacks cb)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            const uint mfString = 0x0000;
            const uint mfSeparator = 0x0800;
            _ = AppendMenuW(menu, mfString, 1, "随手记");
            _ = AppendMenuW(menu, mfString, 2, "今日笔记");
            var recents = cb.RecentProvider().Take(5).ToList();
            if (recents.Count > 0)
            {
                _ = AppendMenuW(menu, mfSeparator, 0, null);
                for (var i = 0; i < recents.Count; i++) _ = AppendMenuW(menu, mfString, (UIntPtr)(100 + i), recents[i].Name);
            }
            _ = AppendMenuW(menu, mfSeparator, 0, null);
            _ = AppendMenuW(menu, mfString, 3, "现在同步");
            _ = AppendMenuW(menu, mfString, 4, "主窗口");
            _ = AppendMenuW(menu, mfSeparator, 0, null);
            _ = AppendMenuW(menu, mfString, 5, "退出");

            _ = GetCursorPos(out var pt);
            _ = SetForegroundWindow(hWnd);
            var chosen = TrackPopupMenuEx(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, pt.X, pt.Y, hWnd, IntPtr.Zero);
            switch (chosen)
            {
                case 1: cb.OnQuickNote(); break;
                case 2: cb.OnToday(); break;
                case 3: cb.OnSync(); break;
                case 4: cb.OnOpen(); break;
                case 5: cb.OnQuit(); break;
                case >= 100 and < 110 when chosen - 100 < recents.Count:
                    recents[chosen - 100].Open();
                    break;
            }
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconDataW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point { public int X, Y; }

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Win32Point lpPoint);
}
