using System.Net.NetworkInformation;
using Markio.Chat;
using Markio.Design;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Markio.Ui;

internal sealed partial class MainWindow : Window
{
    private readonly Wardrobe wardrobe;
    private readonly IMemory memory;
    private readonly FileLibrary library;
    private readonly AppModel model;
    private readonly AddPlace adder;

    /// <summary>从来不换的一层：窗口顶上那条和内容都挂在它上面，换主题只换里面的。</summary>
    private readonly Grid root = new();
    private readonly Border grip = new() { Height = Bar.Tall, VerticalAlignment = VerticalAlignment.Top, Background = Worn.Brush(Tone.White.Faded(0)) };
    private Desk? desk;
    private bool isAsking, isLeft, forceQuit;

    /// <summary>没有缩到任务栏里。</summary>
    private bool isSeen = true;

    /// <summary>字都存好了，正在传最后几个文件。这时候再开一次的，等着自己开。</summary>
    public bool IsLeaving { get; private set; }

    /// <summary>头一个窗口。资料库、开着的字都在它手里，后来的几个跟着它。空的是自己就是。</summary>
    private readonly MainWindow? first;

    /// <summary>另外开着的几个。</summary>
    private readonly List<MainWindow> others = [];

    /// <summary>关掉了，可是还有别的窗口开着：先藏起来，等它们都关了再真的退。</summary>
    private bool isHidden;

    public MainWindow(Wardrobe wardrobe, IMemory memory) : this(wardrobe, memory, null)
    {
    }

