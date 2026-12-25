namespace Markio;

/// <summary>
/// 是哪一种错。<c>Offline</c> 是根本连不上，<c>Slow</c> 是连上了，等很久也没有回应，<c>Unencodable</c> 是有字存不进这种编码，<c>Cancelled</c> 是人自己不要了，
/// <c>Busy</c> 是对面让歇一会儿，<c>Full</c> 是对面没有空间了，<c>Untrusted</c> 是系统不信对面的证书，<c>Away</c> 是附件还没取到这台设备上。
/// </summary>
public enum TroubleCode { NotFound, Exists, InvalidName, NoPermission, ReadOnly, Offline, Slow, BadCredentials, BadServer, TooLarge, Unreadable, Unencodable, Other, Cancelled, Busy, Full, Untrusted, Away }

/// <summary>说得清楚的错误，<see cref="Exception.Message"/> 直接给人看。</summary>
public sealed class Trouble(TroubleCode code, string message, Exception? cause = null) : Exception(message, cause)
{
    public TroubleCode Code => code;

    /// <summary>对面让歇这么久，<see cref="TroubleCode.Busy"/> 才有。</summary>
    public TimeSpan? Wait { get; init; }

    /// <summary>要人看一眼的证书，<see cref="TroubleCode.Untrusted"/> 才有。</summary>
    public CertificateQuestion? Certificate { get; init; }

    /// <summary>对面够不着，不是哪个文件的事。</summary>
    internal bool IsAway => code is TroubleCode.Offline or TroubleCode.Slow;

    /// <summary>系统的错误换成能给人看的一句。</summary>
    internal static Trouble Of(Exception error, string what) => error switch
    {
        Trouble trouble => trouble,
        Refused refused => refused.Trouble,
        DatabaseFailure => new Trouble(TroubleCode.Other, $"资料库打不开：{error.Message}", error),
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => new Trouble(TroubleCode.NotFound, $"{what}不在了", error),
        UnauthorizedAccessException => new Trouble(TroubleCode.NoPermission, $"没有权限动{what}", error),
        PathTooLongException => TooLong(error, what),
        IOException => Reason(error) switch
        {
            Why.Full => new Trouble(TroubleCode.Other, $"没有空间了，{what}没存进去", error),
            Why.Locked => new Trouble(TroubleCode.ReadOnly, $"{what}所在的地方只能看，不能写", error),
            Why.Name => TooLong(error, what),
            Why.Exists => new Trouble(TroubleCode.Exists, $"{what}已经有了", error),
            Why.Unplugged => new Trouble(TroubleCode.NotFound, $"{what}所在的盘或者网络位置这会儿连不上", error),
            Why.Cloud => new Trouble(TroubleCode.NotFound, $"{what}还在云盘上，这会儿取不下来", error),
            _ => new Trouble(TroubleCode.Other, $"{what}没弄成：{error.Message}", error),
        },
        _ => new Trouble(TroubleCode.Other, $"{what}没弄成：{error.Message}", error),
    };

    private static Trouble TooLong(Exception error, string what) => new(TroubleCode.InvalidName, $"{what}的名字太长或者有不能用的字", error);

    private enum Why { Unknown, Full, Locked, Name, Exists, Unplugged, Cloud }

    /// <summary>Windows 上看 Win32 的错误号，别处看 errno。</summary>
    private static Why Reason(Exception error) => OperatingSystem.IsWindows()
        ? (error.HResult & 0xFFFF) switch
        {
            39 or 112 or 1295 => Why.Full,
            19 => Why.Locked,
            123 or 206 => Why.Name,
            80 or 183 => Why.Exists,
            15 or 21 or 53 or 55 or 59 or 64 or 67 or 1167 or 1222 or 1231 or 1232 => Why.Unplugged,
            >= 358 and <= 404 or 426 or 475 => Why.Cloud,
            _ => Why.Unknown,
        }
        : error.HResult switch
        {
            28 or 122 => Why.Full,
            30 => Why.Locked,
            36 => Why.Name,
            17 => Why.Exists,
            _ => Why.Unknown,
        };
}

/// <summary>写、删没成的原因里，同步要分别对待的两种。其余的都是 <see cref="Markio.Trouble"/>。</summary>
internal sealed class Refused : Exception
{
    /// <summary>那里已经不是说好的那一版了。</summary>
    public bool IsChanged { get; }

    /// <summary>不是“变了”的，就是对面说清楚了不收，东西肯定没写进去。</summary>
    public Trouble Trouble { get; }

    private Refused(bool isChanged, Trouble trouble) : base(trouble.Message) => (IsChanged, Trouble) = (isChanged, trouble);

    public static Refused Changed() => new(true, new Trouble(TroubleCode.Other, "刚刚在别处被改过"));

    public static Refused No(TroubleCode code, string message) => No(new Trouble(code, message));

    public static Refused No(Trouble trouble) => new(false, trouble);
}
