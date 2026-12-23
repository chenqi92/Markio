namespace Markio;

/// <summary>
/// Windows 放不下的文件名。别的设备同步过来的名字可能有，硬写会写到别的文件上去：
/// 结尾的点会被悄悄去掉，冒号后面会变成附加数据，反斜杠会跳到别的文件夹。
/// </summary>
internal static class WindowsNames
{
    public const string Unusable = "/\\:*?\"<>|";

    private static readonly HashSet<string> Devices = new(
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. from port in (string[])["COM", "LPT"] from number in "0123456789¹²³" select port + number],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>放不下的原因，放得下就是空的。</summary>
    public static string? Problem(string path)
    {
        foreach (var name in path.Split('/'))
        {
            if (name.IndexOfAny(Unusable.ToCharArray()) is >= 0 and var at) return $"“{name}”里的 {name[at]} 在 Windows 上不能用，换个名字才放得下";
            if (name.Length > 0 && name[^1] is '.' or ' ') return $"“{name}”结尾的点或空格在 Windows 上不能用，换个名字才放得下";
            if (IsDevice(name)) return $"“{name}”是 Windows 留着自己用的名字，换一个才放得下";
        }
        return null;
    }

    /// <summary>和设备撞名的，在前面那一段后面加一道杠。</summary>
    public static string Free(string name) => IsDevice(name) ? Device(name) + "_" + name[Device(name).Length..] : name;

    /// <summary>带着扩展名也算：<c>CON.md</c> 打开的是控制台。</summary>
    private static bool IsDevice(string name) => Devices.Contains(Device(name));

    private static string Device(string name) => (name.IndexOf('.') is >= 0 and var dot ? name[..dot] : name).TrimEnd(' ');
}