    private MainWindow(Wardrobe wardrobe, IMemory memory, MainWindow? first)
    {
        (this.wardrobe, this.memory, this.first) = (wardrobe, memory, first);
        library = first?.library ?? new(Platform.Home, Platform.Files, Environment.MachineName, Platform.Secrets, Platform.Network);
        model = first?.model.Branch() ?? new AppModel(library, memory) { IsDesk = true, Diagrams = new Markio.Writing.Diagrams(Platform.Artist), Assistant = new Assistant(Platform.Home, Platform.Secrets, memory) };
        adder = new AddPlace(this, model);
        // 头一次往一个地方发，先说清楚发去哪里。
        model.Chat!.Consent = async route => await Menus.Ask(root.XamlRoot, $"选中的字和你问到的笔记会发到 {route.Host}", null, "发");
        Title = "Markio";
        if (first is not null) model.Moved += Name;
        Content = root;
        root.Loaded += (_, _) => wardrobe.FollowSystem(root.ActualTheme == ElementTheme.Dark);
        root.ActualThemeChanged += (_, _) =>
        {
            if (wardrobe.Shade == Shade.Auto) wardrobe.FollowSystem(root.ActualTheme == ElementTheme.Dark);
        };
        wardrobe.Changed += Build;
        if (first is null) wardrobe.Transition = RevealTheme;
        model.Troubled += trouble => Say(trouble);
        model.Baffled += MarkioApp.Faults.Note;
        Build();
        Platform.Extend(this, grip, root);
        Place();
        AppWindow.Closing += (sender, args) =>
        {
            if (isLeft) return;
            // 先把最后几个字写进文件再走。
            args.Cancel = true;
            _ = model.Attempt(this.first is null ? Leave : Part);
        };
        Activated += (sender, args) =>
        {
            // 切出去就存、就传，不等那一会儿；回来马上看看别处改了什么。
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                _ = model.Attempt(() => model.Leave());
                return;
            }
            library.Wake();
            model.Assistant?.Sensing.Resume();
            // 单独打开的文件没有来源盯着，自己看一眼。
            if (model.IsLoaded) _ = model.Attempt(library.LookAgain);
        };
        VisibilityChanged += (sender, args) =>
        {
            // 几个窗口都看不见了，才不再挂着等对面。只是没在最前面的，还看得见，照样等。
            isSeen = args.Visible;
            var own = this.first ?? this;
            if (isSeen || !own.isSeen && !own.others.Exists(it => it.isSeen)) library.Front(isSeen);
            if (isSeen) library.Wake();
        };
        if (first is not null) return;
        NetworkChange.NetworkAddressChanged += Connected;
        // 睡着以后挂着的早就断了，先放下；醒来重新挂上，再看一遍。
        Platform.Dozing(isAsleep => DispatcherQueue.TryEnqueue(() =>
        {
            library.Front(!isAsleep && (isSeen || others.Exists(it => it.isSeen)));
            if (!isAsleep) library.Wake();
        }));
        _ = model.Attempt(Begin);
    }

    // 几个窗口

    /// <summary>另开一个窗口，摆上 <paramref name="open"/> 要看的那一篇。空的就停在书架上。</summary>
    public async Task OpenApart(Func<AppModel, Task>? open = null)
    {
        var own = first ?? this;
        var made = new MainWindow(wardrobe, memory, own);
        own.others.Add(made);
        made.Activate();
        await made.model.Join();
        if (open is not null) await open(made.model);
    }

    /// <summary>几个窗口并排开着，任务栏上要看得出是哪一篇。</summary>
    private void Name() => Title = model.Doc is { } id && model.Known(id) is { } card ? card.Name : "Markio";

    /// <summary>另开的这一个关了。字都存好了、问过了才走。</summary>
    private async Task Part()
    {
        if (isAsking || IsLeaving) return;
        isAsking = true;
        try
        {
            if (!await CanLeave()) return;
        }
        finally
        {
            isAsking = false;
        }
        IsLeaving = true;
        wardrobe.Changed -= Build;
        model.Moved -= Name;
        desk?.Leave();
        Platform.Hide(this);
        await model.Part();
        isLeft = true;
        Close();
        first!.others.Remove(this);
        // 头一个早关了，这是最后一个。
        if (first is { isHidden: true, others.Count: 0 }) first.Quit();
    }

    /// <summary>先看见书架，再把上次开着的标签放回来，最后打开从系统里来的那几个。</summary>
    private async Task Begin()
    {
        await model.Begin();
        await model.ShowTrees();
        await model.Restore();
        // 上次开着给别的工具用的口子，接着开。开不了的在设置里说，不拦着人写字。
        if (model.Assistant is { } assistant)
        {
            _ = model.Attempt(() => assistant.Serving.Begin(library));
            assistant.Sensing.Begin(library);
        }
        _ = Platform.ConfigureJumpList();
        RefreshSystemIntegrations();
        if (memory.ClipLoopbackEnabled) model.SetClipLoopbackEnabled(true);
        _ = model.Attempt(model.DrainClipInboxAsync);
        model.Changed += SyncTodoReminders;
        SyncTodoReminders();
        MarkioApp.Inbox.Listen(() => DispatcherQueue.TryEnqueue(() => _ = model.Attempt(Receive)));
    }

    public void RefreshSystemIntegrations()
    {
        if (first is not null) return;
        _ = Platform.RegisterGlobalHotkey(this, memory.GlobalHotkey, () => DispatcherQueue.TryEnqueue(() => QuickNoteWindow.ToggleOrShow(model)));
        Platform.ConfigureTray(
            this,
            memory.TrayEnabled,
            onOpen: () => DispatcherQueue.TryEnqueue(Come),
            onQuickNote: () => DispatcherQueue.TryEnqueue(() => QuickNoteWindow.ToggleOrShow(model)),
            onToday: () => DispatcherQueue.TryEnqueue(() =>
            {
                Come();
                _ = model.Attempt(model.Today);
            }),
            recentProvider: () => [.. model.Docs.Take(5).Select(card => (card.Name, (Action)(() => DispatcherQueue.TryEnqueue(() =>
            {
                Come();
                model.Show(card.Id);
            }))))],
            onSync: () => DispatcherQueue.TryEnqueue(() =>
            {
                foreach (var p in model.Places.Where(p => p.Origin.IsRemote)) model.Run(() => model.Library.Refresh(p.Id));
            }),
            onQuit: () => DispatcherQueue.TryEnqueue(() =>
            {
                forceQuit = true;
                Quit();
            }));
    }

    private void SyncTodoReminders()
    {
        if (!memory.TodoNotificationsEnabled) return;
        _ = model.Attempt(async () =>
        {
            var todos = await model.Library.Todos();
            Platform.SyncTodoNotifications(todos, memory.TodoNotificationsEnabled);
        });
    }

    private async Task Receive()
    {
        // 从外面打开的，键盘跟过去，不留在树里。
        desk?.Rest();
        foreach (var file in MarkioApp.Inbox.Take())
        {
            if (file.Equals("markio:jump-today", StringComparison.OrdinalIgnoreCase))
            {
                Come();
                await model.Today();
            }
            else if (file.Equals("markio:jump-quick", StringComparison.OrdinalIgnoreCase))
            {
                QuickNoteWindow.ToggleOrShow(model);
            }
            else if (file.Equals("markio:jump-new", StringComparison.OrdinalIgnoreCase))
            {
                Come();
                await model.NewDoc();
            }
            else if (file.StartsWith("markio:complete-todo:", StringComparison.OrdinalIgnoreCase))
            {
                await CompleteTodoFromNotification(file["markio:complete-todo:".Length..]);
            }
            else if (file.StartsWith("markio://clip", StringComparison.OrdinalIgnoreCase))
            {
                Come();
                var clipUrl = ExtractClipUrlParam(file);
                if (root.XamlRoot is { } clipRoot) await WebClipDialog.Show(this, clipRoot, model, clipUrl);
            }
            else if (ConnectLink.Parse(file) is { } connect)
            {
                if (root.XamlRoot is { } xamlRoot) await RemoteDialog.Show(xamlRoot, model, connect);
            }
            else
            {
                await model.Open(file);
            }
        }
    }

    private static string? ExtractClipUrlParam(string rawUri)
    {
        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri)) return null;
        var q = uri.Query;
        if (q.StartsWith('?')) q = q[1..];
        foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }
        return null;
    }

    private async Task CompleteTodoFromNotification(string payload)
    {
        var colon = payload.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(payload[(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mark)) return;
        var rawId = payload[..colon];
        var todos = await model.Library.Todos();
        if (todos.FirstOrDefault(t => t.Mark == mark && t.Card.Id.ToString() == rawId) is { } matched)
        {
            await model.Complete(matched);
        }
    }

    /// <summary>和点右上角的叉一样。</summary>
    public void Quit() => _ = model.Attempt(first is null ? Leave : Part);

    /// <summary>网断了又连上，不等它隔很久才再试。这一声在后台线程上。</summary>
    private void Connected(object? sender, EventArgs args)
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return;
            library.Wake();
            DispatcherQueue.TryEnqueue(() => model.Assistant?.Sensing.Resume());
        }
        catch (NetworkInformationException)
        {
            // 系统也说不清，等它自己隔一会儿再试。
        }
    }

    private UIElement? themeVeil;
    private Action? cancelThemeVeil;

    /// <summary>换主题时先拍下旧画面盖在上面，从点的地方在 0.42 秒内晕开，遮住底下长文重排。</summary>
    private async Task RevealTheme(Windows.Foundation.Point? origin, Action applyTheme)
    {
        var (w, h) = (root.ActualWidth, root.ActualHeight);
        if (w < 2 || h < 2)
        {
            applyTheme();
            return;
        }
        DismissThemeVeil();
        RenderTargetBitmap? snapshot = null;
        try
        {
            var captured = new RenderTargetBitmap();
            await captured.RenderAsync(root);
            if (captured.PixelWidth > 0 && captured.PixelHeight > 0) snapshot = captured;
        }
        catch (Exception)
        {
            // 预览宿主不支持截屏时直接换。
        }
        applyTheme();
        if (snapshot is null) return;

        if (Motion.IsReduced)
        {
            var fadeVeil = new Image { Source = snapshot, Width = w, Height = h, Stretch = Stretch.Fill, IsHitTestVisible = false };
            Canvas.SetZIndex(fadeVeil, 100);
            themeVeil = fadeVeil;
            root.Children.Add(fadeVeil);
            Motion.ToOpacity(fadeVeil, 0, Motion.ReducedFadeMs, from: 1, done: DismissThemeVeil);
            return;
        }

        var center = origin ?? new Windows.Foundation.Point(w / 2, h / 2);
        var cx = Math.Clamp(center.X, 0, w);
        var cy = Math.Clamp(center.Y, 0, h);
        var maxDx = Math.Max(cx, w - cx);
        var maxDy = Math.Max(cy, h - cy);
        var maxRadius = Math.Sqrt(maxDx * maxDx + maxDy * maxDy) + 4;

        var veil = new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = w,
            Height = h,
            Fill = new ImageBrush { ImageSource = snapshot, Stretch = Stretch.Fill },
            Data = CutoutGeometry(w, h, cx, cy, 0),
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Canvas.SetZIndex(veil, 100);
        themeVeil = veil;
        root.Children.Add(veil);
        cancelThemeVeil = Motion.AnimateScalar(0, maxRadius, Motion.RevealMs, r => veil.Data = CutoutGeometry(w, h, cx, cy, r), DismissThemeVeil);
    }

    private void DismissThemeVeil()
    {
        var cancel = cancelThemeVeil;
        cancelThemeVeil = null;
        cancel?.Invoke();
        if (themeVeil is { } old)
        {
            themeVeil = null;
            root.Children.Remove(old);
        }
    }

    private static PathGeometry CutoutGeometry(double width, double height, double cx, double cy, double radius)
    {
        var outer = new PathFigure
        {
            StartPoint = new(0, 0),
            IsClosed = true,
            IsFilled = true,
            Segments =
            {
                new LineSegment { Point = new(width, 0) },
                new LineSegment { Point = new(width, height) },
                new LineSegment { Point = new(0, height) },
            },
        };
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd, Figures = { outer } };
        if (radius <= 0.5) return geometry;

        const int sides = 48;
        Windows.Foundation.Point ClampedPoint(int step)
        {
            var angle = step * (Math.PI * 2 / sides);
            return new(
                Math.Clamp(cx + radius * Math.Cos(angle), 0, width),
                Math.Clamp(cy + radius * Math.Sin(angle), 0, height));
        }

        var hole = new PathFigure { StartPoint = ClampedPoint(0), IsClosed = true, IsFilled = true };
        for (var i = 1; i < sides; i++) hole.Segments.Add(new LineSegment { Point = ClampedPoint(i) });
        geometry.Figures.Add(hole);
        return geometry;
    }

    /// <summary>照现在的主题搭一遍。正写着的那一篇不关，光标、撤销、滚到哪里都带过去。</summary>
    private void Build()
    {
        root.RequestedTheme = wardrobe.Shade switch { Shade.Light => ElementTheme.Light, Shade.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        Worn.Wear(wardrobe.Look);
        root.Background = Worn.Brush(Use.Page);
        Platform.Tint(this, Worn.Look);
        var baton = desk?.Detach() ?? default;
        desk = new Desk(this, model, memory, adder, baton);
        root.Children.Clear();
        root.Children.Add(grip);
        root.Children.Add(desk);
        if (themeVeil is { } veil) root.Children.Add(veil);
    }

    /// <param name="isAboutModels">直接看“模型”那一节。</param>
    public void OpenSettings(bool isAboutModels = false) => _ = model.Attempt(async () =>
    {
        // 在里面换了主题，关掉以后已经是另一张纸了，光标要自己放回去。
        var wasWriting = desk?.IsWriting == true;
        await SettingsDialog.Show(root.XamlRoot, model, wardrobe, adder, isAboutModels, (first ?? this).RefreshSystemIntegrations);
        (first ?? this).RefreshSystemIntegrations();
        if (wasWriting) desk?.Write();
    });

    /// <summary>写着的手写先放进文章里，没放成返回假。</summary>
    public Task<bool> PutInk() => desk?.PutInk() ?? Task.FromResult(true);

    // 叫到前面、出了事、要走了

    /// <summary>又开了一次：不另开一个，把这个窗口叫到前面来。</summary>
    public void Come()
    {
        if (isHidden) AppWindow.Show();
        isHidden = false;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        Platform.Front(this);
    }

    /// <summary>没料到的错。没存的字当场先留一份，再照常存。</summary>
    public void Hold(Exception error)
    {
        model.KeepNow(TimeSpan.FromSeconds(3));
        Say($"没做成：{error.Message}");
        _ = model.Attempt(() => model.SaveAll(TimeSpan.FromSeconds(5)));
    }

    /// <summary>程序马上就没了，只来得及留一份。哪个线程都能叫。</summary>
    public void Keep() => model.KeepNow(TimeSpan.FromSeconds(3));

    private async Task Leave()
    {
        if (isAsking || IsLeaving) return;
        isAsking = true;
        try
        {
            if (!await CanLeave()) return;
        }
        finally
        {
            isAsking = false;
        }
        if (others.Count > 0 || (memory.TrayEnabled && !forceQuit))
        {
            // 别的窗口里还写着字，或者开了托盘常驻：先收进后台，资料库还开着。默认关着托盘常驻时直接真退出。
            isHidden = true;
            Platform.Hide(this);
            return;
        }
        IsLeaving = true;
        MarkioApp.Leaving();
        NetworkChange.NetworkAddressChanged -= Connected;
        model.Changed -= SyncTodoReminders;
        model.ClipLoopback.Stop();
        Platform.UnregisterGlobalHotkey(this);
        Platform.ConfigureTray(this, false, () => { }, () => { }, () => { }, () => [], () => { }, () => { });
        try
        {
            KeepPlace();
            desk?.Leave();
            // 字都在文件里了，剩下的是往服务器上传，不用看着它等。
            Platform.Hide(this);
            await model.Quit();
        }
        finally
        {
            isLeft = true;
            Close();
        }
    }

    /// <summary>都存进去了才走。没存成的一篇一篇问。</summary>
    private async Task<bool> CanLeave()
    {
        if (!await PutInk()) return false;
        // 只是藏起来、窗口还开着的不用问。
        if ((first is not null || others.Count == 0) && !await Chat.ErrandCard.CanLose(root.XamlRoot, model.Chat?.Unused() ?? [])) return false;
        // 关了自动保存的不用问，没存的字留着底稿，下次开还在。别的窗口里也开着的更不用问。
        while ((await model.SaveAll(TimeSpan.FromSeconds(5))).Where(it => !it.IsShared && (model.SavesItself || it.Trouble is not null || !it.IsKept)).ToList() is [var first, ..])
        {
            if (!await UnsavedDialog.Ask(root.XamlRoot, model, first)) return false;
        }
        // 对话几个窗口共用，最后一个走的才问。
        if (this.first is { } own ? own is { isHidden: true, others.Count: 1 } : !isHidden && others.Count == 0) return await CanLeaveChats();
        return true;
    }

    private async Task<bool> CanLeaveChats()
    {
        while (model.Assistant is { } assistant && await assistant.Unsaved() is { } lost)
        {
            var dialog = Menus.Dialog(root.XamlRoot, $"“{lost.Name}”这次对话还没存进去", Make.Words($"{lost.Unsaved}。不要了的话，说过的就找不回来了。", Voice.Ui, 14, use: Use.Ink2, leading: 1.5, lines: 6));
            (dialog.PrimaryButtonText, dialog.SecondaryButtonText, dialog.CloseButtonText) = ("再试一次", "不要了", "取消");
            var answer = await Menus.Show(dialog);
            if (answer == ContentDialogResult.None) return false;
            if (answer == ContentDialogResult.Secondary) lost.GiveUp();
        }
        return true;
    }

    private Toast? toast;

    /// <summary>在底下说一句。</summary>
    /// <param name="act">后面跟一个能点的，叫什么。</param>
    /// <param name="isGood">做好了，不是没做成。</param>
    public void Say(string words, string? act = null, Action? run = null, bool isGood = false)
    {
        if (toast is not null) root.Children.Remove(toast);
        Toast now = null!;
        now = toast = new Toast(words, act, isGood: isGood, run: () =>
        {
            root.Children.Remove(now);
            run?.Invoke();
        });
        root.Children.Add(now);
        _ = Fade(now);
    }

    private async Task Fade(Toast one)
    {
        await Task.Delay(6000);
        root.Children.Remove(one);
    }

    // 窗口多大、在哪里

    private void Place()
    {
        if (first is { } own)
        {
            // 错开一点，看得出是两个。
            var (at, size) = (own.AppWindow.Position, own.AppWindow.Size);
            var place = new RectInt32(at.X + 40, at.Y + 40, Math.Min(size.Width, Math.Max(760, size.Width * 3 / 4)), Math.Min(size.Height, Math.Max(560, size.Height * 9 / 10)));
            var room = Platform.Room(place);
            AppWindow.MoveAndResize(place with { X = Math.Max(room.X, Math.Min(place.X, room.X + room.Width - place.Width)), Y = Math.Max(room.Y, Math.Min(place.Y, room.Y + room.Height - place.Height)) });
            return;
        }
        if (memory.Window is [var left, var top, var width, var height] && width > 300 && height > 200)
        {
            // 上次用的那块屏幕可能已经拔掉了。
            var area = Platform.Room(new RectInt32(left, top, width, height));
            var isInside = left < area.X + area.Width - 80 && left + width > area.X + 80 && top >= area.Y - 20 && top < area.Y + area.Height - 80;
            if (isInside) AppWindow.MoveAndResize(new RectInt32(left, top, width, height));
            else AppWindow.Resize(new SizeInt32(Math.Min(width, area.Width), Math.Min(height, area.Height)));
            return;
        }
        var scale = root.XamlRoot?.RasterizationScale ?? 1;
        AppWindow.Resize(new SizeInt32((int)(1240 * scale), (int)(820 * scale)));
    }

    private void KeepPlace()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return;
        memory.Window = [AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height];
    }
}
