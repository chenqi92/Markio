using System.Globalization;

namespace Markio;

/// <summary>没料到的错，一条一行记在这台电脑上，出了事好查。哪个线程都能叫，自己从不出错。</summary>
public sealed class Faults(string file)
{
    /// <summary>记到这么多就换一本，只留上一本。</summary>
    private const long Most = 512 * 1024;

    private readonly Lock gate = new();
    private string? last;

    public void Note(Exception error)
    {
        var words = string.Join(" | ", error.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        lock (gate)
        {
            // 画一帧错一次的，一秒能错几十次。
            if (words == last) return;
            last = words;
            try
            {
                if (Path.GetDirectoryName(file) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
                if (new FileInfo(file) is { Exists: true, Length: > Most }) File.Move(file, file + ".old", overwrite: true);
                File.AppendAllText(file, $"{DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)} {words}{Environment.NewLine}");
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // 盘满了、不让写，没有别的地方可记。
            }
        }
    }
}
