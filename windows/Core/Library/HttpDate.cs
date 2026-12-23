using System.Globalization;

namespace Markio;

/// <summary><c>Sun, 06 Nov 1994 08:49:37 GMT</c>。各家的写法不全照标准，系统的读法太严，自己拆。</summary>
internal static class HttpDate
{
    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    public static DateTimeOffset? Read(string? text)
    {
        var parts = text?.Split([' ', ',', ':', '-'], StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (parts.Length < 7 || Array.IndexOf(Months, parts[2]) is not (>= 0 and var month)) return null;
        if (Number(parts[1]) is not { } day || Number(parts[3]) is not { } year || Number(parts[4]) is not { } hour) return null;
        if (Number(parts[5]) is not { } minute || Number(parts[6]) is not { } second) return null;
        // 老写法只有两位数的年份。
        if (year < 100) year += year < 70 ? 2000 : 1900;
        if (year is < 1 or > 9998 || day is < 1 or > 31 || hour > 23 || minute > 59 || second > 60) return null;
        return new DateTimeOffset(year, month + 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(day - 1).AddHours(hour).AddMinutes(minute).AddSeconds(second);
    }

    private static int? Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    public static string Write(DateTimeOffset date) => date.ToUniversalTime().ToString("ddd, dd MMM yyyy HH:mm:ss 'GMT'", CultureInfo.InvariantCulture);
}
