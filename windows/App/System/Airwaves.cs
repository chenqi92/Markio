using Microsoft.Windows.System.Power;
using Windows.Networking.Connectivity;

namespace Markio.Ui;

/// <summary>Windows 说这会儿的网算不算流量，和电脑是不是要睡了。</summary>
internal sealed class Airwaves : INetwork
{
    private volatile bool isMetered;

    /// <summary>头一次问系统要一小会儿，不占着打开应用的那一下。</summary>
    private readonly Task started;

    public Airwaves() => started = Task.Run(() =>
    {
        // 换了网、人在设置里改了“按流量计费的连接”，都会来说。
        NetworkInformation.NetworkStatusChanged += _ =>
        {
            isMetered = Look();
            Changed?.Invoke();
        };
        isMetered = Look();
    });

    public bool IsMetered
    {
        get
        {
            // 只有同步在后台线程上来问。
            if (!started.IsCompleted) started.ContinueWith(_ => { }, TaskScheduler.Default).Wait();
            return isMetered;
        }
    }

    public event Action? Changed;

    private static bool Look()
    {
        try
        {
            if (NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost() is not { } cost) return false;
            return cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 系统说不清的，当成不算流量，和从前一样。
            return false;
        }
    }

    /// <summary>电脑要睡了是真，醒过来是假。在后台线程上说。</summary>
    public static void Dozing(Action<bool> hear)
    {
        try
        {
            PowerManager.SystemSuspendStatusChanged += (_, _) => hear(PowerManager.SystemSuspendStatus == SystemSuspendStatus.Entering);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // 听不到的，醒来以后切回窗口时也会重新挂。
        }
    }
}
