using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Markio.Ui;

/// <summary>
/// 全应用唯一的动态效果门禁与动画入口。
/// 减弱动态效果打开时：不移动、不缩放，只留 0.15 秒淡入淡出，滚动直接到位；
/// 正常动画时长统一限制在 0.12 到 0.42 秒，并可随时打断。
/// </summary>
internal static class Motion
{
    public const int HoverMs = 120;
    public const int ReducedFadeMs = 150;
    public const int ImageFadeMs = 180;
    public const int ListMs = 280;
    public const int JumpMs = 320;
    public const int RevealMs = 420;

    /// <summary>测试时强制指定减弱动态效果开关；平时为空，跟随系统。</summary>
    public static bool? OverrideReduced { get; set; }

    public static bool IsReduced => OverrideReduced ?? !SystemAnimationsEnabled();

    private static bool SystemAnimationsEnabled()
    {
        try
        {
            return new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static int ClampMs(int ms) => Math.Clamp(ms, 120, 420);

    private static readonly ConditionalWeakTable<DependencyObject, Storyboard> activeStories = [];

    private static void BeginStory(DependencyObject key, Storyboard story)
    {
        if (activeStories.TryGetValue(key, out var previous))
        {
            activeStories.Remove(key);
            previous.Stop();
        }
        activeStories.Add(key, story);
        story.Completed += (_, _) => activeStories.Remove(key);
        story.Begin();
    }

    /// <summary>ScrollViewer 跳转：减弱动态效果时直接到位，否则用系统平滑滚动。</summary>
    public static void ChangeView(ScrollViewer scroll, double? horizontal, double? vertical, float? zoom = null) =>
        scroll.ChangeView(horizontal, vertical, zoom, IsReduced);

    /// <summary>不移动、只变透明度（如悬停 0.12 秒、图片加载完淡入 0.18 秒）。</summary>
    public static void ToOpacity(UIElement target, double to, int ms = HoverMs, double? from = null, Action? done = null)
    {
        var durationMs = IsReduced ? (ms <= HoverMs ? 0 : ReducedFadeMs) : ClampMs(ms);
        if (durationMs <= 0)
        {
            if (activeStories.TryGetValue(target, out var running))
            {
                activeStories.Remove(target);
                running.Stop();
            }
            target.Opacity = to;
            done?.Invoke();
            return;
        }
        if (from is { } initial) target.Opacity = initial;
        var animation = new DoubleAnimation
        {
            From = from ?? target.Opacity,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var story = new Storyboard { Children = { animation } };
        if (done is not null) story.Completed += (_, _) => done();
        BeginStory(target, story);
    }

    /// <summary>封面悬停上浮等位移：减弱动态效果打开时不移动。</summary>
    public static void ToY(TranslateTransform transform, double to, int ms = HoverMs)
    {
        if (IsReduced)
        {
            if (activeStories.TryGetValue(transform, out var running))
            {
                activeStories.Remove(transform);
                running.Stop();
            }
            transform.Y = 0;
            return;
        }
        var animation = new DoubleAnimation
        {
            From = transform.Y,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ClampMs(ms))),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "Y");
        BeginStory(transform, new Storyboard { Children = { animation } });
    }

    /// <summary>主区切页：从书架点开文集时列表从左 12 点处移入（0.28 秒）；减弱动态效果时只做 0.15 秒淡入。</summary>
    public static void Appear(UIElement element, bool slidesFromLeft = false)
    {
        if (IsReduced)
        {
            if (element.RenderTransform is TranslateTransform oldShift) oldShift.X = 0;
            ToOpacity(element, 1, ReducedFadeMs, from: 0);
            return;
        }
        var ms = slidesFromLeft ? ListMs : 160;
        var story = new Storyboard();
        element.Opacity = 0;
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);

        if (slidesFromLeft)
        {
            var shift = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
            element.RenderTransform = shift;
            shift.X = -12;
            var slide = new DoubleAnimation
            {
                From = -12,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(slide, shift);
            Storyboard.SetTargetProperty(slide, "X");
            story.Children.Add(slide);
        }
        BeginStory(element, story);
    }

    /// <summary>列表新建、删除、改名、放回时单行入场让位（0.28 秒；一次变 40 行以上由调用方跳过）。</summary>
    public static void RowEnter(UIElement element)
    {
        if (IsReduced)
        {
            ToOpacity(element, 1, ReducedFadeMs, from: 0);
            return;
        }
        var shift = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = shift;
        element.Opacity = 0;
        shift.Y = 8;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(ListMs));
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var move = new DoubleAnimation { From = 8, To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(move, shift);
        Storyboard.SetTargetProperty(move, "Y");
        BeginStory(element, new Storyboard { Children = { fade, move } });
    }

    /// <summary>标量过渡（如 0.42 秒换主题圆洞扩散、大图双击缩放），返回随时打断的取消动作。</summary>
    public static Action AnimateScalar(double from, double to, int ms, Action<double> apply, Action? done = null)
    {
        if (IsReduced || ms <= 0 || Math.Abs(to - from) < 1e-4)
        {
            apply(to);
            done?.Invoke();
            return static () => { };
        }
        var durationMs = ClampMs(ms);
        var started = Stopwatch.GetTimestamp();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var isStopped = false;
        timer.Tick += (_, _) =>
        {
            if (isStopped) return;
            var t = Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds / durationMs, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 3);
            apply(from + (to - from) * eased);
            if (t < 1) return;
            isStopped = true;
            timer.Stop();
            done?.Invoke();
        };
        apply(from);
        timer.Start();
        return () =>
        {
            if (isStopped) return;
            isStopped = true;
            timer.Stop();
        };
    }

