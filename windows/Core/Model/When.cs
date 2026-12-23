using System.Globalization;

namespace Markio;

/// <summary>时间怎么说给人听。</summary>
public static class When
{
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");

    /// <summary>哪一天几点几分，挑旧版本的时候要分得清。</summary>
    public static string Precise(this DateTimeOffset date, TimeZoneInfo? zone = null) => Local(date, zone).ToString("yyyy年M月d日 HH:mm", Chinese);

    /// <summary>近的说多久以前，远的说哪天。</summary>
    public static string Short(this DateTimeOffset date, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        var moment = now ?? DateTimeOffset.Now;
        var past = moment - date;
        var (day, today) = (Local(date, zone), Local(moment, zone));
        return past switch
        {
            { TotalSeconds: < 60 } => "刚刚",
            { TotalHours: < 1 } => $"{(int)past.TotalMinutes} 分钟前",
            _ when day.Date == today.Date => day.ToString("今天 HH:mm", Chinese),
            _ when day.Date == today.Date.AddDays(-1) => "昨天",
            { TotalDays: < 6 } => day.ToString("ddd", Chinese),
            _ when day.Year == today.Year => day.ToString("M月d日", Chinese),
            _ => day.ToString("yyyy年M月d日", Chinese),
        };
    }

    /// <summary>今日笔记的题目。</summary>
    public static string Heading(this DateOnly day) => day.ToString("M月d日 dddd", Chinese);

    private static DateTimeOffset Local(DateTimeOffset date, TimeZoneInfo? zone) => TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local);
}
