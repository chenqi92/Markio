namespace Markio;

/// <summary>
/// 别的程序正开着这个文件时，等一等再试。杀毒软件、OneDrive、索引服务常常刚好打开看一眼，一会儿就好。
/// </summary>
internal static class Busy
{
    /// <summary>每次隔多少毫秒，加起来一秒半。</summary>
    private static readonly int[] Pauses = [20, 50, 100, 200, 400, 700];

    /// <param name="what">报错时怎么称呼它。</param>
    public static T Wait<T>(string what, Func<T> work)
    {
        foreach (var pause in Pauses)
        {
            try
            {
                return work();
            }
            catch (Exception error) when (IsIt(error))
            {
                Thread.Sleep(pause);
            }
        }
        try
        {
            return work();
        }
        catch (Exception error) when (IsIt(error))
        {
            throw new Trouble(TroubleCode.Other, $"{what}正被别的程序用着，关掉它再试一次", error);
        }
    }

    public static void Wait(string what, Action work) => Wait(what, () =>
    {
        work();
        return 0;
    });

    public static bool IsIt(Exception error)
    {
        if (error is not IOException) return false;
        // Linux 和 macOS 上只有跑测试时才碰得到。
        if (!OperatingSystem.IsWindows()) return error.HResult is 11 or 35;
        // 共享冲突、锁住了一段、换不下来原来的、被映射进了内存。
        return (error.HResult & 0xFFFF) is 32 or 33 or 1175 or 1224;
    }
}