    /// <summary>
    /// 跳到一处：离得远先跳到差 0.6 屏，再在 0.32 秒内滑完最后一段；减弱动态效果打开时直接到位。
    /// 返回的动作一调用就停在当前位置（手一滚、一打字立刻打断）。
    /// </summary>
    public static Action SmoothScroll(double current, double target, double viewport, Action<double> apply, Action? landed = null)
    {
        var distance = target - current;
        if (IsReduced || Math.Abs(distance) < 1 || viewport <= 0)
        {
            apply(target);
            landed?.Invoke();
            return static () => { };
        }
        var maxSpan = viewport * 0.6;
        var start = Math.Abs(distance) > maxSpan ? target - Math.Sign(distance) * maxSpan : current;
        if (Math.Abs(start - current) >= 0.5) apply(start);
        return AnimateScalar(start, target, JumpMs, apply, landed);
    }

    /// <summary>
    /// 跳转停稳后的标记色高亮：0.12 秒亮起、停 0.9 秒、0.4 秒退掉（减弱动态效果时进出均为 0.15 秒）。
    /// 返回的取消动作一调用就立即清零并撤掉。
    /// </summary>
    public static Action RunFlash(Action<double> setAlpha, Action? cleared = null)
    {
        var (riseMs, holdMs, fadeMs) = IsReduced ? (ReducedFadeMs, 900.0, (double)ReducedFadeMs) : (120.0, 900.0, 400.0);
        var totalMs = riseMs + holdMs + fadeMs;
        var started = Stopwatch.GetTimestamp();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var isStopped = false;
        timer.Tick += (_, _) =>
        {
            if (isStopped) return;
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed < riseMs)
            {
                setAlpha(Math.Clamp(elapsed / riseMs, 0, 1));
                return;
            }
            if (elapsed < riseMs + holdMs)
            {
                setAlpha(1);
                return;
            }
            if (elapsed < totalMs)
            {
                var t = (elapsed - riseMs - holdMs) / fadeMs;
                setAlpha(Math.Clamp(1 - t, 0, 1));
                return;
            }
            isStopped = true;
            timer.Stop();
            setAlpha(0);
            cleared?.Invoke();
        };
        setAlpha(0);
        timer.Start();
        return () =>
        {
            if (isStopped) return;
            isStopped = true;
            timer.Stop();
            setAlpha(0);
            cleared?.Invoke();
        };
    }
}
